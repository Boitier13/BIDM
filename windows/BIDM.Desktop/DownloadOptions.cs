using System.Globalization;

namespace BDM.Desktop;

/// <summary>Curated per-download choices captured by BDM before the aria2 service is connected.</summary>
public sealed record DownloadOptions
{
    public long MaxDownloadBytesPerSecond { get; init; }
    public int MaxConnectionsPerServer { get; init; } = 1;
    public bool ContinueOnInterruption { get; init; } = true;
    public int? BitTorrentMaxPeers { get; init; }
    public double? BitTorrentSeedRatio { get; init; }
    public string? SelectedTorrentFiles { get; init; }

    public IReadOnlyDictionary<string, string> ToAria2Options()
    {
        var options = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["max-connection-per-server"] = Math.Clamp(MaxConnectionsPerServer, 1, 16).ToString(CultureInfo.InvariantCulture),
            ["continue"] = ContinueOnInterruption ? "true" : "false",
        };
        if (MaxDownloadBytesPerSecond > 0)
            options["max-download-limit"] = MaxDownloadBytesPerSecond.ToString(CultureInfo.InvariantCulture);
        if (BitTorrentMaxPeers is { } peers)
            options["bt-max-peers"] = Math.Clamp(peers, 1, 1_000).ToString(CultureInfo.InvariantCulture);
        if (BitTorrentSeedRatio is { } ratio && double.IsFinite(ratio) && ratio > 0)
            options["seed-ratio"] = Math.Min(ratio, 100).ToString("0.##", CultureInfo.InvariantCulture);
        var selectedFiles = ParseSelectedTorrentFiles(SelectedTorrentFiles);
        if (selectedFiles is not null)
            options["select-file"] = selectedFiles;
        return options;
    }

    private static string? ParseSelectedTorrentFiles(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        if (value.Length > 65_536) throw new ArgumentException("La sélection des fichiers torrent dépasse la taille autorisée.", nameof(SelectedTorrentFiles));
        var indices = new SortedSet<int>();
        foreach (var part in value.Split(','))
        {
            if (!int.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out var index) || index is < 1 or > 10_000)
                throw new ArgumentException("La sélection des fichiers torrent contient un index invalide.", nameof(SelectedTorrentFiles));
            indices.Add(index);
        }
        return indices.Count == 0 ? null : string.Join(',', indices);
    }
}
