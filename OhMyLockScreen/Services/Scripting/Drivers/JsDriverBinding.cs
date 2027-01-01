using Jint;
using Jint.Native;
using Jint.Runtime;
using Jint.Runtime.Interop;
using OhMyLockScreen.Core.Properties;
using OhMyLockScreen.Shared.Extensions.Scripting;
using OhMyLockScreen.Shared.Models;
using OhMyLockScreen.Shared.Models.Scripting;

namespace OhMyLockScreen.Services.Scripting.Drivers;

internal sealed class JsDriverBinding(JsDriverSession session, ManagedObject owner,
    ManagedProperty property, JsDriverDefinition definition) : IDisposable
{
    private readonly Dictionary<string, JsValue> _readers = new(StringComparer.Ordinal);
    private readonly List<JsDriverSession.Input> _inputs = [];
    private Engine? _engine;
    private JsDriverValues? _values;
    private JsValue? _evaluate;
    private long _evaluation;
    private bool _hasProgram;
    private bool _initializing;
    private bool _stopped;

    public JsDriverDefinition Definition => definition;
    public bool UsesBaseValue
    {
        get; private set;
    }
    public bool IsPassThrough => definition.Script == JsDriverDefinition.DefaultScript;

    public void Start()
    {
        try
        {
            if (IsPassThrough)
            {
                // 默认脚本也是临时覆盖。直接传递基础值可保留复杂画刷和插件对象的身份。
                UsesBaseValue = true;
            }
            else
            {
                if (string.IsNullOrWhiteSpace(definition.Script) || definition.Script.Length > 65536)
                {
                    throw new InvalidOperationException("脚本不能为空或超过 65536 个字符。");
                }

                var program = session.AcquireProgram(definition.Script);
                _hasProgram = true;
                _engine = new Engine(options =>
                {
                    options.Strict = true;
                    options.Host.StringCompilationAllowed = false;
                    options.Interop.AllowGetType = false;
                    options.Interop.AllowSystemReflection = false;
                    options.Interop.AllowWrite = false;
                    options.Constraints.MaxArraySize = 65536;
                    options.Constraints.RegexTimeout = TimeSpan.FromMilliseconds(20);
                    options.MaxStatements(20000).LimitRecursion(48).LimitMemory(4 * 1024 * 1024)
                        .TimeoutInterval(TimeSpan.FromMilliseconds(50));
                });
                var catalog = session.Catalog;
                _values = new JsDriverValues(_engine, catalog);
                _engine.Execute(catalog.Library);
                _engine.SetValue("useValue", new ClrFunction(_engine, "useValue", (_, _) => Hook("useValue")));
                _engine.SetValue("useFrameTime", new ClrFunction(_engine, "useFrameTime", (_, _) => Hook("useFrameTime")));
                _engine.SetValue("useSceneTime", new ClrFunction(_engine, "useSceneTime", (_, _) => Hook("useSceneTime")));
                foreach (var source in catalog.Sources)
                {
                    _engine.SetValue(source.Name, new ClrFunction(_engine, source.Name, (_, _) => Hook(source.Name, source)));
                }
                foreach (var transform in catalog.Transforms)
                {
                    _engine.SetValue(transform.Name, new ClrFunction(_engine, transform.Name,
                        (_, args) => _values.Transform(transform, args), transform.Parameters.Count));
                }

                _initializing = true;
                _evaluate = _engine.Evaluate(program);
                _initializing = false;
                if (!_evaluate.IsCallable())
                {
                    throw new InvalidOperationException("脚本初始化时应返回求值函数。");
                }
            }

            Evaluate();
        }
        catch (Exception error)
        {
            Fail(error, initializing: true);
        }
    }

    private JsValue Hook(string name, JsDriverSourceRegistration? source = null)
    {
        if (!_initializing)
        {
            throw new InvalidOperationException("请在脚本初始化时声明 use 函数。");
        }

        if (_readers.TryGetValue(name, out var existing))
        {
            return existing;
        }

        Func<JsValue> read;
        if (source != null)
        {
            var input = session.Connect(source, this);
            _inputs.Add(input);
            read = () => _values!.ToScript(input.Read());
        }
        else if (name == "useValue")
        {
            UsesBaseValue = true;
            read = () => _values!.ToScript(property.GetBaseValue(owner));
        }
        else
        {
            session.Animate(this);
            read = name == "useSceneTime"
                ? () => session.SceneMilliseconds
                : () => (double)session.UnixMilliseconds;
        }

        long lastRead = -1;
        JsValue? snapshot = null;
        var reader = new ClrFunction(_engine!, name + "Value", (_, _) =>
        {
            if (lastRead == _evaluation)
            {
                return snapshot!;
            }

            snapshot = read();
            lastRead = _evaluation;
            return snapshot;
        });
        _readers.Add(name, reader);
        return reader;
    }

    public void Evaluate()
    {
        if (_stopped)
        {
            return;
        }

        var converting = false;
        try
        {
            _evaluation++;
            if (IsPassThrough)
            {
                property.SetTemporaryValue(owner, property.GetBaseValue(owner), this);
            }
            else
            {
                var value = _engine!.Call(_evaluate!);
                if (_stopped)
                {
                    return;
                }

                converting = true;
                if (property is ManagedProperty<double> numeric)
                {
                    // 动画和频谱驱动的数值更新直接走强类型路径，避免每次求值装箱。
                    ((ITemporaryValueTarget)owner).SetTemporaryValue(numeric, JsDriverValues.Number(value), this);
                }
                else
                {
                    var result = _values!.FromScript(value, property.ValueType);
                    if (result == null && !property.AllowsNull)
                    {
                        throw new InvalidOperationException("这个属性不允许返回 null。");
                    }

                    property.SetTemporaryValue(owner, result, this);
                }
            }

            owner.SetJsDriverError(property, null);
        }
        catch (Exception error)
        {
            Fail(error, initializing: false, converting);
        }
    }

    private void Fail(Exception error, bool initializing, bool converting = false)
    {
        var diagnostic = JsDriverDiagnostics.Describe(error, initializing, _engine, definition.Script,
            converting ? _evaluate : null);
        if (initializing || diagnostic.Kind == JsDriverErrorKind.Limit)
        {
            Stop();
        }

        property.ClearTemporaryValue(owner, this);
        owner.SetJsDriverError(property, diagnostic);
    }

    private void Stop()
    {
        if (_stopped)
        {
            return;
        }

        _stopped = true;
        UsesBaseValue = false;
        foreach (var input in _inputs)
        {
            input.Remove(this);
        }

        _inputs.Clear();
        _readers.Clear();
        if (_hasProgram)
        {
            session.ReleaseProgram(definition.Script);
        }

        session.Detach(this);
        _engine?.Dispose();
        _engine = null;
        _values = null;
        _evaluate = null;
    }

    public void Replaced()
    {
        Stop();
        property.ClearTemporaryValue(owner, this);
    }

    public void Dispose()
    {
        Replaced();
        owner.SetJsDriverError(property, null);
    }
}
