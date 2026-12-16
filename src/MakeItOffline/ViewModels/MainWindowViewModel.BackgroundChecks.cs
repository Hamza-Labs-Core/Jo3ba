using System;
using System.Collections.Generic;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using MakeItOffline.Avalonia.Services;

namespace MakeItOffline.Avalonia.ViewModels;

/// <summary>
/// The line under Settings → Subscriptions → Check for new videos that tells when the next background check runs.
/// </summary>
public partial class MainWindowViewModel
{
    private static readonly Lazy<IReadOnlyDictionary<string, string>> EnglishText = new(() => LocalizationService.LoadCatalog("en"));

    /// <summary>"Next check at 14:05", "Background checks are off" or "Checking subscriptions now".</summary>
    [ObservableProperty]
    private string _backgroundCheckStatus = string.Empty;

    private void HookBackgroundCheckStatus()
    {
        if (_pollingService == null)
            return;

        _pollingService.NextCheckChanged -= OnNextCheckChanged;
        _pollingService.NextCheckChanged += OnNextCheckChanged;
        UpdateBackgroundCheckStatus();
    }

    private void OnNextCheckChanged(object? sender, EventArgs e) => PostBackgroundCheckStatus();

    private void PostBackgroundCheckStatus()
    {
        if (global::Avalonia.Application.Current == null || Dispatcher.UIThread.CheckAccess())
            UpdateBackgroundCheckStatus();
        else
            Dispatcher.UIThread.Post(UpdateBackgroundCheckStatus);
    }

    internal void UpdateBackgroundCheckStatus()
    {
        if (_pollingService == null)
            return;

        try
        {
            BackgroundCheckStatus = _pollingService.DescribeNextCheck(BackgroundCheckText);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not show the next background check time");
        }
    }

    private string BackgroundCheckText(string key)
    {
        if (_localization != null)
            return _localization[key];

        return EnglishText.Value.TryGetValue(key, out var text) ? text : key;
    }
}
