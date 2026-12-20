using System.Text.Json;

namespace BDM.Desktop;

public sealed record SessionRestoreResult(bool Restored, string? Warning = null);

/// <summary>
/// Persists only the prototype's visible queue metadata. It does not save file contents,
/// credentials, original URLs, aria2 GIDs, or aria2 resume/control data.
/// </summary>
public sealed class DownloadSessionStore
{
    private const int CurrentSchemaVersion = 1;
    private const int MaximumEntries = 1_000;
    private const int MaximumNameLength = 512;
    private const int MaximumSourceLength = 256;
    private const long MaximumFileBytes = 8 * 1024 * 1024;
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private readonly string _filePath;
    private readonly SemaphoreSlim _writeGate = new(1, 1);

    public DownloadSessionStore(string? filePath = null)
    {
        _filePath = filePath ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "BDM", "session", "ui-session.json");
    }

    public async Task<(bool Restored, IReadOnlyList<DownloadItem> Items, string? Warning)> LoadAsync(CancellationToken cancellationToken = default)
    {
        if (!File.Exists(_filePath)) return (false, Array.Empty<DownloadItem>(), null);

        try
        {
            var fileInfo = new FileInfo(_filePath);
            if (fileInfo.Length > MaximumFileBytes)
                return (false, Array.Empty<DownloadItem>(), "La session locale dépasse la taille autorisée ; elle n’a pas été chargée ni modifiée.");

            await using var stream = new FileStream(_filePath, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, useAsync: true);
            var document = await JsonSerializer.DeserializeAsync<SessionDocument>(stream, JsonOptions, cancellationToken);
            if (document is null)
                return (false, Array.Empty<DownloadItem>(), "Le fichier de session est vide ; les exemples restent affichés et le fichier n’a pas été modifié.");
            if (document.SchemaVersion > CurrentSchemaVersion)
                return (false, Array.Empty<DownloadItem>(), "Cette session provient d’une version plus récente de BDM. Elle n’a pas été modifiée.");
            if (document.Downloads is null || document.Downloads.Count > MaximumEntries)
                return (false, Array.Empty<DownloadItem>(), "Le contenu de session est invalide ou trop volumineux ; il n’a pas été chargé.");

            var items = document.Downloads
                .Where(entry => !string.IsNullOrWhiteSpace(entry.Name))
                .Select(ToDownloadItem)
                .ToList();
            return (true, items, null);
        }
        catch (JsonException)
        {
            return (false, Array.Empty<DownloadItem>(), "Le fichier de session est illisible. Les exemples restent affichés et le fichier existant n’a pas été modifié.");
        }
        catch (IOException)
        {
            return (false, Array.Empty<DownloadItem>(), "La session locale n’a pas pu être lue. Les exemples restent affichés pour cette session.");
        }
        catch (UnauthorizedAccessException)
        {
            return (false, Array.Empty<DownloadItem>(), "L’accès à la session locale est refusé. Les exemples restent affichés pour cette session.");
        }
    }

    public async Task SaveAsync(IReadOnlyList<DownloadItem> items, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(items);
        await _writeGate.WaitAsync(cancellationToken);
        string? temporaryPath = null;
        try
        {
            var directory = Path.GetDirectoryName(_filePath) ?? throw new InvalidOperationException("Le chemin de session BDM est invalide.");
            Directory.CreateDirectory(directory);
            temporaryPath = Path.Combine(directory, $"ui-session.{Guid.NewGuid():N}.tmp");
            if (items.Count > MaximumEntries)
                throw new InvalidOperationException($"La file dépasse la limite de sauvegarde locale de {MaximumEntries} éléments.");
            var document = new SessionDocument
            {
                SchemaVersion = CurrentSchemaVersion,
                Downloads = items.Select(FromDownloadItem).ToList(),
            };

            await using (var stream = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.Asynchronous | FileOptions.WriteThrough))
            {
                await JsonSerializer.SerializeAsync(stream, document, JsonOptions, cancellationToken);
                await stream.FlushAsync(cancellationToken);
            }

            File.Move(temporaryPath, _filePath, overwrite: true);
            temporaryPath = null;
        }
        finally
        {
            if (temporaryPath is not null)
            {
                try { File.Delete(temporaryPath); }
                catch (IOException) { /* Best-effort cleanup; leave the previous snapshot intact. */ }
                catch (UnauthorizedAccessException) { /* Best effort only. */ }
            }
            _writeGate.Release();
        }
    }

    private static DownloadItem ToDownloadItem(SessionDownload entry)
    {
        var name = LimitText(entry.Name.Trim(), MaximumNameLength);
        var status = entry.Status switch
        {
            "En cours" => "En pause", // A local-only prototype cannot resume a live transfer.
            "En attente" or "En pause" or "Terminé" or "Erreur" => entry.Status,
            _ => "En pause",
        };
        var item = new DownloadItem(
            name,
            SanitizeSource(entry.Source),
            Math.Max(0, entry.TotalBytes),
            Math.Clamp(entry.Progress, 0, 100),
            status,
            string.IsNullOrWhiteSpace(entry.Glyph) ? "\uE8B7" : LimitText(entry.Glyph, 16),
            new DownloadOptions
            {
                MaxDownloadBytesPerSecond = AllowedSpeedLimit(entry.MaxDownloadBytesPerSecond),
                MaxConnectionsPerServer = Math.Clamp(entry.MaxConnectionsPerServer, 1, 16),
                ContinueOnInterruption = entry.ContinueOnInterruption,
            });
        item.Limited = entry.Limited;
        return item;
    }

    private static SessionDownload FromDownloadItem(DownloadItem item) => new()
    {
        Name = LimitText(item.Name, MaximumNameLength),
        Source = SanitizeSource(item.Source),
        TotalBytes = Math.Max(0, item.TotalBytes),
        Progress = Math.Clamp(item.Progress, 0, 100),
        Status = item.Status,
        Glyph = LimitText(item.Glyph, 16),
        Limited = item.Limited,
        MaxDownloadBytesPerSecond = AllowedSpeedLimit(item.Options.MaxDownloadBytesPerSecond),
        MaxConnectionsPerServer = Math.Clamp(item.Options.MaxConnectionsPerServer, 1, 16),
        ContinueOnInterruption = item.Options.ContinueOnInterruption,
    };

    private static long AllowedSpeedLimit(long value) => value is 0 or 1_000_000 or 5_000_000 or 10_000_000 ? value : 0;

    private static string SanitizeSource(string? source)
    {
        if (string.IsNullOrWhiteSpace(source)) return "Session locale";
        var value = source.Trim();
        if (value.Contains("://", StringComparison.Ordinal) || value.Contains('@') || value.Contains('?') || value.Contains('#'))
            return "Source masquée";
        return LimitText(value, MaximumSourceLength);
    }

    private static string LimitText(string value, int maximumLength) =>
        value.Length <= maximumLength ? value : value[..maximumLength];

    private sealed class SessionDocument
    {
        public SessionDocument() { }
        public int SchemaVersion { get; set; } = CurrentSchemaVersion;
        public List<SessionDownload> Downloads { get; set; } = [];
    }

    private sealed class SessionDownload
    {
        public SessionDownload() { }

        public string Name { get; set; } = string.Empty;
        public string Source { get; set; } = string.Empty;
        public long TotalBytes { get; set; }
        public int Progress { get; set; }
        public string Status { get; set; } = "En attente";
        public string Glyph { get; set; } = "\uE8B7";
        public bool Limited { get; set; }
        public long MaxDownloadBytesPerSecond { get; set; }
        public int MaxConnectionsPerServer { get; set; } = 1;
        public bool ContinueOnInterruption { get; set; } = true;
    }
}
