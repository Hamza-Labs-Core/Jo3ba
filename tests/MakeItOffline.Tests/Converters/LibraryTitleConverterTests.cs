using System.Globalization;
using Avalonia;
using FluentAssertions;
using MakeItOffline.Avalonia.Converters;
using Xunit;

namespace MakeItOffline.Tests.Converters;

/// <summary>
/// The Library shows a renamed video's nickname, or the name the site has for it, as chosen in Settings (SU22).
/// </summary>
public sealed class LibraryTitleConverterTests
{
    private readonly LibraryTitleConverter _converter = new();

    [Theory]
    [InlineData(true, "My lecture", "Lecture 7: Vectors", "My lecture")]
    [InlineData(false, "My lecture", "Lecture 7: Vectors", "Lecture 7: Vectors")]
    [InlineData(true, "Lecture 7: Vectors", null, "Lecture 7: Vectors")]
    [InlineData(false, "Lecture 7: Vectors", null, "Lecture 7: Vectors")]
    public void Convert_ShouldShowTheNickname_OrTheNameOnTheSite(bool showNicknames, string title, string? originalTitle, string expected) =>
        _converter.Convert([title, originalTitle, showNicknames], typeof(string), null, CultureInfo.InvariantCulture).Should().Be(expected);

    [Fact]
    public void Convert_WithoutTheSetting_ShouldShowTheNickname() =>
        _converter.Convert(["My lecture", "Lecture 7: Vectors", AvaloniaProperty.UnsetValue], typeof(string), null, CultureInfo.InvariantCulture)
            .Should().Be("My lecture");

    [Fact]
    public void Convert_BeforeThereIsAVideo_ShouldLeaveTheTextEmpty() =>
        _converter.Convert([AvaloniaProperty.UnsetValue, AvaloniaProperty.UnsetValue, true], typeof(string), null, CultureInfo.InvariantCulture)
            .Should().Be(AvaloniaProperty.UnsetValue);
}
