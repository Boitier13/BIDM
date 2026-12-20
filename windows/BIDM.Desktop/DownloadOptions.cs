using System.Globalization;

namespace BDM.Desktop;

/// <summary>Curated per-download choices captured by BDM before the aria2 service is connected.</summary>
public sealed record DownloadOptions
{
    public long MaxDownloadBytesPerSecond { get; init; }
    public int MaxConnectionsPerServer { get; init; } = 1;
    public bool ContinueOnInterruption { get; init; } = true;

    public IReadOnlyDictionary<string, string> ToAria2Options()
    {
        var options = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["max-connection-per-server"] = Math.Clamp(MaxConnectionsPerServer, 1, 16).ToString(CultureInfo.InvariantCulture),
            ["continue"] = ContinueOnInterruption ? "true" : "false",
        };
        if (MaxDownloadBytesPerSecond > 0)
            options["max-download-limit"] = MaxDownloadBytesPerSecond.ToString(CultureInfo.InvariantCulture);
        return options;
    }
}
