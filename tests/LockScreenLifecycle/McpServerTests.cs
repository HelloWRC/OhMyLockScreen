using System.Collections.Concurrent;
using System.ComponentModel;
using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.UI.Xaml.Controls;
using ModelContextProtocol;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Nerdbank.Streams;
using OhMyLockScreen;
using OhMyLockScreen.Abstractions.Services.Http;
using OhMyLockScreen.Abstractions.Services.Mcp;
using OhMyLockScreen.Core;
using OhMyLockScreen.Core.Abstractions.Services.Http;
using OhMyLockScreen.Core.Extensions.Rpc;
using OhMyLockScreen.Core.Models.Http;
using OhMyLockScreen.Core.Services.Rpc;
using OhMyLockScreen.FutariNo.Helpers.Security;
using OhMyLockScreen.FutariNo.Services.Http;
using OhMyLockScreen.Hosting;
using OhMyLockScreen.Models.Http;
using OhMyLockScreen.Models.Mcp;
using OhMyLockScreen.Services;
using OhMyLockScreen.Services.Http;
using OhMyLockScreen.Services.Mcp;
using OhMyLockScreen.Services.Mcp.Tools;
using OhMyLockScreen.Shared.Controls.UI;
using OhMyLockScreen.Shared.Extensions.Http;
using OhMyLockScreen.Shared.Extensions.Mcp;
using OhMyLockScreen.Shared.Models.Http;
using OhMyLockScreen.Views.SettingsPages;
using Sentry;
using Sentry.Extensibility;
using Sentry.Extensions.Hosting;
using Sentry.Protocol.Envelopes;
using Windows.ApplicationModel.Activation;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using Windows.UI.Core.Preview;
using Windows.UI.ViewManagement;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;

internal static class McpServerTests
{
    private static string SettingsPath => Path.Combine(ApplicationData.Current.LocalFolder.Path, "Settings.json");

    private static void Check(bool condition, string message)
    {
        if (!condition)
        {
            throw new Exception(message);
        }
    }

    internal static async Task RunAsync(Action<string, Action> run, Func<string, Func<Task>, Task> runAsync)
    {
        run("MCP queue protocol validates IDs, queue names, loopback URL prefixes, and SDDL", () =>
        {
            var id = Guid.NewGuid().ToString("N");
            Check(HttpQueueProtocol.IsValidRequestId(id), "Valid GUID N should pass.");
            Check(!HttpQueueProtocol.IsValidRequestId(id.ToUpperInvariant()), "Uppercase hex must be rejected.");
            Check(!HttpQueueProtocol.IsValidRequestId("short"), "Short ID must be rejected.");
            Check(!HttpQueueProtocol.IsValidRequestId(Guid.NewGuid().ToString("D")), "Hyphenated GUID must be rejected.");

            var queueName = HttpQueueProtocol.QueueNamePrefix + id;
            Check(HttpQueueProtocol.IsValidQueueName(queueName), "Valid queue name should pass.");
            Check(!HttpQueueProtocol.IsValidQueueName("Other." + id), "Unexpected queue prefix must be rejected.");

            var defaultOptions = new LocalHttpOptions();
            Check(
                defaultOptions.Port == 24325 &&
                defaultOptions.BaseUrl == "http://localhost:24325" &&
                defaultOptions.UrlPrefix == "http://localhost:24325/omls/",
                "Default LocalHttpOptions did not match port 24325.");

            Check(
                HttpQueueProtocol.TryValidateLoopbackUrlPrefix(HttpQueueProtocol.DefaultUrlPrefix, out var defaultPort) &&
                defaultPort == 24325,
                "Default MCP URL prefix should validate.");
            Check(
                HttpQueueProtocol.TryValidateLoopbackUrlPrefix("http://localhost:1024/omls/", out var minPort) &&
                minPort == 1024,
                "Minimum valid port should validate.");

            Check(HttpQueueProtocol.TryValidateLoopbackUrlPrefix("http://127.0.0.1:24325/omls/", out var ipv4Port) &&
                  ipv4Port == 24325, "IPv4 loopback prefix should validate.");

            string[] invalidPrefixes =
            [
                "http://+:24325/omls/",
                "http://*:24325/omls/",
                "http://127.0.0.2:24325/omls/",
                "http://127.0.0.1:24325/other/",
                "http://0.0.0.0:24325/omls/",
                "http://[::1]:24325/omls/",
                "https://localhost:24325/omls/",
                "http://localhost:24325/omls",
                "http://localhost:24325/omls/mcp/",
                "http://localhost:24325/omls/extra/",
                "http://localhost:80/omls/",
                "http://localhost:02432/omls/",
                "http://localhost:70000/omls/"
            ];
            foreach (var invalid in invalidPrefixes)
            {
                Check(!HttpQueueProtocol.TryValidateLoopbackUrlPrefix(invalid, out _), $"Prefix '{invalid}' should be rejected.");
            }

            var userSid = "S-1-5-21-1000-2000-3000-1001";
            var packageSid = "S-1-15-2-1-2-3-4-5-6-7";
            Check(
                HttpSysQueueController.BuildQueueSddl(userSid, packageSid) ==
                $"D:(A;;GA;;;{userSid})(A;;GA;;;{packageSid})S:(ML;;NW;;;LW)",
                "SDDL did not match expected format.");
            Check(
                HttpSysQueueController.BuildQueueSddl(userSid, null) ==
                $"D:(A;;GA;;;{userSid})S:(ML;;NW;;;LW)",
                "Desktop-only SDDL did not match expected format.");

            var threwOnInjectedSid = false;
            try
            {
                _ = HttpSysQueueController.BuildQueueSddl(userSid + ")(A;;GA;;;WD", packageSid);
            }
            catch (ArgumentException)
            {
                threwOnInjectedSid = true;
            }

            Check(threwOnInjectedSid, "Injected SID text must be rejected.");
        });

        run("AppContainer SID hash derivation matches Windows API and validates pipe AppContainer scope", () =>
        {
            const string omlsFamily = "HelloWRC.Dev.OhMyLockScreen_qf24fex5mxnvp";
            const string omlsExpectedSid = "S-1-15-2-1392130710-4268954222-2767383569-1423777506-3845883802-2591097008-2031918493";
            const string calcFamily = "Microsoft.WindowsCalculator_8wekyb3d8bbwe";
            const string calcExpectedSid = "S-1-15-2-466767348-3739614953-2700836392-1801644223-4227750657-1087833535-2488631167";

            Check(
                AppContainerIdentity.DeriveAppContainerSidFromNameHash(omlsFamily) == omlsExpectedSid,
                "SHA-256 SID derivation mismatch for OhMyLockScreen package family name.");
            Check(
                AppContainerIdentity.DeriveAppContainerSidFromNameHash(omlsFamily.ToUpperInvariant()) == omlsExpectedSid,
                "SHA-256 SID derivation must be case-insensitive.");
            Check(
                AppContainerIdentity.DeriveAppContainerSid(omlsFamily) == omlsExpectedSid,
                "DeriveAppContainerSid mismatch for OhMyLockScreen package family name.");
            Check(
                AppContainerIdentity.DeriveAppContainerSidFromNameHash(calcFamily) == calcExpectedSid &&
                AppContainerIdentity.DeriveAppContainerSid(calcFamily) == calcExpectedSid,
                "DeriveAppContainerSid mismatch for Calculator package family name.");

            var leaf = $"OhMyLockScreen.FutariNo.{Guid.NewGuid():N}";
            var pipeName = $@"Sessions\1\AppContainerNamedObjects\{omlsExpectedSid}\{leaf}";
            Check(AppContainerIdentity.IsPackagePipe(pipeName, 1, omlsExpectedSid, leaf),
                "Expected the exact package, session and pipe name to match.");
            Check(!AppContainerIdentity.IsPackagePipe(pipeName, 2, omlsExpectedSid, leaf) &&
                !AppContainerIdentity.IsPackagePipe(pipeName, 1, calcExpectedSid, leaf),
                "The control channel must not cross session or package boundaries.");

            string[] badPipes =
            [
                "",
                $@"OhMyLockScreen.FutariNo.{Guid.NewGuid():N}",
                $@"Sessions\abc\AppContainerNamedObjects\{omlsExpectedSid}\leaf",
                $@"Sessions\1\AppContainerNamedObjects\S-1-5-18\leaf",
                $@"Sessions\1\AppContainerNamedObjects\{omlsExpectedSid}\nested\leaf",
                $@"Sessions\1\AppContainerNamedObjects\{omlsExpectedSid}\"
            ];
            foreach (var badPipe in badPipes)
            {
                Check(!AppContainerIdentity.IsPackagePipe(badPipe, 1, omlsExpectedSid, "leaf"),
                    $"Malformed pipe '{badPipe}' should not match.");
            }
        });

        await runAsync("MCP RPC validates requests, preserves Win32 errors and releases each lease exactly once", async () =>
        {
            var id = Guid.NewGuid().ToString("N");
            var request = new OpenHttpQueueRequest(id, HttpQueueProtocol.QueueNamePrefix + id, HttpQueueProtocol.DefaultUrlPrefix);
            var controller = new TestControllerHandle();
            using var provider = new ServiceCollection().AddRpcService<IHttpQueueRpc>().BuildServiceProvider();
            var connection = provider.GetRequiredService<RpcConnection>();
            var host = provider.GetRequiredService<IHttpQueueRpc>();
            var denied = HttpQueueProtocol.BuildUrlPrefix(48123);
            using var target = new HttpQueueHost((open, _) => open.UrlPrefix == denied
                ? throw new Win32Exception(32)
                : Task.FromResult<IDisposable>(controller));
            var (local, remote) = FullDuplexStream.CreatePair();
            using var server = new RpcSession(remote, []);
            server.AddTarget<IHttpQueueRpc>(target);
            server.StartListening();
            var session = connection.CreateSession(local);
            session.StartListening();
            connection.Attach(session);
            Check(!(await host.OpenHttpQueueAsync(request with { QueueName = "unexpected" }, default)).Success,
                "The host accepted an unbound queue name.");
            Check(!(await host.OpenHttpQueueAsync(request with { UrlPrefix = "http://+:24325/omls/mcp/" }, default)).Success,
                "The host accepted a non-loopback endpoint.");
            var response = await host.OpenHttpQueueAsync(request, default);
            Check(response.Success && response.RequestId == id && response.QueueName == request.QueueName &&
                response.UrlPrefix == request.UrlPrefix, "Unexpected lease response.");
            Check(!(await host.OpenHttpQueueAsync(request, default)).Success, "Duplicate Open replaced a live lease.");
            await host.CloseHttpQueueAsync(id, default);
            await host.CloseHttpQueueAsync(id, default);
            Check(controller.DisposeCalls == 1, "Closing a lease twice released its handle twice.");

            var client = new FutariNoHttpQueueController(host, connection);
            try
            {
                await using var ignored = await client.OpenAsync(denied, default);
                throw new Exception("The client accepted a failed queue request.");
            }
            catch (HttpQueueException error)
            {
                Check(error.Win32Error == 32, "The HTTP.sys error was lost at the RPC boundary.");
            }
        });

        await runAsync("MCP close during Open and session disposal reclaim pending and active controllers", async () =>
        {
            var id = Guid.NewGuid().ToString("N");
            var request = new OpenHttpQueueRequest(id, HttpQueueProtocol.QueueNamePrefix + id, HttpQueueProtocol.DefaultUrlPrefix);
            var pending = new TaskCompletionSource<IDisposable>(TaskCreationOptions.RunContinuationsAsynchronously);
            using var host = new HttpQueueHost((_, _) => pending.Task);
            var opening = host.OpenHttpQueueAsync(request, default);
            await host.CloseHttpQueueAsync(id, default);
            var late = new TestControllerHandle();
            pending.SetResult(late);
            Check(!(await opening).Success && late.DisposeCalls == 1, "A late controller survived cancellation.");

            var active = new TestControllerHandle();
            using var second = new HttpQueueHost((_, _) => Task.FromResult<IDisposable>(active));
            Check((await second.OpenHttpQueueAsync(request, default)).Success, "Failed to establish a new lease.");
            second.Dispose();
            await second.CloseHttpQueueAsync(id, default);
            Check(active.DisposeCalls == 1, "Session teardown did not reclaim the outstanding queue exactly once.");
        });

        await runAsync("Loopback guard allows localhost loopback and blocks external hosts/IPs/origins", async () =>
        {
            var options = new LocalHttpOptions { Port = 24325 };
            var passedCount = 0;
            using var services = new ServiceCollection().BuildServiceProvider();
            var guard = new HttpLoopbackGuard(options, NullLogger<HttpLoopbackGuard>.Instance);

            Task<int> InvokeAsync(string? remoteIp, string? localIp, string? host, string? origin = null, string? secondHost = null)
            {
                var headers = new LocalHttpHeaders();
                if (host is not null)
                {
                    headers.Add("Host", host);
                }

                if (secondHost is not null)
                {
                    headers.Add("Host", secondHost);
                }

                if (origin is not null)
                {
                    headers.Add("Origin", origin);
                }

                var request = new LocalHttpRequest
                {
                    Method = "POST",
                    Path = McpServiceCollectionExtensions.McpPath,
                    Headers = headers,
                    LocalIpAddress = localIp is null ? null : IPAddress.Parse(localIp),
                    RemoteIpAddress = remoteIp is null ? null : IPAddress.Parse(remoteIp)
                };
                var context = new LocalHttpContext(request, new HttpQueueResponse(default, 0), services, default, () => { });
                if (guard.TryValidate(context))
                {
                    passedCount++;
                    return Task.FromResult(200);
                }

                return Task.FromResult(context.Response.StatusCode);
            }

            Check(await InvokeAsync("127.0.0.1", "127.0.0.1", "localhost:24325") == 200, "IPv4 loopback should pass.");
            Check(await InvokeAsync("::1", "::1", "LOCALHOST:24325") == 200, "IPv6 loopback should pass.");
            Check(await InvokeAsync("::ffff:127.0.0.1", "::ffff:127.0.0.1", "localhost:24325", "http://localhost:3000") == 200, "IPv4-mapped loopback should pass.");
            Check(await InvokeAsync("127.0.0.1", "127.0.0.1", "localhost:24325", "http://127.0.0.1:8080") == 200, "Loopback IP origin should pass.");
            Check(await InvokeAsync("::1", "::1", "localhost:24325", "http://[::1]:8080") == 200, "IPv6 loopback origin should pass.");
            Check(await InvokeAsync("127.0.0.1", "127.0.0.1", "127.0.0.1:24325") == 200, "IPv4 literal Host should pass.");
            Check(passedCount == 6, "Expected 6 valid loopback requests to pass.");

            var beforeBlocked = passedCount;
            Check(await InvokeAsync(null, "127.0.0.1", "localhost:24325") == 403, "Null remote IP must be blocked.");
            Check(await InvokeAsync("127.0.0.1", null, "localhost:24325") == 403, "Null local IP must be blocked.");
            Check(await InvokeAsync("192.168.1.10", "192.168.1.1", "localhost:24325") == 403, "LAN IPv4 must be blocked.");
            Check(await InvokeAsync("127.0.0.1", "192.168.1.1", "localhost:24325") == 403, "Non-loopback local IP must be blocked.");
            Check(await InvokeAsync("2001:db8::1", "::1", "localhost:24325") == 403, "External IPv6 must be blocked.");
            Check(await InvokeAsync("::ffff:10.0.0.5", "::ffff:127.0.0.1", "localhost:24325") == 403, "IPv4-mapped private IP must be blocked.");
            Check(await InvokeAsync("127.0.0.1", "127.0.0.1", "evil.example:24325") == 403, "Non-localhost Host must be blocked.");
            Check(await InvokeAsync("127.0.0.1", "127.0.0.1", "127.0.0.2:24325") == 403, "Other loopback hosts must be blocked.");
            Check(await InvokeAsync("127.0.0.1", "127.0.0.1", "127.0.0.1:9999") == 403, "Wrong IPv4 port must be blocked.");
            Check(await InvokeAsync("127.0.0.1", "127.0.0.1", "127.0.0.1.evil.example:24325") == 403, "Lookalike IP host must be blocked.");
            Check(await InvokeAsync("127.0.0.1", "127.0.0.1", "localhost:9999") == 403, "Mismatched port Host must be blocked.");
            Check(await InvokeAsync("127.0.0.1", "127.0.0.1", "localhost:024325") == 403, "Leading-zero port Host must be blocked.");
            Check(await InvokeAsync("127.0.0.1", "127.0.0.1", "localhost:24325", secondHost: "localhost:24325") == 403, "Duplicate Host headers must be blocked.");
            Check(await InvokeAsync("127.0.0.1", "127.0.0.1", null) == 403, "Missing Host must be blocked.");
            Check(await InvokeAsync("127.0.0.1", "127.0.0.1", "localhost:24325", "https://evil.example") == 403, "External Origin must be blocked.");
            Check(await InvokeAsync("127.0.0.1", "127.0.0.1", "localhost:24325", "null") == 403, "Null Origin must be blocked.");
            Check(await InvokeAsync("127.0.0.1", "127.0.0.1", "localhost:24325", "file://") == 403, "File Origin must be blocked.");
            Check(await InvokeAsync("127.0.0.1", "127.0.0.1", "localhost:24325", "http://localhost.evil.com") == 403, "Lookalike Origin must be blocked.");
            Check(await InvokeAsync("127.0.0.1", "127.0.0.1", "localhost:24325", "") == 403, "Empty Origin must be blocked.");
            Check(passedCount == beforeBlocked, "Blocked requests must never pass guard.");
        });

        await runAsync("Native queue streams responses, accepts chunked input concurrently, and observes disconnects", async () =>
        {
            using var controller = new RealHttpSysTestQueueController();
            var port = await controller.ReserveFreePortAsync();
            var prefix = HttpQueueProtocol.BuildUrlPrefix(port);
            await using var lease = await controller.OpenAsync(prefix, CancellationToken.None);
            var disconnected = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var services = new ServiceCollection().BuildServiceProvider();
            using var server = new HttpQueueServer(
                lease.QueueName,
                services.GetRequiredService<IServiceScopeFactory>(),
                async context =>
                {
                    if (context.Request.Method == "GET")
                    {
                        context.Response.Headers.ContentType = "text/event-stream";
                        var readyBytes = Encoding.UTF8.GetBytes("data: ready\n\n");
                        await context.Response.Body.WriteAsync(readyBytes, context.RequestAborted);
                        await context.Response.Body.FlushAsync(context.RequestAborted);
                        try
                        {
                            await Task.Delay(Timeout.InfiniteTimeSpan, context.RequestAborted);
                        }
                        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
                        {
                            disconnected.TrySetResult();
                        }

                        return;
                    }

                    if (context.Request.Headers.TryGetSingleValue("Mcp-Session-Id", out var sessionId) &&
                        sessionId is not null)
                    {
                        context.Response.Headers.Set("Mcp-Session-Id", sessionId);
                    }

                    await context.Request.Body.CopyToAsync(context.Response.Body, context.RequestAborted);
                },
                NullLogger<HttpQueueServer>.Instance);
            server.Start();
            using var handler = new SocketsHttpHandler { UseProxy = false, MaxResponseDrainSize = 0 };
            using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(10) };
            using (var stream = await client.GetStreamAsync(prefix))
            {
                using var reader = new StreamReader(stream, leaveOpen: true);
                Check(await reader.ReadLineAsync().WaitAsync(client.Timeout) == "data: ready", "SSE flush waited for request completion.");
                var content = new string('x', 128 * 1024);
                using var post = new HttpRequestMessage(HttpMethod.Post, prefix) { Content = new StringContent(content) };
                post.Headers.TransferEncodingChunked = true;
                post.Headers.Add("Mcp-Session-Id", "round-trip");
                using var reply = await client.SendAsync(post);
                Check(await reply.Content.ReadAsStringAsync() == content, "Chunked body was truncated while another request was streaming.");
                Check(reply.Headers.GetValues("Mcp-Session-Id").Single() == "round-trip", "Custom session header was lost.");
            }
            await disconnected.Task.WaitAsync(client.Timeout);
            await server.StopAsync(CancellationToken.None);
        });

