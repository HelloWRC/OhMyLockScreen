using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Sentry;
using Sentry.Extensibility;

namespace OhMyLockScreen.Services;

/// <summary>
/// Tracks cold-start phases from early module initialization through first-frame readiness
/// and emits structured Sentry transactions, spans, measurements, metrics, and breadcrumbs.
/// </summary>
internal static class StartupTelemetry
{
    internal const string TransactionOperation = "app.startup";
    internal const string LockScreenTransactionName = "app.startup.lockscreen";
    internal const string EditorTransactionName = "app.startup.editor";
    internal const string BreadcrumbCategory = "app.startup";

    internal const string MetricDuration = "app.startup.duration";
    internal const string MetricTotalDuration = "app.startup.total_duration";
    internal const string MetricStageDuration = "app.startup.stage.duration";

    internal const string StageModuleInitToAppCtor = "module_init_to_app_ctor";
    internal const string StageAppCtorXaml = "app_ctor_xaml";
    internal const string StageAppCtorToActivation = "app_ctor_to_activation";
    internal const string StageLoadingOverlayShow = "loading_overlay_show";
    internal const string StageLoadingOverlayDefer = "loading_overlay_defer";
    internal const string StageHostCreateJsonPolymorphic = "host_create.json_polymorphic";
    internal const string StageHostCreateSentryPrecheck = "host_create.sentry_precheck";
    internal const string StageHostCreateBuild = "host_create.host_build";
    internal const string StageHostCreate = "host_create";
    internal const string StageHostSettingsLoad = "host.settings_load";
    internal const string StageHostSentryUidSync = "host.sentry_uid_sync";
    internal const string StageHostSceneServiceInit = "host.scene_service_init";
    internal const string StageHostServicesStart = "host.services_start";
    internal const string StageViewDispatchToUi = "view.dispatch_to_ui";
    internal const string StageViewWindowPrepare = "view.window_prepare";
    internal const string StageViewNavigate = "view.navigate";
    internal const string StageViewWindowActivate = "view.window_activate";
    internal const string StagePageWaitForLoaded = "page.wait_for_loaded";
    internal const string StageLockScreenSceneReload = "lockscreen.scene_reload";
    internal const string StageLockScreenSceneLoad = "lockscreen.scene_load";
    internal const string StageLockScreenSceneMountLayout = "lockscreen.scene_mount_layout";
    internal const string StageLockScreenBackgroundReady = "lockscreen.background_ready";
    internal const string StageLockScreenRevealDefer = "lockscreen.reveal_defer";
    internal const string StageEditorScenesRefresh = "editor.scenes_refresh";
    internal const string StageOobeLoaded = "oobe.loaded";

    internal const string OutcomeOk = "ok";
    internal const string OutcomeError = "error";
    internal const string OutcomeDismissed = "dismissed";
    internal const string OutcomeUnloaded = "unloaded";
    internal const string OutcomeWindowClosed = "window_closed";
    internal const string OutcomeSuspended = "suspended";
    internal const string OutcomeAppExit = "app_exit";

    private readonly record struct RecordedStage(string Stage, double DurationMs);

    private static readonly object Sync = new();
    private static readonly List<RecordedStage> PreHostStages = [];
    private static readonly List<RecordedStage> AllStages = [];
    private static readonly Dictionary<string, string> PendingTags = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, object> PendingData = new(StringComparer.Ordinal);

    private static long _moduleInitTimestamp;
    private static long _appCtorStartTimestamp;
    private static long _appCtorEndTimestamp;
    private static long _firstActivationTimestamp;
    private static long _hostStartCompletedTimestamp;
    private static long _hostStartDurationTimestamp;
    private static long _showMainPageCompletedTimestamp;
    private static double? _hostStartDurationMs;
    private static double? _preHostDurationMs;
    private static string? _lifetime;
    private static string? _activationKind;
    private static string? _targetPage;
    private static string? _backgroundMode;
    private static object? _primaryWindow;
    private static IHub? _hub;
    private static ITransactionTracer? _transaction;
    private static ISpan? _hostServicesParentSpan;
    private static ISpan? _viewDispatchSpan;
    private static ISpan? _pageWaitForLoadedSpan;
    private static bool _hasCompleted;
    private static bool _isTransactionStarted;

    internal static Func<IHub?>? HubResolverForTesting { get; set; }

    internal static bool IsActive
    {
        get
        {
            lock (Sync)
            {
                return !_hasCompleted;
            }
        }
    }

