using System.Globalization;
using System.Text.Json;

namespace BDM.Desktop;

/// <summary>Maps the BDM view model to an owned aria2 process and its JSON-RPC API.</summary>
public sealed class Aria2DownloadService : IDownloadService, IAsyncDisposable
{
    private sealed record DownloadMetadata(string Name, string Source, DownloadOptions Options);

    private readonly List<DownloadItem> _items = [];
    private readonly Dictionary<string, DownloadMetadata> _metadataByGid = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _sourceUriByGid = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _refreshGate = new(1, 1);
    private readonly Func<BdmSettings, Aria2ProcessOptions>? _processOptionsFactory;
    private Aria2ProcessHost? _host;
    private int _concurrentLimit = 3;
    private long _globalSpeedLimit;
    private string _downloadDirectory = BdmSettings.DefaultDownloadDirectory;
    private bool _initialized;

    public Aria2DownloadService() { }

    public Aria2DownloadService(Func<BdmSettings, Aria2ProcessOptions> processOptionsFactory) =>
        _processOptionsFactory = processOptionsFactory ?? throw new ArgumentNullException(nameof(processOptionsFactory));

    public IReadOnlyList<DownloadItem> Items => _items;
    public int ConcurrentLimit => _concurrentLimit;
    public bool IsConnected => _initialized && _host?.IsReady == true;

