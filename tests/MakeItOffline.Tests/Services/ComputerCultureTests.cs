using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Data.Repositories;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Models.Import;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Avalonia.ViewModels;
using MakeItOffline.Tests.Fixtures;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace MakeItOffline.Tests.Services;

/// <summary>
/// What a computer in Saudi Arabia (Hijri years) or Turkey (I is not the capital of i) must not change: file names,
/// saved dates, and what counts as the same name.
/// </summary>
public sealed class ComputerCultureTests : IDisposable
{
    private readonly CultureInfo _before = CultureInfo.CurrentCulture;
    private readonly SqliteConnection _connection = TestDatabase.InMemory();
    private readonly TestDbContextFactory _library;

    public ComputerCultureTests()
    {
        _connection.Open();
        var options = new DbContextOptionsBuilder<MakeItOfflineDbContext>().UseSqlite(_connection.ConnectionString).Options;
        _library = new TestDbContextFactory(options);
        using var context = new MakeItOfflineDbContext(options);
        context.Database.EnsureCreated();
    }

    public void Dispose()
    {
        CultureInfo.CurrentCulture = _before;
        _connection.Dispose();
    }

    [Fact]
    public void DatesInFileNamesAreGregorian()
    {
        // Linux writes the dates of Saudi Arabia with ordinary years, Windows with those of the Hijri calendar
        CultureInfo.CurrentCulture = new[] { "ar-SA", "th-TH" }.Select(CultureInfo.GetCultureInfo)
            .First(culture => new DateTime(2026, 12, 24).ToString("yyyy", culture) != "2026");
        var year = DateTime.Now.Year.ToString(CultureInfo.InvariantCulture);

        Assert.StartsWith($"jo3ba-export-{year}-", LibraryExportService.GetDefaultExportFileName());
        Assert.StartsWith($"jo3ba-channel-Speaker-{year}-", SourceExportFlow.DefaultFileName(true, "Speaker"));
        Assert.StartsWith("2026-12-24 09:30:00", new BackupInfo("x.db", new DateTime(2026, 12, 24, 9, 30, 0), 1, BackupKind.Manual, null).DisplayName);
    }

    /// <summary>A date written with digits for a file, a saved note or a list names the calendar it is in.</summary>
    [Fact]
    public void DatesWithTheYearInDigitsAreWrittenWithoutTheCulture()
    {
        var date = new Regex(@"[:""]yyyy-?MM");
        // Serilog writes the times of the logs without a culture
        var others = new Regex(@"Invariant|TimeFormat|\{Timestamp:|\b_?[lL]ogger\w*\??\.|TryParseExact");

        Assert.Equal([], LinesOf((line, before) => date.IsMatch(line) && !others.IsMatch(before + line)));
    }

    [Fact]
    public async Task TagsFoldersAndCommentsAreFoundInTurkeyWhateverTheirCase()
    {
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("tr-TR");
        Assert.NotEqual("i", "I".ToLower());
        var tags = new TagRepository(_library);
        await tags.AddAsync(new Tag { Name = "Interviews" });
        var folders = new FolderRepository(_library);
        await folders.AddAsync(new Folder { Name = "Interviews" });

        Assert.NotNull(await tags.GetByNameAsync("INTERVIEWS"));
        Assert.True(await tags.NameExistsAsync("INTERVIEWS"));
        Assert.Single(await tags.SearchByNameAsync("INTER"));
        Assert.NotNull(await folders.GetByNameAsync("INTERVIEWS"));
        Assert.True(await folders.NameExistsAsync("INTERVIEWS"));

        var comment = new VideoComment("1", null, "Iris", "This is fine", null, null, false, false, false);
        foreach (var filter in new[] { "IRIS", "THIS IS" })
        {
            Assert.True(new CommentFilter(filter).ToPredicate()!(comment));
            Assert.True(new CommentFilter(filter, IsRegex: true).ToPredicate()!(comment));
        }

        var matcher = new SubscriptionMatcher([new Channel { Name = "Mini Films", Url = "https://example.com/a" }], []);
        Assert.NotNull(matcher.FindSameName(new SubscriptionCandidate(SubscriptionKind.Channel, "https://example.com/b", Title: "MINI FILMS")));
    }

