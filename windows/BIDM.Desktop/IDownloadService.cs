namespace BDM.Desktop;

/// <summary>
/// Asynchronous application boundary between WinUI and the download engine.
/// Implementations must not expose aria2 JSON-RPC objects to the UI.
/// </summary>
public interface IDownloadService
{
    IReadOnlyList<DownloadItem> Items { get; }
    int ConcurrentLimit { get; }
    bool IsConnected { get; }

    Task InitializeAsync(BdmSettings settings, CancellationToken cancellationToken = default);
    Task<SessionRestoreResult> RestoreSessionAsync(CancellationToken cancellationToken = default);
    Task RefreshAsync(CancellationToken cancellationToken = default);
    Task SaveSessionAsync(CancellationToken cancellationToken = default);
    Task ShutdownAsync(CancellationToken cancellationToken = default);
    Task AddAsync(DownloadItem item, bool atTop = true, CancellationToken cancellationToken = default);
    Task AddUriAsync(string uri, string destination, DownloadOptions options, bool startPaused, CancellationToken cancellationToken = default);
    Task AddTorrentAsync(ReadOnlyMemory<byte> torrentData, string name, string destination, DownloadOptions options, bool startPaused, CancellationToken cancellationToken = default);
    Task AddMetalinkAsync(ReadOnlyMemory<byte> metalinkData, string name, string destination, DownloadOptions options, bool startPaused, CancellationToken cancellationToken = default);
    Task ToggleAsync(DownloadItem item, CancellationToken cancellationToken = default);
    Task PauseAllAsync(CancellationToken cancellationToken = default);
    Task RemoveAsync(DownloadItem item, CancellationToken cancellationToken = default);
    Task<int> ClearCompletedAsync(CancellationToken cancellationToken = default);
    Task SetLimitedAsync(DownloadItem item, bool limited, CancellationToken cancellationToken = default);
    Task SetConcurrentLimitAsync(int limit, CancellationToken cancellationToken = default);
    Task SetGlobalSpeedLimitAsync(long limit, CancellationToken cancellationToken = default);
    Task MoveQueuedAsync(DownloadItem item, int offset, CancellationToken cancellationToken = default);
}