    public async Task InitializeAsync(BdmSettings settings, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (_initialized && IsConnected) return;
        _downloadDirectory = NormalizeDirectory(settings.DownloadDirectory);
        var engineSettings = settings with
        {
            DownloadDirectory = _downloadDirectory,
            MaxConcurrentDownloads = Math.Clamp(settings.MaxConcurrentDownloads, 1, 20),
            GlobalSpeedLimitBytesPerSecond = Math.Max(0, settings.GlobalSpeedLimitBytesPerSecond),
        };
        _host ??= new Aria2ProcessHost(_processOptionsFactory?.Invoke(engineSettings) ?? Aria2ProcessOptions.CreateDefault(engineSettings));
        await _host.StartAsync(cancellationToken);
        _concurrentLimit = engineSettings.MaxConcurrentDownloads;
        _globalSpeedLimit = engineSettings.GlobalSpeedLimitBytesPerSecond;
        var options = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["max-concurrent-downloads"] = _concurrentLimit.ToString(CultureInfo.InvariantCulture),
            ["max-overall-download-limit"] = _globalSpeedLimit.ToString(CultureInfo.InvariantCulture),
        };
        await Rpc.ChangeGlobalOptionAsync(options, cancellationToken);
        _initialized = true;
    }

    public async Task<SessionRestoreResult> RestoreSessionAsync(CancellationToken cancellationToken = default)
    {
        EnsureConnected();
        await RefreshAsync(cancellationToken);
        return new SessionRestoreResult(_items.Count > 0);
    }

    public async Task RefreshAsync(CancellationToken cancellationToken = default)
    {
        EnsureConnected();
        if (!await _refreshGate.WaitAsync(0, cancellationToken)) return;
        try
        {
            var rpc = Rpc;
            var snapshots = await Task.WhenAll(
                rpc.TellActiveAsync(cancellationToken),
                rpc.TellWaitingAsync(0, 1000, cancellationToken),
                rpc.TellStoppedAsync(0, 1000, cancellationToken));

            var ordered = new List<JsonElement>();
            foreach (var result in snapshots)
                if (result.ValueKind == JsonValueKind.Array)
                    ordered.AddRange(result.EnumerateArray());

            var existing = _items.Where(item => !string.IsNullOrWhiteSpace(item.EngineId))
                .ToDictionary(item => item.EngineId!, item => item, StringComparer.OrdinalIgnoreCase);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var updated = new List<DownloadItem>(ordered.Count);
            foreach (var snapshot in ordered)
            {
                if (!TryGetString(snapshot, "gid", out var gid) || !IsValidGid(gid) ||
                    !TryGetString(snapshot, "status", out var rawStatus) || rawStatus == "removed")
                    continue;

                var name = SnapshotName(snapshot);
                var source = SnapshotSource(snapshot);
                var metadata = _metadataByGid.TryGetValue(gid, out var saved) ? saved : null;
                if (metadata is not null)
                {
                    var generatedName = $"Téléchargement {gid[..Math.Min(8, gid.Length)]}";
                    if (string.IsNullOrWhiteSpace(name) || name == generatedName) name = metadata.Name;
                    if (source == "aria2") source = metadata.Source;
                }
                var originalUri = SnapshotUri(snapshot);
                if (!string.IsNullOrWhiteSpace(originalUri)) _sourceUriByGid[gid] = originalUri;
                var targetPath = SnapshotTargetPath(snapshot);
                var totalBytes = ReadLong(snapshot, "totalLength");
                var completedBytes = ReadLong(snapshot, "completedLength");
                var progress = rawStatus == "complete" ? 100 : totalBytes <= 0 ? 0 : (int)Math.Clamp(completedBytes * 100d / totalBytes, 0, 100);
                var speed = ReadLong(snapshot, "downloadSpeed");
                var errorCode = ReadLong(snapshot, "errorCode");
                var error = rawStatus == "error" ? $"Erreur aria2 (code {errorCode})" : string.Empty;
                var status = MapStatus(rawStatus);
                if (existing.TryGetValue(gid, out var item))
                {
                    item.UpdateFromEngine(gid, name, source, targetPath, totalBytes, progress, status, speed, error);
                }
                else
                {
                    item = new DownloadItem(
                        string.IsNullOrWhiteSpace(name) ? metadata?.Name ?? "Téléchargement aria2" : name,
                        string.IsNullOrWhiteSpace(source) ? metadata?.Source ?? "aria2" : source,
                        totalBytes,
                        progress,
                        status,
                        GlyphFor(name),
                        metadata?.Options);
                    item.UpdateFromEngine(gid,
                        string.IsNullOrWhiteSpace(name) ? item.Name : name,
                        string.IsNullOrWhiteSpace(source) ? item.Source : source,
                        targetPath,
                        totalBytes,
                        progress,
                        status,
                        speed,
                        error);
                }
                seen.Add(gid);
                updated.Add(item);
            }

            _items.Clear();
            _items.AddRange(updated);
            foreach (var gid in _metadataByGid.Keys.Where(gid => !seen.Contains(gid)).ToList())
                _metadataByGid.Remove(gid);
            foreach (var gid in _sourceUriByGid.Keys.Where(gid => !seen.Contains(gid)).ToList())
                _sourceUriByGid.Remove(gid);
        }
        finally
        {
            _refreshGate.Release();
        }
    }

    public Task SaveSessionAsync(CancellationToken cancellationToken = default) =>
        Rpc.SaveSessionAsync(cancellationToken);

    public async Task ShutdownAsync(CancellationToken cancellationToken = default)
    {
        if (_host is null) return;
        await _host.DisposeAsync();
        _initialized = false;
    }

    public Task AddAsync(DownloadItem item, bool atTop = true, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("Ajoutez une adresse ou un document torrent/Metalink avec sa source d’origine.");

    public async Task AddUriAsync(string uri, string destination, DownloadOptions options, bool startPaused, CancellationToken cancellationToken = default)
    {
        EnsureConnected();
        ArgumentNullException.ThrowIfNull(options);
        var safeOptions = options.ToAria2Options().ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
        safeOptions["dir"] = NormalizeDirectory(destination);
        Directory.CreateDirectory(safeOptions["dir"]);
        safeOptions["pause"] = startPaused ? "true" : "false";
        var gid = await Rpc.AddUriAsync(uri, safeOptions, cancellationToken);
        var parsed = new Uri(uri, UriKind.Absolute);
        var magnet = parsed.Scheme.Equals("magnet", StringComparison.OrdinalIgnoreCase);
        var name = magnet ? "Nouveau torrent magnet" : Uri.UnescapeDataString(parsed.Segments.LastOrDefault()?.Trim('/') ?? "");
        if (string.IsNullOrWhiteSpace(name)) name = "Nouveau téléchargement";
        var source = magnet ? "Magnet · BitTorrent" : $"{parsed.Host} · {parsed.Scheme.ToUpperInvariant()}";
        _metadataByGid[gid] = new DownloadMetadata(name, source, options);
        _sourceUriByGid[gid] = uri;
    }

    public async Task AddTorrentAsync(ReadOnlyMemory<byte> torrentData, string name, string destination, DownloadOptions options, bool startPaused, CancellationToken cancellationToken = default)
    {
        EnsureConnected();
        ArgumentNullException.ThrowIfNull(options);
        var safeOptions = options.ToAria2Options().ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
        safeOptions["dir"] = NormalizeDirectory(destination);
        Directory.CreateDirectory(safeOptions["dir"]);
        safeOptions["pause"] = startPaused ? "true" : "false";
        var gid = await Rpc.AddTorrentAsync(torrentData, options: safeOptions, cancellationToken: cancellationToken);
        _metadataByGid[gid] = new DownloadMetadata(name, "Fichier local · BitTorrent", options);
    }

    public async Task AddMetalinkAsync(ReadOnlyMemory<byte> metalinkData, string name, string destination, DownloadOptions options, bool startPaused, CancellationToken cancellationToken = default)
    {
        EnsureConnected();
        ArgumentNullException.ThrowIfNull(options);
        var safeOptions = options.ToAria2Options().ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
        safeOptions["dir"] = NormalizeDirectory(destination);
        Directory.CreateDirectory(safeOptions["dir"]);
        safeOptions["pause"] = startPaused ? "true" : "false";
        var gids = await Rpc.AddMetalinkAsync(metalinkData, safeOptions, cancellationToken);
        foreach (var gid in gids)
            _metadataByGid[gid] = new DownloadMetadata(name, "Fichier local · Metalink", options);
    }

    public async Task ToggleAsync(DownloadItem item, CancellationToken cancellationToken = default)
    {
        EnsureKnown(item);
        if (item.Status == "Terminé") return;
        if (item.Status is "En cours" or "En attente")
            await Rpc.PauseAsync(item.EngineId!, cancellationToken);
        else if (item.Status == "En pause")
            await Rpc.UnpauseAsync(item.EngineId!, cancellationToken);
        else if (item.Status == "Erreur" && _sourceUriByGid.TryGetValue(item.EngineId!, out var sourceUri))
        {
            var destination = Path.GetDirectoryName(item.TargetPath);
            if (string.IsNullOrWhiteSpace(destination)) destination = _downloadDirectory;
            await Rpc.RemoveDownloadResultAsync(item.EngineId!, cancellationToken);
            _metadataByGid.Remove(item.EngineId!);
            _sourceUriByGid.Remove(item.EngineId!);
            await AddUriAsync(sourceUri, destination, item.Options, startPaused: false, cancellationToken: cancellationToken);
        }
        else
            throw new InvalidOperationException("Cette tâche en erreur doit être réajoutée depuis son adresse source ou son fichier torrent/Metalink.");
        await RefreshAsync(cancellationToken);
    }

    public async Task PauseAllAsync(CancellationToken cancellationToken = default)
    {
        EnsureConnected();
        await Rpc.PauseAllAsync(cancellationToken);
        await RefreshAsync(cancellationToken);
    }

    public async Task RemoveAsync(DownloadItem item, CancellationToken cancellationToken = default)
    {
        EnsureKnown(item);
        if (item.Status is "Terminé" or "Erreur")
            await Rpc.RemoveDownloadResultAsync(item.EngineId!, cancellationToken);
        else
            await Rpc.RemoveAsync(item.EngineId!, cancellationToken);
        _metadataByGid.Remove(item.EngineId!);
        await RefreshAsync(cancellationToken);
    }

    public async Task<int> ClearCompletedAsync(CancellationToken cancellationToken = default)
    {
        EnsureConnected();
        var completed = _items.Where(item => item.Status == "Terminé").ToList();
        foreach (var item in completed)
        {
            await Rpc.RemoveDownloadResultAsync(item.EngineId!, cancellationToken);
            _metadataByGid.Remove(item.EngineId!);
        }
        await RefreshAsync(cancellationToken);
        return completed.Count;
    }

    public async Task SetLimitedAsync(DownloadItem item, bool limited, CancellationToken cancellationToken = default)
    {
        EnsureKnown(item);
        var bytesPerSecond = limited
            ? item.Options.MaxDownloadBytesPerSecond > 0 ? item.Options.MaxDownloadBytesPerSecond : 1_000_000
            : 0;
        await Rpc.ChangeOptionAsync(item.EngineId!, new Dictionary<string, string>
        {
            ["max-download-limit"] = bytesPerSecond.ToString(CultureInfo.InvariantCulture),
        }, cancellationToken);
        item.Limited = limited;
    }

    public async Task SetConcurrentLimitAsync(int limit, CancellationToken cancellationToken = default)
    {
        EnsureConnected();
        var normalized = Math.Clamp(limit, 1, 20);
        await Rpc.ChangeGlobalOptionAsync(new Dictionary<string, string>
        {
            ["max-concurrent-downloads"] = normalized.ToString(CultureInfo.InvariantCulture),
        }, cancellationToken);
        _concurrentLimit = normalized;
    }

    public async Task SetGlobalSpeedLimitAsync(long limit, CancellationToken cancellationToken = default)
    {
        EnsureConnected();
        if (limit < 0) throw new ArgumentOutOfRangeException(nameof(limit));
        await Rpc.ChangeGlobalOptionAsync(new Dictionary<string, string>
        {
            ["max-overall-download-limit"] = limit.ToString(CultureInfo.InvariantCulture),
        }, cancellationToken);
        _globalSpeedLimit = limit;
    }

    public async Task MoveQueuedAsync(DownloadItem item, int offset, CancellationToken cancellationToken = default)
    {
        EnsureKnown(item);
        if (offset is not (-1 or 1)) throw new ArgumentOutOfRangeException(nameof(offset));
        var waiting = _items.Where(candidate => candidate.Status is "En attente" or "En pause").ToList();
        var index = waiting.IndexOf(item);
        var target = index + offset;
        if (index < 0 || target < 0 || target >= waiting.Count) return;
        await Rpc.ChangePositionAsync(item.EngineId!, offset, "POS_CUR", cancellationToken);
        await RefreshAsync(cancellationToken);
    }

    private Aria2RpcClient Rpc => _host?.RpcClient ?? throw new InvalidOperationException("Le moteur aria2 n’est pas connecté.");

    private void EnsureConnected()
    {
        if (!IsConnected) throw new InvalidOperationException("Le moteur aria2 n’est pas connecté. Vérifiez que aria2c.exe est installé.");
    }

    private void EnsureKnown(DownloadItem item)
    {
        EnsureConnected();
        if (item.EngineId is null || !_items.Contains(item))
            throw new InvalidOperationException("Cette tâche n’est plus présente dans le moteur aria2.");
    }

    private static string NormalizeDirectory(string directory)
    {
        if (string.IsNullOrWhiteSpace(directory)) throw new ArgumentException("Le dossier de destination est obligatoire.", nameof(directory));
        var fullPath = Path.GetFullPath(directory.Trim());
        if (fullPath.Any(char.IsControl)) throw new ArgumentException("Le chemin de destination contient un caractère interdit.", nameof(directory));
        return fullPath;
    }

    private static string MapStatus(string value) => value switch
    {
        "active" => "En cours",
        "waiting" => "En attente",
        "paused" => "En pause",
        "complete" => "Terminé",
        "error" => "Erreur",
        _ => "Erreur",
    };

    private static string SnapshotName(JsonElement snapshot)
    {
        if (TryGetProperty(snapshot, "files", out var files) && files.ValueKind == JsonValueKind.Array && files.GetArrayLength() > 0)
        {
            var file = files[0];
            if (TryGetString(file, "path", out var path))
            {
                var fileName = Path.GetFileName(path);
                if (!string.IsNullOrWhiteSpace(fileName)) return fileName;
            }
        }
        if (TryGetProperty(snapshot, "bittorrent", out var torrent) &&
            TryGetProperty(torrent, "info", out var info) && TryGetString(info, "name", out var torrentName) &&
            !string.IsNullOrWhiteSpace(torrentName)) return torrentName;
        if (TryGetString(snapshot, "gid", out var gid)) return $"Téléchargement {gid[..Math.Min(8, gid.Length)]}";
        return "Téléchargement aria2";
    }

    private static string SnapshotTargetPath(JsonElement snapshot)
    {
        if (TryGetProperty(snapshot, "files", out var files) && files.ValueKind == JsonValueKind.Array && files.GetArrayLength() > 0 &&
            TryGetString(files[0], "path", out var path))
            return path;
        return string.Empty;
    }

    private static string? SnapshotUri(JsonElement snapshot)
    {
        if (TryGetProperty(snapshot, "files", out var files) && files.ValueKind == JsonValueKind.Array && files.GetArrayLength() > 0 &&
            TryGetProperty(files[0], "uris", out var uris) && uris.ValueKind == JsonValueKind.Array && uris.GetArrayLength() > 0 &&
            TryGetString(uris[0], "uri", out var value) && value.Length <= 8192 &&
            Uri.TryCreate(value, UriKind.Absolute, out var uri) &&
            new[] { "http", "https", "ftp", "sftp", "magnet" }.Contains(uri.Scheme, StringComparer.OrdinalIgnoreCase))
            return value;
        return null;
    }

    private static string SnapshotSource(JsonElement snapshot)
    {
        if (TryGetProperty(snapshot, "files", out var files) && files.ValueKind == JsonValueKind.Array && files.GetArrayLength() > 0 &&
            TryGetProperty(files[0], "uris", out var uris) && uris.ValueKind == JsonValueKind.Array && uris.GetArrayLength() > 0 &&
            TryGetString(uris[0], "uri", out var value) && Uri.TryCreate(value, UriKind.Absolute, out var uri))
            return uri.Scheme.Equals("magnet", StringComparison.OrdinalIgnoreCase)
                ? "Magnet · BitTorrent"
                : $"{uri.Host} · {uri.Scheme.ToUpperInvariant()}";
        if (TryGetString(snapshot, "infoHash", out var hash) && !string.IsNullOrWhiteSpace(hash)) return $"Torrent · {hash[..Math.Min(8, hash.Length)]}";
        return "aria2";
    }

    private static bool TryGetProperty(JsonElement element, string name, out JsonElement value)
    {
        if (element.ValueKind == JsonValueKind.Object) return element.TryGetProperty(name, out value);
        value = default;
        return false;
    }

    private static bool TryGetString(JsonElement element, string name, out string value)
    {
        value = string.Empty;
        if (!TryGetProperty(element, name, out var property)) return false;
        if (property.ValueKind == JsonValueKind.String)
        {
            value = property.GetString() ?? string.Empty;
            return true;
        }
        return false;
    }

    private static long ReadLong(JsonElement element, string name)
    {
        if (!TryGetProperty(element, name, out var value)) return 0;
        long number;
        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out number)) return Math.Max(0, number);
        if (value.ValueKind == JsonValueKind.String && long.TryParse(value.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out number)) return Math.Max(0, number);
        return 0;
    }

    private static bool IsValidGid(string gid) => gid.Length == 16 && gid.All(Uri.IsHexDigit);

    private static string GlyphFor(string name) => Path.GetExtension(name).ToLowerInvariant() switch
    {
        ".mp4" or ".mkv" or ".mov" => "\uE714",
        ".mp3" or ".flac" or ".wav" => "\uE8D6",
        ".pdf" or ".txt" or ".csv" => "\uE8A5",
        _ => "\uE8B7",
    };

    public async ValueTask DisposeAsync()
    {
        if (_host is not null) await _host.DisposeAsync();
        _refreshGate.Dispose();
    }
}
