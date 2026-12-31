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
    private readonly ConditionalWeakTable<CoreDispatcher, JsDriverFrameClock> _clocks = new();

    public IJsDriverAttachment Attach(SceneSettings scene, CoreDispatcher dispatcher, bool visible = true)
    {
        // 同一编辑场景的多个呈现器共用覆盖值和订阅。不同视图使用各自的场景快照。
        var session = _sessions.GetValue(scene, _ => new JsDriverSession(services, dispatcher,
            _clocks.GetValue(dispatcher, _ => new JsDriverFrameClock(services))));
        session.Acquire(scene, visible);
        return new Attachment(this, scene, session, visible);
    }

    private sealed class Attachment(JsDriverHost host, SceneSettings scene, JsDriverSession session, bool visible)
        : IJsDriverAttachment
    {
        private bool _disposed;

        public void SetVisible(bool value)
        {
            if (_disposed || visible == value) return;
            visible = value;
            session.ChangeVisibility(value);
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            if (visible) session.ChangeVisibility(false);
            if (session.Release())
            {
                host._sessions.Remove(scene);
            }
        }
    }
}

internal sealed class JsDriverSession(IServiceProvider services, CoreDispatcher dispatcher, JsDriverFrameClock clock)
{
    private readonly Dictionary<ManagedObject, Dictionary<ManagedProperty, JsDriverBinding>> _active =
        new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<JsDriverSourceRegistration, Input> _inputs = [];
    private readonly Dictionary<string, (Prepared<Script> Script, int Users)> _programs = new(StringComparer.Ordinal);
    private readonly Lock _gate = new();
    private readonly long _start = clock.Time.GetTimestamp();
    private readonly HashSet<JsDriverBinding> _continuous = [];
    private HashSet<JsDriverBinding> _pending = [];
    private HashSet<JsDriverBinding> _draining = [];
    private ObservableSettingsGraph? _graph;
    private int _leases;
    private int _visiblePresenters;
    private bool _disposed;
    private bool _queued;
    private long _cycle;

    public JsDriverCatalog Catalog => field ??= services.GetRequiredService<JsDriverCatalog>();
    public double SceneMilliseconds { get; private set; }
    public long UnixMilliseconds { get; private set; }

    private void BeginCycle(long timestamp, long unixMilliseconds)
    {
        _cycle++;
        SceneMilliseconds = clock.Time.GetElapsedTime(_start, timestamp).TotalMilliseconds;
        UnixMilliseconds = unixMilliseconds;
    }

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

    public void Acquire(SceneSettings scene, bool visible)
    {
        if (visible) ChangeVisibility(true);
        if (++_leases == 1)
        {
            _graph = new ObservableSettingsGraph(scene, OnChange, null, OnStructureChanged);
        }
    }

    public void ChangeVisibility(bool visible)
    {
        lock (_gate)
        {
            var wasVisible = _visiblePresenters > 0;
            _visiblePresenters += visible ? 1 : -1;
            if (wasVisible == (_visiblePresenters > 0)) return;
        }
        UpdateFrameRequest();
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
        BeginCycle(clock.Time.GetTimestamp(), clock.Time.GetUtcNow().ToUnixTimeMilliseconds());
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
            BeginCycle(clock.Time.GetTimestamp(), clock.Time.GetUtcNow().ToUnixTimeMilliseconds());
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

    public void Animate(JsDriverBinding binding)
    {
        if (_continuous.Add(binding) && _continuous.Count == 1)
        {
            UpdateFrameRequest();
        }
    }

    public void Detach(JsDriverBinding binding)
    {
        _continuous.Remove(binding);
        lock (_gate)
        {
            _pending.Remove(binding);
        }
        UpdateFrameRequest();
    }

    private void Invalidate(JsDriverBinding binding)
    {
        lock (_gate)
        {
            if (_disposed) return;
            _pending.Add(binding);
        }
        UpdateFrameRequest();
    }

    private async Task DispatchAsync()
    {
        try
        {
            if (await dispatcher.TryRunAsync(CoreDispatcherPriority.Normal, UpdateFrameRequest))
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

    private void UpdateFrameRequest()
    {
        bool request;
        lock (_gate)
        {
            request = !_disposed && _visiblePresenters > 0 && (_continuous.Count > 0 || _pending.Count > 0);
            _queued = request;
        }

        if (request)
        {
            clock.Request(this);
        }
        else
        {
            // 只使用 useValue() 的脚本没有外部输入，连续编辑时仍应复用供电订阅。
            clock.Cancel(this, releasePolicy: _disposed || _visiblePresenters == 0 || _programs.Count == 0);
        }
    }

    public void PrepareFrame()
    {
        lock (_gate)
        {
            (_pending, _draining) = (_draining, _pending);
        }
        _draining.UnionWith(_continuous);
    }

    public void Submit(long timestamp, long unixMilliseconds)
    {
        if (!_disposed && _visiblePresenters > 0)
        {
            BeginCycle(timestamp, unixMilliseconds);
            foreach (var binding in _draining)
            {
                binding.Evaluate();
            }
        }
        else if (!_disposed)
        {
            lock (_gate)
            {
                _pending.UnionWith(_draining);
            }
        }

        _draining.Clear();
        UpdateFrameRequest();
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
                if (_session._queued || _session._visiblePresenters == 0)
                {
                    return;
                }

                _session._queued = true;
            }

            _ = _session.DispatchAsync();
        }
    }
}
