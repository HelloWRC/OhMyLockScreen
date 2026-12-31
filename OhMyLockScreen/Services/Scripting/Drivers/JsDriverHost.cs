using System.Reactive.Disposables;
using System.Runtime.CompilerServices;
using Acornima.Ast;
using Jint;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using OhMyLockScreen.Core.Helpers;
using OhMyLockScreen.Core.Properties;
using OhMyLockScreen.Shared.Abstractions.Services.Scripting;
using OhMyLockScreen.Shared.Extensions.Scripting;
using OhMyLockScreen.Shared.Models;
using OhMyLockScreen.Shared.Models.Scene;
using Windows.UI.Core;

namespace OhMyLockScreen.Services.Scripting.Drivers;

internal sealed class JsDriverHost(IServiceProvider services) : IJsDriverHost
{
    private readonly ConditionalWeakTable<SceneSettings, JsDriverSession> _sessions = new();

    public IDisposable Attach(SceneSettings scene, CoreDispatcher dispatcher)
    {
        // 同一编辑场景的多个呈现器共用覆盖值和订阅。不同视图使用各自的场景快照。
        var session = _sessions.GetValue(scene, _ => new JsDriverSession(services, dispatcher));
        session.Acquire(scene);
        return Disposable.Create(() =>
        {
            if (session.Release())
            {
                _sessions.Remove(scene);
            }
        });
    }
}

internal sealed class JsDriverSession(IServiceProvider services, CoreDispatcher dispatcher)
{
    private readonly Dictionary<ManagedObject, Dictionary<ManagedProperty, JsDriverBinding>> _active =
        new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<JsDriverSourceRegistration, Input> _inputs = [];
    private readonly Dictionary<string, (Prepared<Script> Script, int Users)> _programs = new(StringComparer.Ordinal);
    private readonly Lock _gate = new();
    private HashSet<JsDriverBinding> _pending = [];
    private HashSet<JsDriverBinding> _draining = [];
    private ObservableSettingsGraph? _graph;
    private int _leases;
    private bool _disposed;
    private bool _queued;
    private long _cycle;

    public JsDriverCatalog Catalog => field ??= services.GetRequiredService<JsDriverCatalog>();

    public Prepared<Script> AcquireProgram(string text)
    {
        // 共享解析结果，闭包和全局变量仍按属性隔离。释放最后一个绑定后不再保留脚本。
        if (!_programs.TryGetValue(text, out var entry))
        {
            entry.Script = Engine.PrepareScript($"(() => {{\n{text}\n}})()", "driver.js", strict: true);
        }

        entry.Users++;
        _programs[text] = entry;
        return entry.Script;
    }

    public void ReleaseProgram(string text)
    {
        var entry = _programs[text];
        if (--entry.Users == 0)
        {
            _programs.Remove(text);
        }
        else
        {
            _programs[text] = entry;
        }
    }

    public void Acquire(SceneSettings scene)
    {
        if (++_leases == 1)
        {
            _graph = new ObservableSettingsGraph(scene, OnChange, null, OnStructureChanged);
        }
    }

    public bool Release()
    {
        if (--_leases != 0)
        {
            return false;
        }

        lock (_gate)
        {
            _disposed = true;
            _pending.Clear();
        }
        _graph?.Dispose();
        foreach (var bindings in _active.Values)
        {
            foreach (var binding in bindings.Values)
            {
                binding.Dispose();
            }
        }

        _active.Clear();
        return true;
    }

    private void OnStructureChanged(IReadOnlySet<object> objects)
    {
        _cycle++;
        foreach (var owner in _active.Keys.ToArray())
        {
            if (objects.Contains(owner))
            {
                continue;
            }

            var removed = _active[owner];
            _active.Remove(owner);
            foreach (var binding in removed.Values)
            {
                binding.Dispose();
            }
        }

        foreach (var item in objects)
        {
            if (item is ManagedObject { JsDrivers.Count: > 0 } owner && !_active.ContainsKey(owner))
            {
                Synchronize(owner);
            }
        }
    }

