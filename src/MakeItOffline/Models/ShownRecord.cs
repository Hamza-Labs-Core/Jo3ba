using System.ComponentModel;
using MakeItOffline.Avalonia.Services;

namespace MakeItOffline.Avalonia.Models;

/// <summary>
/// Base of the plain choices and rows a window shows, like <see cref="ShownObject"/> for view models: their stored
/// texts follow the interface language. Two choices stay equal by their own values.
/// </summary>
public abstract record ShownRecord : IShownText
{
    private PropertyChangedEventHandler? _windows;

    protected ShownRecord() => ShownText.Add(this);

    // A copy is a row of its own, which no binding shows yet
    protected ShownRecord(ShownRecord original) => ShownText.Add(this);

    event PropertyChangedEventHandler? INotifyPropertyChanged.PropertyChanged
    {
        add => _windows += value;
        remove => _windows -= value;
    }

    void IShownText.TellWindows(PropertyChangedEventArgs property) => _windows?.Invoke(this, property);

    /// <summary>What a list shows for a choice that has no template of its own (App.axaml).</summary>
    internal string Words => ToString();

    public virtual bool Equals(ShownRecord? other) => other is not null && EqualityContract == other.EqualityContract;

    public override int GetHashCode() => EqualityContract.GetHashCode();
}

/// <summary>
/// Base of the plain rows that come from the library by the thousand: they follow the interface language from the
/// moment a window shows them.
/// </summary>
public abstract class ShownItem : IShownText
{
    private PropertyChangedEventHandler? _windows;

    event PropertyChangedEventHandler? INotifyPropertyChanged.PropertyChanged
    {
        add
        {
            _windows += value;
            ShownText.Add(this);
        }
        remove => _windows -= value;
    }

    void IShownText.TellWindows(PropertyChangedEventArgs property) => _windows?.Invoke(this, property);
}

/// <summary>A choice of a drop-down that is told apart by its place: only a text.</summary>
public sealed record ShownLabel(string Text) : ShownRecord
{
    public static implicit operator ShownLabel(string text) => new(text);

    public override string ToString() => Text;
}

/// <summary>A choice in a list: <paramref name="Value"/> is what is compared and saved, <paramref name="Label"/> what the list shows.</summary>
public sealed record FormChoice<T>(T Value, string Label) : ShownRecord
{
    public override string ToString() => Label;
}
