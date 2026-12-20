using System.ComponentModel;
using System.Runtime.CompilerServices;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace BDM.Desktop;

public sealed class DownloadItem : INotifyPropertyChanged
{
    private string _status;
    private int _progress;
    private bool _limited;
    private long _downloadSpeedBytesPerSecond;

    public DownloadItem(string name, string source, long totalBytes, int progress, string status, string glyph, DownloadOptions? options = null)
    {
        Name = name;
        Source = source;
        TotalBytes = totalBytes;
        _progress = progress;
        _status = status;
        Glyph = glyph;
        Options = options ?? new DownloadOptions();
        Speed = status == "En cours" ? "1,8 Mo/s" : "—";
        Eta = status == "En cours" ? "00:18:42" : "—";
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public string Name { get; private set; }
    public string Source { get; private set; }
    public long TotalBytes { get; private set; }
    public string Glyph { get; }
    public DownloadOptions Options { get; }
    public string? EngineId { get; internal set; }
    public string ErrorMessage { get; private set; } = string.Empty;
    public string TargetPath { get; private set; } = string.Empty;
    public string Speed { get; private set; }
    public string Eta { get; private set; }

    public int Progress
    {
        get => _progress;
        set { if (_progress == value) return; _progress = value; OnPropertyChanged(); OnPropertyChanged(nameof(ProgressText)); }
    }

    public bool Limited
    {
        get => _limited;
        set { if (_limited == value) return; _limited = value; OnPropertyChanged(); }
    }

    public string Status
    {
        get => _status;
        set
        {
            if (_status == value) return;
            _status = value;
            Speed = value == "En cours" ? "1,8 Mo/s" : "—";
            Eta = value == "En cours" ? "00:18:42" : "—";
            OnPropertyChanged();
            OnPropertyChanged(nameof(StatusText));
            OnPropertyChanged(nameof(StatusBrush));
            OnPropertyChanged(nameof(StatusDotBrush));
            OnPropertyChanged(nameof(StatusTextBrush));
            OnPropertyChanged(nameof(ToggleGlyph));
            OnPropertyChanged(nameof(Speed));
            OnPropertyChanged(nameof(Eta));
            OnPropertyChanged(nameof(QueueDescription));
        }
    }

    public string StatusText => Status;
    public string ProgressText => $"{Progress}%";
    public string SizeText => FormatBytes(TotalBytes);
    public string QueueDescription => $"{Status} · {SizeText} · {Source}";
    public string ToggleGlyph => Status == "En cours" ? "\uE769" : "\uE768";
    public Brush StatusBrush => new SolidColorBrush(Status switch
    {
        "En cours" => Color.FromArgb(255, 10, 67, 102),
        "En attente" => Color.FromArgb(255, 73, 57, 22),
        "Terminé" => Color.FromArgb(255, 20, 77, 58),
        "Erreur" => Color.FromArgb(255, 82, 39, 49),
        _ => Color.FromArgb(255, 24, 57, 83),
    });
    public Brush StatusDotBrush => new SolidColorBrush(Status switch
    {
        "En cours" => Color.FromArgb(255, 103, 221, 255),
        "En attente" => Color.FromArgb(255, 255, 213, 115),
        "Terminé" => Color.FromArgb(255, 118, 231, 175),
        "Erreur" => Color.FromArgb(255, 255, 153, 164),
        _ => Color.FromArgb(255, 188, 210, 228),
    });
    public Brush StatusTextBrush => StatusDotBrush;

    internal void UpdateFromEngine(string gid, string name, string source, string targetPath, long totalBytes, int progress, string status, long speedBytesPerSecond, string errorMessage)
    {
        EngineId = gid;
        TargetPath = targetPath ?? string.Empty;
        if (Name != name) { Name = name; OnPropertyChanged(nameof(Name)); }
        if (Source != source) { Source = source; OnPropertyChanged(nameof(Source)); }
        if (TotalBytes != totalBytes) { TotalBytes = totalBytes; OnPropertyChanged(nameof(TotalBytes)); OnPropertyChanged(nameof(SizeText)); OnPropertyChanged(nameof(QueueDescription)); }
        Progress = Math.Clamp(progress, 0, 100);
        Status = status;
        _downloadSpeedBytesPerSecond = Math.Max(0, speedBytesPerSecond);
        Speed = _downloadSpeedBytesPerSecond == 0 ? "—" : $"{_downloadSpeedBytesPerSecond / 1_000_000d:0.#} Mo/s";
        if (_downloadSpeedBytesPerSecond > 0 && TotalBytes > 0)
        {
            var remainingSeconds = Math.Max(0, TotalBytes - TotalBytes * Progress / 100d) / _downloadSpeedBytesPerSecond;
            if (remainingSeconds <= TimeSpan.MaxValue.TotalSeconds)
            {
                var eta = TimeSpan.FromSeconds(remainingSeconds);
                Eta = eta.TotalDays >= 1
                    ? $"{(int)eta.TotalDays} j {eta.ToString(@"hh\:mm\:ss")}"
                    : eta.ToString(@"hh\:mm\:ss");
            }
            else Eta = "—";
        }
        else Eta = "—";
        ErrorMessage = errorMessage;
        OnPropertyChanged(nameof(Speed));
        OnPropertyChanged(nameof(Eta));
        OnPropertyChanged(nameof(ErrorMessage));
        OnPropertyChanged(nameof(QueueDescription));
    }

    public static string FormatBytes(long bytes)
    {
        if (bytes <= 0) return "Inconnue";
        string[] units = ["o", "Ko", "Mo", "Go", "To"];
        double value = bytes;
        var unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }
        return $"{value:0.#} {units[unit]}";
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
