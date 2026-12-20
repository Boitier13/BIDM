using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.IO.Pipes;
using System.Security.Cryptography;
using System.Diagnostics;
using BDM.Desktop;

internal static class Program
{
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    private static async Task<int> Main(string[] args)
    {
        try
        {
            TestDownloadOptions();
            await TestSettingsRoundTripAsync();
            await TestRpcClientAsync();
            await TestBrowserPipeAsync();
            var aria2Path = ReadArgument(args, "--aria2-path");
            var sftpServerPath = ReadArgument(args, "--sftp-server-path");
            if (!string.IsNullOrWhiteSpace(aria2Path))
                await TestRealAria2DownloadAsync(aria2Path, sftpServerPath);
            else
                Console.WriteLine("Real aria2 transfer skipped (no --aria2-path supplied).");

            var desktopPath = ReadArgument(args, "--desktop-path");
            var browserHostPath = ReadArgument(args, "--browser-host-path");
            var extensionBackgroundPath = ReadArgument(args, "--edge-background-path");
            var extensionHarnessPath = ReadArgument(args, "--extension-harness-path");
            if (!string.IsNullOrWhiteSpace(desktopPath) && !string.IsNullOrWhiteSpace(browserHostPath) &&
                !string.IsNullOrWhiteSpace(extensionBackgroundPath) && !string.IsNullOrWhiteSpace(extensionHarnessPath))
            {
                if (args.Contains("--test-live-desktop", StringComparer.OrdinalIgnoreCase))
                    await TestPublishedBrowserFlowAsync(desktopPath, browserHostPath, extensionBackgroundPath, extensionHarnessPath);
                else
                    await TestPackagedBrowserBridgeAsync(desktopPath, browserHostPath, extensionBackgroundPath, extensionHarnessPath);
            }
            else
                Console.WriteLine("Packaged browser bridge check skipped (package paths not supplied).");

            Console.WriteLine("All BDM functional checks passed.");
            return 0;
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine($"Functional check failed: {exception}");
            return 1;
        }
    }

    private static void TestDownloadOptions()
    {
        var options = new DownloadOptions
        {
            MaxConnectionsPerServer = 100,
            MaxDownloadBytesPerSecond = 250_000,
            ContinueOnInterruption = false,
        }.ToAria2Options();

        Assert(options["max-connection-per-server"] == "16", "connection count is clamped");
        Assert(options["max-download-limit"] == "250000", "per-download speed limit is converted");
        Assert(options["continue"] == "false", "resume preference is converted");
    }

    private static async Task TestSettingsRoundTripAsync()
    {
        var directory = Path.Combine(Path.GetTempPath(), "BdmFunctionalChecks", Guid.NewGuid().ToString("N"));
        var path = Path.Combine(directory, "settings.json");
        try
        {
            var store = new SettingsStore(path);
            await store.SaveAsync(new BdmSettings
            {
                DownloadDirectory = Path.Combine(directory, "downloads"),
                CloseBehaviorIndex = 42,
                MaxConcurrentDownloads = 100,
                GlobalSpeedLimitBytesPerSecond = 42,
            });

            var loaded = await store.LoadAsync();
            Assert(loaded.Warning is null, "saved settings load without a warning");
            Assert(loaded.Settings.CloseBehaviorIndex == 2, "close behavior is normalized");
            Assert(loaded.Settings.MaxConcurrentDownloads == 20, "concurrent limit is bounded");
            Assert(loaded.Settings.GlobalSpeedLimitBytesPerSecond == 0, "unsupported global speed value falls back safely");
            Assert(loaded.Settings.DownloadDirectory == Path.Combine(directory, "downloads"), "download path round-trips");
        }
        finally
        {
            try { Directory.Delete(directory, recursive: true); }
            catch (DirectoryNotFoundException) { }
        }
    }

    private static async Task TestRpcClientAsync()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        using var stop = new CancellationTokenSource();
        var calls = new List<string>();
        var server = Task.Run(async () =>
        {
            while (!stop.IsCancellationRequested)
            {
                TcpClient client;
                try { client = await listener.AcceptTcpClientAsync(stop.Token); }
                catch (OperationCanceledException) { break; }
                catch (ObjectDisposedException) { break; }

                using (client)
                {
                    var stream = client.GetStream();
                    var requestBytes = await ReadHttpBodyAsync(stream, stop.Token);
                    using var document = JsonDocument.Parse(requestBytes);
                    var root = document.RootElement;
                    var method = root.GetProperty("method").GetString()!;
                    var parameters = root.GetProperty("params");
                    Assert(parameters[0].GetString() == "token:" + RpcSecret, "RPC token is sent as the first parameter");
                    lock (calls) calls.Add(method);

                    object result = method switch
                    {
                        "aria2.getVersion" => new { version = "1.37.0", enabledFeatures = Array.Empty<string>() },
                        "aria2.addUri" => "0123456789abcdef",
                        "aria2.pause" => "0123456789abcdef",
                        "aria2.changeGlobalOption" => "OK",
                        _ => throw new InvalidOperationException($"Unexpected RPC method: {method}"),
                    };
                    var response = JsonSerializer.SerializeToUtf8Bytes(new
                    {
                        jsonrpc = "2.0",
                        id = root.GetProperty("id").GetInt64(),
                        result,
                    });
                    await WriteHttpResponseAsync(stream, response, stop.Token);
                }
            }
        }, stop.Token);

