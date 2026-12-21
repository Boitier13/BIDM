using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.IO.Pipes;
using System.Security.Cryptography;
using System.Diagnostics;
using System.Runtime.InteropServices;
using BDM.Desktop;

internal static class Program
{
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int GetWindowText(IntPtr window, StringBuilder text, int maxCount);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(IntPtr window);

    private static async Task<int> Main(string[] args)
    {
        try
        {
            if (args.Contains("--test-xaml-probe", StringComparer.OrdinalIgnoreCase))
            {
                var probeDesktopPath = ReadArgument(args, "--desktop-path")
                    ?? throw new ArgumentException("--desktop-path is required for --test-xaml-probe.");
                await TestXamlProbeWindowAsync(probeDesktopPath);
                Console.WriteLine("The packaged BDM minimal XAML window is visible.");
                return 0;
            }
            if (args.Contains("--test-torrent-selection-ui", StringComparer.OrdinalIgnoreCase))
            {
                var torrentUiDesktopPath = ReadArgument(args, "--desktop-path")
                    ?? throw new ArgumentException("--desktop-path is required for --test-torrent-selection-ui.");
                var torrentUiScript = ReadArgument(args, "--ui-automation-script")
                    ?? throw new ArgumentException("--ui-automation-script is required for --test-torrent-selection-ui.");
                var torrentUiArtifactDirectory = ReadArgument(args, "--ui-artifact-directory")
                    ?? throw new ArgumentException("--ui-artifact-directory is required for --test-torrent-selection-ui.");
                await TestTorrentSelectionWinUiAsync(torrentUiDesktopPath, torrentUiScript, torrentUiArtifactDirectory);
                return 0;
            }

            TestDownloadOptions();
            TestTorrentMetainfoReader();
            await TestSettingsRoundTripAsync();
            await TestRpcClientAsync();
            await TestBrowserPipeAsync();
            var aria2Path = ReadArgument(args, "--aria2-path");
            var sftpServerPath = ReadArgument(args, "--sftp-server-path");
            var desktopPath = ReadArgument(args, "--desktop-path");
            var browserHostPath = ReadArgument(args, "--browser-host-path");
            var extensionBackgroundPath = ReadArgument(args, "--edge-background-path");
            var chromeBackgroundPath = ReadArgument(args, "--chrome-background-path");
            var firefoxBackgroundPath = ReadArgument(args, "--firefox-background-path");
            var extensionHarnessPath = ReadArgument(args, "--extension-harness-path");
            var edgeBrowserPath = ReadArgument(args, "--edge-browser-path");
            var edgeExtensionPath = ReadArgument(args, "--edge-extension-path");
            var chromeBrowserPath = ReadArgument(args, "--chrome-browser-path");
            var chromeExtensionPath = ReadArgument(args, "--chrome-extension-path");
            var realEdgeHarnessPath = ReadArgument(args, "--real-edge-harness-path");
            var uiAutomationScript = ReadArgument(args, "--ui-automation-script");
            var uiArtifactDirectory = ReadArgument(args, "--ui-artifact-directory");
            if (!string.IsNullOrWhiteSpace(desktopPath) && !string.IsNullOrWhiteSpace(browserHostPath) &&
                !string.IsNullOrWhiteSpace(extensionBackgroundPath) && !string.IsNullOrWhiteSpace(chromeBackgroundPath) &&
                !string.IsNullOrWhiteSpace(firefoxBackgroundPath) && !string.IsNullOrWhiteSpace(extensionHarnessPath))
            {
                if (args.Contains("--test-live-desktop", StringComparer.OrdinalIgnoreCase))
                    await TestPublishedBrowserFlowAsync(desktopPath, browserHostPath, extensionBackgroundPath, extensionHarnessPath);
                else
                {
                    await TestPackagedBrowserBridgeAsync("Edge", "chrome", desktopPath, browserHostPath, extensionBackgroundPath, extensionHarnessPath);
                    await TestPackagedBrowserBridgeAsync("Chrome", "chrome", desktopPath, browserHostPath, chromeBackgroundPath, extensionHarnessPath);
                    await TestPackagedBrowserBridgeAsync("Firefox", "browser", desktopPath, browserHostPath, firefoxBackgroundPath, extensionHarnessPath);
                }

                if (!string.IsNullOrWhiteSpace(edgeBrowserPath) && !string.IsNullOrWhiteSpace(edgeExtensionPath) && !string.IsNullOrWhiteSpace(realEdgeHarnessPath))
                    await TestRealBrowserFlowAsync("Microsoft Edge", "edge", edgeBrowserPath, edgeExtensionPath, browserHostPath, realEdgeHarnessPath, desktopPath,
                        uiAutomationScript, uiArtifactDirectory, verifyRestore: false);
                else
                    Console.WriteLine("Real Microsoft Edge/native-messaging check skipped (Edge paths were not supplied).");

                if (!string.IsNullOrWhiteSpace(chromeBrowserPath) && !string.IsNullOrWhiteSpace(chromeExtensionPath) && !string.IsNullOrWhiteSpace(realEdgeHarnessPath))
                    await TestRealBrowserFlowAsync("Google Chrome", "chrome", chromeBrowserPath, chromeExtensionPath, browserHostPath, realEdgeHarnessPath, desktopPath,
                        uiAutomationScript: null, uiArtifactDirectory: uiArtifactDirectory, verifyRestore: false);
                else
                    Console.WriteLine("Real Google Chrome/native-messaging check skipped (Chrome paths were not supplied).");
            }
            else
                Console.WriteLine("Packaged browser bridge check skipped (package paths not supplied).");

            if (!string.IsNullOrWhiteSpace(aria2Path) && !args.Contains("--test-live-desktop", StringComparer.OrdinalIgnoreCase))
                await TestRealAria2DownloadAsync(aria2Path, sftpServerPath);
            else if (args.Contains("--test-live-desktop", StringComparer.OrdinalIgnoreCase))
                Console.WriteLine("Full aria2 protocol suite skipped in live-desktop-only mode; the live Edge→BDM transfer is still exercised above.");
            else
                Console.WriteLine("Real aria2 transfer skipped (no --aria2-path supplied).");

            Console.WriteLine("All BDM functional checks passed.");
            return 0;
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine($"Functional check failed: {exception}");
            return 1;
        }
    }

