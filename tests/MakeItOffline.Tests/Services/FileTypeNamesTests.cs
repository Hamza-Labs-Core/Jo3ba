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

    private static string Args(FileNameRules rules, string videoFolder, out string? chapter)
    {
        FileNameTemplate.ValidateRules(rules).Should().BeNull();
        var output = Path.Combine(videoFolder, "%(title)s.%(ext)s");
        var options = new OptionSet { Output = output };
        chapter = FileTypeNames.Apply(options, rules, output, Mock.Of<ILoggerService>());
        options.Output.Should().Be(output);
        return options.ToString();
    }

    private static readonly string Library = Path.Combine(Path.GetTempPath(), "library");

    [Fact]
    public void ExactNames_LeaveOutTheVideoName()
    {
        var rules = new FileNameRules
        {
            ExactTypeNames = true,
            TypeTemplates = new() { ["thumbnail"] = "%(id)s.%(ext)s", ["subtitle"] = "sub %(id)s.%(ext)s" }
        };

        var args = Args(rules, Library, out _);

        args.Should().Contain($"thumbnail:{Path.Combine(Library, "%(id)s.%(ext)s")}")
            .And.Contain($"subtitle:{Path.Combine(Library, "sub %(id)s.%(ext)s")}").And.NotContain("art-");
    }

    [Fact]
    public void Folders_AreInTheVideoFolderOrFullPaths_AndKeepTheVideoNameWithoutATemplate()
    {
        var art = Path.Combine(Path.GetTempPath(), "100% art");
        var rules = new FileNameRules
        {
            TypeFolders = new() { ["thumbnail"] = art, ["infojson"] = "meta/info", ["chapter"] = "parts", ["temp"] = "unfinished" }
        };

        var args = Args(rules, Library, out var chapter);

        args.Should().Contain("thumbnail:" + Path.Combine(Path.GetTempPath(), "100%% art", "%(title)s.%(ext)s"));
        args.Should().Contain("infojson:" + Path.Combine(Library, "meta/info", "%(title)s.%(ext)s"));
        args.Should().NotContain("temp:").And.NotContain("description:");
        chapter.Should().Be("chapter:" + Path.Combine(Library, "parts", DownloadService.ChapterFileTemplate));
    }

    [Fact]
    public void AChapterNameUsedAsItIsInItsOwnFolder_HasNoFolderPerVideo()
    {
        var rules = new FileNameRules
        {
            ExactTypeNames = true,
            TypeTemplates = new() { ["chapter"] = "%(id)s %(section_number)03d.%(ext)s" },
            TypeFolders = new() { ["chapter"] = "parts" }
        };

        Args(rules, Library, out var chapter);

        chapter.Should().Be("chapter:" + Path.Combine(Library, "parts", "%(id)s %(section_number)03d.%(ext)s"));
    }

    [Theory]
    [InlineData("thumbnail", "../art")]
    [InlineData("thumbnail", "art/../../other")]
    [InlineData("thumbnail", "%(title)s")]
    [InlineData("thumbnail", "a:b")]
    [InlineData("thumbnail", "art\"--exec")]
    [InlineData("thumbnail", "art\nmore")]
    [InlineData("thumbnail", "CON")]
    [InlineData("thumbnail", ".")]
    [InlineData("home", "art")]
    [InlineData("unknown", "art")]
    public void InvalidFolders_AreRejectedAndNeverBecomeOptions(string type, string folder)
    {
        var rules = new FileNameRules { TypeFolders = new() { [type] = folder } };
        FileNameTemplate.ValidateRules(rules).Should().NotBeNullOrEmpty();
        var options = new OptionSet();
        FileTypeNames.Apply(options, rules, FileNameTemplate.Default, Mock.Of<ILoggerService>()).Should().BeNull();
        options.ToString().Should().NotContain("--output");
        FileTypeNames.TemporaryFolder(new FileNameRules { TypeFolders = new() { ["temp"] = "x", [type] = folder } }, Library).Should().BeNull();
    }

    [Fact]
    public void FullPaths_MayNotGoUp()
    {
        FileTypeNames.FolderProblem(Path.Combine(Library, "art")).Should().BeNull();
        FileTypeNames.FolderProblem(Library + "/../art").Should().NotBeNull();
        FileTypeNames.FolderProblem("/art").Should().Be(OperatingSystem.IsWindows() ? Loc.T("FileNames.FolderNotFull") : null);
    }

    [Fact]
    public void TemporaryFolder_KeepsSameNamedVideosOfTwoChannelsApart_AndTheOptionsArePutBack()
    {
        var unfinished = Path.Combine(Path.GetTempPath(), "unfinished");
        var rules = new FileNameRules { TypeFolders = new() { ["temp"] = unfinished } };
        var one = FileTypeNames.TemporaryFolder(rules, Path.Combine(Library, "One"))!;
        one.Should().StartWith(unfinished).And.NotBe(FileTypeNames.TemporaryFolder(rules, Path.Combine(Library, "Two")));
        FileTypeNames.TemporaryFolder(new FileNameRules(), Library).Should().BeNull();

        var output = Path.Combine(Library, "One", "%(title)s.%(ext)s");
        var options = new OptionSet { Output = output };
        var before = options.ToString();
        var back = DownloadService.UseTemporaryFolder(options, rules)!;

        options.Output.Should().Be("%(title)s.%(ext)s");
        options.ToString().Should().Contain("home:" + Path.Combine(Library, "One")).And.Contain("temp:" + one);
        back();
        options.ToString().Should().Be(before);
    }

    [Fact]
    public void YoutubeDl_ShouldKeepTheVideosFolderInTheOutput()
    {
        // It has no --paths: without it, a bare name would land in the program's own folder
        var output = Path.Combine(Library, "One", "%(title)s.%(ext)s");
        var options = new OptionSet { Output = output };
        var rules = new FileNameRules { TypeFolders = new() { ["temp"] = "parts" } };

        DownloadService.UseTemporaryFolder(options, rules, youtubeDl: true).Should().BeNull();

        options.Output.Should().Be(output);
        options.ToString().Should().NotContain("--paths");
    }

    private static OptionSet WithTemporaryFolder(string videoFolder, string temporary, out string landing)
    {
        var rules = new FileNameRules { TypeFolders = new() { ["temp"] = temporary } };
        var options = new OptionSet { Output = Path.Combine(videoFolder, "%(title)s.%(ext)s") };
        DownloadService.UseTemporaryFolder(options, rules).Should().NotBeNull();
        landing = FileTypeNames.TemporaryFolder(rules, videoFolder)!;
        return options;
    }

    [Theory]
    [InlineData("Ch$$a")]
    [InlineData("Ch$a")]
    [InlineData("%(uploader)s")]
    [InlineData("50%% off")]
    public void AVideoFolderYtDlpWouldChangeInPaths_StaysInTheOutput(string name)
    {
        // --paths expands $$, %% and variables and knows no fields; only the folders before it go there
        var options = WithTemporaryFolder(Path.Combine(Library, name, "Talks"), "parts", out var landing);

        options.Output.Should().Be(Path.Combine(name, "Talks", "%(title)s.%(ext)s"));
        options.ToString().Should().Contain($"\"home:{Library}\"").And.Contain($"\"temp:{Path.Combine(Library, "parts")}\"");
        landing.Should().Be(Path.Combine(Library, "parts", name, "Talks"), "yt-dlp repeats the output's folders in the temporary folder");
    }

    [Fact]
    public void AVideoFolderThatStartsWithATilde_IsNotTakenForAHomeFolder()
    {
        WithTemporaryFolder(Path.Combine(Library, "~$a"), "parts", out _).Output.Should().StartWith("." + Path.DirectorySeparatorChar);
    }

    [Fact]
    public void ADriveOrShareItself_IsTheHome()
    {
        var root = Path.GetPathRoot(Library)!;
        var options = WithTemporaryFolder(Path.Combine(root, "$a"), Path.Combine(Library, "parts"), out _);
        options.ToString().Should().Contain("home:" + root);
        options.Output.Should().Be(Path.Combine("$a", "%(title)s.%(ext)s"));

        if (!OperatingSystem.IsWindows())
            return;
        // yt-dlp reads "$$" as "$" there
        options = WithTemporaryFolder(@"\\nas\media$\Talks", Path.Combine(Library, "parts"), out _);
        options.ToString().Should().Contain(@"home:\\nas\media$$\Talks");
        options.Output.Should().Be("%(title)s.%(ext)s");
    }

    [Fact]
    public void ATemporaryFolderWithVariableNames_IsPassedAsItIs()
    {
        const string variable = "JO3BA_TEST_TEMP";
        Environment.SetEnvironmentVariable(variable, "elsewhere");
        try
        {
            var folder = Path.Combine(Library, "a$" + variable, "100%");
            if (!OperatingSystem.IsWindows())
            {
                // There is no way to write a set variable's name for yt-dlp there: the video's folder is used
                FileTypeNames.TemporaryFolder(new FileNameRules { TypeFolders = new() { ["temp"] = folder } }, Library).Should().BeNull();
                WithTemporaryFolder(Library, Path.Combine(Library, "a$notset"), out var kept).ToString().Should().Contain("temp:" + kept);
                return;
            }

            WithTemporaryFolder(Library, folder, out var landing).ToString().Should()
                .Contain("temp:" + landing.Replace("$", "$$").Replace("%", "%%"));
            landing.Should().StartWith(folder);
            // Between two single quotes, and after one alone, yt-dlp changes nothing
            WithTemporaryFolder(Library, Path.Combine(Library, "$a 'b $c' $d it's $e"), out landing).ToString().Should()
                .Contain("temp:" + Path.Combine(Library, "$$a 'b $c' $$d it's $e"));
        }
        finally
        {
            Environment.SetEnvironmentVariable(variable, null);
        }
    }

    [Fact]
    public void FoldersAndExactNames_AreKeptInJsonProfilesAndClones()
    {
        var rules = new FileNameRules
        {
            ExactTypeNames = true,
            TypeTemplates = new() { ["thumbnail"] = "%(id)s.%(ext)s" },
            TypeFolders = new() { ["thumbnail"] = "art", ["infojson"] = " " }
        };
        void Check(FileNameRules? read)
        {
            read!.TypeFolders.Should().Equal(new System.Collections.Generic.Dictionary<string, string> { ["thumbnail"] = "art" });
            read.ExactTypeNames.Should().BeTrue();
        }

        Check(FileNameRules.FromJson(rules.ToJson()));
        var profile = new DownloadProfile { Name = "Example" };
        profile.SetFileNameRules(rules);
        Check(profile.GetFileNameRules());
        Check(ProfilePortabilityService.DeserializeProfiles(ProfilePortabilityService.SerializeProfiles([profile.Clone("Copy")])).Single().GetFileNameRules());
        rules.Clone().TypeFolders!.Clear();
        rules.TypeFolders.Should().HaveCount(2);
        new FileNameRules { TypeFolders = new() { ["thumbnail"] = "art" } }.HasAny.Should().BeTrue();
        new FileNameRules { ExactTypeNames = true }.HasAny.Should().BeFalse("alone it changes nothing");
    }

    [Fact]
    public void ImportedProfiles_KeepSubFoldersAndDropFullPaths()
    {
        var json = System.Text.Json.JsonSerializer.Serialize(new System.Collections.Generic.Dictionary<string, string>
        {
            ["thumbnail"] = "art",
            ["infojson"] = @"C:\Users\someone\info",
            ["temp"] = "/tmp/x",
            ["description"] = @"\\server\share"
        });

        FileNameRules.ReadTemplates(FileNameRules.ImportedFolders(json, out var removed)).Should().ContainSingle().Which.Value.Should().Be("art");
        removed.Should().BeTrue();
        FileNameRules.ImportedFolders(null, out removed).Should().BeNull();
        removed.Should().BeFalse();
    }

    [Fact]
    public void Editor_SetsAFolderPerTypeAndExactNames()
    {
        var editor = new FileNameRulesEditorViewModel { TypeIndex = 1 };
        editor.TypeFolder = "art";
        editor.TypePreview.Should().Be(Path.Combine("art", "How To Build Offline Archives.jpg"));
        editor.TypeTemplate = "%(id)s.%(ext)s";
        editor.ExactTypeNames = true;
        editor.TypePreview.Should().Be(Path.Combine("art", "dQw4w9WgXcQ.jpg"));
        editor.TypeIndex = FileTypeNames.FolderTypes.Length - 1;
        editor.CanNameType.Should().BeFalse();
        editor.TypeFolder.Should().BeNull();
        editor.TypeFolder = "..";
        editor.HasError.Should().BeTrue();
        editor.TypeFolder = "unfinished";
        editor.TypePreview.Should().Be("unfinished");

        var rules = editor.ToRules();
        editor.Load(null);
        editor.HasAny.Should().BeFalse();
        editor.Load(rules);
        editor.TypeIndex.Should().Be(1, "the first type with a name or folder is shown");
        editor.ExactTypeNames.Should().BeTrue();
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
