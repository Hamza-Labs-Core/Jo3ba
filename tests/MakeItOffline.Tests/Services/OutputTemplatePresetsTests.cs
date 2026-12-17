using FluentAssertions;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Data.Repositories;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Avalonia.ViewModels.Settings;
using MakeItOffline.Tests.Fixtures;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace MakeItOffline.Tests.Services;

public sealed class OutputTemplatePresetsTests
{
    [Fact]
    public void AllPresets_ShouldPassProfileValidator()
    {
        OutputTemplatePresets.All.Should().NotBeEmpty();
        foreach (var preset in OutputTemplatePresets.All)
        {
            ProfileValidator.ValidateOutputTemplate(preset.Template)
                .Should().BeNull($"preset '{preset.Label}' ({preset.Template}) must be valid");
        }
    }

    [Theory]
    [InlineData(null, "mp4", "How To Build Offline Archives.mp4")]
    [InlineData("%(title)s [%(id)s].%(ext)s", "mkv", "How To Build Offline Archives [dQw4w9WgXcQ].mkv")]
    [InlineData("%(upload_date)s - %(uploader)s - %(title)s.%(ext)s", "webm", "20261210 - Tech Archive - How To Build Offline Archives.webm")]
    [InlineData("%(playlist_index)03d - %(title)s.%(ext)s", "mp3", "001 - How To Build Offline Archives.mp3")]
    [InlineData("%(title)s.%(ext)s", "best", "How To Build Offline Archives.mp4")]
    public void RenderPreview_SubstitutesTokensAndZeroPadding(string? template, string ext, string expected)
    {
        OutputTemplatePresets.RenderPreview(template, ext).Should().Be(expected);
    }

    [Fact]
    public void ProfileEditorViewModel_AppliesPresetAndUpdatesLivePreview()
    {
        using var connection = new SqliteConnection("DataSource=:memory:");
        connection.Open();
        var options = new DbContextOptionsBuilder<MakeItOfflineDbContext>().UseSqlite(connection).Options;
        using (var ctx = new MakeItOfflineDbContext(options))
            ctx.Database.EnsureCreated();

        var profiles = new ProfilesService(new ProfileRepository(new TestDbContextFactory(options)));
        var vm = new ProfileEditorViewModel(profiles);

        vm.OutputTemplatePreview.Should().Be("How To Build Offline Archives.mp4");

        var datePreset = OutputTemplatePresets.All[1];
        vm.FileNames.ApplyPresetCommand.Execute(datePreset);

        vm.OutputTemplate.Should().Be("%(upload_date)s - %(title)s.%(ext)s");
        vm.OutputTemplatePreview.Should().Be("20261210 - How To Build Offline Archives.mp4");

        vm.AudioOnly = true;
        vm.AudioFormat = "m4a";
        vm.OutputTemplatePreview.Should().Be("20261210 - How To Build Offline Archives.m4a");
    }
}
