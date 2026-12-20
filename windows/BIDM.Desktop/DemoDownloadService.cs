namespace BDM.Desktop;

/// <summary>
/// Local-only implementation for UI development. It never starts network activity.
/// Replace it with Aria2DownloadService after process and RPC integration is tested.
/// </summary>
public sealed class DemoDownloadService : IDownloadService
{
    private readonly List<DownloadItem> _items = [];
    private readonly DownloadSessionStore _sessionStore;
    private int _concurrentLimit = 3;

    public DemoDownloadService(DownloadSessionStore? sessionStore = null)
    {
        _sessionStore = sessionStore ?? new DownloadSessionStore();
        _items.AddRange([
            new("Archive_Projet_Creatif_2026.zip", "cdn.exemple.net · HTTP", 1_421_654_016, 1, "En pause", "\uE8B7"),
            new("Sauvegarde_photos_voyage.tar", "stockage.exemple.fr · HTTPS", 62_495_130, 27, "En pause", "\uE8B7"),
            new("ملفات_الدراسة_الجزء_الثالث.pdf", "documents.exemple.org · HTTPS", 793_034_752, 2, "En pause", "\uE8A5"),
            new("Cours_de_montage — Session_04.mp4", "media.exemple.net · HTTPS", 0, 0, "En pause", "\uE714"),
            new("inventaire-maison.csv", "serveur.exemple.fr · FTP", 4_823_012, 0, "En attente", "\uE8A5"),
            new("Album_famille_2025.flac", "musique.exemple.net · SFTP", 353_370_112, 2, "En pause", "\uE8D6"),
            new("Mise_a_jour_logiciel_4.2.1.metalink", "sources.exemple.org · Metalink", 0, 0, "Erreur", "\uE8B7"),
            new("Guide_de_demarrage.pdf", "documentation.exemple.org · HTTPS", 18_432_000, 100, "Terminé", "\uE8A5"),
        ]);
    }

    public IReadOnlyList<DownloadItem> Items => _items;
    public int ConcurrentLimit => _concurrentLimit;
    public bool IsConnected => false;

    public Task InitializeAsync(BdmSettings settings, CancellationToken cancellationToken = default) => Task.CompletedTask;
    public Task RefreshAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
    public Task ShutdownAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

    public async Task<SessionRestoreResult> RestoreSessionAsync(CancellationToken cancellationToken = default)
    {
        var result = await _sessionStore.LoadAsync(cancellationToken);
        if (result.Restored)
        {
            _items.Clear();
            _items.AddRange(result.Items);
        }
        return new SessionRestoreResult(result.Restored, result.Warning);
    }

    public Task SaveSessionAsync(CancellationToken cancellationToken = default) =>
        _sessionStore.SaveAsync(_items, cancellationToken);

    public Task AddAsync(DownloadItem item, bool atTop = true, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (atTop) _items.Insert(0, item);
        else _items.Add(item);
        return Task.CompletedTask;
    }

    public Task AddUriAsync(string uri, string destination, DownloadOptions options, bool startPaused, CancellationToken cancellationToken = default)
    {
        if (!Uri.TryCreate(uri, UriKind.Absolute, out var parsed)) throw new ArgumentException("Adresse invalide.", nameof(uri));
        var magnet = parsed.Scheme.Equals("magnet", StringComparison.OrdinalIgnoreCase);
        var name = magnet ? "Nouveau torrent magnet" : Uri.UnescapeDataString(parsed.Segments.LastOrDefault()?.Trim('/') ?? "");
        if (string.IsNullOrWhiteSpace(name)) name = "Nouveau téléchargement";
        var protocol = magnet ? "BitTorrent" : parsed.Scheme.ToUpperInvariant();
        return AddAsync(new DownloadItem(name, $"{(magnet ? "Magnet" : parsed.Host)} · {protocol}", 0, 0,
            startPaused ? "En pause" : "En attente", "\uE8B7", options), cancellationToken: cancellationToken);
    }

    public Task AddTorrentAsync(ReadOnlyMemory<byte> torrentData, string name, string destination, DownloadOptions options, bool startPaused, CancellationToken cancellationToken = default) =>
        AddAsync(new DownloadItem(name, "Fichier local · BitTorrent", torrentData.Length, 0, startPaused ? "En pause" : "En attente", "\uE8B7", options), cancellationToken: cancellationToken);

    public Task AddMetalinkAsync(ReadOnlyMemory<byte> metalinkData, string name, string destination, DownloadOptions options, bool startPaused, CancellationToken cancellationToken = default) =>
        AddAsync(new DownloadItem(name, "Fichier local · Metalink", metalinkData.Length, 0, startPaused ? "En pause" : "En attente", "\uE8B7", options), cancellationToken: cancellationToken);

    public Task ToggleAsync(DownloadItem item, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_items.Contains(item) && item.Status != "Terminé")
        {
            item.Status = item.Status switch
            {
                "En cours" => "En pause",
                "Erreur" => "En attente",
                _ => "En cours",
            };
        }
        return Task.CompletedTask;
    }

    public Task PauseAllAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        foreach (var item in _items.Where(item => item.Status == "En cours"))
            item.Status = "En pause";
        return Task.CompletedTask;
    }

    public Task RemoveAsync(DownloadItem item, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _items.Remove(item);
        return Task.CompletedTask;
    }

    public Task<int> ClearCompletedAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var completed = _items.Where(item => item.Status == "Terminé").ToList();
        foreach (var item in completed) _items.Remove(item);
        return Task.FromResult(completed.Count);
    }

    public Task SetLimitedAsync(DownloadItem item, bool limited, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_items.Contains(item)) item.Limited = limited;
        return Task.CompletedTask;
    }

    public Task SetGlobalSpeedLimitAsync(long limit, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.CompletedTask;
    }

    public Task SetConcurrentLimitAsync(int limit, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _concurrentLimit = Math.Clamp(limit, 1, 20);
        return Task.CompletedTask;
    }

    public Task MoveQueuedAsync(DownloadItem item, int offset, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var queued = _items.Where(IsQueued).ToList();
        var index = queued.IndexOf(item);
        var targetIndex = index + offset;
        if (index < 0 || targetIndex < 0 || targetIndex >= queued.Count) return Task.CompletedTask;

        var sourcePosition = _items.IndexOf(queued[index]);
        var targetPosition = _items.IndexOf(queued[targetIndex]);
        (_items[sourcePosition], _items[targetPosition]) = (_items[targetPosition], _items[sourcePosition]);
        return Task.CompletedTask;
    }

    private static bool IsQueued(DownloadItem item) => item.Status is "En attente" or "En pause";
}
