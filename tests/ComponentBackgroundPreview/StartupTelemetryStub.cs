namespace OhMyLockScreen.Services;

// 预览进程复用主应用的服务，但不启动遥测。
internal static class StartupTelemetry
{
    internal static bool IsActive => false;

    internal static IDisposable? BeginHostedServiceStart(string serviceName) => null;
}
