using System.Security.AccessControl;
using System.Security.Principal;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Nerdbank.Streams;
using OhMyLockScreen.Core.Abstractions.Services.LockScreenProvider;
using OhMyLockScreen.Core.Extensions.Rpc;
using OhMyLockScreen.Core.Models.Plugins;
using OhMyLockScreen.Core.Plugins;
using OhMyLockScreen.Core.Services.Rpc;
using OhMyLockScreen.FutariNo.Services.Plugins;
using PolyType;
using StreamJsonRpc;
using Windows.Storage;

[JsonRpcContract, GenerateShape(IncludeMethods = MethodShapeFlags.PublicInstance)]
public partial interface IFirstPluginRpc
{
    ValueTask<int> GetGenerationAsync();
}

[JsonRpcContract, GenerateShape(IncludeMethods = MethodShapeFlags.PublicInstance)]
public partial interface ISecondPluginRpc
{
    ValueTask<int> GetGenerationAsync();
}

internal static partial class RpcConnectionTests
{
    private static async Task RunPluginTestsAsync(Func<string, Func<Task>, Task> run)
    {
        await run("FutariNo routes concurrent plugin callbacks back to the requesting client", async () =>
        {
            var context = Context("dev.dual");
            ServiceProvider CreateClient(int id) => new ServiceCollection()
                .AddSingleton(new ClientNumber(id))
                .AddRpcService<IRpcTestService>()
                .AddPluginRpcService<IFirstPluginRpc>(context)
                .AddPluginRpcTarget<ISecondPluginRpcCallback, NumberCallback>(context)
                .BuildServiceProvider();
            using var editor = CreateClient(1);
            using var desktop = CreateClient(2);
            using var broker = new ServiceCollection().AddRpcService<ILockScreenProviderRpc>()
                .AddPluginRpcTarget<IFirstPluginRpc, EchoClient>(context)
                .AddPluginRpcService<ISecondPluginRpcCallback>(context).BuildServiceProvider();
            var connection = broker.GetRequiredService<RpcConnection>();
            var (a, b) = FullDuplexStream.CreatePair();
            var (c, d) = FullDuplexStream.CreatePair();
            using var first = Connect(editor, a);
            using var second = Connect(desktop, c);
            using var uwpSession = connection.CreateClientSession(b);
            using var desktopSession = connection.CreateClientSession(d);
            connection.SetPrimaryClient(uwpSession);
            foreach (var session in new[] { uwpSession, desktopSession })
            {
                session.AddPluginTargets(broker);
                session.StartListening();
            }
            var one = editor.GetRequiredService<IFirstPluginRpc>();
            var two = desktop.GetRequiredService<IFirstPluginRpc>();
            var results = await Task.WhenAll(one.GetGenerationAsync().AsTask(), two.GetGenerationAsync().AsTask())
                .WaitAsync(Timeout);
            Check(results.SequenceEqual([1, 2]));
            connection.SetPrimaryClient(null);
            uwpSession.Dispose();
            Check(await two.GetGenerationAsync() == 2);
            await ThrowsAsync<RpcUnavailableException>(() =>
                broker.GetRequiredService<ISecondPluginRpcCallback>().GetGenerationAsync().AsTask());
        });

        await run("Plugins publish bidirectional prefixed RPC contracts without replacing host methods", async () =>
        {
            var first = Context("dev.first");
            var second = Context("dev.second");
            var client = new ServiceCollection().AddRpcService<IRpcTestService>()
                .AddPluginRpcService<IFirstPluginRpc>(first)
                .AddPluginRpcService<ISecondPluginRpc>(second)
                .AddPluginRpcTarget<ISecondPluginRpcCallback, Callback>(second);
            await ThrowsAsync<ArgumentException>(() =>
                Task.FromResult(client.AddPluginRpcService<ILockScreenUnlockRpc>(first)));
            using var app = client.BuildServiceProvider();
            using var remote = new ServiceCollection().AddRpcService<ILockScreenProviderRpc>()
                .AddPluginRpcTarget<IFirstPluginRpc, FirstTarget>(first)
                .AddPluginRpcTarget<ISecondPluginRpc, SecondTarget>(second)
                .AddPluginRpcService<ISecondPluginRpcCallback>(second).BuildServiceProvider();
            var (localStream, remoteStream) = FullDuplexStream.CreatePair();
            using var local = Connect(app, localStream);
            using var server = Connect(remote, remoteStream, new Target(7));

            Check(await app.GetRequiredService<IRpcTestService>().GetGenerationAsync() == 7);
            Check(await app.GetRequiredService<IFirstPluginRpc>().GetGenerationAsync() == 1);
            Check(await app.GetRequiredService<ISecondPluginRpc>().GetGenerationAsync() == 2);
            Check(await remote.GetRequiredService<ISecondPluginRpcCallback>().GetGenerationAsync() == 3);
            Check(!server.GetProxy<ISecondPluginRpcCallback>().GetType().Assembly.IsDynamic);
        });

        await run("A missing or failed plugin RPC endpoint leaves the host service available", async () =>
        {
            var context = Context("dev.failed");
            var log = new PluginLog<RpcSession>();
            using var app = new ServiceCollection().AddRpcService<IRpcTestService>()
                .AddSingleton<ILogger<RpcSession>>(log)
                .AddPluginRpcService<IFirstPluginRpc>(context).BuildServiceProvider();
            using var remote = new ServiceCollection().AddRpcService<ILockScreenProviderRpc>()
                .AddSingleton<ILogger<RpcSession>>(log)
                .AddPluginRpcTarget<IFirstPluginRpc, FaultyTarget>(context).BuildServiceProvider();
            var (localStream, remoteStream) = FullDuplexStream.CreatePair();
            using var local = Connect(app, localStream);
            using var server = Connect(remote, remoteStream, new Target(8));
            Check(context.GetPluginInfo().Error != null);
            Check(log.Entries.Any(e => e.Level == LogLevel.Debug && e.Message.Contains(nameof(IFirstPluginRpc))));
            Check(log.Entries.Any(e => e.Level == LogLevel.Error && e.Message.Contains("dev.failed") &&
                e.Message.Contains(nameof(InvalidOperationException))));
            Check(log.Entries.All(e => !e.Message.Contains("sensitive-detail")));
            await ThrowsAsync<RpcUnavailableException>(() =>
                app.GetRequiredService<IFirstPluginRpc>().GetGenerationAsync().AsTask());
            Check(await app.GetRequiredService<IRpcTestService>().GetGenerationAsync() == 8);
        });

        if (OperatingSystem.IsWindows())
        {
            await run("FutariNo only repairs extra read-only access to the authorization store",
                TestAuthorizationStoreAccessAsync);
            await run("FutariNo decisions bind to the full package and main application lifetime", TestApprovalAsync);
        }
    }

