using System.ComponentModel;

namespace BDM.Desktop;

public sealed class TorrentFileSelectionItem : INotifyPropertyChanged
{
    private bool _isSelected = true;

    public TorrentFileSelectionItem(TorrentFileDescriptor file)
    {
        Index = file.Index;
        Length = file.Length;
        DisplayText = $"{file.RelativePath}  ·  {DownloadItem.FormatBytes(file.Length)}";
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    public int Index { get; }
    public long Length { get; }
    public string DisplayText { get; }
    public string AutomationId => $"Bdm.TorrentFile.{Index}";

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (_isSelected == value) return;
            _isSelected = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsSelected)));
        }
    }

}
