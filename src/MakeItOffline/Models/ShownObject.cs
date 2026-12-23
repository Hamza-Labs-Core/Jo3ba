using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using MakeItOffline.Avalonia.Services;

namespace MakeItOffline.Avalonia.Models;

/// <summary>
/// Base of every view model and row a window shows: its texts, dates and numbers follow the interface language
/// (<see cref="ShownText"/>). A stored text follows it when it was made with <see cref="Loc"/>.
/// </summary>
public abstract class ShownObject : ObservableObject, INotifyPropertyChanged, IShownText
{
    private PropertyChangedEventHandler? _windows;

    protected ShownObject() => ShownText.Add(this);

    // Bindings subscribe through the interface, the app's own code through the class. Only the bindings are told
    // about a change of language, so no code takes it for a change of a value and saves something
    event PropertyChangedEventHandler? INotifyPropertyChanged.PropertyChanged
    {
        add
        {
            _windows += value;
            PropertyChanged += value;
        }
        remove
        {
            _windows -= value;
            PropertyChanged -= value;
        }
    }

    void IShownText.TellWindows(PropertyChangedEventArgs property) => _windows?.Invoke(this, property);
}
