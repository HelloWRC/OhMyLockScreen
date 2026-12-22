using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using OhMyLockScreen.Services.Diagnostics;
using Sentry;
using Sentry.Protocol;
using Windows.ApplicationModel.Activation;
using Windows.Data.Json;
using Windows.Storage;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Markup;

namespace NativeStackProbe;

public sealed partial class App : Application
{
    private const int ProbeError = unchecked((int)0x80040201);
    private readonly List<string> _report = [];
    private string _path = "";
    private int _changes;
    private bool _finished;
    private bool _firstChance;
    private bool _nativeDispatch;
    private string? _debugScenario;
    private string? _rendezvous;

    public App()
    {
        _nativeDispatch = NativeStackCapture.TryStartDispatch();
        UnhandledException += OnUnhandledException;
        InitializeComponent();
    }

    protected override async void OnLaunched(LaunchActivatedEventArgs args)
    {
        _path = Path.Combine(ApplicationData.Current.LocalFolder.Path, "probe.txt");
        var fixture = (Grid)Resources["LayoutFixture"];
        Window.Current.Content = fixture;
        Window.Current.Activate();
        await Task.Yield();

        string[] options = args.Arguments.Split(' ');
        if (Guid.TryParse(options[0], out var session))
            _rendezvous = Path.Combine(Path.GetDirectoryName(_path)!, session.ToString("N"));
        _nativeDispatch &= options.Contains("dispatch");
        if (options.Contains("first-chance"))
        {
            int start = StartObservation();
            _report.Add($"StartObservation=0x{start:X8}");
            _firstChance = start == 0;
        }
        _report.Add($"AppContainer={IsAppContainer()} OS={Environment.OSVersion.Version} CsWinRT={typeof(WinRT.ExceptionHelpers).Assembly.GetName().Version}");
        File.WriteAllLines(_path, _report);

        Originate();
        Observe("RoOriginateErrorW", new COMException("", ProbeError));
        Observe("mismatched HRESULT", new InvalidOperationException());
        RoClearError();

        Originate();
        var projected = WinRT.ExceptionHelpers.GetExceptionForHR(ProbeError);
        RoClearError();
        Observe("projected after RoClearError", projected ?? throw new InvalidOperationException("Projection failed."));
        DescribeSentryStack(projected, NativeStackCapture.Capture(projected, null));

        int hr = RoCaptureErrorContext(ProbeError);
        Observe($"RoCaptureErrorContext -> 0x{hr:X8}", new COMException("", ProbeError));
        RoClearError();
        ProbeFailure("JSON", () => JsonObject.Parse("{"));
        ProbeFailure("XAML", () => XamlReader.Load("<Grid"));
        ProbeDebugError("WinRT", false);
        ProbeDebugError("XamlParse", true);
        File.WriteAllLines(_path, _report);

        var target = (Border)fixture.Children[0];
        target.SizeChanged += (_, _) => _changes++;
        DebugExceptionTriggers.TriggerLayoutCycle(target);
        await Task.Delay(3000);
        if (!_finished)
            Finish("LayoutCycleException not observed");
    }

    private void ProbeFailure(string scenario, Action action)
    {
        try
        {
            RoClearError();
            action();
            _report.Add($"{scenario}: expected failure missing");
        }
        catch (Exception exception)
        {
            Observe(scenario, exception);
            if (NativeStackCapture.Capture(exception, null) != null)
                _report.Add("ERROR: overwrote a managed stack");
        }
        finally
        {
            RoClearError();
        }
    }

    private void ProbeDebugError(string scenario, bool parseXaml)
    {
        _debugScenario = scenario;
        try
        {
            DebugExceptionTriggers.ReportWinRtError(parseXaml);
            if (_debugScenario != null)
                _report.Add($"ERROR: {scenario} did not raise Application.UnhandledException");
        }
        catch (Exception ex)
        {
            _report.Add($"ERROR: {scenario} returned 0x{ex.HResult:X8}");
        }
        finally
        {
            _debugScenario = null;
        }
    }

