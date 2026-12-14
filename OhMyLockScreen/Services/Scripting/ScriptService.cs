using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Acornima;
using Acornima.Ast;
using Jint;
using Jint.Native;
using Jint.Native.Object;
using Jint.Runtime;
using Jint.Runtime.Interop;
using Microsoft.Extensions.Logging;
using OhMyLockScreen.Abstractions.Services.Mcp;
using OhMyLockScreen.Shared.Abstractions.Models.Scene;
using OhMyLockScreen.Shared.Abstractions.Services;
using OhMyLockScreen.Shared.Abstractions.Services.Scene;
using OhMyLockScreen.Shared.Abstractions.Services.Scripting;
using OhMyLockScreen.Shared.Controls.UI;
using OhMyLockScreen.Shared.Helpers.Serialization;
using OhMyLockScreen.Shared.Models.Audio;
using OhMyLockScreen.Shared.Models.FeatureHost;
using OhMyLockScreen.Shared.Models.Media;
using OhMyLockScreen.Shared.Models.Ruleset;
using OhMyLockScreen.Shared.Models.Scene;
using OhMyLockScreen.Shared.Models.Scripting;
using OhMyLockScreen.Shared.Models.SystemStatus;
using OhMyLockScreen.Shared.Models.Weather;
using OhMyLockScreen.Shared.Services.FeatureHost;
using OhMyLockScreen.Shared.Services.Scene;
using Windows.Foundation;
using Windows.UI;
using Windows.UI.Text;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;
using RadialGradientBrush = Microsoft.UI.Xaml.Media.RadialGradientBrush;
using Windows.UI.Composition;

namespace OhMyLockScreen.Services.Scripting;

internal sealed class ScriptService : IScriptService, IDisposable
{
    private const int MaxLogEntries = 200;
    private const int MaxLogMessageLength = 2000;

    private static readonly HashSet<string> ReservedGlobalNames = new(StringComparer.Ordinal)
    {
        "Object", "Function", "Array", "String", "Number", "Boolean", "Symbol", "BigInt",
        "Date", "Math", "JSON", "RegExp", "Error", "EvalError", "RangeError", "ReferenceError",
        "SyntaxError", "TypeError", "URIError", "Promise", "Map", "Set", "WeakMap", "WeakSet",
        "Proxy", "Reflect", "ArrayBuffer", "DataView", "Uint8Array", "Int32Array",
        "undefined", "NaN", "Infinity", "globalThis", "eval", "parseInt", "parseFloat", "isNaN", "isFinite",
        "encodeURI", "decodeURI", "encodeURIComponent", "decodeURIComponent",
        "console", "omls"
    };

    private readonly object _sync = new();
    private readonly SemaphoreSlim _executionGate = new(1, 1);
    private readonly Dictionary<string, Type> _types = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Func<IScriptExecutionContext, object?>> _globals = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Func<IScriptExecutionContext, object?>> _omlsExtensions = new(StringComparer.Ordinal);

    private readonly IServiceProvider _services;
    private readonly ISceneService _scenes;
    private readonly ISceneBlobStorageService _blobs;
    private readonly ISceneEditorSessionService _session;
    private readonly ComponentRegistryService _components;
    private readonly FeatureRegistryService _features;
    private readonly IRulesetService _rules;
    private readonly FontCatalogService _fonts;
    private readonly ILogger<ScriptService> _logger;
    private readonly ScriptObjectMapper _mapper;

    private int _knownPolymorphicVersion = -1;

    public ScriptService(
        IServiceProvider services,
        ISceneService scenes,
        ISceneBlobStorageService blobs,
        ISceneEditorSessionService session,
        ComponentRegistryService components,
        FeatureRegistryService features,
        IRulesetService rules,
        FontCatalogService fonts,
        IEnumerable<ScriptTypeRegistration> typeRegistrations,
        IEnumerable<ScriptGlobalRegistration> globalRegistrations,
        IEnumerable<ScriptOmlsExtensionRegistration> omlsExtensionRegistrations,
        IEnumerable<IScriptHostContributor> contributors,
        ILogger<ScriptService> logger)
    {
        _services = services;
        _scenes = scenes;
        _blobs = blobs;
        _session = session;
        _components = components;
        _features = features;
        _rules = rules;
        _fonts = fonts;
        _logger = logger;
        _mapper = new ScriptObjectMapper(components, features, rules);

        RegisterBuiltinTypes();

        foreach (var registration in typeRegistrations)
        {
            RegisterType(registration.Name, registration.Type);
        }

        foreach (var registration in globalRegistrations)
        {
            RegisterGlobal(registration.Name, registration.Factory);
        }

        foreach (var registration in omlsExtensionRegistrations)
        {
            RegisterOmlsExtension(registration.Name, registration.Factory);
        }

        foreach (var contributor in contributors)
        {
            RegisterContributor(contributor);
        }
    }

