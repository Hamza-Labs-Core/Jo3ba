using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Data.Converters;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.VisualTree;
using CommunityToolkit.Mvvm.ComponentModel;
using MakeItOffline.Avalonia.Behaviors;
using MakeItOffline.Avalonia.Converters;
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

        [ObservableProperty]
        private string _state = "Cancelled by user";

        [ObservableProperty]
        private bool _isOn = true;

        [ObservableProperty]
        private int _count = 3;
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

    /// <summary>
    /// The formats and the language of the computer the test needs, whatever computer runs it: English keeps the
    /// computer's own format, and so does the computer's language.
    /// </summary>
    private sealed class Computer : IDisposable
    {
        private readonly (CultureInfo Format, CultureInfo Language) _before = (CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture);

        public Computer(string culture) =>
            (CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture) = (CultureInfo.GetCultureInfo(culture), CultureInfo.GetCultureInfo(culture));

        public void Dispose() => (CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture) = _before;
    }

    [AvaloniaFact]
    public void LanguageSwitchReformatsTheNumbersAndDatesThatAreShown()
    {
        using var computer = new Computer("en-US");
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
            localization.SetLanguage("de");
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
    public void NumberBoxesWriteAndReadNumbersAsTheLanguageDoes()
    {
        using var computer = new Computer("en-US");
        using var localization = new LocalizationService(new AppSettings(), new LoggerService());
        Loc.Use(localization);
        NumberBoxFormat.Register();
        var box = new NumericUpDown { Value = 0.5m, Increment = 0.1m, FormatString = "0.0" };
        var window = new Window { Content = box };
        try
        {
            localization.SetLanguage("de");
            window.Show();
            global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.Equal("0,5", box.Text);

            box.Text = "1,5";
            Assert.Equal(1.5m, box.Value);

            localization.SetLanguage("en");
            Assert.Equal("1.5", box.Text);
            Assert.Equal(1.5m, box.Value);
        }
        finally
        {
            localization.SetLanguage("en");
            Loc.Use(null);
            window.Close();
        }
    }

    /// <summary>The choice of the General page, without the rest of the main window.</summary>
    private sealed class LanguageChoice : ShownObject
    {
        private readonly LocalizationService _localization;

        public LanguageChoice(LocalizationService localization)
        {
            _localization = localization;
            localization.LanguageChanged += (_, _) => OnPropertyChanged(nameof(SelectedLanguage));
        }

        public IReadOnlyList<InterfaceLanguage> AvailableLanguages => _localization.Choices;

        public InterfaceLanguage SelectedLanguage
        {
            get => _localization.Choice;
            set => _localization.SetLanguage(value.Code);
        }
    }

    /// <summary>The first choice shows the computer's language, and is called so in the language that is shown.</summary>
    [AvaloniaFact]
    public void TheComputersLanguageCanBeChosenAndItsNameFollowsTheLanguage()
    {
        using var computer = new Computer("de-DE");
        var settings = new AppSettings();
        using var localization = new LocalizationService(settings, new LoggerService());
        Loc.Use(localization);
        var resources = Application.Current!.Resources.MergedDictionaries;
        resources.Add(localization.Resources);
        var model = new LanguageChoice(localization);
        var box = new ComboBox { DataContext = model, DisplayMemberBinding = new Binding(nameof(InterfaceLanguage.DisplayName)) };
        box.Bind(ItemsControl.ItemsSourceProperty, new Binding(nameof(model.AvailableLanguages)));
        box.Bind(SelectingItemsControl.SelectedItemProperty, new Binding(nameof(model.SelectedLanguage)) { Mode = BindingMode.TwoWay });
        var window = new Window { Content = box };
        try
        {
            window.Show();
            Assert.Equal("English", ShownIn(box));

            box.SelectedIndex = 0;
            global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.Equal("system", settings.Language);
            Assert.Equal("de", localization.CurrentLanguage);
            Assert.Equal("Sprache des Computers", ShownIn(box));

            box.SelectedItem = model.AvailableLanguages.Single(language => language.Code == "fr");
            global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.Equal("fr", settings.Language);
            Assert.Equal("Langue de l’ordinateur", model.AvailableLanguages[0].DisplayName);

            // A reset of the page chooses it again
            SettingsDefaults.Reset(settings, SettingsSection.General);
            global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.Equal(0, box.SelectedIndex);
            Assert.Equal("Sprache des Computers", ShownIn(box));
        }
        finally
        {
            localization.SetLanguage("en");
            Loc.Use(null);
            window.Close();
            resources.Remove(localization.Resources);
        }

        static string? ShownIn(ComboBox box) => box.GetVisualDescendants().OfType<TextBlock>().First(text => text.IsEffectivelyVisible).Text;
    }

    /// <summary>A number box reads what is typed, whichever sign stands before the decimals and whatever the language is.</summary>
    [AvaloniaFact]
    public void NumberBoxesReadEveryDecimalSeparatorInEveryLanguage()
    {
        using var localization = new LocalizationService(new AppSettings(), new LoggerService());
        Loc.Use(localization);
        NumberBoxFormat.Register();
        var box = new NumericUpDown { Value = 7m, Increment = 0.25m, FormatString = "0.##" };
        var whole = new NumericUpDown { Value = 7m, FormatString = "0" };
        var window = new Window { Content = new StackPanel { Children = { box, whole } } };
        var wrong = new List<string>();
        try
        {
            window.Show();
            foreach (var language in LocalizationService.Codes)
            {
                localization.SetLanguage(language);
                global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                foreach (var (typed, number) in new[]
                         {
                             ("0.5", 0.5m), ("0,5", 0.5m), ("0\u066b5", 0.5m), ("2.25", 2.25m), ("2,25", 2.25m), ("2\u066b25", 2.25m),
                             ("12", 12m), ("1.234", 1.234m), ("-1,5", -1.5m)
                         })
                {
                    box.Value = 7m;
                    Type(box, typed);
                    if (box.Value != number)
                        wrong.Add($"{language}: \"{typed}\" is {box.Value}");
                }

                Type(whole, "1500");
                if (whole.Value != 1500m)
                    wrong.Add($"{language}: \"1500\" is {whole.Value}");
                Type(whole, "1.5.0");
                if (whole.Value != 1500m)
                    wrong.Add($"{language}: \"1.5.0\" is {whole.Value}");
            }

            Assert.True(wrong.Count == 0, string.Join("\n", wrong));
        }
        finally
        {
            localization.SetLanguage("en");
            Loc.Use(null);
            window.Close();
        }

        void Type(NumericUpDown number, string text)
        {
            var input = number.GetVisualDescendants().OfType<TextBox>().Single();
            input.Focus();
            input.SelectAll();
            window.KeyTextInput(text);
            window.KeyPressQwerty(global::Avalonia.Input.PhysicalKey.Enter, global::Avalonia.Input.RawInputModifiers.None);
            global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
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

    /// <summary>What a converter words in the interface language follows it, though the value it is given stays the same.</summary>
    [AvaloniaFact]
    public void ConvertersAndClosedDropDownsFollowTheLanguage()
    {
        using var localization = new LocalizationService(new AppSettings(), new LoggerService());
        Loc.Use(localization);
        var resources = Application.Current!.Resources.MergedDictionaries;
        resources.Add(localization.Resources);
        TextBlock Shown(string path, IValueConverter converter, object? parameter = null)
        {
            var text = new TextBlock { DataContext = new RowModel() };
            text.Bind(TextBlock.TextProperty, new Binding(path) { Converter = converter, ConverterParameter = parameter });
            return text;
        }

        var state = Shown("State", ShownTextConverter.Instance);
        var isOn = Shown("IsOn", BoolLocConverter.Instance, "Nav.Queue;Nav.Library");
        var count = Shown("Count", LocFormatConverter.Instance, "DownloadRules.CouldNotSave");
        var item = new ComboBoxItem();
        item.Bind(ContentControl.ContentProperty, item.GetResourceObservable("Loc.Nav.Library"));
        var box = new ComboBox
        {
            Items = { item },
            SelectedIndex = 0,
            SelectionBoxItemTemplate = (IDataTemplate)Application.Current.FindResource("ChosenComboBoxItem")!
        };
        // Its title is the same word in German
        var page = new SettingsPage { Title = "Downloads", ResetCommand = new CommunityToolkit.Mvvm.Input.RelayCommand(() => { }) };
        var window = new Window { Content = new StackPanel { Children = { state, isOn, count, box, page } } };
        try
        {
            window.Show();
            Assert.Equal("Library", box.GetVisualDescendants().OfType<TextBlock>().First(text => text.IsVisible).Text);
            var reset = page.GetVisualDescendants().OfType<Button>().Single();
            Assert.Equal("Reset Downloads to defaults", AutomationProperties.GetName(reset));

            localization.SetLanguage("de");
            window.UpdateLayout();

            Assert.Equal(Loc.Shown("Cancelled by user"), state.Text);
            Assert.NotEqual("Cancelled by user", state.Text);
            Assert.Equal(Loc.T("Nav.Queue"), isOn.Text);
            Assert.Equal(Loc.F("DownloadRules.CouldNotSave", 3), count.Text);
            Assert.Equal(Loc.F("SettingsStyles.ResetToDefaultsFormat", "Downloads"), AutomationProperties.GetName(reset));
            Assert.Equal("Mediathek", box.GetVisualDescendants().OfType<TextBlock>().First(text => text.IsVisible).Text);
        }
        finally
        {
            localization.SetLanguage("en");
            Loc.Use(null);
            window.Close();
            resources.Remove(localization.Resources);
        }
    }
}
