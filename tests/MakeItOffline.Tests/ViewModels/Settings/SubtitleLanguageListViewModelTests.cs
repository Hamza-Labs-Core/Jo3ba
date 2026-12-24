using System.Collections.Generic;
using System.Linq;
using FluentAssertions;
using MakeItOffline.Avalonia.ViewModels.Settings;
using Xunit;

namespace MakeItOffline.Tests.ViewModels.Settings;

/// <summary>
/// The subtitle language picker: search, add and remove, in order.
/// </summary>
public sealed class SubtitleLanguageListViewModelTests
{
    [Fact]
    public void Search_ShouldFindByNameOwnNameOrCodeAndPickTheFirst()
    {
        var list = new SubtitleLanguageListViewModel(["en"]);

        list.Search = "arab";
        list.SelectedLanguageToAdd!.Code.Should().Be("ar");

        list.Search = "Español";
        list.SelectedLanguageToAdd!.Code.Should().Be("es");

        list.Search = "العَرَبِيّة";
        list.SelectedLanguageToAdd!.Code.Should().Be("ar", "vowel marks do not matter");

        list.Search = "de";
        list.Matches.Should().Contain(l => l.Code == "de");

        list.Search = "English";
        list.Matches.Should().BeEmpty("English is chosen already");
        list.AddLanguageCommand.CanExecute(null).Should().BeFalse();
    }

    [Fact]
    public void AddAndRemove_ShouldKeepTheOrderAndTellTheOwner()
    {
        var list = new SubtitleLanguageListViewModel(["en"]);
        var told = new List<IReadOnlyList<string>>();
        list.Changed += told.Add;

        list.Search = "ar";
        list.AddLanguageCommand.Execute(null);
        list.Search = "es";
        list.AddLanguageCommand.Execute(null);
        list.RemoveLanguageCommand.Execute(list.Chosen.First());

        list.Codes.Should().Equal("ar", "es");
        told.Select(codes => string.Join(",", codes)).Should().Equal("en,ar", "en,ar,es", "ar,es");
        list.Search.Should().BeEmpty("the search is cleared after adding");
    }

    [Fact]
    public void UnknownCode_ShouldBeKept()
    {
        var list = new SubtitleLanguageListViewModel(["en", "yue"]);

        list.Codes.Should().Equal("en", "yue");
    }

    [Fact]
    public void Empty_ShouldSayNoneIsChosen()
    {
        var list = new SubtitleLanguageListViewModel([]);

        list.HasNone.Should().BeTrue();
        list.Search = "en";
        list.AddLanguageCommand.Execute(null);
        list.HasNone.Should().BeFalse();
    }
}
