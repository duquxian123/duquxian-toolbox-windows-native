using System.ComponentModel;
using DuquxianToolbox.App.Services;

namespace DuquxianToolbox.App;

/// <summary>侧边栏中的一个工具项。</summary>
public sealed class NavEntry : INotifyPropertyChanged
{
    private bool _isChecked;

    public required string Title { get; init; }

    public string Glyph { get; init; } = "";

    public string Key { get; init; } = "";

    public ToolRegistration? Tool { get; init; }

    public bool IsChecked
    {
        get => _isChecked;
        set
        {
            if (_isChecked == value)
            {
                return;
            }

            _isChecked = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsChecked)));
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}
