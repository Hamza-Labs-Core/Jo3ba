using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Data;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.VisualTree;
using CommunityToolkit.Mvvm.ComponentModel;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Avalonia.Views;
using MakeItOffline.Avalonia.Views.Settings;
using MakeItOffline.Avalonia.Views.Settings.Sections;

namespace MakeItOffline.UI.Tests.Views;

public partial class LocalizationTests
{
    /// <summary>A row of a list, like a video: its object never says that a property changed.</summary>
    private sealed class PlainRow : ShownItem
    {
        public double Amount { get; set; }
        public DateTime Day { get; set; }
    }

    private sealed partial class RowModel : ShownObject
    {
        [ObservableProperty]
        private double _amount;
    }

    [AvaloniaFact]
    public void LanguageSwitchUpdatesOpenWindowAndGeneralLabels()
    {
        var settings = new AppSettings();
        var localization = new LocalizationService(settings, new LoggerService());
        var resources = Application.Current!.Resources.MergedDictionaries;
        resources.Add(localization.Resources);
        var window = new MainWindow();
        try
        {
            var general = new GeneralSection();
            window.Content = general;
            window.Show();

            var row = general.GetLogicalDescendants().OfType<SettingRow>().Single(r => r.Title == "Interface language");
            localization.SetLanguage("ar");
            Assert.Equal("ar", settings.Language);
            Assert.Equal("لغة الواجهة", row.Title);
            Assert.Equal(FlowDirection.RightToLeft, window.FlowDirection);

            localization.SetLanguage("en");
            Assert.Equal("Interface language", row.Title);
            Assert.Equal(FlowDirection.LeftToRight, window.FlowDirection);
        }
        finally
        {
            window.Close();
            resources.Remove(localization.Resources);
        }
    }

    [AvaloniaFact]
    public void LanguageSwitchReformatsTheNumbersAndDatesThatAreShown()
    {
        var settings = new AppSettings();
        using var localization = new LocalizationService(settings, new LoggerService());
        Loc.Use(localization);
        var resources = Application.Current!.Resources.MergedDictionaries;
        resources.Add(localization.Resources);

        var plain = new PlainRow { Amount = 1234567.5, Day = new DateTime(2026, 12, 24, 15, 7, 0) };
        var model = new RowModel { Amount = plain.Amount };
        var row = new TextBlock { DataContext = plain };
        row.Bind(TextBlock.TextProperty, new Binding("Amount") { StringFormat = "{0:N1}" });
        var day = new TextBlock { DataContext = plain };
        day.Bind(TextBlock.TextProperty, new Binding("Day") { StringFormat = "{0:d}" });
        var summary = new TextBlock { DataContext = model };
        summary.Bind(TextBlock.TextProperty, new Binding("Amount") { StringFormat = "{0:N1}" });
        var window = new Window { Content = new StackPanel { Children = { row, day, summary } } };
        try
        {
            window.Show();
            var own = localization.DisplayCulture;
            Assert.Equal(plain.Amount.ToString("N1", own), row.Text);
            Assert.Equal(plain.Amount.ToString("N1", own), summary.Text);

            // A language other than the computer's changes the format, without reopening the window
            var language = new[] { "de", "fr", "ar" }.First(code =>
            {
                localization.SetLanguage(code);
                return localization.DisplayCulture.Name != own.Name;
            });
            var culture = localization.DisplayCulture;

            Assert.Equal(culture.Name, CultureInfo.CurrentCulture.Name);
            Assert.Equal(plain.Amount.ToString("N1", culture), row.Text);
            Assert.Equal(plain.Day.ToString("d", culture), day.Text);
            Assert.Equal(plain.Amount.ToString("N1", culture), summary.Text);
            Assert.NotEqual(plain.Amount.ToString("N1", own), row.Text);
        }
        finally
        {
            localization.SetLanguage("en");
            Loc.Use(null);
            window.Close();
            resources.Remove(localization.Resources);
        }
    }
    [AvaloniaFact]
    public void ListsAndDropDownsFollowTheLanguageAndKeepWhatIsSelected()
    {
        var settings = new AppSettings();
        using var localization = new LocalizationService(settings, new LoggerService());
        Loc.Use(localization);
        var rows = Enumerable.Range(0, 200).Select(_ => new ShownLabel(Loc.T("Nav.Library"))).ToList();
        FormChoice<string>[] choices = [new("keep", Loc.T("Nav.Queue")), new("saved", Loc.T("Nav.Library"))];
        var list = new ListBox { ItemsSource = rows, Height = 200 };
        var box = new ComboBox { ItemsSource = choices, SelectedValueBinding = new Binding("Value"), SelectedValue = "saved" };
        var window = new Window { Content = new StackPanel { Children = { list, box } }, Width = 400, Height = 400 };
        try
        {
            window.Show();
            list.SelectedIndex = 150;
            list.ScrollIntoView(150);
            window.UpdateLayout();
            var offset = ((IScrollable)list.Scroll!).Offset;
            Assert.True(offset.Y > 0);
            var changes = 0;
            list.SelectionChanged += (_, _) => changes++;
            box.SelectionChanged += (_, _) => changes++;

            localization.SetLanguage("de");
            window.UpdateLayout();

            var shown = list.GetVisualDescendants().OfType<TextBlock>().Select(text => text.Text).ToList();
            Assert.NotEmpty(shown);
            Assert.All(shown, text => Assert.Equal("Mediathek", text));
            Assert.Contains("Mediathek", box.GetVisualDescendants().OfType<TextBlock>().Select(text => text.Text));
            Assert.Equal((150, "saved", 0), (list.SelectedIndex, box.SelectedValue, changes));
            Assert.Equal(offset, ((IScrollable)list.Scroll!).Offset);
        }
        finally
        {
            localization.SetLanguage("en");
            Loc.Use(null);
            window.Close();
        }
    }
}