        try
        {
            using var rpc = new Aria2RpcClient(port, RpcSecret);
            var version = await rpc.GetVersionAsync();
            Assert(version.GetProperty("version").GetString() == "1.37.0", "version response is parsed");
            var gid = await rpc.AddUriAsync("https://example.invalid/test.bin", new Dictionary<string, string> { ["dir"] = Path.GetTempPath() });
            Assert(gid == "0123456789abcdef", "addUri returns a GID");
            Assert(await rpc.PauseAsync(gid) == gid, "pause returns its GID");
            Assert(await rpc.ChangeGlobalOptionAsync(new Dictionary<string, string> { ["max-concurrent-downloads"] = "4" }) == "OK", "global options are accepted");

            await AssertThrowsAsync<ArgumentException>(
                () => rpc.AddUriAsync("file:///secret.txt"),
                "unsupported URI schemes are rejected before RPC");
            await AssertThrowsAsync<ArgumentOutOfRangeException>(
                () => rpc.TellWaitingAsync(0, 1001),
                "oversized RPC pages are rejected");

            lock (calls)
            {
                Assert(calls.SequenceEqual(new[] { "aria2.getVersion", "aria2.addUri", "aria2.pause", "aria2.changeGlobalOption" }), "expected RPC methods were called in order");
            }
        }
        finally
        {
            stop.Cancel();
            listener.Stop();
            try { await server.WaitAsync(TimeSpan.FromSeconds(3)); }
            catch (TimeoutException) { throw new InvalidOperationException("RPC fake server did not stop promptly."); }
        }
    }

    private static async Task TestRealAria2DownloadAsync(string aria2Path, string? sftpServerPath)
    {
        aria2Path = Path.GetFullPath(aria2Path);
        Assert(File.Exists(aria2Path), $"aria2 executable exists: {aria2Path}");
        var root = Path.Combine(Path.GetTempPath(), "BDM.FunctionalChecks", Guid.NewGuid().ToString("N"));
        var downloadDirectory = Path.Combine(root, "downloads");
        var runtimeDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BDM", "functional-checks", Guid.NewGuid().ToString("N"));
        var expected = new byte[2 * 1024 * 1024];
        new Random(1729).NextBytes(expected);
        await using var httpServer = new LocalFileServer(expected, TimeSpan.FromMilliseconds(8));
        await using var ftpServer = new LocalFtpServer(expected);
        LocalSftpServer? sftpServer = null;
        var service = new Aria2DownloadService(settings => new Aria2ProcessOptions
        {
            ExecutablePath = aria2Path,
            RuntimeDirectory = runtimeDirectory,
            SessionFilePath = Path.Combine(runtimeDirectory, "aria2.session"),
            DownloadDirectory = settings.DownloadDirectory,
            MaxConcurrentDownloads = settings.MaxConcurrentDownloads,
            GlobalSpeedLimitBytesPerSecond = settings.GlobalSpeedLimitBytesPerSecond,
        });

        try
        {
            if (!string.IsNullOrWhiteSpace(sftpServerPath))
            {
                var remoteRoot = Path.Combine(root, "sftp-root");
                Directory.CreateDirectory(remoteRoot);
                await File.WriteAllBytesAsync(Path.Combine(remoteRoot, "sftp.bin"), expected);
                sftpServer = await LocalSftpServer.StartAsync(sftpServerPath, remoteRoot, Path.Combine(root, "sftp-ready.json"), Path.Combine(root, "sftp-events.log"));
            }
            else
            {
                Console.WriteLine("Real SFTP transfer skipped (no --sftp-server-path supplied).");
            }

            await service.InitializeAsync(new BdmSettings
            {
                DownloadDirectory = downloadDirectory,
                MaxConcurrentDownloads = 2,
            });
            await service.RestoreSessionAsync();
            await service.AddUriAsync(httpServer.Url, downloadDirectory, new DownloadOptions(), startPaused: false);

            var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(30);
            DownloadItem? item = null;
            while (DateTime.UtcNow < deadline)
            {
                await service.RefreshAsync();
                item = service.Items.SingleOrDefault(candidate => candidate.Name == "sample.bin");
                if (item?.Status == "Erreur") throw new InvalidOperationException($"aria2 reported a download error: {item.ErrorMessage}");
                if (item?.Status == "En cours" && item.Progress > 0) break;
                await Task.Delay(100);
            }
            Assert(item?.Status == "En cours", "real aria2 transfer becomes active");
            var downloadGid = item!.EngineId ?? throw new InvalidOperationException("Active aria2 task has no GID.");
            await service.ToggleAsync(item);
            Assert(item!.Status == "En pause", "active aria2 transfer pauses");
            await service.ToggleAsync(item);
            Assert(item.Status == "En cours", "paused aria2 transfer resumes");

            deadline = DateTime.UtcNow + TimeSpan.FromSeconds(40);
            while (DateTime.UtcNow < deadline && item.Status != "Terminé")
            {
                await service.RefreshAsync();
                item = service.Items.SingleOrDefault(candidate => candidate.EngineId == downloadGid)
                    ?? throw new InvalidOperationException($"aria2 task {downloadGid} disappeared during resume. Current tasks: {string.Join(", ", service.Items.Select(candidate => candidate.Name + ":" + candidate.Status + ":" + candidate.EngineId))}");
                if (item.Status == "Erreur") throw new InvalidOperationException($"aria2 reported a download error: {item.ErrorMessage}");
                if (item.Status != "Terminé") await Task.Delay(150);
            }

            Assert(item.Status == "Terminé", "real aria2 transfer reaches the completed state");
            Assert(item.Progress == 100, "completed transfer reports 100 percent");
            Assert(File.Exists(item.TargetPath), "downloaded file exists at aria2's reported path");
            Assert((await File.ReadAllBytesAsync(item.TargetPath)).SequenceEqual(expected), "downloaded bytes match the local HTTP source");

            var metalinkHash = Convert.ToHexString(SHA256.HashData(expected)).ToLowerInvariant();
            var metalink = $"""<?xml version="1.0" encoding="UTF-8"?><metalink xmlns="urn:ietf:params:xml:ns:metalink"><file name="metalink.bin"><size>{expected.Length}</size><hash type="sha-256">{metalinkHash}</hash><url>{System.Security.SecurityElement.Escape(httpServer.Url)}</url></file></metalink>""";
            await service.AddMetalinkAsync(Encoding.UTF8.GetBytes(metalink), "local-check.meta4", downloadDirectory, new DownloadOptions(), startPaused: false);
            deadline = DateTime.UtcNow + TimeSpan.FromSeconds(40);
            DownloadItem? metalinkItem = null;
            while (DateTime.UtcNow < deadline)
            {
                await service.RefreshAsync();
                metalinkItem = service.Items.SingleOrDefault(candidate => candidate.Name == "metalink.bin");
                if (metalinkItem?.Status == "Erreur") throw new InvalidOperationException($"aria2 reported a Metalink error: {metalinkItem.ErrorMessage}");
                if (metalinkItem?.Status == "Terminé") break;
                await Task.Delay(100);
            }
            var metalinkDiagnostics = string.Join(", ", service.Items.Select(candidate => candidate.Name + "[" + candidate.Source + "]=" + candidate.Status + ":" + candidate.Progress + "%:" + candidate.TargetPath + ":" + candidate.ErrorMessage));
            Assert(metalinkItem?.Status == "Terminé", $"real aria2 Metalink task reaches the completed state; current tasks: {metalinkDiagnostics}");
            var metalinkPath = Path.Combine(downloadDirectory, "metalink.bin");
            Assert(File.Exists(metalinkPath), "Metalink download exists at the descriptor's named path");
            Assert((await File.ReadAllBytesAsync(metalinkPath)).SequenceEqual(expected), "Metalink HTTP source bytes match the expected digest and payload");

            var ftpDirectory = Path.Combine(downloadDirectory, "ftp");
            await service.AddUriAsync(ftpServer.Url, ftpDirectory, new DownloadOptions(), startPaused: false);
            deadline = DateTime.UtcNow + TimeSpan.FromSeconds(40);
            DownloadItem? ftpItem = null;
            while (DateTime.UtcNow < deadline)
            {
                await service.RefreshAsync();
                ftpItem = service.Items.SingleOrDefault(candidate => candidate.Name == "sample.bin" && candidate.Source.EndsWith("FTP", StringComparison.OrdinalIgnoreCase));
                if (ftpItem?.Status == "Erreur") throw new InvalidOperationException($"aria2 reported an FTP error: {ftpItem.ErrorMessage}");
                if (ftpItem?.Status == "Terminé") break;
                await Task.Delay(100);
            }
            var ftpDiagnostics = string.Join(", ", service.Items.Select(candidate => candidate.Name + "[" + candidate.Source + "]=" + candidate.Status + ":" + candidate.Progress + "%:" + candidate.TargetPath + ":" + candidate.ErrorMessage));
            Assert(ftpItem?.Status == "Terminé", $"real aria2 FTP transfer reaches the completed state; current tasks: {ftpDiagnostics}");
            Assert((await File.ReadAllBytesAsync(ftpItem!.TargetPath)).SequenceEqual(expected), "FTP transfer bytes match the local FTP server payload");

            if (sftpServer is not null)
            {
                var sftpDirectory = Path.Combine(downloadDirectory, "sftp");
                await service.AddUriAsync(sftpServer.Url, sftpDirectory, new DownloadOptions(), startPaused: false);
                deadline = DateTime.UtcNow + TimeSpan.FromSeconds(45);
                DownloadItem? sftpItem = null;
                while (DateTime.UtcNow < deadline)
                {
                    await service.RefreshAsync();
                    sftpItem = service.Items.SingleOrDefault(candidate => candidate.Name == "sftp.bin" && candidate.Source.EndsWith("SFTP", StringComparison.OrdinalIgnoreCase));
                    if (sftpItem?.Status == "Erreur")
                        throw new InvalidOperationException($"aria2 reported an SFTP error: {sftpItem.ErrorMessage}; server log: {await sftpServer.ReadDiagnosticsAsync()}");
                    if (sftpItem?.Status == "Terminé") break;
                    await Task.Delay(100);
                }
                var sftpDiagnostics = string.Join(", ", service.Items.Select(candidate => candidate.Name + "[" + candidate.Source + "]=" + candidate.Status + ":" + candidate.Progress + "%:" + candidate.TargetPath + ":" + candidate.ErrorMessage));
                Assert(sftpItem?.Status == "Terminé", $"real aria2 SFTP transfer reaches the completed state; current tasks: {sftpDiagnostics}");
                Assert((await File.ReadAllBytesAsync(sftpItem!.TargetPath)).SequenceEqual(expected), "SFTP transfer bytes match the encrypted loopback SSH server payload");
            }

            var torrentDirectory = Path.Combine(downloadDirectory, "torrent");
            var torrent = BuildSingleFileWebSeedTorrent(expected, new Uri(httpServer.Url).GetLeftPart(UriPartial.Authority) + "/");
            await service.AddTorrentAsync(torrent, "local-webseed.torrent", torrentDirectory, new DownloadOptions(), startPaused: false);
            deadline = DateTime.UtcNow + TimeSpan.FromSeconds(40);
            DownloadItem? torrentItem = null;
            while (DateTime.UtcNow < deadline)
            {
                await service.RefreshAsync();
                torrentItem = service.Items.SingleOrDefault(candidate => candidate.Name == "torrent.bin");
                if (torrentItem?.Status == "Erreur") throw new InvalidOperationException($"aria2 reported a BitTorrent/web-seed error: {torrentItem.ErrorMessage}");
                if (torrentItem is { Progress: 100 } && File.Exists(torrentItem.TargetPath)) break;
                await Task.Delay(100);
            }
            var torrentDiagnostics = string.Join(", ", service.Items.Select(candidate => candidate.Name + "[" + candidate.Source + "]=" + candidate.Status + ":" + candidate.Progress + "%:" + candidate.TargetPath + ":" + candidate.ErrorMessage));
            Assert(torrentItem?.Progress == 100, $"aria2 downloads all torrent pieces from the web seed; current tasks: {torrentDiagnostics}");
            Assert((await File.ReadAllBytesAsync(torrentItem!.TargetPath)).SequenceEqual(expected), "BitTorrent piece integrity and web-seed payload are verified");
            var torrentGid = torrentItem.EngineId;
            await service.RemoveAsync(torrentItem);
            var torrentStateAfterRemoval = service.Items.SingleOrDefault(candidate => candidate.EngineId == torrentGid)?.Status;
            Assert(torrentStateAfterRemoval is null or "Terminé", "seeding stops after the web-seed payload is verified");

            var cancelUri = new Uri(new Uri(httpServer.Url).GetLeftPart(UriPartial.Authority) + "/cancel.bin");
            await service.AddUriAsync(cancelUri.AbsoluteUri, downloadDirectory, new DownloadOptions(), startPaused: true);
            await service.RefreshAsync();
            var cancelled = service.Items.SingleOrDefault(candidate => candidate.Status == "En pause")
                ?? throw new InvalidOperationException($"Paused aria2 task is missing from the snapshot. Current tasks: {string.Join(", ", service.Items.Select(candidate => candidate.Name + ":" + candidate.Status + ":" + candidate.EngineId))}");
            Assert(cancelled.Name == "cancel.bin", "paused task keeps its requested display name");
            await service.RemoveAsync(cancelled);
            Assert(service.Items.All(candidate => candidate.EngineId != cancelled.EngineId), "removing a paused transfer removes it from the live queue");

            var completedBeforeClear = service.Items.Count(candidate => candidate.Status == "Terminé");
            var cleared = await service.ClearCompletedAsync();
            var minimumCompletedResults = sftpServer is null ? 3 : 4;
            Assert(cleared == completedBeforeClear && completedBeforeClear >= minimumCompletedResults, "clear-completed removes all completed protocol test results");
            Assert(service.Items.Count == 0, "cleared downloads disappear from the service snapshot");
            await service.SaveSessionAsync();
            Console.WriteLine(sftpServer is null
                ? "Real aria2 HTTP, FTP, Metalink and torrent web-seed downloads, pause/resume, cancellation and history clearing passed; SFTP was skipped."
                : "Real aria2 HTTP, FTP, SFTP, Metalink and torrent web-seed downloads, pause/resume, cancellation and history clearing passed.");
        }
        finally
        {
            try { await service.ShutdownAsync(); }
            finally
            {
                if (sftpServer is not null) await sftpServer.DisposeAsync();
                try { Directory.Delete(root, recursive: true); }
                catch (DirectoryNotFoundException) { }
                try { Directory.Delete(runtimeDirectory, recursive: true); }
                catch (DirectoryNotFoundException) { }
            }
        }
    }

    private static async Task TestPackagedBrowserBridgeAsync(string desktopPath, string browserHostPath, string extensionBackgroundPath, string extensionHarnessPath)
    {
        desktopPath = Path.GetFullPath(desktopPath);
        browserHostPath = Path.GetFullPath(browserHostPath);
        extensionBackgroundPath = Path.GetFullPath(extensionBackgroundPath);
        extensionHarnessPath = Path.GetFullPath(extensionHarnessPath);
        Assert(File.Exists(desktopPath), $"published WinUI app exists: {desktopPath}");
        Assert(File.Exists(browserHostPath), $"published Native Messaging host exists: {browserHostPath}");
        Assert(File.Exists(extensionBackgroundPath), $"packaged Edge extension worker exists: {extensionBackgroundPath}");
        Assert(File.Exists(extensionHarnessPath), $"extension/native-host integration harness exists: {extensionHarnessPath}");

        string? receivedUrl = null;
        await using var bridge = new BrowserMessageServer((request, _) =>
        {
            var valid = request.Version == 1 && request.Type == "add-downloads" && request.Urls.Count == 1;
            if (valid && request.Source == "toolbar") receivedUrl = request.Urls[0];
            return Task.FromResult(new BrowserBridgeReply("accepted", valid, "bridge received request"));
        });
        bridge.Start();
        var readiness = await SendBrowserRequestAsync(new BrowserBridgeRequest(1, "add-downloads", "readiness", ["https://example.invalid/ready"]));
        Assert(readiness.Accepted, "the BDM named pipe is accepting connections before launching the native host");
        await Task.Delay(100);

        var root = Path.Combine(Path.GetTempPath(), "BDM.PackagedBrowserBridge", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        Process? node = null;
        try
        {
            var placeholderAppPath = Path.Combine(root, "BDM.exe");
            await File.WriteAllTextAsync(placeholderAppPath, "The bridge is already listening; the host must not launch the desktop app.");
            var startInfo = new ProcessStartInfo
            {
                FileName = "node",
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            startInfo.ArgumentList.Add(extensionHarnessPath);
            startInfo.ArgumentList.Add(extensionBackgroundPath);
            startInfo.ArgumentList.Add(browserHostPath);
            startInfo.ArgumentList.Add(placeholderAppPath);
            startInfo.ArgumentList.Add("https://example.invalid/bdm-bridge-check.bin");
            node = Process.Start(startInfo) ?? throw new InvalidOperationException("Could not start the browser bridge integration harness.");
            var stdoutTask = node.StandardOutput.ReadToEndAsync();
            var stderrTask = node.StandardError.ReadToEndAsync();
            try { await node.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(15)); }
            catch (TimeoutException)
            {
                try { node.Kill(entireProcessTree: true); }
                catch (InvalidOperationException) { }
                throw new TimeoutException("The packaged Edge extension/native messaging bridge timed out.");
            }
            var output = await stdoutTask;
            var errorOutput = await stderrTask;
            Assert(node.ExitCode == 0, $"extension-to-native-host bridge succeeded: {errorOutput} {output}");
            using (var result = JsonDocument.Parse(output))
                Assert(result.RootElement.GetProperty("ok").GetBoolean(), "extension request reached the BDM named pipe");
            Assert(receivedUrl == "https://example.invalid/bdm-bridge-check.bin", "the original URL arrives unchanged at the BDM bridge");
            Console.WriteLine("Packaged Edge extension worker → Native Messaging host → BDM named-pipe request/acknowledgment passed.");
        }
        finally
        {
            if (node is { HasExited: false })
            {
                try { node.Kill(entireProcessTree: true); }
                catch (InvalidOperationException) { }
                try { await node.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5)); }
                catch (TimeoutException) { }
            }
            try { Directory.Delete(root, recursive: true); }
            catch (DirectoryNotFoundException) { }
        }
    }

    private static async Task TestPublishedBrowserFlowAsync(string desktopPath, string browserHostPath, string extensionBackgroundPath, string extensionHarnessPath)
    {
        desktopPath = Path.GetFullPath(desktopPath);
        browserHostPath = Path.GetFullPath(browserHostPath);
        extensionBackgroundPath = Path.GetFullPath(extensionBackgroundPath);
        extensionHarnessPath = Path.GetFullPath(extensionHarnessPath);
        Assert(File.Exists(desktopPath), $"published WinUI app exists: {desktopPath}");
        Assert(File.Exists(browserHostPath), $"published Native Messaging host exists: {browserHostPath}");
        Assert(File.Exists(extensionBackgroundPath), $"packaged Edge extension worker exists: {extensionBackgroundPath}");
        Assert(File.Exists(extensionHarnessPath), $"extension/native-host integration harness exists: {extensionHarnessPath}");

        var root = Path.Combine(Path.GetTempPath(), "BDM.PackagedBrowserFlow", Guid.NewGuid().ToString("N"));
        var profile = Path.Combine(root, "profile");
        var downloads = Path.Combine(root, "downloads");
        var settingsPath = Path.Combine(profile, "BDM", "config", "settings.json");
        var content = new byte[512 * 1024];
        new Random(2718).NextBytes(content);
        await using var httpServer = new LocalFileServer(content, TimeSpan.FromMilliseconds(2));
        Process? node = null;
        Process? desktopProcess = null;

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(settingsPath)!);
            Directory.CreateDirectory(downloads);
            await File.WriteAllTextAsync(settingsPath, JsonSerializer.Serialize(new BdmSettings
            {
                DownloadDirectory = downloads,
                MaxConcurrentDownloads = 2,
            }));

            desktopProcess = Process.Start(new ProcessStartInfo
            {
                FileName = desktopPath,
                WorkingDirectory = Path.GetDirectoryName(desktopPath)!,
                UseShellExecute = false,
                CreateNoWindow = true,
            }) ?? throw new InvalidOperationException("Could not start the published BDM desktop process.");
            Console.WriteLine($"Started published BDM directly for live smoke test: pid={desktopProcess.Id}.");

            var startInfo = new ProcessStartInfo
            {
                FileName = "node",
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            startInfo.ArgumentList.Add(extensionHarnessPath);
            startInfo.ArgumentList.Add(extensionBackgroundPath);
            startInfo.ArgumentList.Add(browserHostPath);
            startInfo.ArgumentList.Add(desktopPath);
            startInfo.ArgumentList.Add(httpServer.Url);
            startInfo.Environment["LOCALAPPDATA"] = profile;
            node = Process.Start(startInfo) ?? throw new InvalidOperationException("Could not start the packaged extension integration harness.");
            var stdoutTask = node.StandardOutput.ReadToEndAsync();
            var stderrTask = node.StandardError.ReadToEndAsync();
            try
            {
                await node.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(45));
            }
            catch (TimeoutException)
            {
                try { node.Kill(entireProcessTree: true); }
                catch (InvalidOperationException) { }
                throw new TimeoutException("The packaged Edge extension/native host/WinUI startup flow timed out.");
            }

            var output = await stdoutTask;
            var errorOutput = await stderrTask;
            var desktopDiagnostics = DescribePublishedDesktopProcesses(desktopPath, desktopProcess);
            var startupLogPath = Path.Combine(profile, "BDM", "logs", "desktop-startup.log");
            var startupLog = File.Exists(startupLogPath) ? await File.ReadAllTextAsync(startupLogPath) : "No managed startup log was written.";
            Console.WriteLine($"Live desktop process diagnostic: {desktopDiagnostics}");
            Console.WriteLine($"Live desktop startup log: {startupLog}");
            Assert(node.ExitCode == 0, $"extension-to-native-host launch succeeded: {errorOutput} {output} Desktop process diagnostic: {desktopDiagnostics} Startup log: {startupLog}");
            using (var result = JsonDocument.Parse(output))
                Assert(result.RootElement.GetProperty("ok").GetBoolean(), "packaged browser flow was accepted by BDM");

            var downloadedPath = Path.Combine(downloads, "sample.bin");
            var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(30);
            while (DateTime.UtcNow < deadline && !File.Exists(downloadedPath))
                await Task.Delay(100);
            Assert(File.Exists(downloadedPath), "published WinUI app and bundled aria2 complete a browser-submitted transfer");
            Assert((await File.ReadAllBytesAsync(downloadedPath)).SequenceEqual(content), "browser-submitted download matches the HTTP source bytes");
            Console.WriteLine("Packaged Edge extension worker → Native Messaging host → WinUI app → bundled aria2 HTTP transfer passed.");
        }
        finally
        {
            if (node is { HasExited: false })
            {
                try { node.Kill(entireProcessTree: true); }
                catch (InvalidOperationException) { }
                try { await node.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5)); }
                catch (TimeoutException) { }
            }
            await StopPublishedDesktopAsync(desktopPath);
            desktopProcess?.Dispose();
            try { Directory.Delete(root, recursive: true); }
            catch (DirectoryNotFoundException) { }
        }
    }

    private static string DescribePublishedDesktopProcesses(string desktopPath, Process? launchedProcess)
    {
        var expectedPath = Path.GetFullPath(desktopPath);
        var descriptions = new List<string>();
        if (launchedProcess is not null)
        {
            try
            {
                var state = launchedProcess.HasExited
                    ? $"exited, exitCode={launchedProcess.ExitCode} (0x{unchecked((uint)launchedProcess.ExitCode):X8})"
                    : "running";
                descriptions.Add($"test-launched pid={launchedProcess.Id}, state={state}");
            }
            catch (InvalidOperationException) { descriptions.Add("test-launched process state unavailable"); }
        }
        foreach (var process in Process.GetProcessesByName("BDM"))
        {
            using (process)
            {
                try
                {
                    var imagePath = process.MainModule?.FileName ?? "unknown-image";
                    if (string.Equals(Path.GetFullPath(imagePath), expectedPath, StringComparison.OrdinalIgnoreCase))
                        descriptions.Add($"pid={process.Id}, exited={process.HasExited}, hwnd=0x{process.MainWindowHandle.ToInt64():X}, title={process.MainWindowTitle}");
                }
                catch (InvalidOperationException) { }
                catch (System.ComponentModel.Win32Exception) { }
            }
        }
        return descriptions.Count == 0 ? "no matching BDM.exe process remained" : string.Join("; ", descriptions);
    }

    private static async Task StopPublishedDesktopAsync(string desktopPath)
    {
        var expectedPath = Path.GetFullPath(desktopPath);
        foreach (var process in Process.GetProcessesByName("BDM"))
        {
            using (process)
            {
                try
                {
                    if (!string.Equals(Path.GetFullPath(process.MainModule?.FileName ?? string.Empty), expectedPath, StringComparison.OrdinalIgnoreCase))
                        continue;
                    if (!process.HasExited)
                    {
                        process.CloseMainWindow();
                        try { await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(15)); }
                        catch (TimeoutException)
                        {
                            process.Kill(entireProcessTree: true);
                            await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
                        }
                    }
                }
                catch (InvalidOperationException) { }
                catch (System.ComponentModel.Win32Exception) { }
            }
        }
    }

    private static string? ReadArgument(string[] args, string name)
    {
        for (var index = 0; index < args.Length; index++)
        {
            if (args[index].Equals(name, StringComparison.OrdinalIgnoreCase))
                return index + 1 < args.Length ? args[index + 1] : throw new ArgumentException($"Missing value for {name}.");
        }
        return null;
    }

    private static async Task TestBrowserPipeAsync()
    {
        var handled = 0;
        await using var server = new BrowserMessageServer((request, _) =>
        {
            Interlocked.Increment(ref handled);
            return Task.FromResult(new BrowserBridgeReply("accepted", request.Urls.Count == 1, "received"));
        });
        server.Start();

        await SendInvalidPipeFrameAsync();
        var reply = await SendBrowserRequestAsync(new BrowserBridgeRequest(1, "add-downloads", "edge", ["https://example.invalid/file.bin"]));
        Assert(reply.Type == "accepted" && reply.Accepted, "valid browser message is accepted");
        Assert(Volatile.Read(ref handled) == 1, "invalid frame was rejected without stopping the bridge");
    }

    private static async Task SendInvalidPipeFrameAsync()
    {
        await using var client = await ConnectPipeAsync();
        var header = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(header, 1);
        await client.WriteAsync(header);
        await client.FlushAsync();
    }

    private static async Task<BrowserBridgeReply> SendBrowserRequestAsync(BrowserBridgeRequest request)
    {
        await using var client = await ConnectPipeAsync();
        var body = JsonSerializer.SerializeToUtf8Bytes(request, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase });
        var header = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(header, body.Length);
        await client.WriteAsync(header);
        await client.WriteAsync(body);
        await client.FlushAsync();

        await client.ReadExactlyAsync(header);
        var length = BinaryPrimitives.ReadInt32LittleEndian(header);
        Assert(length is > 1 and < 1024 * 1024, "pipe response frame length is valid");
        var response = new byte[length];
        await client.ReadExactlyAsync(response);
        return JsonSerializer.Deserialize<BrowserBridgeReply>(response, JsonOptions)
            ?? throw new InvalidOperationException("The browser bridge returned an empty response.");
    }

    private static async Task<NamedPipeClientStream> ConnectPipeAsync()
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(5);
        while (DateTime.UtcNow < deadline)
        {
            var client = new NamedPipeClientStream(".", BrowserMessageServer.PipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
            try
            {
                await client.ConnectAsync(500);
                return client;
            }
            catch (TimeoutException)
            {
                client.Dispose();
                await Task.Delay(50);
            }
            catch (IOException)
            {
                client.Dispose();
                await Task.Delay(50);
            }
        }
        throw new TimeoutException("Could not connect to the BDM browser pipe.");
    }

    private static async Task<byte[]> ReadHttpBodyAsync(Stream stream, CancellationToken cancellationToken)
    {
        var header = new List<byte>();
        var buffer = new byte[1];
        while (header.Count < 16 * 1024)
        {
            await stream.ReadExactlyAsync(buffer, cancellationToken);
            header.Add(buffer[0]);
            var count = header.Count;
            if (count >= 4 && header[count - 4] == 13 && header[count - 3] == 10 && header[count - 2] == 13 && header[count - 1] == 10)
                break;
        }
        var text = Encoding.ASCII.GetString(header.ToArray());
        var contentLengthLine = text.Split("\r\n", StringSplitOptions.RemoveEmptyEntries)
            .FirstOrDefault(line => line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase));
        if (contentLengthLine is null || !int.TryParse(contentLengthLine.AsSpan("Content-Length:".Length).Trim(), out var length) || length is < 1 or > 1024 * 1024)
            throw new InvalidDataException("Invalid HTTP content length.");
        var body = new byte[length];
        await stream.ReadExactlyAsync(body, cancellationToken);
        return body;
    }

    private static async Task WriteHttpResponseAsync(Stream stream, byte[] body, CancellationToken cancellationToken)
    {
        var header = Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n");
        await stream.WriteAsync(header, cancellationToken);
        await stream.WriteAsync(body, cancellationToken);
        await stream.FlushAsync(cancellationToken);
    }

    private static byte[] BuildSingleFileWebSeedTorrent(byte[] content, string webSeedUri)
    {
        using var torrent = new MemoryStream();
        void WriteAscii(string value) => torrent.Write(Encoding.ASCII.GetBytes(value));

        var seedBytes = Encoding.UTF8.GetBytes(webSeedUri);
        WriteAscii($"d4:infod6:lengthi{content.Length}e4:name11:torrent.bin12:piece lengthi{content.Length}e6:pieces20:");
        torrent.Write(SHA1.HashData(content));
        WriteAscii("e8:url-listl");
        WriteAscii($"{seedBytes.Length}:");
        torrent.Write(seedBytes);
        WriteAscii("ee");
        return torrent.ToArray();
    }

    private static async Task AssertThrowsAsync<T>(Func<Task> action, string message) where T : Exception
    {
        try { await action(); }
        catch (T) { return; }
        throw new InvalidOperationException(message);
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private sealed class LocalSftpServer : IAsyncDisposable
    {
        private readonly Process _process;
        private readonly Task<string> _stdout;
        private readonly Task<string> _stderr;
        private readonly string _eventFile;

        private LocalSftpServer(Process process, Task<string> stdout, Task<string> stderr, int port, string eventFile)
        {
            _process = process;
            _stdout = stdout;
            _stderr = stderr;
            _eventFile = eventFile;
            Url = $"sftp://bdm-test@127.0.0.1:{port}/sftp.bin";
        }

        public string Url { get; }

        public async Task<string> ReadDiagnosticsAsync() =>
            File.Exists(_eventFile) ? await File.ReadAllTextAsync(_eventFile) : "no SSH/SFTP connection events were recorded";

        public static async Task<LocalSftpServer> StartAsync(string scriptPath, string root, string readyFile, string eventFile)
        {
            scriptPath = Path.GetFullPath(scriptPath);
            Assert(File.Exists(scriptPath), $"SFTP test server script exists: {scriptPath}");
            var startInfo = new ProcessStartInfo
            {
                FileName = "python",
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            startInfo.ArgumentList.Add(scriptPath);
            startInfo.ArgumentList.Add("--root");
            startInfo.ArgumentList.Add(Path.GetFullPath(root));
            startInfo.ArgumentList.Add("--ready-file");
            startInfo.ArgumentList.Add(Path.GetFullPath(readyFile));
            startInfo.ArgumentList.Add("--event-file");
            startInfo.ArgumentList.Add(Path.GetFullPath(eventFile));
            var process = Process.Start(startInfo) ?? throw new InvalidOperationException("Could not start the loopback SFTP test server.");
            var stdout = process.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync();
            try
            {
                var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(20);
                while (DateTime.UtcNow < deadline)
                {
                    if (process.HasExited)
                        throw new InvalidOperationException($"SFTP test server exited with code {process.ExitCode}: {await stderr} {await stdout}");
                    if (File.Exists(readyFile))
                    {
                        using var ready = JsonDocument.Parse(await File.ReadAllTextAsync(readyFile));
                        var port = ready.RootElement.GetProperty("port").GetInt32();
                        Assert(port is > 0 and <= 65535, $"SFTP test server announced a valid port: {port}");
                        return new LocalSftpServer(process, stdout, stderr, port, Path.GetFullPath(eventFile));
                    }
                    await Task.Delay(100);
                }
                throw new TimeoutException("SFTP test server did not publish its ready port within 20 seconds.");
            }
            catch
            {
                try
                {
                    if (!process.HasExited) process.Kill(entireProcessTree: true);
                    await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
                }
                catch (InvalidOperationException) { }
                catch (TimeoutException) { }
                process.Dispose();
                throw;
            }
        }

        public async ValueTask DisposeAsync()
        {
            if (!_process.HasExited)
            {
                try { _process.Kill(entireProcessTree: true); }
                catch (InvalidOperationException) { }
                try { await _process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5)); }
                catch (TimeoutException) { throw new InvalidOperationException("Loopback SFTP test server did not stop promptly."); }
            }
            try
            {
                await Task.WhenAll(_stdout, _stderr).WaitAsync(TimeSpan.FromSeconds(5));
            }
            catch (TimeoutException) { throw new InvalidOperationException("SFTP test server output streams did not close promptly."); }
            _process.Dispose();
        }
    }

    private sealed class LocalFtpServer : IAsyncDisposable
    {
        private readonly byte[] _content;
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource _stop = new();
        private readonly Task _serverTask;

        public LocalFtpServer(byte[] content)
        {
            _content = content;
            _listener.Start();
            var port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            Url = $"ftp://127.0.0.1:{port}/sample.bin";
            _serverTask = Task.Run(AcceptClientsAsync);
        }

        public string Url { get; }

        private async Task AcceptClientsAsync()
        {
            while (!_stop.IsCancellationRequested)
            {
                TcpClient client;
                try { client = await _listener.AcceptTcpClientAsync(_stop.Token); }
                catch (OperationCanceledException) { break; }
                catch (ObjectDisposedException) { break; }
                _ = HandleClientAsync(client, _stop.Token);
            }
        }

        private async Task HandleClientAsync(TcpClient client, CancellationToken cancellationToken)
        {
            using (client)
            using (var reader = new StreamReader(client.GetStream(), Encoding.ASCII, leaveOpen: true))
            using (var writer = new StreamWriter(client.GetStream(), Encoding.ASCII, leaveOpen: true) { NewLine = "\r\n", AutoFlush = true })
            {
                TcpListener? passive = null;
                var restartOffset = 0;
                try
                {
                    await writer.WriteLineAsync("220 BDM functional-check FTP server");
                    while (!cancellationToken.IsCancellationRequested)
                    {
                        var line = await reader.ReadLineAsync(cancellationToken);
                        if (line is null) break;
                        var split = line.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
                        var command = split[0].ToUpperInvariant();
                        switch (command)
                        {
                            case "USER": await writer.WriteLineAsync("331 Password required"); break;
                            case "PASS": await writer.WriteLineAsync("230 Login successful"); break;
                            case "SYST": await writer.WriteLineAsync("215 UNIX Type: L8"); break;
                            case "FEAT":
                                await writer.WriteLineAsync("211-Features");
                                await writer.WriteLineAsync(" SIZE");
                                await writer.WriteLineAsync(" MDTM");
                                await writer.WriteLineAsync("211 End");
                                break;
                            case "OPTS": await writer.WriteLineAsync("200 UTF8 enabled"); break;
                            case "TYPE": await writer.WriteLineAsync("200 Type set"); break;
                            case "PWD": await writer.WriteLineAsync("257 \"/\" is current directory"); break;
                            case "CWD": await writer.WriteLineAsync("250 Directory changed"); break;
                            case "NOOP": await writer.WriteLineAsync("200 OK"); break;
                            case "SIZE": await writer.WriteLineAsync($"213 {_content.Length}"); break;
                            case "MDTM": await writer.WriteLineAsync("213 20261219000000"); break;
                            case "REST":
                            {
                                if (split.Length > 1 && int.TryParse(split[1], out var offset)) restartOffset = Math.Clamp(offset, 0, _content.Length);
                                await writer.WriteLineAsync("350 Restart position accepted");
                                break;
                            }
                            case "EPSV":
                            case "PASV":
                            {
                                passive?.Stop();
                                passive = new TcpListener(IPAddress.Loopback, 0);
                                passive.Start();
                                var dataPort = ((IPEndPoint)passive.LocalEndpoint).Port;
                                if (command == "EPSV")
                                    await writer.WriteLineAsync($"229 Entering Extended Passive Mode (|||{dataPort}|)");
                                else
                                    await writer.WriteLineAsync($"227 Entering Passive Mode (127,0,0,1,{dataPort / 256},{dataPort % 256})");
                                break;
                            }
                            case "RETR":
                            {
                                if (passive is null)
                                {
                                    await writer.WriteLineAsync("425 Use EPSV or PASV first");
                                    break;
                                }
                                await writer.WriteLineAsync("150 Opening data connection");
                                using (var dataClient = await passive.AcceptTcpClientAsync(cancellationToken))
                                {
                                    var data = dataClient.GetStream();
                                    await data.WriteAsync(_content.AsMemory(restartOffset), cancellationToken);
                                    await data.FlushAsync(cancellationToken);
                                }
                                passive.Stop();
                                passive = null;
                                restartOffset = 0;
                                await writer.WriteLineAsync("226 Transfer complete");
                                break;
                            }
                            case "QUIT": await writer.WriteLineAsync("221 Goodbye"); return;
                            default: await writer.WriteLineAsync("200 OK"); break;
                        }
                    }
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
                catch (IOException) { }
                catch (ObjectDisposedException) { }
                finally { passive?.Stop(); }
            }
        }

        public async ValueTask DisposeAsync()
        {
            _stop.Cancel();
            _listener.Stop();
            try { await _serverTask.WaitAsync(TimeSpan.FromSeconds(3)); }
            catch (TimeoutException) { throw new InvalidOperationException("Local FTP server did not stop promptly."); }
            _stop.Dispose();
        }
    }

    private sealed class LocalFileServer : IAsyncDisposable
    {
        private readonly byte[] _content;
        private readonly TimeSpan _chunkDelay;
        private readonly TcpListener _listener;
        private readonly CancellationTokenSource _stop = new();
        private readonly Task _serverTask;

        public LocalFileServer(byte[] content, TimeSpan chunkDelay)
        {
            _content = content;
            _chunkDelay = chunkDelay;
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();
            var port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            Url = $"http://127.0.0.1:{port}/sample.bin";
            _serverTask = Task.Run(RunAsync);
        }

        public string Url { get; }

        private async Task RunAsync()
        {
            while (!_stop.IsCancellationRequested)
            {
                TcpClient client;
                try { client = await _listener.AcceptTcpClientAsync(_stop.Token); }
                catch (OperationCanceledException) { break; }
                catch (ObjectDisposedException) { break; }

                try
                {
                    using (client)
                    {
                        var stream = client.GetStream();
                        var request = await ReadRequestHeadersAsync(stream, _stop.Token);
                    var firstLine = request.Split("\r\n", StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? string.Empty;
                    var method = firstLine.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
                    var rangeLine = request.Split("\r\n", StringSplitOptions.RemoveEmptyEntries)
                        .FirstOrDefault(line => line.StartsWith("Range:", StringComparison.OrdinalIgnoreCase));

                    var start = 0;
                    var end = _content.Length - 1;
                    if (rangeLine is not null)
                    {
                        var range = rangeLine[(rangeLine.IndexOf(':') + 1)..].Trim();
                        if (range.StartsWith("bytes=", StringComparison.OrdinalIgnoreCase))
                        {
                            var parts = range[6..].Split('-', 2);
                            if (parts.Length == 2 && int.TryParse(parts[0], out var parsedStart) && parsedStart >= 0 && parsedStart < _content.Length)
                            {
                                start = parsedStart;
                                if (int.TryParse(parts[1], out var parsedEnd)) end = Math.Clamp(parsedEnd, start, _content.Length - 1);
                            }
                        }
                    }

                    var body = method?.Equals("HEAD", StringComparison.OrdinalIgnoreCase) == true
                        ? Array.Empty<byte>()
                        : _content.Skip(start).Take(end - start + 1).ToArray();
                    var status = rangeLine is null ? "200 OK" : "206 Partial Content";
                    var contentLength = method?.Equals("HEAD", StringComparison.OrdinalIgnoreCase) == true ? _content.Length : body.Length;
                    var headers = new StringBuilder()
                        .Append($"HTTP/1.1 {status}\r\n")
                        .Append("Content-Type: application/octet-stream\r\n")
                        .Append($"Content-Length: {contentLength}\r\n")
                        .Append("Accept-Ranges: bytes\r\n")
                        .Append("Connection: close\r\n");
                    if (rangeLine is not null && method?.Equals("HEAD", StringComparison.OrdinalIgnoreCase) != true)
                        headers.Append($"Content-Range: bytes {start}-{end}/{_content.Length}\r\n");
                    headers.Append("\r\n");
                    await stream.WriteAsync(Encoding.ASCII.GetBytes(headers.ToString()), _stop.Token);
                    for (var offset = 0; offset < body.Length; offset += 16 * 1024)
                    {
                        var count = Math.Min(16 * 1024, body.Length - offset);
                        await stream.WriteAsync(body.AsMemory(offset, count), _stop.Token);
                        await stream.FlushAsync(_stop.Token);
                        if (_chunkDelay > TimeSpan.Zero) await Task.Delay(_chunkDelay, _stop.Token);
                    }
                    }
                }
                catch (IOException) { }
                catch (OperationCanceledException) when (_stop.IsCancellationRequested) { break; }
            }
        }

        private static async Task<string> ReadRequestHeadersAsync(Stream stream, CancellationToken cancellationToken)
        {
            var bytes = new List<byte>();
            var one = new byte[1];
            while (bytes.Count < 16 * 1024)
            {
                await stream.ReadExactlyAsync(one, cancellationToken);
                bytes.Add(one[0]);
                var count = bytes.Count;
                if (count >= 4 && bytes[count - 4] == 13 && bytes[count - 3] == 10 && bytes[count - 2] == 13 && bytes[count - 1] == 10)
                    return Encoding.ASCII.GetString(bytes.ToArray());
            }
            throw new InvalidDataException("HTTP request headers exceed the test server limit.");
        }

        public async ValueTask DisposeAsync()
        {
            _stop.Cancel();
            _listener.Stop();
            try { await _serverTask.WaitAsync(TimeSpan.FromSeconds(3)); }
            catch (TimeoutException) { throw new InvalidOperationException("Local HTTP file server did not stop promptly."); }
            finally { _stop.Dispose(); }
        }
    }

    private const string RpcSecret = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";
}