    private static HostBuilderContext Context(string id) => new(new Dictionary<object, object>
    {
        [typeof(PluginInfo)] = new PluginInfo(new PluginManifest { Id = id }, "") { IsLoaded = true }
    });

    private static RpcSession Connect(IServiceProvider services, Stream stream, Target? target = null)
    {
        var connection = services.GetRequiredService<RpcConnection>();
        var session = connection.CreateSession(stream);
        if (target != null) session.AddTarget<IRpcTestService>(target);
        session.AddPluginTargets(services);
        session.StartListening();
        connection.Attach(session);
        return session;
    }

    private sealed record ClientNumber(int Value);

    private sealed class NumberCallback(ClientNumber number) : ISecondPluginRpcCallback
    {
        public ValueTask<int> GetGenerationAsync() => ValueTask.FromResult(number.Value);
    }

    private sealed class EchoClient(ISecondPluginRpcCallback callback) : IFirstPluginRpc
    {
        public async ValueTask<int> GetGenerationAsync()
        {
            await Task.Yield();
            return await callback.GetGenerationAsync();
        }
    }

    private sealed class FirstTarget : IFirstPluginRpc
    {
        public ValueTask<int> GetGenerationAsync() => ValueTask.FromResult(1);
    }

    private sealed class SecondTarget : ISecondPluginRpc
    {
        public ValueTask<int> GetGenerationAsync() => ValueTask.FromResult(2);
    }

    private sealed class Callback : ISecondPluginRpcCallback
    {
        public ValueTask<int> GetGenerationAsync() => ValueTask.FromResult(3);
    }

    private sealed class FaultyTarget : IFirstPluginRpc
    {
        public FaultyTarget() => throw new InvalidOperationException("sensitive-detail");
        public ValueTask<int> GetGenerationAsync() => throw new NotSupportedException();
    }