    /// <summary>Arabic is found with and without its vowel marks, whatever the computer is; é is still not e.</summary>
    [Theory]
    [InlineData("en-US")]
    [InlineData("ar-SA")]
    [InlineData("de-DE")]
    public void ArabicIsFoundWithAndWithoutItsVowelMarks(string computer)
    {
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(computer);
        const string bare = "محمد", marked = "مُحَمَّد", stretched = "محـــمد";
        foreach (var written in new[] { bare, marked, stretched })
        {
            var matcher = new SubscriptionMatcher([new Channel { Name = written, Url = "https://example.com/a" }], []);
            foreach (var typed in new[] { bare, marked, stretched })
            {
                Assert.True(new CommentFilter(typed).ToPredicate()!(Comment($"قال {written} نعم")), $"{typed} in {written}");
                Assert.NotNull(matcher.FindSameName(new SubscriptionCandidate(SubscriptionKind.Channel, "https://example.com/b", Title: typed)));
            }
        }

        Assert.False(new CommentFilter("\u064e").ToPredicate()!(Comment(bare)));
        Assert.False(new CommentFilter("cafe").ToPredicate()!(Comment("café")));
        Assert.True(new CommentFilter("CAFÉ").ToPredicate()!(Comment("café")));

        static VideoComment Comment(string text) => new("1", null, "A", text, null, null, false, false, false);
    }

    /// <summary>
    /// Whether two names are the same does not depend on the computer; only the order of a list does. The columns of a
    /// query (<c>t.Name.ToLower()</c>) are lowered by the database.
    /// </summary>
    [Fact]
    public void NothingIsMatchedWithTheRulesOfTheCulture()
    {
        var cased = new Regex(@"\.To(Lower|Upper)\(\)|char\.To(Lower|Upper)\(|(\.Equals|Contains|StartsWith|EndsWith|IndexOf)\([^;]*StringComparison\.CurrentCulture|(Dictionary|HashSet)<.*StringComparer\.CurrentCulture");
        var column = new Regex(@"\b[a-z]\.(?:\w+!?\.|Trim\(\)\.)+ToLower\(\)");
        // The compiler makes a generated expression, with the culture it runs in
        var expression = new Regex(@"RegexOptions\.IgnoreCase(?!.*CultureInvariant)(?<!CultureInvariant.*)");

        Assert.Equal([], LinesOf((line, before) => cased.IsMatch(column.Replace(line, string.Empty))
                                                   || (expression.IsMatch(line) && !(before + line).Contains("GeneratedRegex"))));
    }

    /// <summary>The lines of the app that <paramref name="isWrong"/>, which also gets the three lines before each.</summary>
    private static List<string> LinesOf(Func<string, string, bool> isWrong)
    {
        var found = new List<string>();
        var source = LocalizationCoverageTests.SourceDir();
        foreach (var file in Directory.EnumerateFiles(source, "*.cs", SearchOption.AllDirectories).Where(file => !LocalizationCoverageTests.IsBuildOutput(file)))
        {
            var name = Path.GetRelativePath(source, file).Replace('\\', '/');
            if (name.StartsWith("Migrations/"))
                continue;
            var lines = File.ReadAllLines(file);
            for (var i = 0; i < lines.Length; i++)
            {
                if (!lines[i].TrimStart().StartsWith("//") && isWrong(lines[i], string.Concat(lines[Math.Max(0, i - 3)..i])))
                    found.Add($"{name}:{i + 1}: {lines[i].Trim()}");
            }
        }

        return found;
    }
}