    public IReadOnlyDictionary<string, Type> GetRegisteredTypes()
    {
        EnsurePolymorphicTypesSynchronized();
        lock (_sync)
        {
            return new Dictionary<string, Type>(_types, StringComparer.Ordinal);
        }
    }

    public void RegisterType(string name, Type type)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(type);
        lock (_sync)
        {
            _types[name.Trim()] = type;
        }
    }

    public void RegisterGlobal(string name, Func<IScriptExecutionContext, object?> factory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(factory);
        lock (_sync)
        {
            _globals[name.Trim()] = factory;
        }
    }

    public void RegisterOmlsExtension(string name, Func<IScriptExecutionContext, object?> factory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(factory);
        lock (_sync)
        {
            _omlsExtensions[name.Trim()] = factory;
        }
    }

    public void RegisterContributor(IScriptHostContributor contributor)
    {
        ArgumentNullException.ThrowIfNull(contributor);
        contributor.Configure(new HostBuilder(this));
    }

    public async Task<ScriptExecutionResult> ExecuteAsync(
        string script,
        ScriptExecutionOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(script))
        {
            return new ScriptExecutionResult(
                false,
                null,
                [],
                "脚本内容不能为空。",
                "ArgumentException");
        }

        options ??= new ScriptExecutionOptions();
        var stopwatch = Stopwatch.StartNew();
        var logs = new List<ScriptLogEntry>();

        string preparedScript;
        try
        {
            preparedScript = PrepareScript(script);
        }
        catch (ParseErrorException parseError)
        {
            stopwatch.Stop();
            return new ScriptExecutionResult(
                false,
                null,
                logs,
                parseError.Message,
                "SyntaxError",
                parseError.ToString(),
                stopwatch.ElapsedMilliseconds);
        }

        await _executionGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await _session.RunOnDesktopUiAsync(
                () => ExecuteOnUiThread(preparedScript, options, logs, stopwatch, cancellationToken),
                cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException canceled)
        {
            stopwatch.Stop();
            return new ScriptExecutionResult(
                false,
                null,
                logs.ToArray(),
                "脚本执行已取消。",
                nameof(OperationCanceledException),
                canceled.ToString(),
                stopwatch.ElapsedMilliseconds);
        }
        catch (Exception exception)
        {
            stopwatch.Stop();
            return new ScriptExecutionResult(
                false,
                null,
                logs.ToArray(),
                exception.Message,
                exception.GetType().Name,
                exception.ToString(),
                stopwatch.ElapsedMilliseconds);
        }
        finally
        {
            _executionGate.Release();
        }
    }

    private ScriptExecutionResult ExecuteOnUiThread(
        string preparedScript,
        ScriptExecutionOptions options,
        List<ScriptLogEntry> logs,
        Stopwatch stopwatch,
        CancellationToken cancellationToken)
    {
        EnsurePolymorphicTypesSynchronized();

        Dictionary<string, Type> typesSnapshot;
        Dictionary<string, Func<IScriptExecutionContext, object?>> globalsSnapshot;
        Dictionary<string, Func<IScriptExecutionContext, object?>> extensionsSnapshot;
        lock (_sync)
        {
            typesSnapshot = new Dictionary<string, Type>(_types, StringComparer.Ordinal);
            globalsSnapshot = new Dictionary<string, Func<IScriptExecutionContext, object?>>(_globals, StringComparer.Ordinal);
            extensionsSnapshot = new Dictionary<string, Func<IScriptExecutionContext, object?>>(_omlsExtensions, StringComparer.Ordinal);
        }

        var timeout = options.Timeout > TimeSpan.Zero ? options.Timeout : ScriptExecutionOptions.DefaultTimeout;
        var maxStatements = options.MaxStatements > 0 ? options.MaxStatements : ScriptExecutionOptions.DefaultMaxStatements;
        var maxRecursion = options.MaxRecursionDepth > 0 ? options.MaxRecursionDepth : ScriptExecutionOptions.DefaultMaxRecursionDepth;
        var memoryLimit = options.MemoryLimitBytes > 0 ? options.MemoryLimitBytes : ScriptExecutionOptions.DefaultMemoryLimitBytes;

        using var timeoutCts = new CancellationTokenSource(timeout);
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutCts.Token);

        var engineOptions = new Options();
        engineOptions.TimeoutInterval(timeout);
        engineOptions.MaxStatements(maxStatements);
        engineOptions.LimitRecursion(maxRecursion);
        engineOptions.LimitMemory(memoryLimit);
        engineOptions.CancellationToken(linkedCts.Token);
        engineOptions.Interop.AllowGetType = false;
        engineOptions.Interop.AllowSystemReflection = false;
        engineOptions.Interop.AllowWrite = true;
        engineOptions.Interop.AllowOperatorOverloading = true;

        try
        {
            using var engine = new Engine(engineOptions);
            var jsonOptions = McpJsonOptionsFactory.GetOptions();
            var executionContext = new ExecutionContext(_services, linkedCts.Token, logs);

            var consoleBridge = new ScriptConsoleBridge(executionContext, jsonOptions);
            engine.SetValue("console", consoleBridge);

            var typesObject = new JsObject(engine);
            foreach (var (alias, type) in typesSnapshot)
            {
                var typeRef = TypeReference.CreateTypeReference(engine, type);
                typesObject.FastSetDataProperty(alias, typeRef);
                if (IsValidTopLevelIdentifier(alias) && !ReservedGlobalNames.Contains(alias))
                {
                    engine.SetValue(alias, typeRef);
                }
            }

            var sceneManager = new ScriptSceneManager(_scenes, _blobs, _session);
            var omlsApi = new OmlsScriptApi(
                engine,
                _session,
                sceneManager,
                _blobs,
                _components,
                _features,
                _rules,
                _fonts,
                _mapper,
                typesSnapshot);

            var omlsWrapper = ObjectWrapper.Create(engine, omlsApi, typeof(OmlsScriptApi));
            var omlsObject = new JsObject(engine)
            {
                Prototype = omlsWrapper
            };
            omlsObject.FastSetDataProperty("types", typesObject);

            foreach (var (extName, factory) in extensionsSnapshot)
            {
                var extValue = factory(executionContext);
                omlsObject.FastSetDataProperty(extName, JsValue.FromObject(engine, extValue));
            }

            engine.SetValue("omls", omlsObject);

            foreach (var (globalName, factory) in globalsSnapshot)
            {
                if (string.Equals(globalName, "omls", StringComparison.Ordinal)
                    || string.Equals(globalName, "console", StringComparison.Ordinal))
                {
                    continue;
                }

                var globalValue = factory(executionContext);
                engine.SetValue(globalName, JsValue.FromObject(engine, globalValue));
            }

            var evaluationResult = engine.Evaluate(preparedScript);

            if (_session.CurrentScene is { } currentScene)
            {
                // 确保直接修改 Brush 子属性等不触发属性通知的变更有机会被持久化。
                _scenes.QueueSave(currentScene);
            }

            var serialized = ScriptValueSerializer.ToJsonNode(evaluationResult, jsonOptions);
            stopwatch.Stop();
            return new ScriptExecutionResult(
                true,
                serialized,
                logs.ToArray(),
                ElapsedMilliseconds: stopwatch.ElapsedMilliseconds);
        }
        catch (JavaScriptException jsEx)
        {
            stopwatch.Stop();
            _logger.LogDebug(jsEx, "MCP 脚本运行时抛出 JS 异常");
            return new ScriptExecutionResult(
                false,
                null,
                logs.ToArray(),
                jsEx.Message,
                nameof(JavaScriptException),
                jsEx.JavaScriptStackTrace,
                stopwatch.ElapsedMilliseconds);
        }
        catch (ExecutionCanceledException canceledEx)
        {
            stopwatch.Stop();
            var timedOut = timeoutCts.IsCancellationRequested && !cancellationToken.IsCancellationRequested;
            return new ScriptExecutionResult(
                false,
                null,
                logs.ToArray(),
                timedOut ? $"脚本执行超时（>{timeout.TotalMilliseconds:0} ms）。" : "脚本执行已取消。",
                timedOut ? nameof(TimeoutException) : nameof(OperationCanceledException),
                canceledEx.ToString(),
                stopwatch.ElapsedMilliseconds);
        }
        catch (TimeoutException timeoutEx)
        {
            stopwatch.Stop();
            return new ScriptExecutionResult(
                false,
                null,
                logs.ToArray(),
                timeoutEx.Message,
                nameof(TimeoutException),
                timeoutEx.ToString(),
                stopwatch.ElapsedMilliseconds);
        }
        catch (Exception ex) when (ex is MemoryLimitExceededException or StatementsCountOverflowException or RecursionDepthOverflowException)
        {
            stopwatch.Stop();
            return new ScriptExecutionResult(
                false,
                null,
                logs.ToArray(),
                ex.Message,
                ex.GetType().Name,
                ex.ToString(),
                stopwatch.ElapsedMilliseconds);
        }
        catch (Exception ex)
        {
            stopwatch.Stop();
            _logger.LogWarning(ex, "MCP 脚本执行失败");
            return new ScriptExecutionResult(
                false,
                null,
                logs.ToArray(),
                ex.Message,
                ex.GetType().Name,
                ex.ToString(),
                stopwatch.ElapsedMilliseconds);
        }
    }

    internal static string PrepareScript(string script)
    {
        var parser = new Parser(new ParserOptions
        {
            AllowReturnOutsideFunction = true
        });
        var parsed = parser.ParseScript(script);
        return HasTopLevelReturn(parsed)
            ? "(function() {\n" + script + "\n})()"
            : script;
    }

    private static bool HasTopLevelReturn(Node node)
    {
        foreach (var child in node.ChildNodes)
        {
            if (child is ReturnStatement)
            {
                return true;
            }

            if (child is IFunction)
            {
                continue;
            }

            if (HasTopLevelReturn(child))
            {
                return true;
            }
        }

        return false;
    }

    private void RegisterBuiltinTypes()
    {
        Type[] builtins =
        [
            // 核心场景树与规则模型
            typeof(SceneSettings),
            typeof(LayerSettings),
            typeof(ComponentSettings),
            typeof(BackgroundSettings),
            typeof(BackgroundMode),
            typeof(GridElement),
            typeof(GridElementMode),
            typeof(LayoutKind),
            typeof(FeatureInfo),
            typeof(Ruleset),
            typeof(RuleGroup),
            typeof(Rule),
            typeof(RulesetLogicalMode),
            // UWP / 界面布局与画刷类型
            typeof(HorizontalAlignment),
            typeof(VerticalAlignment),
            typeof(Orientation),
            typeof(Thickness),
            typeof(CornerRadius),
            typeof(Color),
            typeof(Colors),
            typeof(ElementTheme),
            typeof(TextAlignment),
            typeof(FontStyle),
            typeof(Brush),
            typeof(SolidColorBrush),
            typeof(LinearGradientBrush),
            typeof(RadialGradientBrush),
            typeof(AcrylicBrush),
            typeof(ImageBrush),
            typeof(BrushMappingMode),
            typeof(GradientSpreadMethod),
            typeof(ColorInterpolationMode),
            typeof(AcrylicBackgroundSource),
            typeof(CompositionColorSpace),
            typeof(Windows.UI.Xaml.Media.Stretch),
            typeof(StretchDirection),
            typeof(AlignmentX),
            typeof(AlignmentY),
            typeof(Point),
            typeof(Size),
            typeof(Rect),
            // 领域枚举
            typeof(SpectrumDock),
            typeof(SpectrumColorSource),
            typeof(MediaTextField),
            typeof(MediaAction),
            typeof(MediaVariant),
            typeof(SystemStatusKind),
            typeof(WeatherAlertTextMode),
            typeof(StrokePosition),
            typeof(OpacityBlendMode)
        ];

        foreach (var type in builtins)
        {
            RegisterType(type.Name, type);
        }

        foreach (var component in _components.Registered)
        {
            if (component.ClientSettingsType is { } settingsType)
            {
                RegisterType(settingsType.Name, settingsType);
            }
        }

        foreach (var feature in _features.Registered)
        {
            if (feature.ClientSettingsType is { } settingsType)
            {
                RegisterType(settingsType.Name, settingsType);
            }
        }

        foreach (var rule in _rules.Rules.Values)
        {
            if (rule.SettingsType is { } settingsType)
            {
                RegisterType(settingsType.Name, settingsType);
            }
        }

        EnsurePolymorphicTypesSynchronized();
    }

    private void EnsurePolymorphicTypesSynchronized()
    {
        var currentVersion = AutoJsonPolymorphicRegistrationHelper.RegistrationVersion;
        if (_knownPolymorphicVersion == currentVersion)
        {
            return;
        }

        lock (_sync)
        {
            currentVersion = AutoJsonPolymorphicRegistrationHelper.RegistrationVersion;
            if (_knownPolymorphicVersion == currentVersion)
            {
                return;
            }

            foreach (var baseType in AutoJsonPolymorphicRegistrationHelper.GetRegisteredBaseTypes())
            {
                foreach (var concreteType in AutoJsonPolymorphicRegistrationHelper.GetDerivedTypes(baseType).Values)
                {
                    _types.TryAdd(concreteType.Name, concreteType);
                }
            }

            _knownPolymorphicVersion = currentVersion;
        }
    }

    private static bool IsValidTopLevelIdentifier(string name)
    {
        if (string.IsNullOrEmpty(name))
        {
            return false;
        }

        if (!(char.IsLetter(name[0]) || name[0] is '_' or '$'))
        {
            return false;
        }

        for (var i = 1; i < name.Length; i++)
        {
            if (!(char.IsLetterOrDigit(name[i]) || name[i] is '_' or '$'))
            {
                return false;
            }
        }

        return true;
    }

    public void Dispose()
    {
        _executionGate.Dispose();
    }

    private sealed class HostBuilder(ScriptService owner) : IScriptHostBuilder
    {
        public IScriptHostBuilder AddType(string name, Type type)
        {
            owner.RegisterType(name, type);
            return this;
        }

        public IScriptHostBuilder AddType<T>(string? name = null)
        {
            var type = typeof(T);
            owner.RegisterType(string.IsNullOrWhiteSpace(name) ? type.Name : name, type);
            return this;
        }

        public IScriptHostBuilder AddGlobal(string name, Func<IScriptExecutionContext, object?> factory)
        {
            owner.RegisterGlobal(name, factory);
            return this;
        }

        public IScriptHostBuilder AddOmlsExtension(string name, Func<IScriptExecutionContext, object?> factory)
        {
            owner.RegisterOmlsExtension(name, factory);
            return this;
        }
    }

    private sealed class ExecutionContext(
        IServiceProvider services,
        CancellationToken cancellationToken,
        List<ScriptLogEntry> logs) : IScriptExecutionContext
    {
        public IServiceProvider Services => services;

        public CancellationToken CancellationToken => cancellationToken;

        public void Log(string level, string message)
        {
            if (logs.Count >= MaxLogEntries)
            {
                return;
            }

            var normalizedLevel = string.IsNullOrWhiteSpace(level) ? "info" : level.Trim().ToLowerInvariant();
            var normalizedMessage = message.Length > MaxLogMessageLength
                ? message[..MaxLogMessageLength] + "…"
                : message;
            logs.Add(new ScriptLogEntry(normalizedLevel, normalizedMessage));
        }
    }

    private sealed class ScriptConsoleBridge(IScriptExecutionContext context, JsonSerializerOptions jsonOptions)
    {
        public void Log(params JsValue[] args) => Write("log", args);
        public void Info(params JsValue[] args) => Write("info", args);
        public void Warn(params JsValue[] args) => Write("warn", args);
        public void Error(params JsValue[] args) => Write("error", args);
        public void Debug(params JsValue[] args) => Write("debug", args);

        private void Write(string level, JsValue[] args)
        {
            if (args.Length == 0)
            {
                context.Log(level, string.Empty);
                return;
            }

            var formatted = string.Join(" ", args.Select(FormatArg));
            context.Log(level, formatted);
        }

        private string FormatArg(JsValue? jsVal)
        {
            if (jsVal is null || jsVal.IsUndefined())
            {
                return "undefined";
            }

            if (jsVal.IsNull())
            {
                return "null";
            }

            if (jsVal.IsString())
            {
                return jsVal.AsString();
            }

            if (jsVal.IsBoolean())
            {
                return jsVal.AsBoolean() ? "true" : "false";
            }

            if (jsVal.IsNumber())
            {
                return jsVal.AsNumber().ToString(CultureInfo.InvariantCulture);
            }

            try
            {
                var node = ScriptValueSerializer.ToJsonNode(jsVal, jsonOptions);
                return node?.ToJsonString(jsonOptions) ?? "null";
            }
            catch
            {
                return jsVal.ToString();
            }
        }
    }
}
