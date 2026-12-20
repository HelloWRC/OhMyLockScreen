using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using OhMyLockScreen.Core.Abstractions.Services.Rpc;
using OhMyLockScreen.Core.Models.Rpc;
using OhMyLockScreen.Core.Services.Rpc;
using OhMyLockScreen.Services;
using Windows.ApplicationModel;
using Windows.ApplicationModel.Core;
using Windows.Storage;

namespace OhMyLockScreen.Hosting;

internal static class FutariNoServiceCollectionExtensions
{
    public static IServiceCollection AddFutariNo(this IServiceCollection services)
    {
        services.AddSingleton<FutariNoLaunchMonitor>();
        services.AddTransient<ApplicationSession>();
        return services.AddHostedService<FutariNoClient>();
    }
}

internal sealed class ApplicationSession : IApplicationSessionRpc
{
    private readonly TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);

    internal FutariNoStartup Startup { get; } = new(
        Guid.NewGuid(), Environment.ProcessId, Convert.ToHexString(RandomNumberGenerator.GetBytes(32)));

    internal Task Ready => _ready.Task;

    public Task<bool> ConfirmSessionAsync(Guid sessionId, string proof, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var valid = sessionId == Startup.SessionId && proof == Startup.Proof;
        if (!valid)
        {
            _ready.TrySetException(new InvalidDataException("FutariNo 的会话凭据无效。"));
        }

        return Task.FromResult(valid && _ready.TrySetResult());
    }
}

internal sealed class FutariNoClient(
    RpcConnection connection,
    FutariNoLaunchMonitor monitor,
    IServiceProvider services) : IHostedService, IDisposable
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        connection.ConnectionFailed += OnConnectionFailed;
        CoreApplication.Suspending += OnSuspending;
        CoreApplication.Resuming += OnResuming;
        connection.Start(ConnectAsync);
        return Task.CompletedTask;
    }

    private void OnConnectionFailed(object? sender, Exception error) => monitor.ReportFailure(error);

    private void OnSuspending(object? sender, SuspendingEventArgs args) => connection.Suspend();

    private void OnResuming(object? sender, object args) => connection.Resume();

    private async Task<RpcSession> ConnectAsync(CancellationToken cancellationToken)
    {
        var application = services.GetRequiredService<ApplicationSession>();
        var startup = application.Startup;
        var directory = Path.Combine(ApplicationData.Current.LocalFolder.Path, FutariNoStartup.DirectoryName);
        Directory.CreateDirectory(directory);
        var request = Path.Combine(directory, $"{startup.SessionId:N}{FutariNoStartup.RequestExtension}");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(FutariNoStartup.Timeout);
        var token = timeout.Token;
        var pipe = new NamedPipeServerStream(
            @"LOCAL\" + FutariNoStartup.PipeName(startup.SessionId), PipeDirection.InOut, 1,
            PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        RpcSession? session = null;
        try
        {
            await File.WriteAllTextAsync(request + ".tmp", JsonSerializer.Serialize(startup), token)
                .ConfigureAwait(false);
            File.Move(request + ".tmp", request);
            await LaunchAsync().WaitAsync(token).ConfigureAwait(false);
            await pipe.WaitForConnectionAsync(token).ConfigureAwait(false);
            session = connection.CreateSession(pipe);
            session.AddTarget<IApplicationSessionRpc>(application);
            session.AddPluginTargets(services);
            session.StartListening();
            await Task.WhenAny(application.Ready, session.Completion).WaitAsync(token).ConfigureAwait(false);
            if (!application.Ready.IsCompleted)
            {
                throw new IOException("FutariNo 在握手完成前断开了连接。");
            }

            await application.Ready.ConfigureAwait(false);
            return session;
        }
        catch
        {
            session?.Dispose();
            pipe.Dispose();
            throw;
        }
        finally
        {
            TryDelete(request);
            TryDelete(request + ".tmp");
        }
    }

    private static async Task LaunchAsync() =>
        await FullTrustProcessLauncher.LaunchFullTrustProcessForCurrentAppAsync(FutariNoStartup.ParameterGroupId);

    private static void TryDelete(string file)
    {
        try
        {
            File.Delete(file);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            System.Diagnostics.Debug.WriteLine(error);
        }
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        Dispose();
        return connection.StopAsync(cancellationToken);
    }

    public void Dispose()
    {
        CoreApplication.Suspending -= OnSuspending;
        CoreApplication.Resuming -= OnResuming;
        connection.ConnectionFailed -= OnConnectionFailed;
        connection.Dispose();
    }
}
