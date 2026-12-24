using System;
using System.Globalization;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// The culture the UI thread runs with: always the one <paramref name="current"/> gives now. It is set once, when
/// the app starts. .NET keeps the current culture per flow of async code, so a culture set later is lost at the end
/// of the async method that set it, and code that has been waiting since before still has the old one. All of them
/// hold this one object instead.
/// </summary>
internal sealed class FollowingCulture(Func<CultureInfo> current) : CultureInfo(string.Empty, useUserOverride: false)
{
    public override string Name => current().Name;
    public override int LCID => current().LCID;
    public override string DisplayName => current().DisplayName;
    public override string EnglishName => current().EnglishName;
    public override string NativeName => current().NativeName;
    public override string TwoLetterISOLanguageName => current().TwoLetterISOLanguageName;
    public override string ThreeLetterISOLanguageName => current().ThreeLetterISOLanguageName;
    public override string ThreeLetterWindowsLanguageName => current().ThreeLetterWindowsLanguageName;
    public override CultureInfo Parent => current().Parent;
    public override bool IsNeutralCulture => current().IsNeutralCulture;
    public override CompareInfo CompareInfo => current().CompareInfo;
    public override TextInfo TextInfo => current().TextInfo;
    public override Calendar Calendar => current().Calendar;
    public override Calendar[] OptionalCalendars => current().OptionalCalendars;

    public override NumberFormatInfo NumberFormat
    {
        get => current().NumberFormat;
        set => throw new InvalidOperationException("The culture follows the interface language.");
    }

    public override DateTimeFormatInfo DateTimeFormat
    {
        get => current().DateTimeFormat;
        set => throw new InvalidOperationException("The culture follows the interface language.");
    }

    public override object? GetFormat(Type? formatType) => current().GetFormat(formatType);
    public override object Clone() => current().Clone();
    public override string ToString() => current().ToString();
    public override bool Equals(object? value) => ReferenceEquals(this, value) || current().Equals(value);
    public override int GetHashCode() => current().GetHashCode();
}