    internal static void MarkProcessModuleInitialized()
    {
        lock (Sync)
        {
            if (_moduleInitTimestamp == 0)
            {
                _moduleInitTimestamp = Stopwatch.GetTimestamp();
            }
        }
    }

    internal static void MarkAppConstructorStarted()
    {
        var now = Stopwatch.GetTimestamp();
        lock (Sync)
        {
            if (_hasCompleted || _appCtorStartTimestamp != 0)
            {
                return;
            }

            _appCtorStartTimestamp = now;
            if (_moduleInitTimestamp != 0 && now >= _moduleInitTimestamp)
            {
                RecordPreHostStageLocked(StageModuleInitToAppCtor, ElapsedMs(_moduleInitTimestamp, now));
            }
        }
    }

    internal static void MarkAppInitializeComponentCompleted(long initializeStartTimestamp)
    {
        var now = Stopwatch.GetTimestamp();
        lock (Sync)
        {
            if (_hasCompleted || _appCtorEndTimestamp != 0)
            {
                return;
            }

            _appCtorEndTimestamp = now;
            RecordPreHostStageLocked(StageAppCtorXaml, ElapsedMs(initializeStartTimestamp, now));
        }
    }

    internal static bool MarkFirstActivation(object window, bool isLockScreen, string activationKind)
    {
        var now = Stopwatch.GetTimestamp();
        lock (Sync)
        {
            if (_hasCompleted || _firstActivationTimestamp != 0)
            {
                return false;
            }

            _firstActivationTimestamp = now;
            _primaryWindow = window;
            _lifetime = isLockScreen ? App.SentryLockScreenLifetime : App.SentryEditorLifetime;
            _activationKind = activationKind;
            PendingTags["startup.activation_kind"] = activationKind;
            if (_appCtorEndTimestamp != 0 && now >= _appCtorEndTimestamp)
            {
                RecordPreHostStageLocked(StageAppCtorToActivation, ElapsedMs(_appCtorEndTimestamp, now));
            }

            return true;
        }
    }

    internal static bool IsPrimaryWindow(object? window)
    {
        if (window is null)
        {
            return false;
        }

        lock (Sync)
        {
            return !_hasCompleted && ReferenceEquals(_primaryWindow, window);
        }
    }

    internal static void RecordPreHostStage(string stage, long startTimestamp)
    {
        var elapsedMs = ElapsedMs(startTimestamp, Stopwatch.GetTimestamp());
        lock (Sync)
        {
            if (_hasCompleted || _isTransactionStarted)
            {
                return;
            }

            RecordPreHostStageLocked(stage, elapsedMs);
        }
    }

    internal static void SetJitProfileHit(bool? hitExistingProfile)
    {
        if (hitExistingProfile is null)
        {
            return;
        }

        var value = hitExistingProfile.Value ? "hit" : "miss";
        SetTag("startup.jit_profile", value);
    }

    internal static void BeginHostStartTransaction(IServiceProvider? services)
    {
        var now = Stopwatch.GetTimestamp();
        lock (Sync)
        {
            if (_hasCompleted || _isTransactionStarted)
            {
                return;
            }

            _isTransactionStarted = true;
            _hostStartDurationTimestamp = now;
            _lifetime ??= App.CurrentSentryLifetime ?? App.SentryEditorLifetime;

            var anchor = ResolveStartAnchorLocked();
            if (anchor != 0 && now >= anchor)
            {
                _preHostDurationMs = ElapsedMs(anchor, now);
            }

            _hub = ResolveHub(services);
            if (_hub is null)
            {
                return;
            }

            try
            {
                var transactionName = string.Equals(_lifetime, App.SentryLockScreenLifetime, StringComparison.Ordinal)
                    ? LockScreenTransactionName
                    : EditorTransactionName;
                _transaction = _hub.StartTransaction(transactionName, TransactionOperation);
                _transaction.SetTag(App.SentryLifetimeTagKey, _lifetime);
                foreach (var pair in PendingTags)
                {
                    _transaction.SetTag(pair.Key, pair.Value);
                }

                foreach (var pair in PendingData)
                {
                    _transaction.SetData(pair.Key, pair.Value);
                }

                if (_preHostDurationMs is { } preHostMs)
                {
                    _transaction.SetMeasurement("startup.pre_host", RoundMs(preHostMs), MeasurementUnit.Duration.Millisecond);
                    _transaction.SetData("startup.pre_host_ms", RoundMs(preHostMs));
                }

                foreach (var stage in PreHostStages)
                {
                    AttachStageToTransactionLocked(stage.Stage, stage.DurationMs);
                }
            }
            catch
            {
                _transaction = null;
            }
        }
    }

