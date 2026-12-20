using System.IO.Pipes;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Nerdbank.Streams;
using OhMyLockScreen.Core.Abstractions.Services.LockScreenProvider;
using OhMyLockScreen.Core.Abstractions.Services.Rpc;
using OhMyLockScreen.Core.Extensions.Rpc;
using OhMyLockScreen.Core.Models.LockScreenProvider;
using OhMyLockScreen.Core.Models.Rpc;
using OhMyLockScreen.Core.Services.Rpc;
using OhMyLockScreen.Hosting;
using PolyType;
using StreamJsonRpc;
using Windows.ApplicationModel;
using Windows.ApplicationModel.Core;
using Windows.Storage;

[JsonRpcContract, GenerateShape(IncludeMethods = MethodShapeFlags.PublicInstance)]
public partial interface IRpcTestService
{
    Task FailAsync();
    ValueTask PingAsync(CancellationToken token);
    ValueTask<int> GetGenerationAsync();
    Task<int> WaitAsync(CancellationToken token);
}

internal static partial class RpcConnectionTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

    internal static async Task RunAsync(Func<string, Func<Task>, Task> run)
    {
        await RunPluginTestsAsync(run);
        await run("RPC registration is idempotent, offline and rejects non-contract types", async () =>
        {
            var services = new ServiceCollection();
            services.AddRpcService<IRpcTestService>().AddRpcService<IRpcTestService>();
            await ThrowsAsync<ArgumentException>(() => Task.FromResult(services.AddRpcService<string>()));
            await ThrowsAsync<ArgumentException>(() => Task.FromResult(services.AddRpcService<IDisposable>()));
            using var provider = services.AddSingleton<Consumer>().BuildServiceProvider();
            var client = provider.GetRequiredService<Consumer>().Client;
            Check(ReferenceEquals(client, provider.GetServices<IRpcTestService>().Single()));
            Check(provider.GetServices<IRpcRegistration>().Count() == 1);
            using var cancellation = new CancellationTokenSource();
            var pending = client.PingAsync(cancellation.Token);
            Check(!pending.IsCompleted);
            cancellation.Cancel();
            await ThrowsAsync<OperationCanceledException>(() => pending.AsTask());
        });

        await run("RPC waits asynchronously, shares sessions, propagates errors and never replays calls", async () =>
        {
            using var provider = new ServiceCollection()
                .AddRpcService<IRpcTestService>()
                .AddRpcService<ILockScreenProviderRpc>()
                .BuildServiceProvider();
            var client = provider.GetRequiredService<IRpcTestService>();
            var connection = provider.GetRequiredService<RpcConnection>();
            var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var attempts = 0;
            var first = new Target(1);
            var second = new Target(2);
            using var firstServer = MakeServer(first, out var firstStream);
            using var secondServer = MakeServer(second, out var secondStream);
            var disconnected = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            connection.Disconnected += (_, _) => disconnected.TrySetResult();
            connection.Start(async token =>
            {
                var index = Interlocked.Increment(ref attempts);
                await gate.Task.WaitAsync(token);
                Check(index == 1 || disconnected.Task.IsCompleted);
                var session = connection.CreateSession(index == 1 ? firstStream : secondStream);
                Check(!session.GetProxy<IRpcTestService>().GetType().Assembly.IsDynamic);
                session.StartListening();
                return session;
            });
            var calls = Enumerable.Range(0, 10).Select(_ => client.GetGenerationAsync().AsTask()).ToArray();
            using var cancel = new CancellationTokenSource();
            var abandoned = client.PingAsync(cancel.Token);
            cancel.Cancel();
            await ThrowsAsync<OperationCanceledException>(() => abandoned.AsTask());
            Check(calls.All(task => !task.IsCompleted));
            gate.SetResult();
            Check((await Task.WhenAll(calls).WaitAsync(Timeout)).All(value => value == 1));
            Check(attempts == 1);
            await client.PingAsync(default);
            await ThrowsAsync<RemoteInvocationException>(client.FailAsync);
            var command = provider.GetRequiredService<ILockScreenProviderRpc>();
            Check((await command.QueryLockScreenProviderAsync("test", default)).RequestId == "test");
            var submitted = client.WaitAsync(default);
            await first.Invoked.Task.WaitAsync(Timeout);
            firstServer.Dispose();
            await ThrowsAsync<ConnectionLostException>(() => submitted);
            await disconnected.Task.WaitAsync(Timeout);
            Check(await client.GetGenerationAsync().AsTask().WaitAsync(Timeout) == 2);
            Check(attempts == 2 && !second.Invoked.Task.IsCompleted);
            Check(ReferenceEquals(client, provider.GetRequiredService<IRpcTestService>()));
            await connection.StopAsync(default);
            await ThrowsAsync<RpcUnavailableException>(() => client.PingAsync(default).AsTask());
            Check(attempts == 2);
        });

        await run("An unsuccessful automatic reconnect stays idle until the next request", async () =>
        {
            using var provider = new ServiceCollection().AddRpcService<IRpcTestService>().BuildServiceProvider();
            var connection = provider.GetRequiredService<RpcConnection>();
            using var first = MakeServer(new Target(1), out var local);
            using var next = MakeServer(new Target(3), out var retry);
            var attempts = 0;
            var failed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            connection.ConnectionFailed += (_, _) => failed.TrySetResult();
            connection.Start(_ =>
            {
                var attempt = Interlocked.Increment(ref attempts);
                if (attempt == 2)
                {
                    throw new IOException("Simulated connection failure");
                }

                var session = connection.CreateSession(attempt == 1 ? local : retry);
                session.StartListening();
                return Task.FromResult(session);
            });
            await connection.EnsureConnectedAsync().WaitAsync(Timeout);
            first.Dispose();
            await failed.Task.WaitAsync(Timeout);
            await Task.Delay(100);
            Check(attempts == 2 && !connection.IsConnected);
            var client = provider.GetRequiredService<IRpcTestService>();
            Check(await client.GetGenerationAsync().AsTask().WaitAsync(Timeout) == 3 && attempts == 3);
        });

        await run("Suspending during disconnect defers recovery and isolates faulty event subscribers", async () =>
        {
            using var provider = new ServiceCollection().AddRpcService<IRpcTestService>().BuildServiceProvider();
            var connection = provider.GetRequiredService<RpcConnection>();
            using var first = MakeServer(new Target(1), out var local);
            using var next = MakeServer(new Target(2), out var retry);
            var attempts = 0;
            var suspended = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            connection.Connected += (_, _) => throw new InvalidOperationException("Simulated listener failure");
            connection.Disconnected += (_, _) => throw new InvalidOperationException("Simulated listener failure");
            connection.Disconnected += (_, _) =>
            {
                connection.Suspend();
                suspended.SetResult();
            };
            connection.Start(_ =>
            {
                var session = connection.CreateSession(Interlocked.Increment(ref attempts) == 1 ? local : retry);
                session.StartListening();
                return Task.FromResult(session);
            });
            await connection.EnsureConnectedAsync().WaitAsync(Timeout);
            first.Dispose();
            await suspended.Task.WaitAsync(Timeout);
            await ThrowsAsync<RpcUnavailableException>(() => connection.EnsureConnectedAsync());
            Check(attempts == 1);
            connection.Resume();
            await connection.EnsureConnectedAsync().WaitAsync(Timeout);
            Check(attempts == 2 && connection.IsConnected);
        });

        await run("FullTrust startup confirms the private session over reverse RPC and stops with the application", async () =>
        {
            using var app = new HostBuilder().ConfigureServices(services =>
                services.AddFutariNo().AddRpcService<ILockScreenProviderRpc>()).Build();
            using var remote = new ServiceCollection().AddRpcService<IApplicationSessionRpc>()
                .AddSingleton<ILockScreenProviderRpc>(new Target(1)).BuildServiceProvider();
            var directory = Path.Combine(ApplicationData.Current.LocalFolder.Path, FutariNoStartup.DirectoryName);
            var launches = 0;
            var confirmed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            FullTrustProcessLauncher.Launch = group =>
            {
                Check(group == FutariNoStartup.ParameterGroupId);
                Interlocked.Increment(ref launches);
                _ = Task.Run(async () =>
                {
                    try
                    {
                        var path = Directory.EnumerateFiles(directory, "*.start").Single();
                        var startup = JsonSerializer.Deserialize<FutariNoStartup>(await File.ReadAllTextAsync(path))!;
                        await using var stream = new NamedPipeClientStream(".", @"LOCAL\" + FutariNoStartup.PipeName(startup.SessionId),
                            PipeDirection.InOut, PipeOptions.Asynchronous);
                        await stream.ConnectAsync().WaitAsync(Timeout);
                        var connection = remote.GetRequiredService<RpcConnection>();
                        using var session = connection.CreateSession(stream);
                        session.AddTarget(remote.GetRequiredService<ILockScreenProviderRpc>());
                        session.StartListening();
                        connection.Attach(session);
                        var application = remote.GetRequiredService<IApplicationSessionRpc>();
                        Check(await application.ConfirmSessionAsync(startup.SessionId, startup.Proof, default));
                        confirmed.SetResult();
                        await session.Completion;
                        stopped.SetResult();
                    }
                    catch (Exception error)
                    {
                        confirmed.TrySetException(error);
                        stopped.TrySetException(error);
                    }
                });
                return Task.CompletedTask;
            };

            var provider = app.Services.GetRequiredService<ILockScreenProviderRpc>();
            await app.StartAsync();
            await confirmed.Task.WaitAsync(Timeout);
            Check((await provider.QueryLockScreenProviderAsync("handshake", default)).Success);
            Check(!Directory.EnumerateFiles(directory).Any());
            CoreApplication.Suspend();
            CoreApplication.Resume();
            Check(launches == 1 && app.Services.GetRequiredService<RpcConnection>().IsConnected);
            await app.StopAsync().WaitAsync(Timeout);
            await stopped.Task.WaitAsync(Timeout);
            Check(launches == 1);
        });

        await run("A bad startup proof cannot make the application session ready", async () =>
        {
            var session = new ApplicationSession();
            Check(!await session.ConfirmSessionAsync(session.Startup.SessionId, "invalid", default));
            await ThrowsAsync<InvalidDataException>(() => session.Ready);
            Check(!await session.ConfirmSessionAsync(session.Startup.SessionId, session.Startup.Proof, default));
        });
    }

    private static RpcSession MakeServer(Target target, out Stream local)
    {
        (local, var remote) = FullDuplexStream.CreatePair();
        var session = new RpcSession(remote, []);
        session.AddTarget<IRpcTestService>(target);
        session.AddTarget<ILockScreenProviderRpc>(target);
        session.StartListening();
        return session;
    }

    private static void Check(bool valid, [System.Runtime.CompilerServices.CallerArgumentExpression(nameof(valid))] string? expression = null)
    {
        if (!valid)
        {
            throw new InvalidOperationException(expression);
        }
    }

    private static async Task ThrowsAsync<T>(Func<Task> run) where T : Exception
    {
        try
        {
            await run().WaitAsync(Timeout);
            throw new InvalidOperationException($"Expected {typeof(T).Name}.");
        }
        catch (T)
        {
        }
    }

    private sealed record Consumer(IRpcTestService Client);

    private sealed class Target(int generation) : IRpcTestService, ILockScreenProviderRpc
    {
        internal TaskCompletionSource Invoked { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task FailAsync() => throw new InvalidOperationException("Simulated failure");
        public ValueTask PingAsync(CancellationToken token) => ValueTask.CompletedTask;
        public ValueTask<int> GetGenerationAsync() => ValueTask.FromResult(generation);

        public async Task<int> WaitAsync(CancellationToken token)
        {
            Invoked.TrySetResult();
            await Task.Delay(System.Threading.Timeout.InfiniteTimeSpan, token);
            return generation;
        }

        public Task<LockScreenProviderResponse> QueryLockScreenProviderAsync(string requestId, CancellationToken token) =>
            Task.FromResult(new LockScreenProviderResponse(requestId, true, false, null, null));

        public Task<LockScreenProviderResponse> SetLockScreenProviderEnabledAsync(
            string requestId, bool enabled, CancellationToken token) => throw new NotSupportedException();

        public Task<LockScreenProviderResponse> RestartExplorerAsync(string requestId, CancellationToken token) =>
            throw new NotSupportedException();
    }
}