    private static async Task TestTorrentSelectionWinUiAsync(string desktopPath, string uiAutomationScript, string uiArtifactDirectory)
    {
        desktopPath = Path.GetFullPath(desktopPath);
        uiAutomationScript = Path.GetFullPath(uiAutomationScript);
        uiArtifactDirectory = Path.GetFullPath(uiArtifactDirectory);
        Assert(File.Exists(desktopPath), $"Packaged BDM exists for torrent-selection UI check: {desktopPath}");
        Assert(File.Exists(uiAutomationScript), $"WinUI automation script exists: {uiAutomationScript}");

        var root = Path.Combine(Path.GetTempPath(), "BDM.TorrentSelectionUI", Guid.NewGuid().ToString("N"));
        var profile = Path.Combine(root, "profile");
        var torrentPath = Path.Combine(root, "multi-file-ui.torrent");
        Process? desktop = null;
        try
        {
            Directory.CreateDirectory(profile);
            var torrent = BuildMultiFileTorrent(new byte[] { 1, 2, 3, 4 }, new byte[] { 5, 6, 7 }, "http://127.0.0.1:1/announce");
            await File.WriteAllBytesAsync(torrentPath, torrent);
            await StopPublishedDesktopAsync(desktopPath);
            var startInfo = new ProcessStartInfo
            {
                FileName = desktopPath,
                WorkingDirectory = Path.GetDirectoryName(desktopPath)!,
                UseShellExecute = false,
            };
            startInfo.Environment["BDM_PROFILE_ROOT"] = profile;
            startInfo.Environment["BDM_UI_AUTOMATION_TORRENT_PATH"] = torrentPath;
            desktop = Process.Start(startInfo) ?? throw new InvalidOperationException("Could not start BDM for the torrent-selection UI validation.");
            var startupLogPath = Path.Combine(profile, "BDM", "logs", "desktop-startup.log");
            var title = await WaitForVisibleMainWindowAsync(desktop, startupLogPath, TimeSpan.FromSeconds(30));
            Assert(title.Contains("BDM", StringComparison.OrdinalIgnoreCase), $"visible BDM window is ready for torrent selection: '{title}'");
            await WaitForBrowserPipeReadyAsync(TimeSpan.FromSeconds(30));
            await RunUiAutomationScriptAsync(uiAutomationScript, desktop.Id, "torrent-ui-test.bin", Path.Combine(root, "downloads"), torrentPath, uiArtifactDirectory,
                afterRestore: false, torrentDialogOnly: true);
            Console.WriteLine("PASS: live WinUI multi-file torrent dialog rendered, default selection and recalculated summary verified.");
        }
        finally
        {
            if (desktop is { HasExited: false })
            {
                try { desktop.Kill(entireProcessTree: true); }
                catch (InvalidOperationException) { }
                try { await desktop.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5)); }
                catch (TimeoutException) { }
            }
            desktop?.Dispose();
            try { Directory.Delete(root, recursive: true); }
            catch (DirectoryNotFoundException) { }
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

