using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace BDM.Desktop;

public sealed record Aria2ProcessOptions
{
    public required string ExecutablePath { get; init; }
    public required string RuntimeDirectory { get; init; }
    public required string SessionFilePath { get; init; }
    public required string DownloadDirectory { get; init; }
    public int MaxConcurrentDownloads { get; init; } = 3;
    public long GlobalSpeedLimitBytesPerSecond { get; init; }
    public bool EnableDht { get; init; } = true;
    public bool EnablePeerExchange { get; init; } = true;
    public bool EnableLocalPeerDiscovery { get; init; } = true;
    public TimeSpan StartupTimeout { get; init; } = TimeSpan.FromSeconds(15);

    public static Aria2ProcessOptions CreateDefault(BdmSettings settings)
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var bdm = Path.Combine(local, "BDM");
        return new Aria2ProcessOptions
        {
            ExecutablePath = Path.Combine(AppContext.BaseDirectory, "aria2", "aria2c.exe"),
            RuntimeDirectory = Path.Combine(bdm, "runtime"),
            SessionFilePath = Path.Combine(bdm, "session", "aria2.session"),
            DownloadDirectory = settings.DownloadDirectory,
            MaxConcurrentDownloads = settings.MaxConcurrentDownloads,
            GlobalSpeedLimitBytesPerSecond = settings.GlobalSpeedLimitBytesPerSecond,
        };
    }
}

/// <summary>
/// Owns one aria2c process and its loopback RPC client. The default Aria2DownloadService
/// constructs and starts it; no engine starts until the desktop window initializes the service.
/// </summary>
public sealed class Aria2ProcessHost : IAsyncDisposable
{
    private readonly SemaphoreSlim _lifecycleGate = new(1, 1);
    private readonly Aria2ProcessOptions _options;
    private Process? _process;
    private Aria2RpcClient? _rpcClient;
    private FileStream? _profileLock;
    private string? _runtimeConfigPath;
    private Task? _stdoutDrain;
    private Task? _stderrDrain;
    private bool _disposed;
    private int? _lastExitCode;

    public Aria2ProcessHost(Aria2ProcessOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        _options = Normalize(options);
    }

    public bool IsRunning => _process is { HasExited: false };
    public bool IsReady { get; private set; }
    public int? LastExitCode => _lastExitCode;
    public Aria2RpcClient? RpcClient => IsReady ? _rpcClient : null;

    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        await _lifecycleGate.WaitAsync(cancellationToken);
        try
        {
            if (_disposed) throw new ObjectDisposedException(nameof(Aria2ProcessHost));
            if (IsReady && IsRunning) return;
            if (_process is not null) await StopCoreAsync(requestGracefulShutdown: false);
            if (!File.Exists(_options.ExecutablePath))
                throw new FileNotFoundException("aria2c.exe est absent. Placez le moteur validé dans le dossier aria2 de l’application.");

            Directory.CreateDirectory(_options.RuntimeDirectory);
            Directory.CreateDirectory(Path.GetDirectoryName(_options.SessionFilePath)!);
            Directory.CreateDirectory(_options.DownloadDirectory);
            AcquireProfileLock();
            if (!File.Exists(_options.SessionFilePath))
                await File.WriteAllTextAsync(_options.SessionFilePath, string.Empty, cancellationToken);

            var port = ReserveLoopbackPort();
            var secret = CreateRpcSecret();
            _runtimeConfigPath = Path.Combine(_options.RuntimeDirectory, $"aria2-{Guid.NewGuid():N}.conf");
            await WriteRuntimeConfigAsync(_runtimeConfigPath, port, secret, cancellationToken);

            var startInfo = new ProcessStartInfo
            {
                FileName = _options.ExecutablePath,
                WorkingDirectory = Path.GetDirectoryName(_options.ExecutablePath)!,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            startInfo.ArgumentList.Add($"--conf-path={_runtimeConfigPath}");

            var childProcess = new Process { StartInfo = startInfo, EnableRaisingEvents = true };
            _process = childProcess;
            childProcess.Exited += (_, _) =>
            {
                IsReady = false;
                try { _lastExitCode = childProcess.ExitCode; }
                catch (InvalidOperationException) { }
                catch (System.ComponentModel.Win32Exception) { }
            };
            if (!childProcess.Start()) throw new InvalidOperationException("Le processus aria2 n’a pas pu démarrer.");
            _stdoutDrain = DrainAndDiscardAsync(childProcess.StandardOutput);
            _stderrDrain = DrainAndDiscardAsync(childProcess.StandardError);
            _rpcClient = new Aria2RpcClient(port, secret);

            await WaitUntilReadyAsync(cancellationToken);
            if (childProcess.HasExited) throw new InvalidOperationException("aria2 s’est arrêté après son initialisation.");
            IsReady = true;
        }
        catch
        {
            await StopCoreAsync(requestGracefulShutdown: false);
            throw;
        }
        finally
        {
            _lifecycleGate.Release();
        }
    }