    private void OnUnhandledException(object sender, Windows.UI.Xaml.UnhandledExceptionEventArgs args)
    {
        var entry = StackInspector.FromThread(-1, -2);
        Exception exception = args.Exception;
        var native = NativeStackCapture.Capture(exception, _nativeDispatch ? args : null);
        if (_debugScenario is { } scenario)
        {
            args.Handled = true;
            _debugScenario = null;
            _report.Add($"Debug {scenario}: {exception.GetType().Name} 0x{exception.HResult:X8} managedStack={exception.StackTrace != null} source={native?.Source} frames={native?.Stack.Frames.Count}");
            if (exception.StackTrace != null || native?.Source != "winrt_origin")
                _report.Add($"ERROR: {scenario} did not capture the original native stack");
            return;
        }
        Observe("Application.UnhandledException", exception);
        args.Handled = true;
        _report.Add($"TEB before args.Exception: 0x{entry.Result:X8} frames={entry.Frames.Length}");
        DescribeSentryStack(exception, native);
        Finish($"changes={_changes}");
    }

    private void DescribeSentryStack(Exception exception, SentryNativeStack? native)
    {
        if (native == null)
            return;

        var evt = new SentryEvent(exception)
        {
            SentryExceptions = new[] { new SentryException { Type = exception.GetType().FullName } }
        };
        SentryNativeStack.Attach(evt, native.CreateHint());
        using var stream = File.Create(Path.Combine(Path.GetDirectoryName(_path)!, native.Source + ".json"));
        using var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true });
        evt.WriteTo(writer, null);

        _report.Add($"Sentry {native.Source} frames={native.Stack.Frames.Count}");
        foreach (var image in native.Images)
            _report.Add($"  {image.CodeFile} {image.CodeId} {image.DebugFile} {image.DebugId}");
    }

    private void Finish(string status)
    {
        _finished = true;
        if (_firstChance)
            StopObservation();
        _report.Add(status);
        File.WriteAllLines(_path, _report);
        Exit();
    }

    private void Observe(string scenario, Exception exception)
    {
        int index = _report.Count;
        if (_rendezvous != null)
        {
            // Optional desktop comparison only. Keep the throwing thread alive for a bounded time.
            string request = _rendezvous + ".request";
            File.WriteAllText(request + ".tmp", GetCurrentThreadId().ToString());
            File.Move(request + ".tmp", request);
            var timer = Stopwatch.StartNew();
            while (!File.Exists(_rendezvous) && timer.ElapsedMilliseconds < 1500)
                Thread.Sleep(5);
            if (File.Exists(_rendezvous))
            {
                _report.Add($"desktop TEB (unverified): {File.ReadAllText(_rendezvous)}");
                File.Delete(_rendezvous);
            }
            else
            {
                _rendezvous = null;
                _report.Add("desktop timeout");
            }
        }
        ErrorProbe.Inspect(exception, _report, _firstChance);
        _report.Insert(index, $"[{scenario}] {exception.GetType().Name} 0x{exception.HResult:X8} managedStack={exception.StackTrace != null}");
    }

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("FirstChance.dll")]
    private static extern int StartObservation();

    [DllImport("FirstChance.dll")]
    private static extern void StopObservation();

    private static unsafe bool IsAppContainer()
    {
        const int TokenIsAppContainer = 29;
        int value, size;
        return GetTokenInformation(-4, TokenIsAppContainer, &value, sizeof(int), &size) != 0 && value != 0;
    }

    private static unsafe void Originate()
    {
        const string message = "Probe";
        fixed (char* text = message)
            RoOriginateErrorW(ProbeError, message.Length, text);
    }

    [DllImport("advapi32.dll")]
    private static extern unsafe int GetTokenInformation(nint token, int kind, int* data, int size, int* written);

    [DllImport("combase.dll")]
    private static extern unsafe int RoOriginateErrorW(int hr, int length, char* text);

    [DllImport("combase.dll")]
    private static extern int RoCaptureErrorContext(int hr);

    [DllImport("combase.dll")]
    private static extern void RoClearError();
}