    private void OnChange(object sender, string? property, bool collection)
    {
        if (sender is not ManagedObject owner || property == null)
        {
            return;
        }

        if (property == nameof(ManagedObject.JsDrivers))
        {
            _cycle++;
            Synchronize(owner);
            return;
        }

        if (_active.TryGetValue(owner, out var bindings) &&
            ManagedProperty.GetRegistered(owner.GetType()).TryGetValue(property, out var descriptor) &&
            bindings.TryGetValue(descriptor, out var binding) && binding.UsesBaseValue)
        {
            if (binding.IsPassThrough)
            {
                binding.Evaluate();
            }
            else
            {
                Invalidate(binding);
            }
        }
    }

    private void Synchronize(ManagedObject owner)
    {
        if (!_active.TryGetValue(owner, out var bindings))
        {
            _active.Add(owner, bindings = []);
        }

        foreach (var property in ManagedProperty.GetRegistered(owner.GetType()).Values)
        {
            var definition = owner.GetJsDriver(property);
            if (bindings.TryGetValue(property, out var current) && definition == current.Definition)
            {
                continue;
            }

            if (definition is not { Enabled: true })
            {
                if (bindings.Remove(property))
                {
                    current!.Dispose();
                }

                continue;
            }

            // 先让新闭包接手同一个覆盖槽，避免编辑脚本时短暂显示基础值或重启数据源。
            var binding = new JsDriverBinding(this, owner, property, definition);
            bindings[property] = binding;
            binding.Start();
            current?.Replaced();
        }

        if (bindings.Count == 0)
        {
            _active.Remove(owner);
        }
    }

    public Input Connect(JsDriverSourceRegistration source, JsDriverBinding consumer)
    {
        if (!_inputs.TryGetValue(source, out var input))
        {
            input = new Input(this, source, source.Create(services));
            _inputs.Add(source, input);
        }

        input.Add(consumer);
        return input;
    }

    private void Invalidate(JsDriverBinding binding)
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _pending.Add(binding);
            if (_queued)
            {
                return;
            }

            _queued = true;
        }
        _ = DispatchAsync();
    }

    private async Task DispatchAsync()
    {
        try
        {
            if (await dispatcher.TryRunAsync(CoreDispatcherPriority.Normal, Drain))
            {
                return;
            }
        }
        catch (Exception error)
        {
            if (!_disposed)
            {
                services.GetService<ILogger<JsDriverSession>>()?.LogDebug(error, "无法调度驱动器更新");
            }
        }
        lock (_gate)
        {
            _queued = false;
        }
    }

    private void Drain()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _queued = false;
            (_pending, _draining) = (_draining, _pending);
        }

        _cycle++;
        foreach (var binding in _draining)
        {
            binding.Evaluate();
        }

        _draining.Clear();
    }

    private void ReleaseInput(JsDriverSourceRegistration source, IDisposable subscription)
    {
        _inputs.Remove(source);
        try
        {
            subscription.Dispose();
        }
        catch (Exception error)
        {
            services.GetService<ILogger<JsDriverSession>>()?.LogWarning(error, "释放驱动器来源 {Name} 失败", source.Name);
        }
    }

    internal sealed class Input
    {
        private readonly JsDriverSession _session;
        private readonly JsDriverSourceRegistration _source;
        private readonly JsDriverSourceBinding _binding;
        private readonly IDisposable _subscription;
        private readonly HashSet<JsDriverBinding> _consumers = [];
        private long _lastCycle = -1;
        private object? _value;

        public Input(JsDriverSession session, JsDriverSourceRegistration source, JsDriverSourceBinding binding)
        {
            _session = session;
            _source = source;
            _binding = binding;
            _subscription = binding.Subscribe(OnChanged);
        }

        public object? Read()
        {
            if (_lastCycle != _session._cycle)
            {
                _value = _binding.Read();
                _lastCycle = _session._cycle;
            }
            return _value;
        }

        public void Add(JsDriverBinding consumer)
        {
            lock (_session._gate)
            {
                _consumers.Add(consumer);
            }
        }

        public void Remove(JsDriverBinding consumer)
        {
            lock (_session._gate)
            {
                _consumers.Remove(consumer);
                if (_consumers.Count != 0)
                {
                    return;
                }
            }

            _session.ReleaseInput(_source, _subscription);
        }

        private void OnChanged()
        {
            lock (_session._gate)
            {
                if (_session._disposed || _consumers.Count == 0)
                {
                    return;
                }

                _session._pending.UnionWith(_consumers);
                if (_session._queued)
                {
                    return;
                }

                _session._queued = true;
            }

            _ = _session.DispatchAsync();
        }
    }
}