    public async Task StopAsync(CancellationToken cancellationToken = default)
    {
        await _lifecycleGate.WaitAsync(cancellationToken);
        try
        {
            await StopCoreAsync(requestGracefulShutdown: true);
        }
        finally
        {
            _lifecycleGate.Release();
        }
    }

    private async Task WaitUntilReadyAsync(CancellationToken cancellationToken)
    {
        var deadline = DateTimeOffset.UtcNow + _options.StartupTimeout;
        while (DateTimeOffset.UtcNow < deadline)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (_process is null || _process.HasExited)
            {
                _lastExitCode = _process?.ExitCode;
                throw new InvalidOperationException("aria2 s’est arrêté avant que son interface RPC soit prête.");
            }

            using var attemptTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            attemptTimeout.CancelAfter(TimeSpan.FromSeconds(2));
            try
            {
                _ = await _rpcClient!.GetVersionAsync(attemptTimeout.Token);
                return;
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                // A short per-attempt timeout is expected while aria2 binds its local RPC port.
            }
            catch (HttpRequestException)
            {
                // Retry until the bounded startup deadline; never surface raw engine output.
            }
            catch (Aria2RpcException)
            {
                // A service may be listening before the RPC endpoint is initialized; retry briefly.
            }

            await Task.Delay(TimeSpan.FromMilliseconds(200), cancellationToken);
        }