    private sealed class PluginLog<T> : ILogger<T>
    {
        public List<(LogLevel Level, string Message)> Entries { get; } = [];
        public bool IsEnabled(LogLevel logLevel) => true;
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public void Log<TState>(LogLevel level, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) => Entries.Add((level, formatter(state, exception) + exception));
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static async Task TestAuthorizationStoreAccessAsync()
    {
        const string id = "dev.Monitor";
        var root = new DirectoryInfo(Path.Combine(ApplicationData.Current.LocalFolder.Path, "Private"));
        var store = new PluginAuthorizationStore(root.FullName);
        var record = new PluginAuthorization(new string('A', 64), AuthorizationChoice.Allow, 1);
        store.Save(id, record);
        var grant = new FileInfo(Path.Combine(root.FullName, "Grants", id + ".json"));
        var other = new SecurityIdentifier(WellKnownSidType.NullSid, null);

        void AddRule(DirectorySecurity security, FileSystemRights rights, AccessControlType type)
        {
            security.AddAccessRule(new FileSystemAccessRule(other, rights,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, type));
            root.SetAccessControl(security);
        }

        using var identity = WindowsIdentity.GetCurrent();
        bool IsPrivate(FileSystemSecurity security) =>
            security.GetAccessRules(true, true, typeof(SecurityIdentifier)) is [FileSystemAccessRule rule] &&
            rule.IdentityReference == identity.User && rule.AccessControlType == AccessControlType.Allow &&
            rule.FileSystemRights == FileSystemRights.FullControl;

        AddRule(root.GetAccessControl(), FileSystemRights.ReadAndExecute, AccessControlType.Allow);
        Check(!IsPrivate(grant.GetAccessControl()));
        var reopened = new PluginAuthorizationStore(root.FullName);
        Check(root.GetAccessControl().AreAccessRulesProtected);
        Check(IsPrivate(root.GetAccessControl()));
        Check(IsPrivate(grant.GetAccessControl()));
        Check(reopened.Read(id) == record);

        async Task CheckRejectedAsync()
        {
            var before = root.GetAccessControl().GetSecurityDescriptorSddlForm(AccessControlSections.Access);
            await ThrowsAsync<UnauthorizedAccessException>(() =>
                Task.FromResult(new PluginAuthorizationStore(root.FullName)));
            Check(root.GetAccessControl().GetSecurityDescriptorSddlForm(AccessControlSections.Access) == before);
        }

        var clean = root.GetAccessControl();
        AddRule(root.GetAccessControl(), FileSystemRights.WriteData, AccessControlType.Allow);
        await CheckRejectedAsync();
        AddRule(clean, FileSystemRights.Read, AccessControlType.Deny);
        await CheckRejectedAsync();
    }