    internal static StageScope BeginStage(string stage, string? description = null, bool isHostedServicesParent = false)
    {
        var startTimestamp = Stopwatch.GetTimestamp();
        ISpan? span = null;
        lock (Sync)
        {
            if (!_hasCompleted && _transaction is not null)
            {
                try
                {
                    span = _transaction.StartChild($"app.startup.{stage}", description ?? stage);
                    if (isHostedServicesParent)
                    {
                        _hostServicesParentSpan = span;
                    }
                }
                catch
                {
                    span = null;
                }
            }
        }

        return new StageScope(stage, startTimestamp, span, isHostedServicesParent);
    }

    internal static StageScope BeginHostedServiceStart(string serviceName)
    {
        var stage = $"host.service.{serviceName}";
        var startTimestamp = Stopwatch.GetTimestamp();
        ISpan? span = null;
        lock (Sync)
        {
            if (!_hasCompleted && (_hostServicesParentSpan ?? (ISpan?)_transaction) is { } parent)
            {
                try
                {
                    span = parent.StartChild("app.startup.host.service", serviceName);
                }
                catch
                {
                    span = null;
                }
            }
        }

        return new StageScope(stage, startTimestamp, span, isHostedServicesParent: false);
    }

    internal static void MarkHostStartCompleted(long hostStartElapsedMs)
    {
        var now = Stopwatch.GetTimestamp();
        lock (Sync)
        {
            if (_hasCompleted)
            {
                return;
            }

            _hostStartCompletedTimestamp = now;
            _hostStartDurationMs = hostStartElapsedMs;
            if (_transaction is not null)
            {
                try
                {
                    _transaction.SetMeasurement("startup.host_start", hostStartElapsedMs, MeasurementUnit.Duration.Millisecond);
                    _transaction.SetData("startup.host_start_ms", hostStartElapsedMs);
                    _viewDispatchSpan = _transaction.StartChild($"app.startup.{StageViewDispatchToUi}", "Dispatch host completion to UI thread");
                }
                catch
                {
                }
            }
        }
    }

    internal static void MarkViewDispatchArrived(object window)
    {
        var now = Stopwatch.GetTimestamp();
        lock (Sync)
        {
            if (_hasCompleted || !ReferenceEquals(_primaryWindow, window) || _hostStartCompletedTimestamp == 0)
            {
                return;
            }

            var elapsedMs = ElapsedMs(_hostStartCompletedTimestamp, now);
            _hostStartCompletedTimestamp = 0;
            FinishAndRecordSpanLocked(StageViewDispatchToUi, elapsedMs, _viewDispatchSpan, SpanStatus.Ok);
            _viewDispatchSpan = null;
        }
    }

    internal static void MarkShowMainPageCompleted(object window, string targetPage)
    {
        var now = Stopwatch.GetTimestamp();
        lock (Sync)
        {
            if (_hasCompleted || !ReferenceEquals(_primaryWindow, window))
            {
                return;
            }

            _targetPage = targetPage;
            _showMainPageCompletedTimestamp = now;
            SetTagLocked("startup.target_page", targetPage);
            if (_transaction is not null && _pageWaitForLoadedSpan is null)
            {
                try
                {
                    _pageWaitForLoadedSpan = _transaction.StartChild($"app.startup.{StagePageWaitForLoaded}", $"Wait for {targetPage}.Loaded");
                }
                catch
                {
                }
            }
        }
    }

    internal static bool TryMarkPageLoaded(string pageName)
    {
        var now = Stopwatch.GetTimestamp();
        lock (Sync)
        {
            if (_hasCompleted ||
                _showMainPageCompletedTimestamp == 0 ||
                !string.Equals(_targetPage, pageName, StringComparison.Ordinal))
            {
                return false;
            }

            var elapsedMs = ElapsedMs(_showMainPageCompletedTimestamp, now);
            _showMainPageCompletedTimestamp = 0;
            FinishAndRecordSpanLocked(StagePageWaitForLoaded, elapsedMs, _pageWaitForLoadedSpan, SpanStatus.Ok);
            _pageWaitForLoadedSpan = null;
            return true;
        }
    }

