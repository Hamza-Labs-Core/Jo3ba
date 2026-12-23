using System;
using System.Collections.ObjectModel;
using System.Threading.Tasks;
using System.Diagnostics;
using System.Reflection;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Services;

namespace MakeItOffline.Avalonia.ViewModels;

/// <summary>
/// ViewModel for the About dialog
/// </summary>
public partial class AboutDialogViewModel : ViewModelBase
{
    private readonly IUpdateService? _updateService;
    private readonly AppSettings? _settings;
    private static readonly ILoggerService Logger = LoggerService.ForContext<AboutDialogViewModel>();

    /// <summary>
    /// Event raised when the dialog should close
    /// </summary>
    public event EventHandler? CloseRequested;

    /// <summary>
    /// Application name
    /// </summary>
    public string AppName => "Jo3ba";

    /// <summary>
    /// Application version
    /// </summary>
    [ObservableProperty]
    private string _appVersion = "0.1.0";

    /// <summary>
    /// yt-dlp version
    /// </summary>
    [ObservableProperty]
    private string _ytDlpVersion = Loc.T("Common.Unknown");

    /// <summary>
    /// .NET runtime version
    /// </summary>
    public string DotNetVersion => Environment.Version.ToString();

    /// <summary>
    /// Avalonia version
    /// </summary>
    public string AvaloniaVersion => typeof(global::Avalonia.Application).Assembly.GetName().Version?.ToString(3) ?? "11.3.7";

    /// <summary>
    /// Copyright text
    /// </summary>
    public string Copyright => Loc.F("AboutDialog.Copyright", DateTime.Now.Year);

    /// <summary>
    /// Project description
    /// </summary>
    public string Description => Loc.T("AboutDialog.AModernVideoDownloadingAnd");

    /// <summary>
    /// License text
    /// </summary>
    public string License => Loc.T("AboutDialog.MITLicense");

    /// <summary>
    /// GitHub repository URL
    /// </summary>
    public string GitHubUrl => "https://github.com/Hamza-Labs-Core/Jo3ba";

    public AboutDialogViewModel()
    {
        // Design-time constructor
    }

    public AboutDialogViewModel(IUpdateService? updateService, AppSettings? settings)
    {
        _updateService = updateService;
        _settings = settings;

        LoadVersionInfo();
        _ = LoadSystemInfoAsync();
    }

    /// <summary>
    /// Jo3ba's own update: checking, downloading and Restart &amp; Update. It is the main window's, the same as in
    /// Settings → Tools &amp; updates, so an update started in one shows in the other. Null when there is no main window.
    /// </summary>
    public MainWindowViewModel? Updates { get; init; }

    /// <summary>True when the About window can check for and install updates.</summary>
    public bool CanUpdate => Updates != null;

    /// <summary>Jo3ba's version, the tools with their versions and paths, the OS and the folders (SY8).</summary>
    public ObservableCollection<SystemInfoItem> SystemInformation { get; } = [];

    /// <summary>True while the tools are asked for their versions.</summary>
    [ObservableProperty]
    private bool _isCollectingSystemInfo;

    /// <summary>Said after Copy, or why copying did not work.</summary>
    [ObservableProperty]
    private string? _systemInfoMessage;

    /// <summary>Puts text on the clipboard; set by the dialog, which owns the clipboard.</summary>
    public Func<string, Task>? CopyText { get; set; }

    /// <summary>Collects the system information; replaces what was shown.</summary>
    public async Task LoadSystemInfoAsync(Func<Task<System.Collections.Generic.IReadOnlyList<SystemInfoItem>>>? collect = null)
    {
        IsCollectingSystemInfo = true;
        try
        {
            var items = await (collect ?? (() => SystemInfo.CollectAsync(_settings, AppVersion)))();
            SystemInformation.Clear();
            foreach (var item in items)
                SystemInformation.Add(item);
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "Could not collect the system information");
            SystemInfoMessage = Loc.F("SystemInfo.CouldNotCollect", ex.Message);
        }
        finally
        {
            IsCollectingSystemInfo = false;
        }
    }

    /// <summary>The arguments of the yt-dlp command to test.</summary>
    [ObservableProperty]
    private string _testArguments = "--version";

    /// <summary>The tested command, what it printed and its exit code.</summary>
    [ObservableProperty]
    private string? _testOutput;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RunTestCommand))]
    private bool _isTesting;

    /// <summary>Runs the test; replaced in tests.</summary>
    internal Func<string, Task<string>>? TestRunner { get; set; }

    private bool CanRunTest() => !IsTesting;

    [RelayCommand(CanExecute = nameof(CanRunTest))]
    private async Task RunTest()
    {
        IsTesting = true;
        TestOutput = Loc.T("SystemInfo.Running");
        try
        {
            TestOutput = await (TestRunner ?? (arguments => SystemInfo.TestYtDlpAsync(_settings, arguments)))(TestArguments);
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "yt-dlp test command failed");
            TestOutput = Loc.F("SystemInfo.TestFailed", ex.Message);
        }
        finally
        {
            IsTesting = false;
        }
    }

    [RelayCommand]
    private async Task CopySystemInfo()
    {
        if (CopyText == null || SystemInformation.Count == 0)
            return;

        try
        {
            await CopyText(SystemInfo.ToText(SystemInformation));
            SystemInfoMessage = Loc.T("SystemInfo.Copied");
            Logger.LogInformation("System information copied to the clipboard: {Lines} lines", SystemInformation.Count);
        }
        catch (Exception ex)
        {
            Logger.LogWarning("System information not copied: {Error}", ex.Message);
            SystemInfoMessage = Loc.F("SystemInfo.CouldNotCopy", ex.Message);
        }
    }

    private void LoadVersionInfo()
    {
        // Get app version
        if (_updateService != null)
        {
            AppVersion = _updateService.GetAppVersion();
        }
        else
        {
            try
            {
                var version = Assembly.GetExecutingAssembly().GetName().Version;
                AppVersion = version?.ToString() ?? "0.1.0";
            }
            catch
            {
                AppVersion = "0.1.0";
            }
        }

        // Get yt-dlp version from settings
        if (_settings?.Update?.InstalledYtDlpVersion != null)
        {
            YtDlpVersion = _settings.Update.InstalledYtDlpVersion;
        }
    }

    [RelayCommand]
    private void OpenGitHub()
    {
        try
        {
            SystemShell.Start(new ProcessStartInfo
            {
                FileName = GitHubUrl,
                UseShellExecute = true
            });
        }
        catch
        {
            // Ignore errors opening browser
        }
    }

    [RelayCommand]
    private void Close()
    {
        CloseRequested?.Invoke(this, EventArgs.Empty);
    }
}