        throw new TimeoutException("aria2 n’a pas rendu son interface RPC disponible dans le délai prévu.");
    }

    private async Task StopCoreAsync(bool requestGracefulShutdown)
    {
        IsReady = false;
        if (_rpcClient is not null && requestGracefulShutdown)
        {
            try { await _rpcClient.SaveSessionAsync(); }
            catch { /* Keep shutdown bounded; the last atomic/session-engine snapshot may still exist. */ }
            try { await _rpcClient.ShutdownAsync(); }
            catch { /* aria2 can close the RPC socket before replying to shutdown. */ }
        }

        if (_process is not null)
        {
            var child = _process;
            var stopped = false;
            try
            {
                if (child.HasExited) stopped = true;
                else
                {
                    try
                    {
                        await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
                        stopped = true;
                    }
                    catch (TimeoutException)
                    {
                        child.Kill(entireProcessTree: true);
                        try { await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5)); }
                        catch (TimeoutException) { }
                        stopped = child.HasExited;
                    }
                }
            }
            catch (InvalidOperationException)
            {
                stopped = true; // Process.Start never succeeded.
            }
            catch (System.ComponentModel.Win32Exception)
            {
                try { stopped = child.HasExited; }
                catch (InvalidOperationException) { stopped = true; }
            }

            if (!stopped)
                throw new InvalidOperationException("aria2 n’a pas pu être arrêté ; le verrou du profil reste conservé pour éviter un second moteur.");
            try { if (child.HasExited) _lastExitCode = child.ExitCode; }
            catch (InvalidOperationException) { }
            child.Dispose();
            _process = null;
        }

        _rpcClient?.Dispose();
        _rpcClient = null;
        await AwaitDrainAsync(_stdoutDrain);
        await AwaitDrainAsync(_stderrDrain);
        _stdoutDrain = null;
        _stderrDrain = null;

        if (_runtimeConfigPath is not null)
        {
            try { File.Delete(_runtimeConfigPath); }
            catch (IOException) { /* The token-bearing config is removed best-effort after child exit. */ }
            catch (UnauthorizedAccessException) { /* Best effort only. */ }
            _runtimeConfigPath = null;
        }
        _profileLock?.Dispose();
        _profileLock = null;
    }

    private void AcquireProfileLock()
    {
        var lockPath = Path.Combine(_options.RuntimeDirectory, "aria2.profile.lock");
        try
        {
            _profileLock = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.WriteThrough);
        }
        catch (IOException ex)
        {
            throw new InvalidOperationException("Une autre instance BDM utilise déjà ce profil aria2.", ex);
        }
    }

    private static int ReserveLoopbackPort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var endpoint = (IPEndPoint)listener.LocalEndpoint;
        return endpoint.Port;
    }

    private static string CreateRpcSecret()
    {
        Span<byte> random = stackalloc byte[32];
        RandomNumberGenerator.Fill(random);
        return Convert.ToHexString(random);
    }

    private async Task WriteRuntimeConfigAsync(string path, int port, string secret, CancellationToken cancellationToken)
    {
        // Paths are canonicalized and control characters rejected so they cannot inject config lines.
        var lines = new[]
        {
            "enable-rpc=true",
            "rpc-listen-all=false",
            $"rpc-listen-port={port}",
            "rpc-max-request-size=24M",
            $"rpc-secret={secret}",
            "rpc-allow-origin-all=false",
            "continue=true",
            $"input-file={ConfigPath(_options.SessionFilePath)}",
            $"save-session={ConfigPath(_options.SessionFilePath)}",
            $"save-session-interval=30",
            $"dir={ConfigPath(_options.DownloadDirectory)}",
            $"max-concurrent-downloads={_options.MaxConcurrentDownloads}",
            $"max-overall-download-limit={_options.GlobalSpeedLimitBytesPerSecond}",
            $"enable-dht={_options.EnableDht.ToString().ToLowerInvariant()}",
            $"enable-peer-exchange={_options.EnablePeerExchange.ToString().ToLowerInvariant()}",
            $"bt-enable-lpd={_options.EnableLocalPeerDiscovery.ToString().ToLowerInvariant()}",
            $"bt-save-metadata=true",
        };
        var content = string.Join('\n', lines) + "\n";
        await using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.Asynchronous | FileOptions.WriteThrough);
        var bytes = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(content);
        await stream.WriteAsync(bytes.AsMemory(), cancellationToken);
        await stream.FlushAsync(cancellationToken);
    }

    private static string ConfigPath(string path)
    {
        var fullPath = Path.GetFullPath(path);
        if (fullPath.Any(char.IsControl)) throw new ArgumentException("Un chemin contient des caractères de contrôle.");
        return fullPath;
    }

    private static Aria2ProcessOptions Normalize(Aria2ProcessOptions options)
    {
        if (options.StartupTimeout < TimeSpan.FromSeconds(3) || options.StartupTimeout > TimeSpan.FromMinutes(1))
            throw new ArgumentOutOfRangeException(nameof(options), "Le délai de démarrage aria2 doit être compris entre 3 et 60 secondes.");
        if (options.GlobalSpeedLimitBytesPerSecond < 0)
            throw new ArgumentOutOfRangeException(nameof(options), "La limite de débit ne peut pas être négative.");
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrWhiteSpace(localAppData))
            throw new InvalidOperationException("Le dossier de données local Windows est introuvable.");
        var runtimeDirectory = Path.GetFullPath(options.RuntimeDirectory);
        var protectedRoot = Path.GetFullPath(Path.Combine(localAppData, "BDM")) + Path.DirectorySeparatorChar;
        if (!runtimeDirectory.StartsWith(protectedRoot, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Le fichier RPC temporaire doit rester dans le profil local BDM de l’utilisateur.", nameof(options));
        return options with
        {
            ExecutablePath = Path.GetFullPath(options.ExecutablePath),
            RuntimeDirectory = runtimeDirectory,
            SessionFilePath = Path.GetFullPath(options.SessionFilePath),
            DownloadDirectory = Path.GetFullPath(options.DownloadDirectory),
            MaxConcurrentDownloads = Math.Clamp(options.MaxConcurrentDownloads, 1, 20),
        };
    }

    private static async Task DrainAndDiscardAsync(StreamReader reader)
    {
        var buffer = new char[2048];
        while (await reader.ReadAsync(buffer.AsMemory()) > 0)
        {
            // Discard child output: aria2 diagnostics may contain URLs or credentials.
        }
    }

    private static async Task AwaitDrainAsync(Task? task)
    {
        if (task is null) return;
        try { await task.WaitAsync(TimeSpan.FromSeconds(2)); }
        catch (TimeoutException) { }
        catch (IOException) { }
        catch (ObjectDisposedException) { }
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        await _lifecycleGate.WaitAsync();
        try
        {
            if (_disposed) return;
            await StopCoreAsync(requestGracefulShutdown: true);
            _disposed = true;
        }
        finally
        {
            _lifecycleGate.Release();
        }
    }
}
