using CommunityToolkit.Mvvm.ComponentModel;
using System;
using System.Reflection;
using MakeItOffline.Avalonia.Services;

namespace MakeItOffline.Avalonia.ViewModels;

/// <summary>
/// ViewModel for the splash screen that displays during application initialization
/// </summary>
public partial class SplashViewModel : ViewModelBase
{
    [ObservableProperty]
    private string _statusMessage = Loc.T("Splash.Initializing");

    [ObservableProperty]
    private int _progressValue = 0;

    [ObservableProperty]
    private int _progressMaximum = 100;

    [ObservableProperty]
    private bool _isIndeterminate = false;

    [ObservableProperty]
    private bool _isLoading = true;

    [ObservableProperty]
    private string _version = string.Empty;

    [ObservableProperty]
    private string _progressText = string.Empty;

    public SplashViewModel()
    {
        // Get version from assembly
        var version = Assembly.GetExecutingAssembly()
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?
            .InformationalVersion ?? "1.0.0-beta.38";

        // Clean up version string (remove commit hash if present)
        var plusIndex = version.IndexOf('+');
        if (plusIndex > 0)
        {
            version = version.Substring(0, plusIndex);
        }

        Version = Loc.F("About.VersionFormat", version);
    }

    /// <summary>
    /// Updates the status message displayed to the user
    /// </summary>
    public void UpdateStatus(string message)
    {
        StatusMessage = message;
    }

    /// <summary>
    /// Updates the progress bar with a specific value
    /// </summary>
    public void UpdateProgress(int current, int maximum)
    {
        IsIndeterminate = false;
        ProgressValue = current;
        ProgressMaximum = maximum;
        ProgressText = Loc.F("Splash.ProgressOf", current, maximum);
    }

    /// <summary>
    /// Updates the progress bar with a percentage
    /// </summary>
    public void UpdateProgressPercentage(int percentage)
    {
        IsIndeterminate = false;
        ProgressValue = percentage;
        ProgressMaximum = 100;
        ProgressText = $"{percentage}%";
    }

    /// <summary>
    /// Sets the progress bar to indeterminate mode
    /// </summary>
    public void SetIndeterminate(bool isIndeterminate)
    {
        IsIndeterminate = isIndeterminate;
        if (isIndeterminate)
        {
            ProgressText = string.Empty;
        }
    }

    /// <summary>
    /// Marks initialization as complete
    /// </summary>
    public void SetComplete()
    {
        IsLoading = false;
        StatusMessage = Loc.T("Splash.Ready");
        ProgressValue = ProgressMaximum;
        ProgressText = "100%";
    }
}
