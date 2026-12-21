using System;
using System.IO;
using System.Linq;
using FluentAssertions;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Avalonia.ViewModels;
using Moq;
using Xunit;
using YoutubeDLSharp.Options;

namespace MakeItOffline.Tests.Services;

public sealed class FileTypeNamesTests
{
    [Fact]
    public void Editor_SwitchesTypesWithoutLosingOverridesAndClearsBackToInherited()
    {
        var editor = new FileNameRulesEditorViewModel();
        editor.TypeTemplate = "lesson.%(ext)s";
        editor.TypePreview.Should().EndWith(".cc-lesson.en.srt");
        editor.TypeIndex = 1;
        editor.TypeTemplate.Should().BeNull();
        editor.TypeTemplate = "poster.%(ext)s";
        editor.TypePreview.Should().EndWith(".art-poster.jpg");
        editor.TypeIndex = 0;
        editor.TypeTemplate.Should().Be("lesson.%(ext)s");
        var saved = editor.ToRules();
        editor.Load(FileNameRules.FromJson(saved.ToJson()));
        editor.TypeTemplate = "";
        editor.TypeIndex = 1;
        editor.TypeTemplate = null;
        editor.HasAny.Should().BeFalse();
        saved.TypeTemplates.Should().HaveCount(2);
    }

    [Fact]
    public void Templates_SurviveProfileExportAndCloning()
    {
        var rules = new FileNameRules { TypeTemplates = new() { ["infojson"] = "notes.%(ext)s" } };
        var profile = new DownloadProfile { Name = "Example" };
        profile.SetFileNameRules(rules);
        var saved = ProfilePortabilityService.SerializeProfiles([profile.Clone("Copy")]);
        var copy = ProfilePortabilityService.DeserializeProfiles(saved).Single();
        copy.GetFileNameRules()!.TypeTemplates.Should().Equal(rules.TypeTemplates);
        rules.Clone().TypeTemplates!.Clear();
        rules.HasAny.Should().BeTrue();
        profile.SetFileNameRules(null);
        profile.GetFileNameRules().Should().BeNull();
    }

    [Theory]
    [InlineData("unknown", "%(title)s.%(ext)s")]
    [InlineData("thumbnail", "../%(title)s.%(ext)s")]
    [InlineData("thumbnail", "cover.jpg")]
    [InlineData("thumbnail", "%(ext)s.%(ext)s")]
    [InlineData("subtitle", "%(bad)s.%(ext)s")]
    [InlineData("chapter", "%(section_title)s.%(ext)s")]
    public void InvalidTemplates_AreRejectedAndNeverBecomeOptions(string type, string template)
    {
        var rules = new FileNameRules { TypeTemplates = new() { [type] = template } };
        FileNameTemplate.ValidateRules(rules).Should().NotBeNullOrEmpty();
        var options = new OptionSet();
        FileTypeNames.Apply(options, rules, FileNameTemplate.Default, Mock.Of<ILoggerService>()).Should().BeNull();
        options.ToString().Should().NotContain("--output");
    }

    [Fact]
    public void EveryOutput_HasItsOwnOptionInsideTheFinalFolder()
    {
        var rules = new FileNameRules
        {
            TypeTemplates = FileTypeNames.Types.ToDictionary(type => type, type =>
                type == "chapter" ? "%(section_number)02d.%(ext)s" : "%(id)s.%(ext)s")
        };
        var folder = Path.Combine("My library", "Channel");
        var output = Path.Combine(folder, "%(title)s.%(ext)s");
        var options = new OptionSet { Output = output };
        var chapter = FileTypeNames.Apply(options, rules, output, Mock.Of<ILoggerService>());
        chapter.Should().Be("chapter:" + Path.Combine(folder, "%(title)s - chapters", "%(section_number)02d.%(ext)s"));
        var args = options.ToString();
        foreach (var type in FileTypeNames.Types.Where(t => t != "chapter"))
            args.Should().Contain("--output \"" + type + ":" + folder);
        args.Should().Contain("%(title)s.cc-%(id)s.%(ext)s").And.Contain("%(title)s.art-%(id)s.%(ext)s");
        options.Output.Should().Be(output);
    }

    [Theory]
    [InlineData("Talk.Part2.cc-lesson.ar.srt")]
    [InlineData("Talk.Part2.cc-lesson.en.sub")]
    [InlineData("Talk.Part2.art-poster.jpg")]
    [InlineData("Talk.Part2.info-extra.info.json")]
    [InlineData("Talk.Part2.desc-summary.description")]
    [InlineData("Talk.Part2.notes-extra.annotations.xml")]
    public void MissingVideo_DoesNotTransferItsCompanionsToAShorterTitle(string file)
    {
        MisplacedVideoMover.OwnerName(file, name => name == "Talk").Should().BeNull();
        MisplacedVideoMover.OwnerName(file, name => name is "Talk" or "Talk.Part2").Should().Be("Talk.Part2");
    }

    [Fact]
    public void Subtitles_PreserveLanguagesInPlaybackAndDetailsAndRespectTheLongestVideoName()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            string Add(string name)
            {
                var path = Path.Combine(folder.FullName, name);
                File.WriteAllText(path, "sample");
                return path;
            }

            var main = Add("Talk.mp4");
            var ar = Add("Talk.cc-lesson.ar.srt");
            var zh = Add("Talk.cc-2026.12.21.zh-Hans.srt");
            Add("Talk.cc-other.mp4");
            Add("Talk.cc-other.en.srt");
            Add("Talk.Part2.cc-lesson.fr.srt");
            var files = MisplacedVideoMover.CompanionFiles(main).ToList();
            files.Should().BeEquivalentTo([ar, zh]);
            VideoPlayerService.FindSubtitleFiles(main).Should().BeEquivalentTo([ar, zh]);
            LanguageFiles.Of(main, files).Select(f => f.Language).Should().BeEquivalentTo(["ar", "zh-Hans"]);
            var video = new Video { Title = "Talk", Url = "local", FilePath = main };
            CompanionFiles.Record(video, files, false);
            video.SubtitleFiles.Select(f => f.LanguageCode).Should().BeEquivalentTo(["ar", "zh-Hans"]);
        }
        finally
        {
            folder.Delete(true);
        }
    }
}