    internal static void SetTag(string key, string value)
    {
        lock (Sync)
        {
            if (_hasCompleted)
            {
                return;
            }

            SetTagLocked(key, value);
        }
    }

    internal static void SetData(string key, object value)
    {
        lock (Sync)
        {
            if (_hasCompleted)
            {
                return;
            }

            PendingData[key] = value;
            try
            {
                _transaction?.SetData(key, value);
            }
            catch
            {
            }
        }
    }

    internal static void SetBackgroundMode(string mode)
    {
        lock (Sync)
        {
            if (_hasCompleted)
            {
                return;
            }

            _backgroundMode = mode;
            SetTagLocked("startup.background_mode", mode);
        }
    }

    internal static void Complete(
        string outcome,
        SpanStatus status = SpanStatus.Ok,
        Exception? exception = null,
        ILogger? logger = null)
    {
        var now = Stopwatch.GetTimestamp();
        IHub? hub;
        ITransactionTracer? transaction;
        string lifetime;
        string? targetPage;
        string? backgroundMode;
        double? firstFrameMs;
        double? totalMs;
        double? hostStartMs;
        RecordedStage[] stagesSnapshot;

        lock (Sync)
        {
            if (_hasCompleted)
            {
                return;
            }

            _hasCompleted = true;
            hub = _hub;
            transaction = _transaction;
            _transaction = null;
            _hub = null;
            lifetime = _lifetime ?? App.CurrentSentryLifetime ?? App.SentryEditorLifetime;
            targetPage = _targetPage;
            backgroundMode = _backgroundMode;
            hostStartMs = _hostStartDurationMs;

            FinishDanglingSpanLocked(ref _viewDispatchSpan, SpanStatus.Cancelled);
            FinishDanglingSpanLocked(ref _pageWaitForLoadedSpan, SpanStatus.Cancelled);
            _hostServicesParentSpan = null;

            firstFrameMs = _firstActivationTimestamp != 0 && now >= _firstActivationTimestamp
                ? ElapsedMs(_firstActivationTimestamp, now)
                : null;
            var anchor = ResolveStartAnchorLocked();
            totalMs = anchor != 0 && now >= anchor
                ? ElapsedMs(anchor, now)
                : firstFrameMs;

            stagesSnapshot = [.. AllStages];
        }

        if (transaction is not null)
        {
            try
            {
                transaction.SetTag("startup.outcome", outcome);
                if (firstFrameMs is { } ffMs)
                {
                    transaction.SetMeasurement("startup.first_frame", RoundMs(ffMs), MeasurementUnit.Duration.Millisecond);
                    transaction.SetData("startup.first_frame_ms", RoundMs(ffMs));
                }

                if (totalMs is { } tMs)
                {
                    transaction.SetMeasurement("startup.total", RoundMs(tMs), MeasurementUnit.Duration.Millisecond);
                    transaction.SetData("startup.total_ms", RoundMs(tMs));
                }

                if (exception is not null)
                {
                    transaction.Finish(exception, status);
                }
                else
                {
                    transaction.Finish(status);
                }
            }
            catch
            {
            }
        }

        if (hub is not null)
        {
            try
            {
                EmitCompletionTelemetry(hub, lifetime, targetPage, backgroundMode, outcome, firstFrameMs, totalMs, stagesSnapshot);
            }
            catch
            {
            }
        }

        if (logger is not null)
        {
            try
            {
                var topStages = string.Join(", ",
                    stagesSnapshot
                        .OrderByDescending(static s => s.DurationMs)
                        .Take(5)
                        .Select(static s => $"{s.Stage}={Math.Round(s.DurationMs, 1).ToString("0.#", CultureInfo.InvariantCulture)}ms"));
                logger.LogInformation(
                    "冷启动完成: lifetime={Lifetime}, page={Page}, outcome={Outcome}, firstFrameMs={FirstFrameMs}, totalMs={TotalMs}, hostStartMs={HostStartMs}, topStages=[{TopStages}]",
                    lifetime,
                    targetPage ?? "unknown",
                    outcome,
                    firstFrameMs is { } ff ? Math.Round(ff, 1) : -1d,
                    totalMs is { } tt ? Math.Round(tt, 1) : -1d,
                    hostStartMs is { } hs ? Math.Round(hs, 1) : -1d,
                    topStages);
            }
            catch
            {
            }
        }
    }

    internal static void CompleteIfPrimaryWindow(object? window, string outcome, SpanStatus status = SpanStatus.Cancelled)
    {
        if (!IsPrimaryWindow(window))
        {
            return;
        }

        Complete(outcome, status);
    }

    internal static void CompleteIfActive(string outcome, SpanStatus status = SpanStatus.Cancelled)
    {
        if (!IsActive)
        {
            return;
        }

        Complete(outcome, status);
    }

    internal static void ResetForTesting()
    {
        lock (Sync)
        {
            PreHostStages.Clear();
            AllStages.Clear();
            PendingTags.Clear();
            PendingData.Clear();
            _moduleInitTimestamp = 0;
            _appCtorStartTimestamp = 0;
            _appCtorEndTimestamp = 0;
            _firstActivationTimestamp = 0;
            _hostStartCompletedTimestamp = 0;
            _hostStartDurationTimestamp = 0;
            _showMainPageCompletedTimestamp = 0;
            _hostStartDurationMs = null;
            _preHostDurationMs = null;
            _lifetime = null;
            _activationKind = null;
            _targetPage = null;
            _backgroundMode = null;
            _primaryWindow = null;
            _hub = null;
            _transaction = null;
            _hostServicesParentSpan = null;
            _viewDispatchSpan = null;
            _pageWaitForLoadedSpan = null;
            _hasCompleted = false;
            _isTransactionStarted = false;
            HubResolverForTesting = null;
        }
    }

    private static void FinishStage(
        string stage,
        long startTimestamp,
        ISpan? span,
        bool isHostedServicesParent,
        SpanStatus status,
        Exception? exception)
    {
        var elapsedMs = ElapsedMs(startTimestamp, Stopwatch.GetTimestamp());
        lock (Sync)
        {
            if (isHostedServicesParent && ReferenceEquals(_hostServicesParentSpan, span))
            {
                _hostServicesParentSpan = null;
            }

            if (_hasCompleted)
            {
                try
                {
                    if (span is { IsFinished: false })
                    {
                        span.Finish(status);
                    }
                }
                catch
                {
                }

                return;
            }

            FinishAndRecordSpanLocked(stage, elapsedMs, span, status, exception);
        }
    }

    private static void FinishAndRecordSpanLocked(
        string stage,
        double elapsedMs,
        ISpan? span,
        SpanStatus status,
        Exception? exception = null)
    {
        AllStages.Add(new RecordedStage(stage, elapsedMs));
        try
        {
            if (span is { IsFinished: false })
            {
                if (exception is not null)
                {
                    span.Finish(exception, status);
                }
                else
                {
                    span.Finish(status);
                }
            }
        }
        catch
        {
        }

        AttachStageToTransactionLocked(stage, elapsedMs);
    }

    private static void RecordPreHostStageLocked(string stage, double elapsedMs)
    {
        var entry = new RecordedStage(stage, elapsedMs);
        PreHostStages.Add(entry);
        AllStages.Add(entry);
    }

    private static void AttachStageToTransactionLocked(string stage, double elapsedMs)
    {
        if (_transaction is null)
        {
            return;
        }

        try
        {
            var rounded = RoundMs(elapsedMs);
            _transaction.SetMeasurement($"startup.{stage}", rounded, MeasurementUnit.Duration.Millisecond);
            _transaction.SetData($"startup.{stage}_ms", rounded);
        }
        catch
        {
        }
    }

    private static void SetTagLocked(string key, string value)
    {
        PendingTags[key] = value;
        try
        {
            _transaction?.SetTag(key, value);
        }
        catch
        {
        }
    }

    private static void FinishDanglingSpanLocked(ref ISpan? span, SpanStatus status)
    {
        var current = span;
        span = null;
        if (current is { IsFinished: false })
        {
            try
            {
                current.Finish(status);
            }
            catch
            {
            }
        }
    }

    private static long ResolveStartAnchorLocked()
    {
        if (_moduleInitTimestamp != 0)
        {
            return _moduleInitTimestamp;
        }

        if (_appCtorStartTimestamp != 0)
        {
            return _appCtorStartTimestamp;
        }

        if (_firstActivationTimestamp != 0)
        {
            return _firstActivationTimestamp;
        }

        return _hostStartDurationTimestamp;
    }

    private static IHub? ResolveHub(IServiceProvider? services)
    {
        try
        {
            if (HubResolverForTesting is not null)
            {
                var resolved = HubResolverForTesting();
                return resolved is { IsEnabled: true } ? resolved : null;
            }

            var hub = services?.GetService<IHub>();
            if (hub is { IsEnabled: true })
            {
                return hub;
            }

            return SentrySdk.IsEnabled ? HubAdapter.Instance : null;
        }
        catch
        {
            return null;
        }
    }

    private static void EmitCompletionTelemetry(
        IHub hub,
        string lifetime,
        string? targetPage,
        string? backgroundMode,
        string outcome,
        double? firstFrameMs,
        double? totalMs,
        RecordedStage[] stages)
    {
        var attributes = new List<KeyValuePair<string, object>>(4)
        {
            new(App.SentryLifetimeTagKey, lifetime),
            new("startup.outcome", outcome)
        };
        if (!string.IsNullOrEmpty(targetPage))
        {
            attributes.Add(new("startup.target_page", targetPage));
        }

        if (!string.IsNullOrEmpty(backgroundMode))
        {
            attributes.Add(new("startup.background_mode", backgroundMode));
        }

        if (firstFrameMs is { } ffMs)
        {
            hub.Metrics.EmitDistribution(MetricDuration, RoundMs(ffMs), MeasurementUnit.Duration.Millisecond, attributes);
        }

        if (totalMs is { } tMs)
        {
            hub.Metrics.EmitDistribution(MetricTotalDuration, RoundMs(tMs), MeasurementUnit.Duration.Millisecond, attributes);
        }

        foreach (var stage in stages)
        {
            Span<KeyValuePair<string, object>> stageAttributes =
            [
                new(App.SentryLifetimeTagKey, lifetime),
                new("startup.stage", stage.Stage)
            ];
            hub.Metrics.EmitDistribution(MetricStageDuration, RoundMs(stage.DurationMs), MeasurementUnit.Duration.Millisecond, stageAttributes);
        }

        var breadcrumbData = new Dictionary<string, string>(stages.Length + 4, StringComparer.Ordinal)
        {
            [App.SentryLifetimeTagKey] = lifetime,
            ["startup.outcome"] = outcome
        };
        if (!string.IsNullOrEmpty(targetPage))
        {
            breadcrumbData["startup.target_page"] = targetPage;
        }

        if (firstFrameMs is { } ffm)
        {
            breadcrumbData["startup.first_frame_ms"] = FormatMs(ffm);
        }

        if (totalMs is { } tm)
        {
            breadcrumbData["startup.total_ms"] = FormatMs(tm);
        }

        foreach (var stage in stages)
        {
            breadcrumbData[$"stage.{stage.Stage}_ms"] = FormatMs(stage.DurationMs);
        }

        hub.AddBreadcrumb(
            $"Cold startup completed ({lifetime}, {outcome})",
            category: BreadcrumbCategory,
            type: "default",
            data: breadcrumbData,
            level: string.Equals(outcome, OutcomeError, StringComparison.Ordinal) ? BreadcrumbLevel.Warning : BreadcrumbLevel.Info);
    }

    private static double ElapsedMs(long startTimestamp, long endTimestamp) =>
        Math.Max(0d, Stopwatch.GetElapsedTime(startTimestamp, endTimestamp).TotalMilliseconds);

    private static double RoundMs(double ms) => Math.Round(ms, 2);

    private static string FormatMs(double ms) => RoundMs(ms).ToString("0.##", CultureInfo.InvariantCulture);

    internal struct StageScope : IDisposable
    {
        private readonly string _stage;
        private readonly long _startTimestamp;
        private readonly ISpan? _span;
        private readonly bool _isHostedServicesParent;
        private bool _finished;

        internal StageScope(string stage, long startTimestamp, ISpan? span, bool isHostedServicesParent)
        {
            _stage = stage;
            _startTimestamp = startTimestamp;
            _span = span;
            _isHostedServicesParent = isHostedServicesParent;
            _finished = false;
        }

        public void SetData(string key, object value)
        {
            try
            {
                _span?.SetData(key, value);
            }
            catch
            {
            }
        }

        public void Fail(Exception exception, SpanStatus status = SpanStatus.InternalError)
        {
            if (_finished || string.IsNullOrEmpty(_stage))
            {
                return;
            }

            _finished = true;
            FinishStage(_stage, _startTimestamp, _span, _isHostedServicesParent, status, exception);
        }

        public void Dispose()
        {
            if (_finished || string.IsNullOrEmpty(_stage))
            {
                return;
            }

            _finished = true;
            FinishStage(_stage, _startTimestamp, _span, _isHostedServicesParent, SpanStatus.Ok, exception: null);
        }
    }
}