        run("Plugin HTTP registrations require a method and an unambiguous path below /omls/", () =>
        {
            try
            {
                new ServiceCollection().AddHttpRoute("GET POST", "/omls/example", _ => Task.CompletedTask);
                throw new Exception("Accepted an invalid HTTP method.");
            }
            catch (FormatException)
            {
            }

            foreach (var path in new[] { "/", "/omls2/a", "/omls/../a", "/omls/a?b", "/omls/a#b",
                         "/omls//a", "/omls/a\\b", "/omls/%2e%2e/a", "https://example.com/omls/a" })
            {
                try
                {
                    new ServiceCollection().AddHttpRoute("GET", path, _ => Task.CompletedTask);
                    throw new Exception($"Unexpectedly accepted {path}.");
                }
                catch (ArgumentException)
                {
                }
            }
        });

        await runAsync("Root HTML is identical on localhost and 127.0.0.1 without plugins or enabled MCP", async () =>
        {
            using var controller = new RealHttpSysTestQueueController();
            var port = await controller.ReserveFreePortAsync();
            using var host = BuildMcpTestHost(controller, new LocalHttpOptions { Port = port }, false);
            IAppHost.Host = host;
            await host.StartAsync();
            var server = host.Services.GetRequiredService<LocalHttpServer>();
            Check(controller.OpenCalls == 0, "Root page started before desktop activation.");
            server.NotifyDesktopActivated();
            await server.WaitForPendingWorkAsync();
            Check(server.State == LocalHttpServerState.Running, $"Root page did not start: {server.LastError}");

            using var client = new HttpClient(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false })
            {
                Timeout = TimeSpan.FromSeconds(10)
            };
            string? first = null;
            foreach (var name in new[] { "localhost", "127.0.0.1" })
            {
                var url = $"http://{name}:{port}/omls/";
                using var response = await client.GetAsync(url);
                var html = await response.Content.ReadAsStringAsync();
                Check(response.StatusCode == HttpStatusCode.OK &&
                      response.Content.Headers.ContentType is { MediaType: "text/html", CharSet: "utf-8" } &&
                      response.Headers.CacheControl?.NoStore == true &&
                      html.Contains("<body>Hello, OMLS!</body>"), $"Unexpected root response from {name}.");
                first ??= html;
                Check(first == html && await client.GetStringAsync(url + "?check=1") == first, "Root HTML changed.");
                using var mcp = await client.PostAsync(url + "mcp", null);
                Check(mcp.StatusCode == HttpStatusCode.NotFound, "Root route enabled MCP.");
            }

            Check(controller.OpenCalls == 1, "Both hostnames must share a single queue.");
            await host.StopAsync();
            Check(controller.LastLease?.Disposed == true, "Root route leaked its queue.");
        });

        await runAsync("Real HTTP.sys routes isolate plugin requests and toggle MCP without replacing the queue", async () =>
        {
            using var controller = new RealHttpSysTestQueueController();
            var port = await controller.ReserveFreePortAsync();
            var pending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var tool = new PendingTool();
            var calls = 0;
            using var host = BuildMcpTestHost(controller, new LocalHttpOptions { Port = port }, false, services =>
            {
                services.AddSingleton(tool).AddMcpTools<PendingToolHandler>();
                services.AddScoped(_ => new RouteScope());
                services.AddHttpRoute("get", "/omls/example/", async context =>
                {
                    Interlocked.Increment(ref calls);
                    var scope = context.RequestServices.GetRequiredService<RouteScope>();
                    context.Response.Headers.Set("X-Scope", scope.Id);
                    var text = context.Request.QueryString + context.Request.Headers.GetFirstOrDefault("X-Input");
                    await context.Response.WriteBytesAsync(200, "text/plain", Encoding.UTF8.GetBytes(text), context.RequestAborted);
                });
                services.AddHttpRoute("GET", "/OMLS/EXAMPLE", _ => throw new Exception("Duplicate won."));
                services.AddHttpRoute("POST", "/omls/example", async context =>
                {
                    pending.TrySetResult();
                    await release.Task.WaitAsync(context.RequestAborted);
                    await context.Request.Body.CopyToAsync(context.Response.Body, context.RequestAborted);
                });
                services.AddHttpRoute("GET", "/OMLS/", _ => throw new Exception("Root was replaced."));
                services.AddHttpRoute("GET", "/omls/mcp/", _ => throw new Exception("Reserved path won."));
                services.AddHttpRoute("POST", "/OMLS/MCP", _ => throw new Exception("MCP was replaced."));
                services.AddHttpRoute("GET", "/omls/error", _ => throw new Exception("private message"));
                services.AddHttpRoute("GET", "/omls/invalid-header", context =>
                {
                    context.Response.Headers.Set("X-Test", "invalid\r\nX-Injected: yes");
                    return Task.CompletedTask;
                });
                services.AddHttpRoute("GET", "/omls/stream", async context =>
                {
                    await context.Response.Body.WriteAsync("ready"u8.ToArray(), context.RequestAborted);
                    try
                    {
                        await Task.Delay(Timeout.InfiniteTimeSpan, context.RequestAborted);
                    }
                    catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
                    {
                        cancelled.TrySetResult();
                    }
                });
            });
            IAppHost.Host = host;
            await host.StartAsync();
            var settings = host.Services.GetRequiredService<SettingsService>().Settings;
            var server = host.Services.GetRequiredService<LocalHttpServer>();
            Check(!settings.EnableMcpServer && controller.OpenCalls == 0, "Queue opened before desktop activation.");
            server.NotifyDesktopActivated();
            await server.WaitForPendingWorkAsync();
            var lease = controller.LastLease;
            Check(server.State == LocalHttpServerState.Running && lease?.UrlPrefix == $"http://localhost:{port}/omls/",
                $"Plugin-only server failed to start: {server.LastError}");
            using var client = new HttpClient(new SocketsHttpHandler { UseProxy = false })
            {
                BaseAddress = new Uri(server.BaseUrl),
                Timeout = TimeSpan.FromSeconds(10)
            };
            using var root = await client.GetAsync("/omls/");
            Check(root.IsSuccessStatusCode, "A plugin replaced the root page.");
            using var blocked = new HttpRequestMessage(HttpMethod.Get, "/omls/example");
            blocked.Headers.Add("Origin", "https://example.org");
            using var rejected = await client.SendAsync(blocked);
            Check(rejected.StatusCode == HttpStatusCode.Forbidden && calls == 0, "Guard did not precede dispatch.");
            using var first = new HttpRequestMessage(HttpMethod.Get, "/omls/EXAMPLE/?q=1");
            first.Headers.Add("X-Input", "ok");
            using var response = await client.SendAsync(first);
            using var second = await client.GetAsync($"http://127.0.0.1:{port}/omls/example");
            Check(await response.Content.ReadAsStringAsync() == "?q=1ok" && calls == 2 &&
                  response.Headers.GetValues("X-Scope").Single() != second.Headers.GetValues("X-Scope").Single(),
                "Route normalization, query, headers, first registration or request scope failed.");
            using var wrongMethod = await client.DeleteAsync("/omls/example");
            Check(wrongMethod.StatusCode == HttpStatusCode.MethodNotAllowed &&
                  wrongMethod.Content.Headers.Allow.Order().SequenceEqual(["GET", "POST"]), "Wrong Allow header.");
            using var missing = await client.GetAsync("/omls/example/child");
            using var disabled = await client.GetAsync("/omls/mcp");
            Check(missing.StatusCode == HttpStatusCode.NotFound && disabled.StatusCode == HttpStatusCode.NotFound,
                "Unknown path or disabled built-in path was exposed.");
            using var failure = await client.GetAsync("/omls/error");
            Check(failure.StatusCode == HttpStatusCode.InternalServerError && await failure.Content.ReadAsStringAsync() == "",
                "Handler failure leaked details.");
            using var invalid = await client.GetAsync("/omls/invalid-header");
            Check(invalid.StatusCode == HttpStatusCode.InternalServerError && !invalid.Headers.Contains("X-Injected"),
                "Invalid plugin headers reached HTTP.sys.");

            var post = client.PostAsync("/omls/example", new StringContent("in flight"));
            await pending.Task.WaitAsync(client.Timeout);
            settings.EnableMcpServer = true;
            await server.WaitForPendingWorkAsync();
            var list = await PostMcpAsync(client, $"http://127.0.0.1:{port}/omls/mcp", """{"jsonrpc":"2.0","id":1,"method":"tools/list","params":{}}""");
            Check(list.StatusCode == HttpStatusCode.OK && list.Body.Contains("get_app_version"), "MCP did not join plugin routes.");
            var call = PostMcpAsync(client, "/omls/mcp",
                """{"jsonrpc":"2.0","id":2,"method":"tools/call","params":{"name":"wait_for_disable","arguments":{}}}""");
            await tool.Started.Task.WaitAsync(client.Timeout);
            settings.EnableMcpServer = false;
            await server.WaitForPendingWorkAsync();
            await tool.Cancelled.Task.WaitAsync(client.Timeout);
            try
            {
                await call.WaitAsync(client.Timeout);
            }
            catch (HttpRequestException)
            {
                // 关闭路由时，HTTP.sys 可能在发送响应头之前就断开连接。
            }

            using var off = await client.PostAsync("/omls/mcp/", null);
            Check(off.StatusCode == HttpStatusCode.NotFound && controller.OpenCalls == 1 && !lease!.Disposed,
                "MCP remained enabled or disrupted the shared queue.");
            release.TrySetResult();
            using var echoed = await post;
            Check(await echoed.Content.ReadAsStringAsync() == "in flight", "Plugin request was interrupted.");
            using var stream = await client.GetStreamAsync("/omls/stream");
            await stream.ReadExactlyAsync(new byte[5]);
            server.NotifyDesktopDeactivated();
            await cancelled.Task.WaitAsync(client.Timeout);
            await server.WaitForPendingWorkAsync().WaitAsync(client.Timeout);
            Check(lease!.Disposed && server.State == LocalHttpServerState.Stopped, "Desktop close leaked the queue.");
            server.NotifyDesktopActivated();
            await server.WaitForPendingWorkAsync();
            using var resumed = await client.GetAsync("/omls/example");
            Check(resumed.IsSuccessStatusCode && controller.OpenCalls == 2, "Plugin routes did not resume.");
            await host.StopAsync();
        });

        await runAsync("Real HTTP.sys Split-Queue hosts MCP Streamable HTTP and serves get_app_version", async () =>
        {
            using var queueController = new RealHttpSysTestQueueController();
            var port = await queueController.ReserveFreePortAsync();
            var endpointOptions = new LocalHttpOptions { Port = port };

            using var host = new HostBuilder()
                .ConfigureServices(services =>
                {
                    services.AddSingleton<IHostLifetime, UwpHostLifetime>();
                    services.AddSingleton(provider => new SettingsService(
                        provider.GetRequiredService<ILogger<SettingsService>>(),
                        SettingsPath));
                    services.AddSingleton(endpointOptions);
                    services.AddSingleton<IHttpQueueController>(queueController);
                    services.AddLocalHttpServer().AddMcpServerFoundation().AddMcpTools<AppInfoMcpTools>();
                })
                .Build();

            IAppHost.Host = host;
            var settingsService = host.Services.GetRequiredService<SettingsService>();
            await settingsService.LoadSettingsAsync();
            await host.StartAsync();

            var httpServer = host.Services.GetRequiredService<LocalHttpServer>();
            settingsService.Settings.EnableMcpServer = true;
            httpServer.NotifyDesktopActivated();
            await httpServer.WaitForPendingWorkAsync();

            Check(httpServer.State == LocalHttpServerState.Running, $"Expected Running state, got {httpServer.State}: {httpServer.LastError}");
            var endpointUrl = httpServer.BaseUrl + McpServiceCollectionExtensions.McpPath;
            Check(endpointUrl == $"http://localhost:{port}/omls/mcp", "Unexpected endpoint URL.");

            using var handler = new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false };
            using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(10) };

            var initResponse = await PostMcpAsync(
                client,
                endpointUrl,
                """{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-11-25","capabilities":{},"clientInfo":{"name":"test-client","version":"1.0.0"}}}""");
            Check(initResponse.StatusCode == HttpStatusCode.OK, $"Initialize failed with {(int)initResponse.StatusCode}: {initResponse.Body}");
            var initJson = ParseMcpJsonPayload(initResponse.Body);
            Check(initJson["result"]?["serverInfo"]?["name"]?.GetValue<string>() == "OhMyLockScreen", "Unexpected serverInfo.name.");
            Check(initJson["result"]?["serverInfo"]?["version"]?.GetValue<string>() == IAppHost.AppVersion, "Unexpected serverInfo.version.");

            var listResponse = await PostMcpAsync(
                client,
                endpointUrl + "/",
                """{"jsonrpc":"2.0","id":2,"method":"tools/list","params":{}}""");
            Check(listResponse.StatusCode == HttpStatusCode.OK, $"tools/list failed with {(int)listResponse.StatusCode}: {listResponse.Body}");
            var listJson = ParseMcpJsonPayload(listResponse.Body);
            var tools = listJson["result"]?["tools"]?.AsArray();
            var versionTool = tools?.FirstOrDefault(node => node?["name"]?.GetValue<string>() == "get_app_version");
            Check(versionTool is not null, "get_app_version tool was not advertised.");
            Check(versionTool!["annotations"]?["readOnlyHint"]?.GetValue<bool>() == true, "get_app_version must be marked readOnly.");
            Check(versionTool["annotations"]?["idempotentHint"]?.GetValue<bool>() == true, "get_app_version must be marked idempotent.");
            Check(versionTool["annotations"]?["openWorldHint"]?.GetValue<bool>() == false, "get_app_version must be marked non-openWorld.");

            var callResponse = await PostMcpAsync(
                client,
                endpointUrl,
                """{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"get_app_version","arguments":{}}}""");
            Check(callResponse.StatusCode == HttpStatusCode.OK, $"tools/call failed with {(int)callResponse.StatusCode}: {callResponse.Body}");
            var callJson = ParseMcpJsonPayload(callResponse.Body);
            var isError = callJson["result"]?["isError"]?.GetValue<bool>() ?? false;
            Check(!isError, $"tools/call returned error: {callResponse.Body}");

            var toolText = callJson["result"]?["content"]?[0]?["text"]?.GetValue<string>();
            Check(!string.IsNullOrWhiteSpace(toolText), "get_app_version returned empty text content.");
            var payload = JsonNode.Parse(toolText!)!;
            Check(payload["version"]?.GetValue<string>() == IAppHost.AppVersion, "Tool version mismatch.");
            Check(payload["longVersion"]?.GetValue<string>() == IAppHost.AppVersionLong, "Tool longVersion mismatch.");
            Check(payload["codeName"]?.GetValue<string>() == IAppHost.AppCodeName, "Tool codeName mismatch.");
            Check(payload["gitHash"]?.GetValue<string>() == IAppHost.AppGitHash, "Tool gitHash mismatch.");
            Check(payload["gitBranch"]?.GetValue<string>() == IAppHost.AppGitBranch, "Tool gitBranch mismatch.");

            var blockedOriginResponse = await PostMcpAsync(
                client,
                endpointUrl,
                """{"jsonrpc":"2.0","id":4,"method":"tools/list","params":{}}""",
                origin: "https://evil.example");
            Check(blockedOriginResponse.StatusCode == HttpStatusCode.Forbidden, $"Evil origin expected 403, got {(int)blockedOriginResponse.StatusCode}.");

            var wrongPathResponse = await PostMcpAsync(
                client,
                endpointUrl + "/unknown",
                """{"jsonrpc":"2.0","id":5,"method":"tools/list","params":{}}""");
            Check(wrongPathResponse.StatusCode == HttpStatusCode.NotFound, $"Subpath expected 404, got {(int)wrongPathResponse.StatusCode}.");

            var notificationResponse = await PostMcpAsync(
                client,
                endpointUrl,
                """{"jsonrpc":"2.0","method":"notifications/initialized","params":{}}""");
            Check(notificationResponse.StatusCode == HttpStatusCode.Accepted, $"Notification expected 202, got {(int)notificationResponse.StatusCode}: {notificationResponse.Body}");
            Check(string.IsNullOrEmpty(notificationResponse.Body), $"Notification 202 expected empty body, got: {notificationResponse.Body}");

            using (var getResponse = await client.GetAsync(endpointUrl))
            {
                Check(getResponse.StatusCode == HttpStatusCode.MethodNotAllowed, $"GET expected 405, got {(int)getResponse.StatusCode}.");
                Check(getResponse.Content.Headers.Allow.Contains("POST"), "GET 405 response must advertise Allow: POST.");
            }

            using (var deleteResponse = await client.DeleteAsync(endpointUrl))
            {
                Check(deleteResponse.StatusCode == HttpStatusCode.MethodNotAllowed, $"DELETE expected 405, got {(int)deleteResponse.StatusCode}.");
                Check(deleteResponse.Content.Headers.Allow.Contains("POST"), "DELETE 405 response must advertise Allow: POST.");
            }

            using (var legacySseResponse = await client.GetAsync(endpointUrl + "/sse"))
            {
                Check(legacySseResponse.StatusCode == HttpStatusCode.NotFound, $"Legacy /sse expected 404, got {(int)legacySseResponse.StatusCode}.");
            }

            using (var badAcceptRequest = new HttpRequestMessage(HttpMethod.Post, endpointUrl))
            {
                badAcceptRequest.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
                badAcceptRequest.Content = new StringContent("""{"jsonrpc":"2.0","id":7,"method":"tools/list","params":{}}""", Encoding.UTF8, "application/json");
                using var badAcceptResponse = await client.SendAsync(badAcceptRequest);
                Check(badAcceptResponse.StatusCode == HttpStatusCode.NotAcceptable, $"Missing text/event-stream Accept expected 406, got {(int)badAcceptResponse.StatusCode}.");
            }

            using (var badContentTypeRequest = new HttpRequestMessage(HttpMethod.Post, endpointUrl))
            {
                badContentTypeRequest.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
                badContentTypeRequest.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
                badContentTypeRequest.Content = new StringContent("{}", Encoding.UTF8, "text/plain");
                using var badContentTypeResponse = await client.SendAsync(badContentTypeRequest);
                Check(badContentTypeResponse.StatusCode == HttpStatusCode.UnsupportedMediaType, $"text/plain Content-Type expected 415, got {(int)badContentTypeResponse.StatusCode}.");
            }

            using (var badVersionRequest = new HttpRequestMessage(HttpMethod.Post, endpointUrl))
            {
                badVersionRequest.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
                badVersionRequest.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
                badVersionRequest.Headers.TryAddWithoutValidation("MCP-Protocol-Version", "1999-01-01");
                badVersionRequest.Content = new StringContent("""{"jsonrpc":"2.0","id":8,"method":"tools/list","params":{}}""", Encoding.UTF8, "application/json");
                using var badVersionResponse = await client.SendAsync(badVersionRequest);
                var badVersionBody = await badVersionResponse.Content.ReadAsStringAsync();
                Check(badVersionResponse.StatusCode == HttpStatusCode.BadRequest, $"Unsupported protocol version expected 400, got {(int)badVersionResponse.StatusCode}: {badVersionBody}");
                var badVersionJson = JsonNode.Parse(badVersionBody)!;
                Check(badVersionJson["error"]?["code"]?.GetValue<int>() == -32022, $"Expected -32022 error code, got: {badVersionBody}");
            }

            var malformedJsonResponse = await PostMcpAsync(client, endpointUrl, "{");
            Check(malformedJsonResponse.StatusCode == HttpStatusCode.BadRequest, $"Malformed JSON expected 400, got {(int)malformedJsonResponse.StatusCode}: {malformedJsonResponse.Body}");
            var malformedJsonNode = JsonNode.Parse(malformedJsonResponse.Body)!;
            Check(malformedJsonNode["error"]?["code"]?.GetValue<int>() == -32700, $"Expected -32700 parse error code, got: {malformedJsonResponse.Body}");

            foreach (var transportMode in new[] { HttpTransportMode.StreamableHttp, HttpTransportMode.AutoDetect })
            {
                var clientTransport = new HttpClientTransport(
                    new HttpClientTransportOptions
                    {
                        Endpoint = new Uri(endpointUrl),
                        TransportMode = transportMode
                    },
                    client,
                    ownsHttpClient: false);
                await using var sdkClient = await McpClient.CreateAsync(clientTransport);
                var sdkTools = await sdkClient.ListToolsAsync();
                Check(sdkTools.Any(tool => tool.Name == "get_app_version"), $"SDK client ({transportMode}) did not list get_app_version.");
                var sdkResult = await sdkClient.CallToolAsync("get_app_version");
                Check(sdkResult.IsError != true, $"SDK client ({transportMode}) returned tool error.");
                var sdkText = sdkResult.Content.OfType<TextContentBlock>().FirstOrDefault()?.Text;
                Check(!string.IsNullOrWhiteSpace(sdkText), $"SDK client ({transportMode}) returned empty tool output.");
                var sdkPayload = JsonNode.Parse(sdkText!)!;
                Check(sdkPayload["version"]?.GetValue<string>() == IAppHost.AppVersion, $"SDK client ({transportMode}) version mismatch.");
            }

            settingsService.Settings.EnableMcpServer = false;
            await httpServer.WaitForPendingWorkAsync();
            Check(httpServer.State == LocalHttpServerState.Running && queueController.LastLease?.Disposed == false,
                "Disabling MCP stopped the root route.");
            using var disabled = await client.PostAsync(endpointUrl, null);
            Check(disabled.StatusCode == HttpStatusCode.NotFound, "Disabled MCP endpoint remained available.");
            using var root = await client.GetAsync($"http://127.0.0.1:{port}/omls/");
            Check(root.IsSuccessStatusCode, "Root page stopped responding after disabling MCP.");
            httpServer.NotifyDesktopDeactivated();
            await httpServer.WaitForPendingWorkAsync();
            Check(queueController.LastLease?.Disposed == true, "HTTP.sys controller lease was not disposed on desktop close.");
        });

        await runAsync("Lock-screen activation never starts MCP even when EnableMcpServer is true", async () =>
        {
            var queueController = new FakeHttpQueueController();
            var app = new App(() => BuildMcpTestHost(queueController, new LocalHttpOptions { Port = 48123 }, true,
                services => services.AddHttpRoute("GET", "/omls/plugin", _ => Task.CompletedTask)));
            LockScreenHosting.IsHosted = () => true;
            app.Launch(new LaunchActivatedEventArgs());
            app.Activate(new ActivatedEventArgs(ActivationKind.LockScreen));

            var httpServer = IAppHost.GetRequiredService<LocalHttpServer>();
            await httpServer.WaitForPendingWorkAsync();
            Check(queueController.OpenCalls == 0, "Lock-screen activation must not open HTTP.sys queue.");
            Check(httpServer.State == LocalHttpServerState.Stopped, "MCP service must remain Stopped on lock screen.");
            await app.ExitAsync();
        });

        await runAsync("MCP disposes a lost queue and reopens only while a desktop still needs it", async () =>
        {
            using var controller = new RealHttpSysTestQueueController();
            var port = await controller.ReserveFreePortAsync();
            var app = new App(() => BuildMcpTestHost(controller, new LocalHttpOptions { Port = port }, enableByDefault: true));
            LockScreenHosting.IsHosted = () => false;
            app.Launch(new LaunchActivatedEventArgs());
            var service = IAppHost.GetRequiredService<LocalHttpServer>();
            await service.WaitForPendingWorkAsync();
            Check(service.State == LocalHttpServerState.Running, $"Initial server startup failed: {service.LastError}");
            var previous = controller.LastLease;
            controller.Disconnect();
            await service.WaitForPendingWorkAsync();
            Check(previous?.Disposed == true && service.State == LocalHttpServerState.Stopped && controller.OpenCalls == 1,
                "Disconnect left an obsolete worker running or opened a new queue before reconnect.");
            controller.Reconnect();
            controller.Reconnect();
            await service.WaitForPendingWorkAsync();
            Check(service.State == LocalHttpServerState.Running && controller.OpenCalls == 2,
                $"The worker did not resume exactly once: {service.LastError}");
            controller.Disconnect();
            service.NotifyDesktopDeactivated();
            controller.Reconnect();
            await service.WaitForPendingWorkAsync();
            Check(service.State == LocalHttpServerState.Stopped && controller.OpenCalls == 2,
                "Reconnect opened a queue after the last desktop closed.");
            await app.ExitAsync();
        });

        await runAsync("Desktop activation honors EnableMcpServer toggle, degrades on Win32 error 32, and updates GeneralSettingsPage", async () =>
        {
            using var queueController = new RealHttpSysTestQueueController();
            var port = await queueController.ReserveFreePortAsync();
            var app = new App(() => BuildMcpTestHost(queueController, new LocalHttpOptions { Port = port }, enableByDefault: false));
            LockScreenHosting.IsHosted = () => false;

            var editorWindow = Window.Current;
            queueController.NextError = new HttpQueueException("sharing violation", win32Error: 32);
            app.Launch(new LaunchActivatedEventArgs());

            var httpServer = IAppHost.GetRequiredService<LocalHttpServer>();
            var settings = IAppHost.GetRequiredService<SettingsService>().Settings;
            await httpServer.WaitForPendingWorkAsync();
            Window.Current = editorWindow;
            Check(httpServer.State == LocalHttpServerState.Failed && queueController.OpenCalls == 1,
                "Expected a root route startup failure.");

            var settingsPage = new GeneralSettingsPage();
            settingsPage.Load();
            Check(!settingsPage.HasMcpError, "Initial settings page should have no MCP error.");

            settings.EnableMcpServer = true;
            await httpServer.WaitForPendingWorkAsync();
            Window.Current = editorWindow;
            editorWindow.Dispatcher.Drain();

            Check(httpServer.State == LocalHttpServerState.Failed, "Expected Failed state on Win32 32 error.");
            Check(
                httpServer.LastError is not null &&
                httpServer.LastError.Contains(port.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal) &&
                httpServer.LastError.Contains("32", StringComparison.Ordinal),
                $"Unexpected failure message: {httpServer.LastError}");
            Check(settingsPage.HasMcpError && settingsPage.McpErrorMessage == httpServer.LastError, "GeneralSettingsPage did not surface MCP startup error.");
            Check(queueController.OpenCalls == 2, "Expected one failed restart.");

            // Subsequent desktop activations must not repeatedly respawn a failing queue while enabled.
            httpServer.NotifyDesktopActivated();
            await httpServer.WaitForPendingWorkAsync();
            Check(queueController.OpenCalls == 2, "Failed startup should not retry without toggling setting.");

            queueController.NextError = null;
            settings.EnableMcpServer = false;
            await httpServer.WaitForPendingWorkAsync();
            Window.Current = editorWindow;
            editorWindow.Dispatcher.Drain();
            Check(httpServer.State == LocalHttpServerState.Running, "The root route should recover independently of MCP.");
            Check(!settingsPage.HasMcpError, "Disabling setting should clear UI error banner.");

            settings.EnableMcpServer = true;
            await httpServer.WaitForPendingWorkAsync();
            Check(httpServer.State == LocalHttpServerState.Running && queueController.OpenCalls == 3, $"Re-enabling should start MCP cleanly, got {httpServer.State}: {httpServer.LastError}");
            var activeLease = queueController.LastLease!;
            Check(!activeLease.Disposed, "Active lease should remain open while Running.");

            settingsPage.Unload();
            await app.ExitAsync();
            Check(httpServer.State == LocalHttpServerState.Stopped, "App exit must stop MCP service.");
            Check(activeLease.Disposed, "App exit must dispose active MCP queue lease.");
        });

        await runAsync("GeneralSettingsPage requires warning confirmation to enable MCP and copies endpoint URL", async () =>
        {
            var editorWindow = Window.Current;
            using var queueController = new RealHttpSysTestQueueController();
            var port = await queueController.ReserveFreePortAsync();
            Window.Current = editorWindow;
            var expectedUrl = $"http://localhost:{port}/omls/mcp";
            var app = new App(() => BuildMcpTestHost(queueController, new LocalHttpOptions { Port = port }, enableByDefault: false));
            LockScreenHosting.IsHosted = () => false;

            app.Launch(new LaunchActivatedEventArgs());

            var httpServer = IAppHost.GetRequiredService<LocalHttpServer>();
            var settings = IAppHost.GetRequiredService<SettingsService>().Settings;
            await httpServer.WaitForPendingWorkAsync();
            Window.Current = editorWindow;

            var toastHost = new WindowToastHost(editorWindow, new Frame());
            editorWindow.Content = toastHost;
            var xamlRoot = new XamlRoot { Content = toastHost };

            var settingsPage = new GeneralSettingsPage
            {
                VisualParent = toastHost.Frame,
                XamlRoot = xamlRoot
            };
            settingsPage.PageRoot.XamlRoot = xamlRoot;
            settingsPage.Load();

            Check(settingsPage.McpEndpointUrl == expectedUrl, $"Unexpected McpEndpointUrl: {settingsPage.McpEndpointUrl}");
            Check(settingsPage.McpEndpointDisplayText == "未启用 MCP",
                $"Expected disabled endpoint text '未启用 MCP', got '{settingsPage.McpEndpointDisplayText}'.");
            Check(!settingsPage.McpServiceDescription.Contains(expectedUrl, StringComparison.Ordinal),
                "McpServiceDescription should not duplicate the endpoint URL.");
            Check(!settingsPage.McpEnableToggleSwitch.IsOn, "Toggle should start off.");

            settingsPage.ClickCopyMcpEndpoint();
            Check(Clipboard.LastText is null && Clipboard.FlushCalls == 0 && toastHost.Toasts.Messages.Count == 0,
                "Copying while MCP is disabled must not write to clipboard or show a toast.");

            // Canceling the confirmation dialog must keep MCP disabled and revert the toggle.
            settingsPage.EnableMcpDialog.DeferShow = true;
            settingsPage.McpEnableToggleSwitch.IsOn = true;
            Check(settingsPage.EnableMcpDialog.ShowCalls == 1, "Expected confirmation dialog when enabling MCP.");
            Check(ReferenceEquals(settingsPage.EnableMcpDialog.XamlRoot, xamlRoot), "Expected dialog XamlRoot from PageRoot.");
            Check(!settings.EnableMcpServer && queueController.OpenCalls == 1,
                "EnableMcpServer must remain false while confirmation dialog is open.");
            Check(settingsPage.McpEndpointDisplayText == "未启用 MCP",
                $"Endpoint display must remain '未启用 MCP' while pending, got '{settingsPage.McpEndpointDisplayText}'.");

            settingsPage.EnableMcpDialog.Complete(ContentDialogResult.None);
            await httpServer.WaitForPendingWorkAsync();
            Window.Current = editorWindow;
            Check(!settings.EnableMcpServer && !settingsPage.McpEnableToggleSwitch.IsOn && queueController.OpenCalls == 1,
                "Canceling dialog must revert toggle and keep MCP disabled.");
            Check(settingsPage.McpEndpointDisplayText == "未启用 MCP",
                $"Expected '未启用 MCP' after canceling dialog, got '{settingsPage.McpEndpointDisplayText}'.");

            // Confirming the dialog enables MCP on the existing queue.
            settingsPage.McpEnableToggleSwitch.IsOn = true;
            Check(settingsPage.EnableMcpDialog.ShowCalls == 2, "Expected confirmation dialog on second enable attempt.");
            settingsPage.EnableMcpDialog.Complete(ContentDialogResult.Primary);
            await httpServer.WaitForPendingWorkAsync();
            Window.Current = editorWindow;
            editorWindow.Dispatcher.Drain();
            Check(settings.EnableMcpServer && settingsPage.McpEnableToggleSwitch.IsOn,
                "Confirming dialog must enable MCP and keep toggle on.");
            Check(settingsPage.McpEndpointDisplayText == expectedUrl,
                $"Expected endpoint URL '{expectedUrl}' after confirmation, got '{settingsPage.McpEndpointDisplayText}'.");
            Check(httpServer.State == LocalHttpServerState.Running && queueController.OpenCalls == 1,
                $"Expected MCP Running after confirmation, got {httpServer.State}.");

            // Disabling must not open the confirmation dialog.
            settingsPage.McpEnableToggleSwitch.IsOn = false;
            await httpServer.WaitForPendingWorkAsync();
            Window.Current = editorWindow;
            editorWindow.Dispatcher.Drain();
            Check(settingsPage.EnableMcpDialog.ShowCalls == 2, "Disabling MCP must not show warning dialog.");
            Check(!settings.EnableMcpServer && httpServer.State == LocalHttpServerState.Running,
                "Disabling MCP must leave the root route running.");
            Check(settingsPage.McpEndpointDisplayText == "未启用 MCP",
                $"Expected '未启用 MCP' after disabling, got '{settingsPage.McpEndpointDisplayText}'.");

            // Unloading while the confirmation dialog is open must hide the dialog and leave MCP disabled.
            settingsPage.McpEnableToggleSwitch.IsOn = true;
            Check(settingsPage.EnableMcpDialog.ShowCalls == 3, "Expected confirmation dialog before unload.");
            settingsPage.Unload();
            await httpServer.WaitForPendingWorkAsync();
            Window.Current = editorWindow;
            Check(settingsPage.EnableMcpDialog.HideCalls == 1, "Unloading page while confirming must hide the dialog.");
            Check(!settings.EnableMcpServer && !settingsPage.McpEnableToggleSwitch.IsOn && queueController.OpenCalls == 1,
                "Unloading while confirming must keep MCP disabled and revert toggle.");

            // Loading a fresh page when already enabled must not show the confirmation dialog.
            settings.EnableMcpServer = true;
            await httpServer.WaitForPendingWorkAsync();
            Window.Current = editorWindow;
            var enabledPage = new GeneralSettingsPage
            {
                VisualParent = toastHost.Frame,
                XamlRoot = xamlRoot
            };
            enabledPage.PageRoot.XamlRoot = xamlRoot;
            enabledPage.Load();
            Check(enabledPage.McpEnableToggleSwitch.IsOn && enabledPage.EnableMcpDialog.ShowCalls == 0,
                "Initializing an already-enabled page must not open the confirmation dialog.");
            Check(enabledPage.McpEndpointDisplayText == expectedUrl,
                $"Expected enabled page endpoint display '{expectedUrl}', got '{enabledPage.McpEndpointDisplayText}'.");

            // Copying the MCP endpoint sets clipboard content, flushes it, and shows a success toast.
            enabledPage.ClickCopyMcpEndpoint();
            Check(Clipboard.LastText == expectedUrl && Clipboard.FlushCalls == 1,
                $"Expected clipboard text '{expectedUrl}' and Flush(), got '{Clipboard.LastText}' ({Clipboard.FlushCalls}).");
            Check(toastHost.Toasts.Messages.Count == 1 && toastHost.Toasts.Messages[0].Severity == InfoBarSeverity.Success,
                "Expected success toast after copying MCP endpoint.");

            Clipboard.NextError = new InvalidOperationException("clipboard unavailable");
            enabledPage.ClickCopyMcpEndpoint();
            Check(toastHost.Toasts.Messages.Count == 2 && toastHost.Toasts.Messages[0].Severity == InfoBarSeverity.Error,
                "Expected error toast when clipboard copy fails.");
            Clipboard.NextError = null;

            enabledPage.Unload();
            toastHost.Clear();
            await app.ExitAsync();
        });

        await runAsync("MCP tools/call emits Sentry metrics, mcp.server transactions, and breadcrumbs without leaking arguments or secrets", async () =>
        {
            var previousDsnOverride = App.SentryDsnOverride;
            var transport = new RecordingSentryTransport();
            using var queueController = new RealHttpSysTestQueueController();
            var port = await queueController.ReserveFreePortAsync();
            var endpointOptions = new LocalHttpOptions { Port = port };

            IHost? host = null;
            try
            {
                App.SentryDsnOverride = "https://public@example.ingest.sentry.io/1";
                host = new HostBuilder()
                    .ConfigureServices(services =>
                    {
                        services.AddSingleton<IHostLifetime, UwpHostLifetime>();
                        services.AddSingleton(provider => new SettingsService(
                            provider.GetRequiredService<ILogger<SettingsService>>(),
                            SettingsPath));
                        services.AddSingleton(endpointOptions);
                        services.AddSingleton<IHttpQueueController>(queueController);
                        services.AddLocalHttpServer().AddMcpServerFoundation()
                            .AddMcpTools<AppInfoMcpTools>()
                            .AddMcpTools<TelemetryTestMcpTools>();
                    })
                    .UseSentry(options =>
                    {
                        App.ConfigureSentry(options, "https://public@example.ingest.sentry.io/1");
                        options.Transport = transport;
                        options.CacheDirectoryPath = null;
                        options.TracesSampleRate = 1.0;
                    })
                    .Build();

                IAppHost.Host = host;
                var settingsService = host.Services.GetRequiredService<SettingsService>();
                await settingsService.LoadSettingsAsync();
                await host.StartAsync();

                var httpServer = host.Services.GetRequiredService<LocalHttpServer>();
                settingsService.Settings.EnableMcpServer = true;
                httpServer.NotifyDesktopActivated();
                await httpServer.WaitForPendingWorkAsync();
                Check(httpServer.State == LocalHttpServerState.Running, $"Expected Running state, got {httpServer.State}: {httpServer.LastError}");

                using var handler = new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false };
                using var httpClient = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(10) };
                var clientTransport = new HttpClientTransport(
                    new HttpClientTransportOptions
                    {
                        Endpoint = new Uri(httpServer.BaseUrl + McpServiceCollectionExtensions.McpPath),
                        TransportMode = HttpTransportMode.StreamableHttp
                    },
                    httpClient,
                    ownsHttpClient: false);
                await using var sdkClient = await McpClient.CreateAsync(clientTransport);

                var okResult = await sdkClient.CallToolAsync("get_app_version");
                Check(okResult.IsError != true, "get_app_version should succeed.");

                var errorResult = await sdkClient.CallToolAsync("test_error_tool");
                Check(errorResult.IsError == true, "test_error_tool should return IsError=true.");

                var throwResult = await sdkClient.CallToolAsync("test_throwing_tool");
                Check(throwResult.IsError == true, "test_throwing_tool must return IsError=true to the MCP client.");

                var missing = await sdkClient.CallToolAsync("test_required");
                Check(missing.IsError == true, "The client must receive a tool error for missing arguments.");
                var invalid = await sdkClient.CallToolAsync("test_required", new Dictionary<string, object?>
                {
                    ["id"] = new { payload = "untrusted-binding-value" }
                });
                Check(invalid.IsError == true, "The client must receive a tool error for incompatible arguments.");

                var threwOnUnknownTool = false;
                try
                {
                    var unknownResult = await sdkClient.CallToolAsync("secret_unknown_tool_xyz");
                    Check(unknownResult.IsError == true, "Unknown tool must fail when not throwing.");
                }
                catch (McpException)
                {
                    threwOnUnknownTool = true;
                }

                Check(threwOnUnknownTool, "Calling an unknown tool should raise McpException.");

                await SentrySdk.FlushAsync(TimeSpan.FromSeconds(3));
                var items = ParseSentryEnvelopeItems(transport.Payloads);
                var metrics = ExtractSentryMetrics(items);

                bool HasMetric(string name, string toolName, string status, string? errorType = null) =>
                    metrics.Any(m =>
                        m.Name == name &&
                        m.ToolName == toolName &&
                        m.Status == status &&
                        m.ErrorType == errorType);

                Check(HasMetric("mcp.tool.calls", "get_app_version", "ok"),
                    $"Missing ok call counter for get_app_version. Metrics: {FormatMetricsSummary(metrics)}");
                Check(HasMetric("mcp.tool.duration", "get_app_version", "ok"),
                    "Missing ok duration metric for get_app_version.");

                Check(HasMetric("mcp.tool.calls", "test_error_tool", "error", "tool_error"),
                    $"Missing tool_error call counter for test_error_tool. Metrics: {FormatMetricsSummary(metrics)}");
                Check(HasMetric("mcp.tool.duration", "test_error_tool", "error", "tool_error"),
                    "Missing tool_error duration metric for test_error_tool.");

                Check(HasMetric("mcp.tool.calls", "test_throwing_tool", "error", "exception"),
                    $"Missing exception call counter for test_throwing_tool. Metrics: {FormatMetricsSummary(metrics)}");
                Check(HasMetric("mcp.tool.duration", "test_throwing_tool", "error", "exception"),
                    "Missing exception duration metric for test_throwing_tool.");

                Check(HasMetric("mcp.tool.calls", "unknown", "error", "unknown_tool"),
                    $"Missing unknown_tool call counter for unmatched tool. Metrics: {FormatMetricsSummary(metrics)}");
                Check(HasMetric("mcp.tool.duration", "unknown", "error", "unknown_tool"),
                    "Missing unknown_tool duration metric for unmatched tool.");

                var transactions = items
                    .Where(item => item.Type == "transaction")
                    .Select(item => item.Payload)
                    .ToList();
                Check(transactions.Any(tx =>
                        tx["transaction"]?.GetValue<string>() == "tools/call get_app_version" &&
                        tx["contexts"]?["trace"]?["op"]?.GetValue<string>() == "mcp.server" &&
                        tx["contexts"]?["trace"]?["data"]?["mcp.method.name"]?.GetValue<string>() == "tools/call" &&
                        tx["contexts"]?["trace"]?["data"]?["mcp.tool.name"]?.GetValue<string>() == "get_app_version" &&
                        tx["contexts"]?["trace"]?["data"]?["mcp.tool.result.is_error"]?.GetValue<bool>() == false),
                    "Missing mcp.server transaction metadata for get_app_version.");
                Check(transactions.Any(tx =>
                        tx["transaction"]?.GetValue<string>() == "tools/call test_error_tool" &&
                        tx["contexts"]?["trace"]?["op"]?.GetValue<string>() == "mcp.server" &&
                        tx["contexts"]?["trace"]?["data"]?["mcp.tool.result.is_error"]?.GetValue<bool>() == true &&
                        tx["tags"]?["mcp.tool.status"]?.GetValue<string>() == "error" &&
                        tx["tags"]?["mcp.tool.error_type"]?.GetValue<string>() == "tool_error"),
                    "Missing mcp.server transaction error tags/data for test_error_tool.");
                Check(transactions.Any(tx =>
                        tx["transaction"]?.GetValue<string>() == "tools/call test_throwing_tool" &&
                        tx["contexts"]?["trace"]?["op"]?.GetValue<string>() == "mcp.server" &&
                        tx["contexts"]?["trace"]?["data"]?["mcp.tool.result.is_error"]?.GetValue<bool>() == true &&
                        tx["tags"]?["mcp.tool.status"]?.GetValue<string>() == "error" &&
                        tx["tags"]?["mcp.tool.error_type"]?.GetValue<string>() == "exception"),
                    "Missing mcp.server transaction error tags/data for test_throwing_tool.");
                Check(transactions.Any(tx =>
                        tx["transaction"]?.GetValue<string>() == "tools/call unknown" &&
                        tx["tags"]?["mcp.tool.error_type"]?.GetValue<string>() == "unknown_tool"),
                    "Missing mcp.server transaction for unknown tool.");

                var allPayloads = string.Join('\n', transport.Payloads);
                Check(!allPayloads.Contains("sensitive-error-arg-42", StringComparison.Ordinal),
                    "Tool error message from CallToolResult(IsError=true) leaked into Sentry payloads.");

                string[] sensitiveTokens =
                [
                    "sensitive-error-arg-42", "sensitive-exception-99", "secret_unknown_tool_xyz",
                    "untrusted-binding-value", "The arguments dictionary is missing", "AIFunctionMcpServerTool.InvokeAsync"
                ];
                bool HasSensitiveToken(string? json) =>
                    json is not null && sensitiveTokens.Any(token => json.Contains(token, StringComparison.Ordinal));

                Check(!HasSensitiveToken(allPayloads),
                    "The MCP SDK exposed an exception or an unknown tool name outside the normalized telemetry.");

                foreach (var metricPayload in items.Where(i => i.Type == "trace_metric"))
                {
                    Check(!HasSensitiveToken(metricPayload.Payload.ToJsonString()),
                        "Sensitive token leaked into trace_metric payload.");
                }

                var mcpTransactions = transactions
                    .Where(tx => tx["contexts"]?["trace"]?["op"]?.GetValue<string>() == "mcp.server")
                    .ToList();
                Check(mcpTransactions.Count >= 4, $"Expected at least 4 mcp.server transactions, got {mcpTransactions.Count}.");
                foreach (var tx in mcpTransactions)
                {
                    Check(!HasSensitiveToken(tx["transaction"]?.ToJsonString()) &&
                          !HasSensitiveToken(tx["tags"]?.ToJsonString()) &&
                          !HasSensitiveToken(tx["contexts"]?["trace"]?["data"]?.ToJsonString()),
                        "Sensitive token leaked into mcp.server transaction metadata.");
                }

                var mcpBreadcrumbs = items
                    .Where(i => i.Type is "transaction" or "event")
                    .SelectMany(i => ExtractBreadcrumbs(i.Payload))
                    .Where(b => b["category"]?.GetValue<string>() == "mcp.tool")
                    .ToList();
                Check(mcpBreadcrumbs.Count > 0, "Expected mcp.tool breadcrumbs in captured Sentry payloads.");
                foreach (var breadcrumb in mcpBreadcrumbs)
                {
                    Check(!HasSensitiveToken(breadcrumb.ToJsonString()),
                        "Sensitive token leaked into mcp.tool breadcrumb.");
                }
            }
            finally
            {
                IAppHost.Host = null;
                if (host is not null)
                {
                    await host.StopAsync();
                    host.Dispose();
                }

                SentrySdk.Close();
                App.SentryDsnOverride = previousDsnOverride;
            }

            Check(!SentrySdk.IsEnabled, "SentrySdk must remain disabled after MCP telemetry test cleanup.");
        });

        await runAsync("McpToolSentryTelemetry handles cancellations, protocol errors, exceptions, and disabled Sentry", async () =>
        {
            var emptyServices = new ServiceCollection().BuildServiceProvider();
            var disabledTelemetry = new McpToolSentryTelemetry(emptyServices);

            await using var serverTransport = new StreamableHttpServerTransport();
            await using var server = McpServer.Create(serverTransport, new McpServerOptions());
            var matchedPrimitive = new StubMcpPrimitive("unit_matched_tool");

            var passthroughContext = CreateToolCallContext(server, matchedPrimitive, "unit_matched_tool", 1);
            var passthroughResult = await disabledTelemetry.InvokeAsync(
                passthroughContext,
                (_, _) => ValueTask.FromResult(McpToolResultHelper.JsonResult(new { ok = true })),
                CancellationToken.None);
            Check(passthroughResult.IsError != true, "Disabled Sentry should pass through tool call result cleanly.");

            var transport = new RecordingSentryTransport();
            var sentryOptions = new SentryGenericHostOptions();
            App.ConfigureSentry(sentryOptions, "https://public@example.ingest.sentry.io/1");
            sentryOptions.Transport = transport;
            sentryOptions.CacheDirectoryPath = null;
            sentryOptions.TracesSampleRate = 1.0;
            using (SentrySdk.Init(sentryOptions))
            {
                var telemetry = new McpToolSentryTelemetry(emptyServices);

                // 1. Cancelled call
                using var cts = new CancellationTokenSource();
                cts.Cancel();
                var cancelContext = CreateToolCallContext(server, matchedPrimitive, "unit_matched_tool", 2);
                var cancelledThrew = false;
                try
                {
                    _ = await telemetry.InvokeAsync(
                        cancelContext,
                        (_, token) => ValueTask.FromCanceled<CallToolResult>(token),
                        cts.Token);
                }
                catch (OperationCanceledException)
                {
                    cancelledThrew = true;
                }

                Check(cancelledThrew, "OperationCanceledException should be rethrown.");

                // 2. Protocol error on matched primitive
                var protocolContext = CreateToolCallContext(server, matchedPrimitive, "unit_matched_tool", 3);
                var protocolThrew = false;
                try
                {
                    _ = await telemetry.InvokeAsync(
                        protocolContext,
                        (_, _) => throw new McpProtocolException("secret-invalid-params", McpErrorCode.InvalidParams),
                        CancellationToken.None);
                }
                catch (McpProtocolException)
                {
                    protocolThrew = true;
                }

                Check(protocolThrew, "McpProtocolException should be rethrown.");

                // 3. Unhandled exception escaping next
                var exceptionContext = CreateToolCallContext(server, matchedPrimitive, "unit_matched_tool", 4);
                var exceptionThrew = false;
                try
                {
                    _ = await telemetry.InvokeAsync(
                        exceptionContext,
                        (_, _) => throw new InvalidOperationException("secret-direct-exception"),
                        CancellationToken.None);
                }
                catch (InvalidOperationException)
                {
                    exceptionThrew = true;
                }

                Check(exceptionThrew, "Unhandled exception should be rethrown.");

                await SentrySdk.FlushAsync(TimeSpan.FromSeconds(3));
            }

            SentrySdk.Close();
            Check(!SentrySdk.IsEnabled, "SentrySdk must close cleanly after unit test.");

            var items = ParseSentryEnvelopeItems(transport.Payloads);
            var metrics = ExtractSentryMetrics(items);
            var transactions = items
                .Where(item => item.Type == "transaction")
                .Select(item => item.Payload)
                .ToList();

            Check(metrics.Any(m => m.Name == "mcp.tool.calls" && m.ToolName == "unit_matched_tool" && m.Status == "error" && m.ErrorType == "cancelled"),
                $"Missing cancelled metric. Metrics: {FormatMetricsSummary(metrics)}");
            Check(metrics.Any(m => m.Name == "mcp.tool.calls" && m.ToolName == "unit_matched_tool" && m.Status == "error" && m.ErrorType == "protocol_error"),
                $"Missing protocol_error metric. Metrics: {FormatMetricsSummary(metrics)}");
            Check(metrics.Any(m => m.Name == "mcp.tool.calls" && m.ToolName == "unit_matched_tool" && m.Status == "error" && m.ErrorType == "exception"),
                $"Missing exception metric. Metrics: {FormatMetricsSummary(metrics)}");

            Check(transactions.Any(tx =>
                    tx["tags"]?["mcp.tool.error_type"]?.GetValue<string>() == "cancelled" &&
                    tx["contexts"]?["trace"]?["status"]?.GetValue<string>() == "cancelled"),
                "Missing cancelled transaction status.");
            Check(transactions.Any(tx =>
                    tx["tags"]?["mcp.tool.error_type"]?.GetValue<string>() == "protocol_error" &&
                    tx["contexts"]?["trace"]?["status"]?.GetValue<string>() == "invalid_argument"),
                "Missing invalid_argument transaction status for InvalidParams protocol error.");
            Check(transactions.Any(tx =>
                    tx["tags"]?["mcp.tool.error_type"]?.GetValue<string>() == "exception" &&
                    tx["contexts"]?["trace"]?["status"]?.GetValue<string>() == "internal_error"),
                "Missing internal_error transaction status for unhandled exception.");

            var allPayloads = string.Join('\n', transport.Payloads);
            Check(!allPayloads.Contains("secret-invalid-params", StringComparison.Ordinal) &&
                !allPayloads.Contains("secret-direct-exception", StringComparison.Ordinal),
                "Exception messages must never appear in Sentry payloads.");
        });

        await runAsync("Desktop close lifecycle stops MCP on last desktop window close and restarts on reactivation", async () =>
        {
            using var queueController = new RealHttpSysTestQueueController();
            var port = await queueController.ReserveFreePortAsync();
            var endpointOptions = new LocalHttpOptions { Port = port };
            var app = new App(() => BuildMcpTestHost(queueController, endpointOptions, enableByDefault: true));
            LockScreenHosting.IsHosted = () => false;

            var firstWindow = Window.Current;
            app.Launch(new LaunchActivatedEventArgs());
            var httpServer = IAppHost.GetRequiredService<LocalHttpServer>();
            await WaitUntilAsync(() => httpServer.State == LocalHttpServerState.Running);
            var firstLease = queueController.LastLease;
            Check(firstLease is not null && !firstLease.Disposed, "Expected active MCP lease after desktop activation.");

            var secondWindow = new Window();
            OnWindow(secondWindow, () => app.Launch(new LaunchActivatedEventArgs()));
            await WaitUntilAsync(() => secondWindow.Content is not null);
            await httpServer.WaitForPendingWorkAsync();
            Check(httpServer.State == LocalHttpServerState.Running, "MCP should stay running when second desktop window opens.");

            var firstCloseArgs = OnWindow(firstWindow, () => SystemNavigationManagerPreview.GetForCurrentView().RaiseCloseRequested());
            Check(firstCloseArgs.Deferral is null, "Closing a non-last desktop window should not stop MCP or take a deferral.");
            OnWindow(firstWindow, firstWindow.Close);
            await httpServer.WaitForPendingWorkAsync();
            Check(httpServer.State == LocalHttpServerState.Running && !firstLease!.Disposed,
                "MCP must keep running while another desktop window remains open.");

            var lastCloseArgs = OnWindow(secondWindow, () => SystemNavigationManagerPreview.GetForCurrentView().RaiseCloseRequested());
            if (lastCloseArgs.Deferral is not null)
            {
                await WaitUntilAsync(() => lastCloseArgs.Deferral.IsComplete);
            }

            await httpServer.WaitForPendingWorkAsync();
            Check(httpServer.State == LocalHttpServerState.Stopped, $"Expected MCP to stop on last desktop window close, got {httpServer.State}.");
            Check(firstLease!.Disposed, "MCP queue lease must be disposed when last desktop window closes.");
            OnWindow(secondWindow, secondWindow.Close);

            var thirdWindow = new Window();
            OnWindow(thirdWindow, () => app.Launch(new LaunchActivatedEventArgs()));
            await WaitUntilAsync(() => httpServer.State == LocalHttpServerState.Running);
            var secondLease = queueController.LastLease;
            Check(secondLease is not null && !ReferenceEquals(secondLease, firstLease) && !secondLease.Disposed,
                "MCP should restart with a fresh lease when desktop is activated again in the same process.");

            OnWindow(thirdWindow, () => ApplicationView.GetForCurrentView().RaiseConsolidated());
            await WaitUntilAsync(() => httpServer.State == LocalHttpServerState.Stopped);
            Check(secondLease!.Disposed, "MCP lease must be disposed when last desktop view consolidates.");
            OnWindow(thirdWindow, thirdWindow.Close);

            await app.ExitAsync();
        });

        await runAsync("LocalHttpServer NotifyDesktopDeactivated cancels in-flight startup and clears prior failure state", async () =>
        {
            var openStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var openCanceled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var failFirst = false;
            var openCalls = 0;

            using var realController = new RealHttpSysTestQueueController();
            var port = await realController.ReserveFreePortAsync();
            var endpointOptions = new LocalHttpOptions { Port = port };
            var controller = new CallbackHttpQueueController(async (urlPrefix, cancellationToken) =>
            {
                var attempt = Interlocked.Increment(ref openCalls);
                if (attempt == 1)
                {
                    openStarted.TrySetResult();
                    using var reg = cancellationToken.Register(() => openCanceled.TrySetResult());
                    await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
                }

                if (failFirst)
                {
                    failFirst = false;
                    throw new HttpQueueException("simulated busy port", 32);
                }

                return await realController.OpenAsync(urlPrefix, cancellationToken);
            });

            using var host = BuildMcpTestHost(controller, endpointOptions, enableByDefault: true);
            IAppHost.Host = host;
            var settingsService = host.Services.GetRequiredService<SettingsService>();
            await settingsService.LoadSettingsAsync();
            await host.StartAsync();

            var httpServer = host.Services.GetRequiredService<LocalHttpServer>();
            httpServer.NotifyDesktopActivated();
            await openStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Check(httpServer.State == LocalHttpServerState.Starting, $"Expected Starting state, got {httpServer.State}.");

            httpServer.NotifyDesktopDeactivated();
            await openCanceled.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await httpServer.WaitForPendingWorkAsync();
            Check(httpServer.State == LocalHttpServerState.Stopped, $"Expected Stopped after canceling startup, got {httpServer.State}.");

            failFirst = true;
            httpServer.NotifyDesktopActivated();
            await httpServer.WaitForPendingWorkAsync();
            Check(httpServer.State == LocalHttpServerState.Failed, $"Expected Failed state, got {httpServer.State}.");

            httpServer.NotifyDesktopDeactivated();
            await httpServer.WaitForPendingWorkAsync();
            Check(httpServer.State == LocalHttpServerState.Stopped && httpServer.LastError is null,
                "Deactivating desktop should clear prior startup failure state.");

            httpServer.NotifyDesktopActivated();
            await httpServer.WaitForPendingWorkAsync();
            Check(httpServer.State == LocalHttpServerState.Running,
                $"Expected Running after reactivating desktop, got {httpServer.State}: {httpServer.LastError}");

            await host.StopAsync();
            Check(realController.LastLease?.Disposed == true, "Lease should be disposed when host stops.");
        });
    }

    private static T OnWindow<T>(Window window, Func<T> action)
    {
        var previous = Window.Current;
        Window.Current = window;
        try
        {
            return action();
        }
        finally
        {
            Window.Current = previous;
        }
    }

    private static void OnWindow(Window window, Action action)
    {
        var previous = Window.Current;
        Window.Current = window;
        try
        {
            action();
        }
        finally
        {
            Window.Current = previous;
        }
    }

    private static async Task WaitUntilAsync(Func<bool> predicate, int timeoutMs = 5000)
    {
        var deadline = Environment.TickCount64 + timeoutMs;
        while (!predicate())
        {
            if (Environment.TickCount64 >= deadline)
            {
                throw new TimeoutException("Timed out waiting for MCP lifecycle condition.");
            }

            await Task.Delay(15);
        }
    }

    private sealed class CallbackHttpQueueController(
        Func<string, CancellationToken, Task<IHttpQueueLease>> openAsync) : IHttpQueueController
    {
        public Task<IHttpQueueLease> OpenAsync(string urlPrefix, CancellationToken cancellationToken) =>
            openAsync(urlPrefix, cancellationToken);
    }

    private sealed class PendingTool
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Cancelled { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private sealed class PendingToolHandler(PendingTool tool)
    {
        [McpServerTool(Name = "wait_for_disable")]
        public async Task WaitAsync(CancellationToken token)
        {
            tool.Started.TrySetResult();
            try
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, token);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                tool.Cancelled.TrySetResult();
            }
        }
    }

    private sealed class RouteScope
    {
        public string Id { get; } = Guid.NewGuid().ToString("N");
    }

    private static IHost BuildMcpTestHost(
        IHttpQueueController queueController,
        LocalHttpOptions endpointOptions,
        bool enableByDefault,
        Action<IServiceCollection>? configure = null)
    {
        var host = new HostBuilder()
            .ConfigureServices(services =>
            {
                services.AddSingleton<IHostLifetime, UwpHostLifetime>();
                services.AddSingleton(provider => new SettingsService(
                    provider.GetRequiredService<ILogger<SettingsService>>(),
                    SettingsPath));
                services.AddSingleton(endpointOptions);
                services.AddSingleton(queueController);
                services.AddLocalHttpServer().AddMcpServerFoundation().AddMcpTools<AppInfoMcpTools>();
                configure?.Invoke(services);
            })
            .Build();

        if (enableByDefault)
        {
            host.Services.GetRequiredService<SettingsService>().Settings.EnableMcpServer = true;
            host.Services.GetRequiredService<SettingsService>().SaveSettings("test seed");
        }

        return host;
    }

    private static async Task<(HttpStatusCode StatusCode, string Body)> PostMcpAsync(
        HttpClient client,
        string url,
        string json,
        string? origin = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, url);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
        if (origin is not null)
        {
            request.Headers.TryAddWithoutValidation("Origin", origin);
        }

        request.Content = new StringContent(json, Encoding.UTF8, "application/json");
        using var response = await client.SendAsync(request);
        var body = await response.Content.ReadAsStringAsync();
        return (response.StatusCode, body);
    }

    private static JsonNode ParseMcpJsonPayload(string rawBody)
    {
        var trimmed = rawBody.Trim();
        if (trimmed.StartsWith('{'))
        {
            return JsonNode.Parse(trimmed)!;
        }

        var dataLines = new List<string>();
        foreach (var line in rawBody.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            if (line.StartsWith("data:", StringComparison.Ordinal))
            {
                dataLines.Add(line["data:".Length..].TrimStart());
            }
        }

        Check(dataLines.Count > 0, $"Expected JSON or SSE data line, got: {rawBody}");
        return JsonNode.Parse(string.Join('\n', dataLines))!;
    }

    private sealed class FakeHttpQueueController : IHttpQueueController
    {
        public int OpenCalls { get; private set; }

        public HttpQueueException? NextError { get; set; }

        public FakeLease? LastLease { get; private set; }

        public Task<IHttpQueueLease> OpenAsync(string urlPrefix, CancellationToken cancellationToken)
        {
            OpenCalls++;
            if (NextError is not null)
            {
                throw NextError;
            }

            var lease = new FakeLease("FakeQueue." + Guid.NewGuid().ToString("N"), urlPrefix);
            LastLease = lease;
            return Task.FromResult<IHttpQueueLease>(lease);
        }
    }

    private sealed class TestControllerHandle : IDisposable
    {
        internal int DisposeCalls { get; private set; }

        public void Dispose() => DisposeCalls++;
    }

    internal sealed class RealHttpSysTestQueueController : IHttpQueueController, IHttpQueueConnectionEvents, IDisposable
    {
        public bool IsConnected { get; private set; } = true;
        public event EventHandler? Connected;
        public event EventHandler? Disconnected;

        internal void Disconnect()
        {
            IsConnected = false;
            Disconnected?.Invoke(this, EventArgs.Empty);
        }

        internal void Reconnect()
        {
            IsConnected = true;
            Connected?.Invoke(this, EventArgs.Empty);
        }

        private HttpSysQueueController? _preReservedController;
        private string? _preReservedQueueName;
        private int _reservedPort;

        public int OpenCalls { get; private set; }

        public HttpQueueException? NextError { get; set; }

        public FakeLease? LastLease { get; private set; }

        public async Task<int> ReserveFreePortAsync()
        {
            if (!OperatingSystem.IsWindows())
            {
                throw new PlatformNotSupportedException("HTTP.sys tests require Windows.");
            }

            var userSid = WindowsIdentity.GetCurrent().User?.Value
                ?? throw new InvalidOperationException("Current Windows user SID unavailable.");
            var sddl = HttpSysQueueController.BuildQueueSddl(userSid, null);

            for (var attempt = 0; attempt < 40; attempt++)
            {
                var candidatePort = Random.Shared.Next(20000, 48000);
                var queueName = HttpQueueProtocol.QueueNamePrefix + Guid.NewGuid().ToString("N");
                var urlPrefix = HttpQueueProtocol.BuildUrlPrefix(candidatePort);
                try
                {
                    _preReservedController = await HttpSysQueueController.CreateAsync(
                        queueName,
                        urlPrefix,
                        sddl,
                        maxAlreadyExistsRetries: 0);
                    _preReservedQueueName = queueName;
                    _reservedPort = candidatePort;
                    return candidatePort;
                }
                catch (Win32Exception)
                {
                }
            }

            throw new InvalidOperationException("Unable to reserve a free non-excluded local HTTP.sys port for test.");
        }

        public async Task<IHttpQueueLease> OpenAsync(string urlPrefix, CancellationToken cancellationToken)
        {
            if (!OperatingSystem.IsWindows())
            {
                throw new PlatformNotSupportedException("HTTP.sys tests require Windows.");
            }

            OpenCalls++;
            if (NextError is not null)
            {
                throw NextError;
            }

            if (_preReservedController is not null && _preReservedQueueName is not null)
            {
                var controller = _preReservedController;
                var queueName = _preReservedQueueName;
                _preReservedController = null;
                _preReservedQueueName = null;
                var lease = new FakeLease(queueName, urlPrefix, controller);
                LastLease = lease;
                return lease;
            }

            var userSid = WindowsIdentity.GetCurrent().User?.Value
                ?? throw new InvalidOperationException("Current Windows user SID unavailable.");
            var sddl = HttpSysQueueController.BuildQueueSddl(userSid, null);
            var freshQueue = HttpQueueProtocol.QueueNamePrefix + Guid.NewGuid().ToString("N");
            var created = await HttpSysQueueController.CreateAsync(
                freshQueue,
                HttpQueueProtocol.BuildUrlPrefix(_reservedPort),
                sddl,
                cancellationToken);
            var newLease = new FakeLease(freshQueue, urlPrefix, created);
            LastLease = newLease;
            return newLease;
        }

        public void Dispose()
        {
            _preReservedController?.Dispose();
            _preReservedController = null;
        }
    }

    internal sealed class FakeLease(string queueName, string urlPrefix, IDisposable? inner = null) : IHttpQueueLease
    {
        public string QueueName => queueName;

        public string UrlPrefix => urlPrefix;

        public bool Disposed { get; private set; }

        public ValueTask DisposeAsync()
        {
            Disposed = true;
            inner?.Dispose();
            return ValueTask.CompletedTask;
        }
    }

    [McpServerToolType]
    internal sealed class TelemetryTestMcpTools
    {
        [McpServerTool(Name = "test_required")]
        public static string RequireId(string id) => id;

        [McpServerTool(Name = "test_error_tool")]
        public static CallToolResult ReturnError() =>
            McpToolResultHelper.Error("sensitive-error-arg-42");

        [McpServerTool(Name = "test_throwing_tool")]
        public static string ThrowError() =>
            throw new InvalidOperationException("sensitive-exception-99");
    }

    private sealed class StubMcpPrimitive(string id) : IMcpServerPrimitive
    {
        public string Id => id;

        public IReadOnlyList<object> Metadata { get; } = [];
    }

    private sealed class RecordingSentryTransport : Sentry.Extensibility.ITransport
    {
        private readonly ConcurrentQueue<string> _payloads = new();

        internal IReadOnlyCollection<string> Payloads => _payloads.ToArray();

        public async Task SendEnvelopeAsync(
            Envelope envelope,
            CancellationToken cancellationToken = default)
        {
            using var stream = new MemoryStream();
            await envelope.SerializeAsync(stream, null, cancellationToken).ConfigureAwait(false);
            _payloads.Enqueue(Encoding.UTF8.GetString(stream.ToArray()));
        }
    }

    private sealed record ParsedEnvelopeItem(string Type, JsonNode Payload);

    private sealed record RecordedToolMetric(string Name, string? ToolName, string? Status, string? ErrorType);

    private static List<ParsedEnvelopeItem> ParseSentryEnvelopeItems(IEnumerable<string> rawEnvelopes)
    {
        var items = new List<ParsedEnvelopeItem>();
        foreach (var raw in rawEnvelopes)
        {
            var lines = raw.Split('\n', StringSplitOptions.RemoveEmptyEntries);
            // Line 0 is the envelope header; subsequent lines alternate item header and item payload.
            for (var i = 1; i + 1 < lines.Length; i += 2)
            {
                var header = JsonNode.Parse(lines[i]);
                var itemType = header?["type"]?.GetValue<string>();
                if (itemType is null)
                {
                    continue;
                }

                var payload = JsonNode.Parse(lines[i + 1]);
                if (payload is not null)
                {
                    items.Add(new ParsedEnvelopeItem(itemType, payload));
                }
            }
        }

        return items;
    }

    private static List<RecordedToolMetric> ExtractSentryMetrics(IEnumerable<ParsedEnvelopeItem> items)
    {
        var metrics = new List<RecordedToolMetric>();
        foreach (var item in items)
        {
            if (item.Type != "trace_metric")
            {
                continue;
            }

            var metricItems = item.Payload["items"]?.AsArray();
            if (metricItems is null)
            {
                continue;
            }

            foreach (var entry in metricItems)
            {
                var name = entry?["name"]?.GetValue<string>();
                if (name is null)
                {
                    continue;
                }

                var attrs = entry?["attributes"];
                metrics.Add(new RecordedToolMetric(
                    name,
                    attrs?["mcp.tool.name"]?["value"]?.GetValue<string>(),
                    attrs?["mcp.tool.status"]?["value"]?.GetValue<string>(),
                    attrs?["mcp.tool.error_type"]?["value"]?.GetValue<string>()));
            }
        }

        return metrics;
    }

    private static string FormatMetricsSummary(IEnumerable<RecordedToolMetric> metrics) =>
        string.Join(", ", metrics.Select(m => $"{m.Name}[tool={m.ToolName},status={m.Status},err={m.ErrorType}]"));

    private static IEnumerable<JsonNode> ExtractBreadcrumbs(JsonNode payload)
    {
        var raw = payload["breadcrumbs"];
        if (raw is JsonArray array)
        {
            return array.OfType<JsonNode>();
        }

        if (raw is JsonObject obj && obj["values"] is JsonArray values)
        {
            return values.OfType<JsonNode>();
        }

        return [];
    }

    private static RequestContext<CallToolRequestParams> CreateToolCallContext(
        McpServer server,
        IMcpServerPrimitive matchedPrimitive,
        string toolName,
        long requestId) =>
        new(
            server,
            new JsonRpcRequest { Id = new RequestId(requestId), Method = "tools/call" },
            new CallToolRequestParams { Name = toolName })
        {
            MatchedPrimitive = matchedPrimitive
        };
}