    private static async Task TestApprovalAsync()
    {
        const string id = "dev.Monitor";
        var directory = ApplicationData.Current.LocalFolder.Path;
        var catalog = new PluginCatalog(Path.Combine(directory, "LocalState"));
        var root = Directory.CreateDirectory(Path.Combine(catalog.RootPath, id)).FullName;
        var storage = Path.Combine(directory, "Private");
        var dialog = new ApprovalDialog();
        var log = new PluginLog<PluginAuthorizationService>();
        File.WriteAllText(Path.Combine(root, "manifest.yml"), """
            id: dev.Monitor
            name: Hardware monitor
            version: 1.0.0.0
            apiVersion: 1.0.0.0
            entranceAssembly: ui.dll
            futarinoAssemblyEntrance: service.dll
            """);
        File.WriteAllText(Path.Combine(root, "ui.dll"), "ui");
        File.WriteAllText(Path.Combine(root, "service.dll"), "service");
        var icon = Path.Combine(root, "icon.png");
        File.WriteAllText(icon, "icon");
        catalog.PrepareStartup();

        PluginAuthorizationService Start(long applicationStart)
        {
            var service = new PluginAuthorizationService(catalog, new PluginAuthorizationStore(storage),
                applicationStart, dialog, log);
            service.PrepareStartup(default);
            service.ConfirmSession();
            return service;
        }

        using (var service = Start(1))
        {
            var beforeQuery = log.Entries.Count;
            Check(await service.GetFutariNoPluginStatusAsync(id) == FutariNoPluginStatus.NotRequested);
            Check(log.Entries.Count == beforeQuery);
            Check(await service.RequestFutariNoPluginAsync("../invalid") == FutariNoPluginStatus.Unavailable);
            Check(await service.RequestFutariNoPluginAsync(id) == FutariNoPluginStatus.DesktopRequired);
            Check(dialog.Requests == 0);
            dialog.IsDesktopUnlocked = true;
            Check(await service.RequestFutariNoPluginAsync(id) == FutariNoPluginStatus.Deferred);
            Check(await service.RequestFutariNoPluginAsync(id) == FutariNoPluginStatus.Deferred);
            Check(dialog.Requests == 1);
        }
        using (var reconnect = Start(1))
        {
            Check(await reconnect.RequestFutariNoPluginAsync(id) == FutariNoPluginStatus.Deferred);
            Check(dialog.Requests == 1);
        }
        using (var service = Start(2))
        {
            dialog.Answer = AuthorizationChoice.Deny;
            Check(await service.RequestFutariNoPluginAsync(id) == FutariNoPluginStatus.Denied);
        }
        using (var service = Start(3))
        {
            Check(await service.RequestFutariNoPluginAsync(id) == FutariNoPluginStatus.Denied);
            Check(dialog.Requests == 2);
            Check(await service.ManageFutariNoPluginAsync(id) == FutariNoPluginStatus.NotRequested);
            dialog.Answer = AuthorizationChoice.Allow;
            Check(await service.RequestFutariNoPluginAsync(id) == FutariNoPluginStatus.PendingRestart);
            Check(dialog.Requests == 3);
        }
        var store = new PluginAuthorizationStore(storage);
        using (var service = Start(3))
        {
            Check(await service.GetFutariNoPluginStatusAsync(id) == FutariNoPluginStatus.PendingRestart);
            Check(!Directory.EnumerateDirectories(store.SnapshotRoot).Any());
        }
        Directory.CreateDirectory(catalog.ConfigsPath);
        File.WriteAllText(Path.Combine(catalog.ConfigsPath, "settings.json"), "{}");
        using (var service = Start(4))
        {
            var copy = Directory.EnumerateFiles(store.SnapshotRoot, "icon.png", SearchOption.AllDirectories).Single();
            File.WriteAllText(icon, "replacement");
            Check(File.ReadAllText(copy) == "icon");
        }
        using (var service = Start(5))
        {
            Check(!Directory.EnumerateDirectories(store.SnapshotRoot).Any());
            Check(await service.GetFutariNoPluginStatusAsync(id) == FutariNoPluginStatus.NotRequested);
            dialog.BeforeResponse = () => File.WriteAllText(Path.Combine(root, "private.dll"), "new");
            Check(await service.RequestFutariNoPluginAsync(id) == FutariNoPluginStatus.NotRequested);
            dialog.BeforeResponse = null;
            Check(await service.RequestFutariNoPluginAsync(id) == FutariNoPluginStatus.PendingRestart);
            Check(dialog.Requests == 5);
            var empty = Directory.CreateDirectory(Path.Combine(root, "empty"));
            Check(await service.GetFutariNoPluginStatusAsync(id) == FutariNoPluginStatus.NotRequested);
            empty.Delete();
            File.Move(icon, icon + ".old");
            Check(await service.GetFutariNoPluginStatusAsync(id) == FutariNoPluginStatus.NotRequested);
            File.Move(icon + ".old", icon);
            Check(await service.GetFutariNoPluginStatusAsync(id) == FutariNoPluginStatus.PendingRestart);
        }

        using var archive = new MemoryStream();
        await catalog.ExportAsync(id, archive);
        catalog.SetEnabled(id, false);
        catalog.PrepareStartup();
        using (var disabled = Start(6))
        {
            Check(await disabled.GetFutariNoPluginStatusAsync(id) == FutariNoPluginStatus.Allowed);
            Check(await disabled.RequestFutariNoPluginAsync(id) == FutariNoPluginStatus.Unavailable);
            Check(await disabled.ManageFutariNoPluginAsync(id) == FutariNoPluginStatus.NotRequested);
        }
        catalog.SetUninstall(id, true);
        catalog.PrepareStartup();
        Check(!Directory.Exists(root));
        archive.Position = 0;
        await catalog.StageInstallAsync(archive);
        catalog.PrepareStartup();
        using (var reinstalled = Start(7))
        {
            Check(!Directory.EnumerateDirectories(store.SnapshotRoot).Any());
            Check(await reinstalled.GetFutariNoPluginStatusAsync(id) == FutariNoPluginStatus.NotRequested);
            Check(dialog.Requests == 5);
        }
        Check(store.Read(id) == null);
        Check(log.Entries.Count(e => e.Message.Contains("正在询问")) == dialog.Requests);
        Check(log.Entries.Count(e => e.Message.Contains("已保存全信任插件")) == dialog.Requests - 1);
        Check(log.Entries.Count(e => e.Message.Contains("已重置全信任插件")) == 2);
        Check(log.Entries.Any(e => e.Level == LogLevel.Warning && e.Message.Contains("授权期间发生变化")));
        Check(log.Entries.All(e => !e.Message.Contains(directory) && !e.Message.Contains("../invalid")));
    }

    private sealed class ApprovalDialog : IPluginAuthorizationDialog
    {
        public bool IsDesktopUnlocked { get; set; }
        public AuthorizationChoice Answer { get; set; }
        public Action? BeforeResponse { get; set; }
        public int Requests { get; private set; }

        public Task<AuthorizationChoice> AskAsync(PluginManifest manifest, CancellationToken token)
        {
            Requests++;
            BeforeResponse?.Invoke();
            return Task.FromResult(Answer);
        }

        public Task<bool> ConfirmResetAsync(PluginManifest manifest, bool allowed, CancellationToken token)
            => Task.FromResult(true);
    }
}

[JsonRpcContract, GenerateShape(IncludeMethods = MethodShapeFlags.PublicInstance)]
public partial interface ISecondPluginRpcCallback
{
    ValueTask<int> GetGenerationAsync();
}
