using System.ComponentModel;
using System.IO;

namespace ITool;

public sealed class QueueEntry(FileInfo file, Action changed) : INotifyPropertyChanged
{
    public FileInfo File => file;
    public string Name => file.Name;
    public string FullName => file.FullName;
    public event PropertyChangedEventHandler? PropertyChanged;
    bool isChecked;
    public bool IsChecked
    {
        get => isChecked;
        set
        {
            if (isChecked == value) return;
            isChecked = value;
            PropertyChanged?.Invoke(this, new(nameof(IsChecked)));
            changed();
        }
    }
}
