using FluentAssertions;
using Microsoft.EntityFrameworkCore;

namespace MakeItOffline.Cli.Tests;

/// <summary>
/// Settings → Site logins, and a download that needs one: the row and the toast offer Add login, the form opens with
/// the site filled in, and the retried download gets the login through a config file, never on the command line.
/// </summary>
[Collection(AppCollection.Name)]
public sealed class SiteLoginTests(AppFixture app) : IAsyncLifetime
{
    private const string Items = "#QueueItemsControl";
    private const string Password = "Tiger-Lily-4417";

    private string LoginFiles => Path.Combine(app.Root, "Local", "Jo3ba", "temp", "logins");

    public async Task InitializeAsync()
    {
        await app.RunAsync("home");
    }

    public async Task DisposeAsync()
    {
        // A login left behind would be used by every other test's downloads from that site
        await using (var context = app.OpenDatabase())
        {
            await context.SiteCredentials.ExecuteDeleteAsync();
        }

        await app.RunAsync("home");
    }

    [Fact]
    public async Task AddLogin_ShouldListItAndKeepThePasswordOutOfTheDatabase()
    {
        await app.RunAsync("open", "settings", "Network");
        await app.RunAsync("click", "button:Add site login");
        await app.RunAsync("wait", "Login site");
        await app.RunAsync("click", "button:Save login");
        (await app.RunAsync("text")).Should().Contain("Enter the site", "an empty form is refused");

        await app.RunAsync("type", "Login site", "https://www.members-only.example/videos/42");
        await app.RunAsync("type", "Login username", "tester");
        await app.RunAsync("type", "Login password", Password);
        await app.RunAsync("click", "button:Save login");
        await app.RunAsync("wait", "#SiteLoginsList >> row:members-only.example");
        (await app.RunAsync("text")).Should().Contain("Login for members-only.example added").And.NotContain(Password);

        await using (var context = app.OpenDatabase())
        {
            var saved = await context.SiteCredentials.SingleAsync(c => c.SiteDomain == "members-only.example");
            saved.Username.Should().Be("tester");
            saved.EncryptedPassword.Should().NotContain(Password).And.StartWith("aesgcm:", "tests use the key file, never the system's store");
        }

        await app.RunAsync("click", "#SiteLoginsList >> row:members-only.example >> Remove");
        await app.RunAsync("wait", "#SiteLoginsList >> row:members-only.example", "--gone");
        await using (var context = app.OpenDatabase())
        {
            (await context.SiteCredentials.AnyAsync(c => c.SiteDomain == "members-only.example")).Should().BeFalse();
        }
    }

    [Fact]
    public async Task ADownloadThatNeedsALogin_ShouldOfferAddLogin_AndUseTheLoginWithoutShowingThePassword()
    {
        const string id = "login000071";
        await app.RunAsync("vm", "run", "Queue.ClearAll"); // downloads other tests left move this one's row
        await app.RunAsync("open", "queue");
        await app.RunAsync("click", "tab:Downloads");
        await app.RunAsync("click", "#AddUrlButton");
        await app.RunAsync("type", "textbox:URL", $"https://www.youtube.com/watch?v={id}");
        await app.RunAsync("click", "button:Add");
        await app.RunAsync("click", "Start queue");

        // The row and the toast both say what to do
        await app.RunAsync("wait", $"{Items} >> row:{id} >> Add login", "--timeout", "60");
        await app.RunAsync("wait", "text:This site needs a login");
        await app.RunAsync("click", "button:Copy log");
        (await app.RunAsync("clipboard")).Should().StartWith("Log: app-", "the toast copies the shareable log");
        await app.RunAsync("menu", "button:Copy log", "Copy full log (shows addresses, titles and paths)");
        await AppFixture.EventuallyAsync(async () => (await app.RunAsync("clipboard")).StartsWith("Full log: "),
            "the right-click menu copies the full log");
        await app.RunAsync("click", "button:Dismiss");

        await app.RunAsync("click", $"{Items} >> row:{id} >> Add login");
        await app.RunAsync("wait", "Login site", "--value", "youtube.com");
        await app.RunAsync("type", "Login username", "viewer");
        await app.RunAsync("type", "Login password", Password);
        await app.RunAsync("click", "button:Save login");
        await app.RunAsync("wait", "#SiteLoginsList >> row:youtube.com");

        // Retried with the login: it is read from a config file that is gone afterwards
        await app.RunAsync("open", "queue");
        await app.RunAsync("click", "tab:Downloads");
        await app.RunAsync("click", $"{Items} >> row:{id} >> Retry");
        await AppFixture.EventuallyAsync(
            async () => (await app.RunAsync("rows", Items)).Split('\n').Any(l => l.Contains(id) && l.Contains("Complete")),
            "the download succeeds with the login", 60, async () => await app.RunAsync("rows", Items) + "\n" + app.ReadLog(id));

        var runs = (await app.ReadYtDlpLogAsync()).Where(l => l.Contains(id)).ToList();
        runs.Should().Contain(l => l.Contains("--config-locations"));
        runs.Should().NotContain(l => l.Contains(Password) || l.Contains("--password"));
        app.ReadLog(Password).Split('\n').Should().NotContain(l => l.Contains(Password), "the password is never logged");
        (Directory.Exists(LoginFiles) ? Directory.GetFileSystemEntries(LoginFiles) : []).Should().BeEmpty("the config file is deleted when the download ends");

        await app.RunAsync("vm", "run", "Queue.ClearAll");
    }
}
