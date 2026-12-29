using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Avalonia.ViewModels;
using MakeItOffline.Avalonia.ViewModels.Settings;
using Xunit;

namespace MakeItOffline.Tests.ViewModels;

/// <summary>
/// The file-name editor: a sample name and the problem follow every change; Settings → Downloads keeps what it shows.
/// </summary>
public sealed class FileNameRulesEditorViewModelTests
{
    [Fact]
    public void Editing_ShouldUpdateThePreviewAndTheProblemAndReportTheRules()
    {
        var reported = new List<FileNameRules>();
        var editor = new FileNameRulesEditorViewModel(reported.Add);
        var changed = new List<string?>();
        editor.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        editor.Preview.Should().Be("How To Build Offline Archives.mp4");
        editor.HasAny.Should().BeFalse();

        editor.ApplyPresetCommand.Execute(OutputTemplatePresets.All.Single(p => p.Template == "%(title)s [%(id)s].%(ext)s"));
        editor.RestrictToAscii = true;
        editor.Extension = "mkv";

        editor.Preview.Should().Be("How_To_Build_Offline_Archives [dQw4w9WgXcQ].mkv");
        changed.Should().Contain(nameof(FileNameRulesEditorViewModel.Preview));
        reported.Last().Template.Should().Be("%(title)s [%(id)s].%(ext)s");
        reported.Last().RestrictToAscii.Should().BeTrue();

        editor.Template = "%(nosuchfield)s.%(ext)s";
        editor.HasError.Should().BeTrue();
        editor.Error.Should().Contain("nosuchfield");
    }

    [Fact]
    public void AddPart_ShouldPutThePartBeforeTheExtension()
    {
        var reported = new List<FileNameRules>();
        var editor = new FileNameRulesEditorViewModel(reported.Add);
        int Part(string field) => OutputTemplatePresets.Parts.ToList().FindIndex(p => p.Field.Contains(field));

        editor.PartIndex = Part("height");
        editor.AddPartCommand.Execute(null);
        editor.PartIndex = Part("duration");
        editor.AddPartCommand.Execute(null);

        editor.Template.Should().Be("%(title)s - %(height)sp - %(duration>%H-%M-%S)s.%(ext)s");
        editor.Preview.Should().Be("How To Build Offline Archives - 1080p - 00-12-34.mp4");
        reported.Should().HaveCount(2);

        editor.PartIndex = -1;
        editor.AddPartCommand.Execute(null);
        reported.Should().HaveCount(2);
    }

    [Fact]
    public void EveryPart_ShouldBeAValidNameWithASample()
    {
        foreach (var (label, field) in OutputTemplatePresets.Parts)
        {
            var template = OutputTemplatePresets.AddPart("", field);
            FileNameTemplate.Validate(template).Should().BeNull(label);
            OutputTemplatePresets.RenderPreview(template).Should().NotContain("NA", label).And.NotContain("%", label);
        }
    }

    [Fact]
    public void Load_ShouldShowTheRulesWithoutReportingAChange()
    {
        var reported = new List<FileNameRules>();
        var editor = new FileNameRulesEditorViewModel(reported.Add);

        editor.Load(new FileNameRules { Template = "%(id)s.%(ext)s", MaxLength = 40, ReplaceCharacters = "#", ReplaceWith = "" });

        reported.Should().BeEmpty();
        editor.Template.Should().Be("%(id)s.%(ext)s");
        editor.MaxLength.Should().Be(40);
        editor.ReplaceWith.Should().BeEmpty();
        editor.ToRules().Should().BeEquivalentTo(new FileNameRules
        {
            Template = "%(id)s.%(ext)s",
            MaxLength = 40,
            ReplaceCharacters = "#",
            ReplaceWith = ""
        });

        editor.Load(null);
        editor.HasAny.Should().BeFalse();
        editor.ReplaceWith.Should().Be("_");
    }

    [Fact]
    public void ZeroLength_ShouldMeanNoLimit()
    {
        var editor = new FileNameRulesEditorViewModel { MaxLength = 0 };

        editor.ToRules().MaxLength.Should().BeNull();
        editor.HasError.Should().BeFalse();
    }

    [Fact]
    public void SettingsScreen_ShouldKeepTheFileNamesAndRefuseToSaveBadOnes()
    {
        var settings = new AppSettings();
        var saves = 0;
        var screen = new SettingsViewModel(() => settings, _ =>
        {
            saves++;
            return Task.CompletedTask;
        });

        screen.FileNames.Template = "%(upload_date)s - %(title)s.%(ext)s";
        screen.FileNames.WindowsSafe = true;

        settings.Download.FileNames.Template.Should().Be("%(upload_date)s - %(title)s.%(ext)s");
        settings.Download.FileNames.WindowsSafe.Should().BeTrue();
        new SettingsValidator().Validate(settings).Should().NotContain(p => p.Field == SettingsFields.FileNames);

        screen.FileNames.Template = "%(title)s/%(id)s.%(ext)s";
        new SettingsValidator().Validate(settings).Should().Contain(p => p.Field == SettingsFields.FileNames && p.IsError);

        screen.ResetSectionCommand.Execute(SettingsSection.Downloads);
        settings.Download.FileNames.HasAny.Should().BeFalse();
        screen.FileNames.Template.Should().BeNull("the editor shows the reset rules");
    }
}