        var torrentOptions = new DownloadOptions
        {
            BitTorrentMaxPeers = 1_200,
            BitTorrentSeedRatio = 2.5,
        }.ToAria2Options();
        Assert(torrentOptions["bt-max-peers"] == "1000", "BitTorrent peer limit is safely clamped");
        Assert(torrentOptions["seed-ratio"] == "2.5", "BitTorrent seed ratio uses invariant aria2 formatting");
        Assert(!new DownloadOptions { BitTorrentSeedRatio = double.NaN }.ToAria2Options().ContainsKey("seed-ratio"), "invalid BitTorrent ratios are omitted");
        var selection = new DownloadOptions { SelectedTorrentFiles = "3,2,2" }.ToAria2Options();
        Assert(selection["select-file"] == "2,3", "selected torrent file indices are de-duplicated and ordered");
        var rejectedSelection = false;
        try { _ = new DownloadOptions { SelectedTorrentFiles = "0,not-an-index" }.ToAria2Options(); }
        catch (ArgumentException) { rejectedSelection = true; }
        Assert(rejectedSelection, "invalid torrent file selections are rejected instead of silently downloading every file");
    }

    private static void TestTorrentMetainfoReader()
    {
        var encoded = BuildMultiFileTorrent([1, 2, 3], [4, 5], "http://tracker.invalid/announce");
        var files = TorrentMetainfoReader.ReadMultiFileEntries(encoded);
        Assert(files.Count == 2, "multi-file torrent metadata exposes both files");
        Assert(files[0] == new TorrentFileDescriptor(1, "multi-root/first.bin", 3), "first torrent path and one-based aria2 index are parsed");
        Assert(files[1] == new TorrentFileDescriptor(2, "multi-root/second.bin", 2), "second torrent path and one-based aria2 index are parsed");

        var singleFile = Encoding.ASCII.GetBytes("d4:infod4:name6:single12:piece lengthi16384e6:pieces20:abcdefghijklmnopqrstee");
        Assert(TorrentMetainfoReader.ReadMultiFileEntries(singleFile).Count == 0, "single-file torrents skip the selection UI");
        var rejected = false;
        try { _ = TorrentMetainfoReader.ReadMultiFileEntries(Encoding.ASCII.GetBytes("d4:infod5:filesld6:lengthi-1e4:pathl1:xeeeee")); }
        catch (InvalidDataException) { rejected = true; }
        Assert(rejected, "malformed multi-file torrent metadata is rejected before selection");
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

            var previousProfileRoot = Environment.GetEnvironmentVariable("BDM_PROFILE_ROOT");
            try
            {
                Environment.SetEnvironmentVariable("BDM_PROFILE_ROOT", directory);
                Assert(BdmSettings.LocalDataDirectory == Path.GetFullPath(directory), "the isolated BDM profile root is honored");
                var profileStore = new SettingsStore();
                await profileStore.SaveAsync(new BdmSettings { DownloadDirectory = Path.Combine(directory, "profile-downloads") });
                Assert(File.Exists(Path.Combine(directory, "BDM", "config", "settings.json")), "default settings storage uses the isolated BDM profile root");
            }
            finally
            {
                Environment.SetEnvironmentVariable("BDM_PROFILE_ROOT", previousProfileRoot);
            }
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
            EnableDht = false,
            EnablePeerExchange = false,
            EnableLocalPeerDiscovery = false,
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

            await using (var tracker = new LocalBitTorrentTracker())
            {
                var peerSeedDirectory = Path.Combine(root, "peer-seed");
                var peerDownloadDirectory = Path.Combine(downloadDirectory, "peer-to-peer");
                Directory.CreateDirectory(peerSeedDirectory);
                await File.WriteAllBytesAsync(Path.Combine(peerSeedDirectory, "peer-to-peer.bin"), expected);
                var peerTorrent = BuildSingleFileTorrent(expected, "peer-to-peer.bin", tracker.Url);
                var peerTorrentPath = Path.Combine(root, "peer-to-peer.torrent");
                await File.WriteAllBytesAsync(peerTorrentPath, peerTorrent);
                var peerPort = ReserveTcpPort();
                await using var seeder = await LocalTorrentSeeder.StartAsync(aria2Path, peerTorrentPath, peerSeedDirectory, peerPort, tracker);

                var peerDirectory = Path.Combine(downloadDirectory, "peer-to-peer-client");
                await service.AddTorrentAsync(peerTorrent, "local-peer.torrent", peerDirectory, new DownloadOptions(), startPaused: false);
                deadline = DateTime.UtcNow + TimeSpan.FromSeconds(60);
                DownloadItem? peerItem = null;
                while (DateTime.UtcNow < deadline)
                {
                    await service.RefreshAsync();
                    peerItem = service.Items.SingleOrDefault(candidate => candidate.Name == "peer-to-peer.bin");
                    if (peerItem?.Status == "Erreur") throw new InvalidOperationException($"aria2 reported a peer-to-peer torrent error: {peerItem.ErrorMessage}");
                    if (peerItem is { Progress: 100 } && File.Exists(peerItem.TargetPath)) break;
                    await Task.Delay(150);
                }
                var peerDiagnostics = string.Join(", ", service.Items.Select(candidate => candidate.Name + "[" + candidate.Source + "]=" + candidate.Status + ":" + candidate.Progress + "%:" + candidate.TargetPath + ":" + candidate.ErrorMessage));
                Assert(peerItem?.Progress == 100, $"aria2 completes a tracker-discovered peer-to-peer transfer without a web seed; tracker peer offers={tracker.PeerOffers}; current tasks: {peerDiagnostics}");
                Assert(tracker.PeerOffers > 0, $"the local BitTorrent tracker supplied the independent seeder to the client; offers={tracker.PeerOffers}");
                Assert((await File.ReadAllBytesAsync(peerItem!.TargetPath)).SequenceEqual(expected), "peer-to-peer torrent bytes match all advertised piece hashes");
                await service.RemoveAsync(peerItem);
            }

            await using (var selectionTracker = new LocalBitTorrentTracker())
            {
                var firstBytes = Enumerable.Range(0, 16 * 1024).Select(index => (byte)(index % 251)).ToArray();
                var selectedBytes = new byte[] { 21, 22, 23, 24 };
                var multiTorrent = BuildMultiFileTorrent(firstBytes, selectedBytes, selectionTracker.Url);
                var multiTorrentPath = Path.Combine(root, "multi-file.torrent");
                await File.WriteAllBytesAsync(multiTorrentPath, multiTorrent);
                var seedRoot = Path.Combine(root, "multi-file-seed", "multi-root");
                Directory.CreateDirectory(seedRoot);
                await File.WriteAllBytesAsync(Path.Combine(seedRoot, "first.bin"), firstBytes);
                await File.WriteAllBytesAsync(Path.Combine(seedRoot, "second.bin"), selectedBytes);
                var seedPort = ReserveTcpPort();
                await using var multiSeeder = await LocalTorrentSeeder.StartAsync(
                    aria2Path, multiTorrentPath, Path.GetDirectoryName(seedRoot)!, seedPort, selectionTracker);

                var multiDownloadRoot = Path.Combine(downloadDirectory, "selected-torrent-files");
                var existingGids = service.Items.Select(item => item.EngineId).Where(gid => gid is not null).ToHashSet(StringComparer.OrdinalIgnoreCase);
                await service.AddTorrentAsync(multiTorrent, "multi-file.torrent", multiDownloadRoot,
                    new DownloadOptions { SelectedTorrentFiles = "2", BitTorrentMaxPeers = 20, BitTorrentSeedRatio = 1 }, startPaused: false);
                var selectedPath = Path.Combine(multiDownloadRoot, "multi-root", "second.bin");
                var unselectedPath = Path.Combine(multiDownloadRoot, "multi-root", "first.bin");
                deadline = DateTime.UtcNow + TimeSpan.FromSeconds(60);
                DownloadItem? selectedTorrent = null;
                while (DateTime.UtcNow < deadline)
                {
                    await service.RefreshAsync();
                    selectedTorrent = service.Items.FirstOrDefault(item => item.EngineId is not null && !existingGids.Contains(item.EngineId));
                    if (selectedTorrent?.Status == "Erreur")
                        throw new InvalidOperationException($"aria2 reported a selected-file torrent error: {selectedTorrent.ErrorMessage}");
                    if (selectedTorrent is { Progress: 100 } && File.Exists(selectedPath) && new FileInfo(selectedPath).Length == selectedBytes.Length) break;
                    await Task.Delay(150);
                }
                Assert(selectedTorrent is { Progress: 100 } && File.Exists(selectedPath) && new FileInfo(selectedPath).Length == selectedBytes.Length,
                    $"aria2 completed the selected second torrent file; item={selectedTorrent?.Status}/{selectedTorrent?.Progress}, path={selectedPath}");
                Assert(selectedTorrent is not null, "aria2 exposes the selected multi-file torrent in its live queue");
                await service.RemoveAsync(selectedTorrent!); // Stop seeding before reading; aria2 may keep the completed file handle open.
                byte[]? selectedContent = null;
                deadline = DateTime.UtcNow + TimeSpan.FromSeconds(5);
                while (DateTime.UtcNow < deadline)
                {
                    try { selectedContent = await File.ReadAllBytesAsync(selectedPath); break; }
                    catch (IOException) { await Task.Delay(100); }
                }
                Assert(selectedContent is not null && selectedContent.SequenceEqual(selectedBytes),
                    $"selected multi-file torrent payload matches its advertised piece data; expected={Convert.ToHexString(selectedBytes)}, actual={(selectedContent is null ? "unreadable" : Convert.ToHexString(selectedContent))}");
                Assert(!File.Exists(unselectedPath) || new FileInfo(unselectedPath).Length == 0,
                    "unselected torrent file content is not downloaded (aria2 may leave an empty placeholder)");
                Assert(selectionTracker.PeerOffers > 0, "the selected-file torrent was retrieved from the controlled BitTorrent peer");
            }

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
            var minimumCompletedResults = sftpServer is null ? 4 : 5;
            Assert(cleared == completedBeforeClear && completedBeforeClear >= minimumCompletedResults, "clear-completed removes all completed protocol test results");
            var clearSnapshotDeadline = DateTime.UtcNow + TimeSpan.FromSeconds(5);
            while (service.Items.Count > 0 && DateTime.UtcNow < clearSnapshotDeadline)
            {
                await Task.Delay(100);
                await service.RefreshAsync();
            }
            Assert(service.Items.Count == 0, $"cleared downloads disappear from the service snapshot; remaining: {string.Join(", ", service.Items.Select(item => $"{item.Name} [{item.EngineId}] {item.Status}"))}");
            await service.SaveSessionAsync();
            Console.WriteLine(sftpServer is null
                ? "Real aria2 HTTP, FTP, Metalink, torrent web-seed and tracker-discovered peer-to-peer downloads, pause/resume, cancellation and history clearing passed; SFTP was skipped."
                : "Real aria2 HTTP, FTP, SFTP, Metalink, torrent web-seed and tracker-discovered peer-to-peer downloads, pause/resume, cancellation and history clearing passed.");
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

    private static async Task TestPackagedBrowserBridgeAsync(string browserName, string apiNamespace, string desktopPath, string browserHostPath, string extensionBackgroundPath, string extensionHarnessPath)
    {
        desktopPath = Path.GetFullPath(desktopPath);
        browserHostPath = Path.GetFullPath(browserHostPath);
        extensionBackgroundPath = Path.GetFullPath(extensionBackgroundPath);
        extensionHarnessPath = Path.GetFullPath(extensionHarnessPath);
        Assert(File.Exists(desktopPath), $"published WinUI app exists: {desktopPath}");
        Assert(File.Exists(browserHostPath), $"published Native Messaging host exists: {browserHostPath}");
        Assert(File.Exists(extensionBackgroundPath), $"packaged {browserName} extension worker exists: {extensionBackgroundPath}");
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
            startInfo.ArgumentList.Add(apiNamespace);
            node = Process.Start(startInfo) ?? throw new InvalidOperationException($"Could not start the {browserName} browser bridge integration harness.");
            var stdoutTask = node.StandardOutput.ReadToEndAsync();
            var stderrTask = node.StandardError.ReadToEndAsync();
            try { await node.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(15)); }
            catch (TimeoutException)
            {
                try { node.Kill(entireProcessTree: true); }
                catch (InvalidOperationException) { }
                throw new TimeoutException($"The packaged {browserName} extension/native messaging bridge timed out.");
            }
            var output = await stdoutTask;
            var errorOutput = await stderrTask;
            Assert(node.ExitCode == 0, $"extension-to-native-host bridge succeeded: {errorOutput} {output}");
            using (var result = JsonDocument.Parse(output))
                Assert(result.RootElement.GetProperty("ok").GetBoolean(), "extension request reached the BDM named pipe");
            Assert(receivedUrl == "https://example.invalid/bdm-bridge-check.bin", "the original URL arrives unchanged at the BDM bridge");
            Console.WriteLine($"Packaged {browserName} extension ({apiNamespace} API) → Native Messaging host → BDM named-pipe request/acknowledgment passed.");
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

    private static async Task TestRealBrowserFlowAsync(string browserName, string browserKind, string edgeBrowserPath, string edgeExtensionPath, string browserHostPath, string harnessPath, string desktopPath,
        string? uiAutomationScript, string? uiArtifactDirectory, bool verifyRestore)
    {
        edgeBrowserPath = Path.GetFullPath(edgeBrowserPath);
        edgeExtensionPath = Path.GetFullPath(edgeExtensionPath);
        browserHostPath = Path.GetFullPath(browserHostPath);
        harnessPath = Path.GetFullPath(harnessPath);
        desktopPath = Path.GetFullPath(desktopPath);
        Assert(File.Exists(edgeBrowserPath), $"{browserName} executable exists: {edgeBrowserPath}");
        Assert(Directory.Exists(edgeExtensionPath), $"Published {browserName} extension directory exists: {edgeExtensionPath}");
        Assert(File.Exists(browserHostPath), $"Published Native Messaging host exists: {browserHostPath}");
        Assert(File.Exists(harnessPath), $"Real {browserName} integration harness exists: {harnessPath}");
        Assert(File.Exists(desktopPath), $"Published WinUI app exists for real {browserName} end-to-end flow: {desktopPath}");

        var root = Path.Combine(Path.GetTempPath(), $"BDM.Real{browserKind}LiveFlow", Guid.NewGuid().ToString("N"));
        var profile = Path.Combine(root, "profile");
        var downloads = Path.Combine(root, "downloads");
        var settingsPath = Path.Combine(profile, "BDM", "config", "settings.json");
        var manifest = Path.Combine(root, "native-host.json");
        var content = new byte[8 * 1024 * 1024];
        new Random(9341).NextBytes(content);
        LocalFileServer? httpServer = null;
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
            httpServer = new LocalFileServer(content, TimeSpan.FromMilliseconds(100));

            await StopPublishedDesktopAsync(desktopPath);
            var desktopStartInfo = new ProcessStartInfo
            {
                FileName = desktopPath,
                WorkingDirectory = Path.GetDirectoryName(desktopPath)!,
                UseShellExecute = false,
            };
            desktopStartInfo.Environment["BDM_PROFILE_ROOT"] = profile;
            desktopProcess = Process.Start(desktopStartInfo) ?? throw new InvalidOperationException($"Could not start BDM for the real {browserName} end-to-end flow.");
            var startupLogPath = Path.Combine(profile, "BDM", "logs", "desktop-startup.log");
            var windowTitle = await WaitForVisibleMainWindowAsync(desktopProcess, startupLogPath, TimeSpan.FromSeconds(30));
            Assert(windowTitle.Contains("BDM", StringComparison.OrdinalIgnoreCase), $"real BDM window is visible before launching {browserName}; title='{windowTitle}'");
            await WaitForBrowserPipeReadyAsync(TimeSpan.FromSeconds(30));

            Console.WriteLine($"Real {browserName} E2E: visible BDM window '{windowTitle}', configured download folder '{downloads}', source '{httpServer.Url}'.");
            Directory.CreateDirectory(Path.GetDirectoryName(manifest)!);
            var startInfo = new ProcessStartInfo
            {
                FileName = "node",
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            startInfo.ArgumentList.Add(harnessPath);
            startInfo.ArgumentList.Add(edgeBrowserPath);
            startInfo.ArgumentList.Add(edgeExtensionPath);
            startInfo.ArgumentList.Add(browserHostPath);
            startInfo.ArgumentList.Add(Path.Combine(root, $"{browserKind}-profile"));
            startInfo.ArgumentList.Add(manifest);
            startInfo.ArgumentList.Add(httpServer.Url);
            startInfo.ArgumentList.Add(browserKind);
            node = Process.Start(startInfo) ?? throw new InvalidOperationException($"Could not start the real {browserName} end-to-end harness.");
            var stdoutTask = node.StandardOutput.ReadToEndAsync();
            var stderrTask = node.StandardError.ReadToEndAsync();
            try { await node.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(120)); }
            catch (TimeoutException)
            {
                try { node.Kill(entireProcessTree: true); }
                catch (InvalidOperationException) { }
                throw new TimeoutException($"The real {browserName} → Native Messaging host → live BDM flow timed out.");
            }

            var output = await stdoutTask;
            var errorOutput = await stderrTask;
            Assert(node.ExitCode == 0, $"real {browserName} submitted the request to live BDM: {errorOutput} {output}");
            using (var result = JsonDocument.Parse(output))
            {
                Assert(result.RootElement.GetProperty("ok").GetBoolean(), $"real {browserName} received an accepted response from live BDM");
                Console.WriteLine($"Real {browserName} response: {result.RootElement.GetProperty("message").GetString()}");
            }

            var downloadName = Path.GetFileName(new Uri(httpServer.Url).AbsolutePath);
            if (!string.IsNullOrWhiteSpace(uiAutomationScript) && !string.IsNullOrWhiteSpace(uiArtifactDirectory))
                await RunUiAutomationScriptAsync(uiAutomationScript, desktopProcess.Id, downloadName, downloads, null,
                    Path.Combine(uiArtifactDirectory, "standard"), afterRestore: false);
            else
                Console.WriteLine("Visual UIA journey skipped (no --ui-automation-script and --ui-artifact-directory supplied).");

            var downloadedPath = Path.Combine(downloads, downloadName);
            if (!verifyRestore)
            {
                var directDeadline = DateTime.UtcNow + TimeSpan.FromSeconds(90);
                while (DateTime.UtcNow < directDeadline)
                {
                    try
                    {
                        if (File.Exists(downloadedPath) &&
                            (await File.ReadAllBytesAsync(downloadedPath)).SequenceEqual(content))
                        {
                            Console.WriteLine($"PASS: real {browserName} submitted a direct download to live BDM; exact file content verified.");
                            return;
                        }
                    }
                    catch (IOException) { }
                    await Task.Delay(100);
                }
                throw new TimeoutException($"Real {browserName} did not complete the expected direct download: {downloadedPath}.");
            }

            Console.WriteLine("PASS: UIA journey completed; closing BDM now to test saved-session restoration.");
            await StopPublishedDesktopAsync(desktopPath);
            Console.WriteLine("PASS: BDM closed cleanly after the visual journey.");
            desktopProcess.Dispose();
            desktopProcess = null;

            var aria2SessionPath = Path.Combine(profile, "BDM", "session", "aria2.session");
            Assert(File.Exists(aria2SessionPath), $"BDM saved an aria2 session before exiting: {aria2SessionPath}");
            var savedSession = await File.ReadAllTextAsync(aria2SessionPath);
            Assert(savedSession.Contains(httpServer.Url, StringComparison.Ordinal), $"the active {browserName}-submitted URL is present in the saved aria2 session");
            Console.WriteLine($"PASS: closing BDM saved the in-progress {browserName} download for session restoration.");

            var restoredStartInfo = new ProcessStartInfo
            {
                FileName = desktopPath,
                WorkingDirectory = Path.GetDirectoryName(desktopPath)!,
                UseShellExecute = false,
            };
            restoredStartInfo.Environment["BDM_PROFILE_ROOT"] = profile;
            Console.WriteLine($"Restarting BDM for {browserName} session restoration from the saved profile.");
            desktopProcess = Process.Start(restoredStartInfo) ?? throw new InvalidOperationException("Could not restart BDM to validate session restoration.");
            Console.WriteLine($"Started restored BDM process {desktopProcess.Id}; waiting for the visible window.");
            var restoredTitle = await WaitForVisibleMainWindowAsync(desktopProcess, startupLogPath, TimeSpan.FromSeconds(30));
            Assert(restoredTitle.Contains("BDM", StringComparison.OrdinalIgnoreCase), "the BDM window is visible after restarting with the saved profile");
            Console.WriteLine($"Restored BDM window is visible: '{restoredTitle}'. Waiting for its browser pipe.");
            await WaitForBrowserPipeReadyAsync(TimeSpan.FromSeconds(30));
            Console.WriteLine("PASS: BDM main window and browser pipe are ready after restart; the restored transfer is verified against the exact source bytes below.");

            var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(60);
            while (DateTime.UtcNow < deadline)
            {
                try
                {
                    if (File.Exists(downloadedPath) && new FileInfo(downloadedPath).Length == content.Length) break;
                }
                catch (IOException) { }
                await Task.Delay(100);
            }
            Assert(File.Exists(downloadedPath) && new FileInfo(downloadedPath).Length == content.Length,
                $"aria2 resumed the in-progress {browserName} transfer after BDM restart into the configured folder: {downloadedPath}; desktop log: {(File.Exists(startupLogPath) ? await File.ReadAllTextAsync(startupLogPath) : "missing")}");
            var verifiedBytes = false;
            var verifyDeadline = DateTime.UtcNow + TimeSpan.FromSeconds(60);
            while (DateTime.UtcNow < verifyDeadline)
            {
                try
                {
                    if ((await File.ReadAllBytesAsync(downloadedPath)).SequenceEqual(content))
                    {
                        verifiedBytes = true;
                        break;
                    }
                }
                catch (IOException) { }
                await Task.Delay(100);
            }
            Assert(verifiedBytes, $"resumed real {browserName} → live BDM transfer bytes match the HTTP source exactly after aria2 releases the destination file");
            Console.WriteLine($"PASS: real {browserName} → live BDM transfer survived a clean BDM restart; configured folder and exact file content verified.");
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
            if (httpServer is not null) await httpServer.DisposeAsync();
            try { Directory.Delete(root, recursive: true); }
            catch (DirectoryNotFoundException) { }
        }
    }

    private static async Task RunUiAutomationScriptAsync(string scriptPath, int processId, string downloadName, string downloadFolder,
        string? torrentPath, string outputDirectory, bool afterRestore, bool torrentDialogOnly = false)
    {
        scriptPath = Path.GetFullPath(scriptPath);
        Assert(File.Exists(scriptPath), $"Windows UI automation script exists: {scriptPath}");
        if (Directory.Exists(outputDirectory)) Directory.Delete(outputDirectory, recursive: true);
        Directory.CreateDirectory(outputDirectory);
        var expectedScreenshots = afterRestore
            ? new[] { "08-session-restored.png" }
            : torrentDialogOnly
                ? new[] { "07-torrent-file-selection.png", "07-torrent-file-selection-updated.png" }
                : new[]
                {
                    "01-home-active.png", "02-filter-active.png", "03-download-paused.png",
                    "04-queue.png", "05-search-empty.png", "06-settings.png",
                };
        var startInfo = new ProcessStartInfo
        {
            FileName = "powershell.exe",
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        startInfo.ArgumentList.Add("-NoProfile");
        startInfo.ArgumentList.Add("-ExecutionPolicy");
        startInfo.ArgumentList.Add("Bypass");
        startInfo.ArgumentList.Add("-File");
        startInfo.ArgumentList.Add(scriptPath);
        startInfo.ArgumentList.Add("-ProcessId");
        startInfo.ArgumentList.Add(processId.ToString(CultureInfo.InvariantCulture));
        startInfo.ArgumentList.Add("-DownloadName");
        startInfo.ArgumentList.Add(downloadName);
        startInfo.ArgumentList.Add("-DownloadFolder");
        startInfo.ArgumentList.Add(downloadFolder);
        if (!string.IsNullOrWhiteSpace(torrentPath))
        {
            startInfo.ArgumentList.Add("-TorrentPath");
            startInfo.ArgumentList.Add(torrentPath);
        }
        startInfo.ArgumentList.Add("-OutputDirectory");
        startInfo.ArgumentList.Add(outputDirectory);
        if (afterRestore) startInfo.ArgumentList.Add("-AfterRestore");
        if (torrentDialogOnly) startInfo.ArgumentList.Add("-TorrentDialogOnly");

        using var process = Process.Start(startInfo) ?? throw new InvalidOperationException("Could not start Windows UI Automation for BDM.");
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(120);
        while (DateTime.UtcNow < deadline)
        {
            if (process.HasExited)
            {
                var failurePath = Path.Combine(outputDirectory, "uia-error.txt");
                var failureDetails = File.Exists(failurePath) ? $" Details: {File.ReadAllText(failurePath)}" : string.Empty;
                Assert(process.ExitCode == 0, $"Windows UI Automation exited with code {process.ExitCode}.{failureDetails}");
                Assert(AllUiScreenshotsExist(), "Windows UI Automation exited successfully and produced every required screenshot.");
                Console.WriteLine($"PASS: BDM visual UIA journey completed (restored={afterRestore}); captured {expectedScreenshots.Length} screenshot(s).");
                return;
            }
            if (AllUiScreenshotsExist())
            {
                Console.WriteLine($"PASS: BDM visual UIA assertions completed and produced {expectedScreenshots.Length} screenshot(s); dismissing the modal test window.");
                try { process.Kill(entireProcessTree: true); }
                catch (InvalidOperationException) { }
                return;
            }
            await Task.Delay(100);
        }

        bool AllUiScreenshotsExist() => expectedScreenshots.All(name =>
        {
            var path = Path.Combine(outputDirectory, name);
            return File.Exists(path) && new FileInfo(path).Length > 0;
        });

        if (!process.HasExited)
        {
            try { process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) { }
        }
        throw new TimeoutException($"Visual UI Automation for BDM did not complete within 120 seconds: {string.Join(", ", expectedScreenshots)}.");
    }

    private static async Task WaitForBrowserPipeReadyAsync(TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            try
            {
                await using var pipe = new NamedPipeClientStream(".", BrowserMessageServer.PipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
                await pipe.ConnectAsync(250);
                return;
            }
            catch (TimeoutException) { }
            catch (IOException) { }
            await Task.Delay(100);
        }
        throw new TimeoutException($"The live BDM browser named pipe did not become ready within {timeout}.");
    }

    private static async Task TestXamlProbeWindowAsync(string desktopPath)
    {
        desktopPath = Path.GetFullPath(desktopPath);
        Assert(File.Exists(desktopPath), $"published BDM app exists for the minimal XAML probe: {desktopPath}");
        var root = Path.Combine(Path.GetTempPath(), "BDM.XamlProbe", Guid.NewGuid().ToString("N"));
        var profile = Path.Combine(root, "profile");
        var startupLogPath = Path.Combine(profile, "BDM", "logs", "desktop-startup.log");
        Process? desktopProcess = null;
        try
        {
            Directory.CreateDirectory(profile);
            var startInfo = new ProcessStartInfo
            {
                FileName = desktopPath,
                WorkingDirectory = Path.GetDirectoryName(desktopPath)!,
                UseShellExecute = false,
            };
            startInfo.Environment["BDM_PROFILE_ROOT"] = profile;
            startInfo.Environment["BDM_XAML_PROBE"] = "1";
            Console.WriteLine($"Starting packaged BDM minimal-XAML mode: sessionId={Process.GetCurrentProcess().SessionId}, userInteractive={Environment.UserInteractive}, profile={profile}.");
            desktopProcess = Process.Start(startInfo) ?? throw new InvalidOperationException("Could not start BDM in minimal-XAML mode.");
            var title = await WaitForVisibleMainWindowAsync(desktopProcess, startupLogPath, TimeSpan.FromSeconds(20));
            Assert(title == "BDM XAML Probe", $"minimal runtime-XAML window is the visible window; actual title='{title}'");
            var probeLog = File.Exists(startupLogPath) ? await File.ReadAllTextAsync(startupLogPath) : "No startup log was written.";
            Console.WriteLine($"Minimal XAML probe startup diagnostics: {probeLog}");
            Console.WriteLine($"PASS: packaged BDM displayed its minimal runtime-XAML window '{title}'.");
        }
        finally
        {
            await StopPublishedDesktopAsync(desktopPath);
            desktopProcess?.Dispose();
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

            var desktopStartInfo = new ProcessStartInfo
            {
                FileName = desktopPath,
                WorkingDirectory = Path.GetDirectoryName(desktopPath)!,
                UseShellExecute = false,
            };
            desktopStartInfo.Environment["BDM_PROFILE_ROOT"] = profile;
            Console.WriteLine($"Hosted WinUI launch context: sessionId={Process.GetCurrentProcess().SessionId}, userInteractive={Environment.UserInteractive}, currentDirectory={Environment.CurrentDirectory}, profile={profile}.");
            desktopProcess = Process.Start(desktopStartInfo) ?? throw new InvalidOperationException("Could not start the published BDM desktop process.");
            Console.WriteLine($"Started published BDM directly for live smoke test: pid={desktopProcess.Id}.");
            var windowTitle = await WaitForVisibleMainWindowAsync(desktopProcess, Path.Combine(profile, "BDM", "logs", "desktop-startup.log"), TimeSpan.FromSeconds(30));
            Console.WriteLine($"Live WinUI main window is visible: title={windowTitle}.");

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
            startInfo.Environment["BDM_PROFILE_ROOT"] = profile;
            Console.WriteLine("Starting the packaged Edge extension → BDM integration and configured-directory transfer check.");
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
            Console.WriteLine($"Browser/native-host harness exited with {node.ExitCode}; stdout={output}; stderr={errorOutput}");
            var startupLogPath = Path.Combine(profile, "BDM", "logs", "desktop-startup.log");
            var startupLog = File.Exists(startupLogPath) ? await File.ReadAllTextAsync(startupLogPath) : "No managed startup log was written.";
            Console.WriteLine($"Live desktop process diagnostic: {desktopDiagnostics}");
            Console.WriteLine($"Live desktop startup log: {startupLog}");
            Assert(node.ExitCode == 0, $"extension-to-native-host launch succeeded: {errorOutput} {output} Desktop process diagnostic: {desktopDiagnostics} Startup log: {startupLog}");
            using (var result = JsonDocument.Parse(output))
            {
                var response = result.RootElement;
                Assert(response.GetProperty("ok").GetBoolean(), "extension/native-host flow completed");
                Assert(response.GetProperty("accepted").GetBoolean(),
                    $"published BDM accepted the browser download request: {response.GetProperty("message").GetString()}. Startup log: {startupLog}");
            }

            var downloadedPath = Path.Combine(downloads, "sample.bin");
            Console.WriteLine($"Verifying browser-submitted file at {downloadedPath}; expected bytes={content.Length}.");
            var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(30);
            while (DateTime.UtcNow < deadline)
            {
                try
                {
                    if (File.Exists(downloadedPath) && new FileInfo(downloadedPath).Length == content.Length) break;
                }
                catch (IOException) { }
                await Task.Delay(100);
            }
            Assert(File.Exists(downloadedPath) && new FileInfo(downloadedPath).Length == content.Length, "published WinUI app and bundled aria2 complete a browser-submitted transfer");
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

    private static async Task<string> WaitForVisibleMainWindowAsync(Process process, string startupLogPath, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        string observed = "no visible BDM main window yet";
        while (DateTime.UtcNow < deadline)
        {
            process.Refresh();
            if (process.HasExited)
            {
                var exitCode = unchecked((uint)process.ExitCode);
                var startupLog = File.Exists(startupLogPath) ? await File.ReadAllTextAsync(startupLogPath) : "No managed startup log was written.";
                throw new InvalidOperationException($"Published BDM exited before showing its WinUI window (0x{exitCode:X8}). Startup log: {startupLog}");
            }

            var window = process.MainWindowHandle;
            if (window != IntPtr.Zero && IsWindowVisible(window))
            {
                var title = new StringBuilder(512);
                _ = GetWindowText(window, title, title.Capacity);
                observed = $"visible window handle=0x{window.ToInt64():X}, title='{title}'";
                if (title.ToString().Contains("BDM", StringComparison.OrdinalIgnoreCase)) return title.ToString();
            }
            await Task.Delay(100);
        }

        var finalLog = File.Exists(startupLogPath) ? await File.ReadAllTextAsync(startupLogPath) : "No managed startup log was written.";
        throw new TimeoutException($"Published BDM did not expose a visible BDM WinUI window within {timeout}. Last observation: {observed}. Startup log: {finalLog}");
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

    private static int ReserveTcpPort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private static byte[] BuildSingleFileTorrent(byte[] content, string name, string announceUrl)
    {
        const int pieceLength = 256 * 1024;
        using var pieces = new MemoryStream();
        for (var offset = 0; offset < content.Length; offset += pieceLength)
            pieces.Write(SHA1.HashData(content.AsSpan(offset, Math.Min(pieceLength, content.Length - offset))));

        using var info = new MemoryStream();
        void WriteInfo(string value) => info.Write(Encoding.ASCII.GetBytes(value));
        var nameBytes = Encoding.UTF8.GetBytes(name);
        WriteInfo($"d6:lengthi{content.Length}e4:name{nameBytes.Length}:");
        info.Write(nameBytes);
        WriteInfo($"12:piece lengthi{pieceLength}e6:pieces{pieces.Length}:");
        info.Write(pieces.ToArray());
        WriteInfo("e");

        using var torrent = new MemoryStream();
        var announceBytes = Encoding.ASCII.GetBytes(announceUrl);
        torrent.Write(Encoding.ASCII.GetBytes($"d8:announce{announceBytes.Length}:"));
        torrent.Write(announceBytes);
        torrent.Write(Encoding.ASCII.GetBytes("4:info"));
        torrent.Write(info.ToArray());
        torrent.WriteByte((byte)'e');
        return torrent.ToArray();
    }

    private static byte[] BuildMultiFileTorrent(byte[] firstFile, byte[] secondFile, string announceUrl)
    {
        const int pieceLength = 16 * 1024;
        var allBytes = firstFile.Concat(secondFile).ToArray();
        using var pieces = new MemoryStream();
        for (var offset = 0; offset < allBytes.Length; offset += pieceLength)
            pieces.Write(SHA1.HashData(allBytes.AsSpan(offset, Math.Min(pieceLength, allBytes.Length - offset))));

        using var torrent = new MemoryStream();
        void WriteAscii(string value) => torrent.Write(Encoding.ASCII.GetBytes(value));
        void WriteFile(string name, byte[] content)
        {
            var nameBytes = Encoding.UTF8.GetBytes(name);
            WriteAscii($"d6:lengthi{content.Length}e4:pathl{nameBytes.Length}:");
            torrent.Write(nameBytes);
            WriteAscii("ee");
        }

        var announceBytes = Encoding.UTF8.GetBytes(announceUrl);
        WriteAscii($"d8:announce{announceBytes.Length}:");
        torrent.Write(announceBytes);
        WriteAscii("4:infod5:filesl");
        WriteFile("first.bin", firstFile);
        WriteFile("second.bin", secondFile);
        WriteAscii("e4:name10:multi-root12:piece lengthi16384e6:pieces");
        var pieceHashes = pieces.ToArray();
        WriteAscii($"{pieceHashes.Length}:");
        torrent.Write(pieceHashes);
        WriteAscii("ee");
        return torrent.ToArray();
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

    private sealed class LocalBitTorrentTracker : IAsyncDisposable
    {
        private sealed record Peer(IPAddress Address, int Port);

        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource _stop = new();
        private readonly ConcurrentDictionary<string, ConcurrentDictionary<int, Peer>> _peers = new(StringComparer.Ordinal);
        private readonly ConcurrentBag<Task> _handlers = [];
        private readonly Task _acceptTask;
        private int _peerOffers;

        public LocalBitTorrentTracker()
        {
            _listener.Start();
            var port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            Url = $"http://127.0.0.1:{port}/announce";
            _acceptTask = Task.Run(AcceptClientsAsync);
        }

        public string Url { get; }
        public int PeerOffers => Volatile.Read(ref _peerOffers);
        public bool HasAnnounced(int port) => _peers.Values.Any(peers => peers.ContainsKey(port));

        private async Task AcceptClientsAsync()
        {
            while (!_stop.IsCancellationRequested)
            {
                TcpClient client;
                try { client = await _listener.AcceptTcpClientAsync(_stop.Token); }
                catch (OperationCanceledException) { break; }
                catch (ObjectDisposedException) { break; }
                _handlers.Add(HandleClientAsync(client, _stop.Token));
            }
        }

        private async Task HandleClientAsync(TcpClient client, CancellationToken cancellationToken)
        {
            using (client)
            {
                try
                {
                    var stream = client.GetStream();
                    using var reader = new StreamReader(stream, Encoding.ASCII, detectEncodingFromByteOrderMarks: false, 1024, leaveOpen: true);
                    var requestLine = await reader.ReadLineAsync(cancellationToken);
                    if (string.IsNullOrWhiteSpace(requestLine)) return;
                    string? header;
                    while (!string.IsNullOrEmpty(header = await reader.ReadLineAsync(cancellationToken))) { }
                    var parts = requestLine.Split(' ', 3, StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length < 2) return;
                    var question = parts[1].IndexOf('?');
                    if (question < 0) return;
                    var fields = parts[1][(question + 1)..].Split('&')
                        .Select(field => field.Split('=', 2))
                        .Where(pair => pair.Length == 2)
                        .ToDictionary(pair => pair[0], pair => pair[1], StringComparer.Ordinal);
                    if (!fields.TryGetValue("info_hash", out var encodedHash) || !fields.TryGetValue("port", out var encodedPort)) return;
                    var hashBytes = DecodeTrackerValue(encodedHash);
                    if (hashBytes.Length != 20 || !int.TryParse(Encoding.ASCII.GetString(DecodeTrackerValue(encodedPort)), out var peerPort) || peerPort is < 1 or > 65535) return;
                    var infoHash = Convert.ToHexString(hashBytes);
                    var address = ((IPEndPoint)client.Client.RemoteEndPoint!).Address.MapToIPv4();
                    var peers = _peers.GetOrAdd(infoHash, _ => new ConcurrentDictionary<int, Peer>());
                    peers[peerPort] = new Peer(address, peerPort);
                    var offeredPeers = peers.Values.Where(peer => peer.Port != peerPort).ToArray();
                    if (offeredPeers.Length > 0) Interlocked.Increment(ref _peerOffers);

                    using var compact = new MemoryStream();
                    foreach (var peer in offeredPeers)
                    {
                        compact.Write(peer.Address.GetAddressBytes());
                        compact.WriteByte((byte)(peer.Port >> 8));
                        compact.WriteByte((byte)peer.Port);
                    }
                    var payload = compact.ToArray();
                    var bodyPrefix = Encoding.ASCII.GetBytes($"d8:intervali2e5:peers{payload.Length}:");
                    var body = new byte[bodyPrefix.Length + payload.Length + 1];
                    bodyPrefix.CopyTo(body, 0);
                    payload.CopyTo(body, bodyPrefix.Length);
                    body[^1] = (byte)'e';
                    var responseHeader = Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: application/octet-stream\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n");
                    await stream.WriteAsync(responseHeader, cancellationToken);
                    await stream.WriteAsync(body, cancellationToken);
                    await stream.FlushAsync(cancellationToken);
                }
                catch (IOException) { }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
            }
        }

        private static byte[] DecodeTrackerValue(string value)
        {
            using var decoded = new MemoryStream();
            for (var index = 0; index < value.Length; index++)
            {
                if (value[index] == '%' && index + 2 < value.Length &&
                    byte.TryParse(value.AsSpan(index + 1, 2), System.Globalization.NumberStyles.HexNumber, null, out var item))
                {
                    decoded.WriteByte(item);
                    index += 2;
                }
                else if (value[index] == '+') decoded.WriteByte((byte)' ');
                else decoded.WriteByte((byte)value[index]);
            }
            return decoded.ToArray();
        }

        public async ValueTask DisposeAsync()
        {
            _stop.Cancel();
            _listener.Stop();
            try { await _acceptTask.WaitAsync(TimeSpan.FromSeconds(3)); }
            catch (TimeoutException) { throw new InvalidOperationException("Local BitTorrent tracker did not stop promptly."); }
            try { await Task.WhenAll(_handlers.ToArray()).WaitAsync(TimeSpan.FromSeconds(5)); }
            catch (TimeoutException) { throw new InvalidOperationException("Local BitTorrent tracker requests did not finish promptly."); }
            _stop.Dispose();
        }
    }

    private sealed class LocalTorrentSeeder : IAsyncDisposable
    {
        private readonly Process _process;
        private readonly Task<string> _stdout;
        private readonly Task<string> _stderr;

        private LocalTorrentSeeder(Process process)
        {
            _process = process;
            _stdout = process.StandardOutput.ReadToEndAsync();
            _stderr = process.StandardError.ReadToEndAsync();
        }

        public static async Task<LocalTorrentSeeder> StartAsync(string aria2Path, string torrentPath, string directory, int listenPort, LocalBitTorrentTracker tracker)
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = aria2Path,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            foreach (var argument in new[]
            {
                "--no-conf=true", "--enable-rpc=false", "--enable-dht=false", "--enable-peer-exchange=false",
                "--bt-enable-lpd=false", "--check-integrity=true", "--seed-time=5",
                $"--listen-port={listenPort}", $"--dir={Path.GetFullPath(directory)}", Path.GetFullPath(torrentPath),
            }) startInfo.ArgumentList.Add(argument);
            var process = Process.Start(startInfo) ?? throw new InvalidOperationException("Could not start the local BitTorrent seed peer.");
            var seeder = new LocalTorrentSeeder(process);
            try
            {
                var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(25);
                while (DateTime.UtcNow < deadline)
                {
                    if (process.HasExited)
                        throw new InvalidOperationException($"Local BitTorrent seed process exited with code {process.ExitCode}: {await seeder._stderr} {await seeder._stdout}");
                    if (tracker.HasAnnounced(listenPort)) return seeder;
                    await Task.Delay(100);
                }
                throw new TimeoutException("Local BitTorrent seed peer did not announce to the loopback tracker within 25 seconds.");
            }
            catch (Exception exception)
            {
                await seeder.DisposeAsync();
                if (exception is TimeoutException)
                    throw new TimeoutException($"{exception.Message} aria2 output: {await seeder.GetDiagnosticsAsync()}");
                throw;
            }
        }

        public async Task<string> GetDiagnosticsAsync() =>
            string.Join(Environment.NewLine, await Task.WhenAll(_stdout, _stderr));

        public async ValueTask DisposeAsync()
        {
            if (!_process.HasExited)
            {
                try { _process.Kill(entireProcessTree: true); }
                catch (InvalidOperationException) { }
                try { await _process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5)); }
                catch (TimeoutException) { throw new InvalidOperationException("Local BitTorrent seed process did not stop promptly."); }
            }
            await Task.WhenAll(_stdout, _stderr).WaitAsync(TimeSpan.FromSeconds(5));
            _process.Dispose();
        }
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
