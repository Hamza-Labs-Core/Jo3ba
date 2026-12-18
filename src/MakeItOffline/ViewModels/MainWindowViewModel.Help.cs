using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MakeItOffline.Avalonia.Services;

namespace MakeItOffline.Avalonia.ViewModels;

/// <summary>
/// The help pages (ST8): the user guide's sections, searchable, in a panel over the window, with each section's
/// page on GitHub one click away.
/// </summary>
public partial class MainWindowViewModel
{
    /// <summary>Where the sections come from; tests give their own.</summary>
    internal Func<IReadOnlyList<HelpSection>> LoadHelpSections { get; set; } = () => HelpPages.Sections;

    /// <summary>The sections that match <see cref="HelpSearch"/>.</summary>
    public ObservableCollection<HelpSection> HelpSections { get; } = new();

    [ObservableProperty]
    private bool _isHelpOpen;

    [ObservableProperty]
    private string _helpSearch = string.Empty;

    [ObservableProperty]
    private HelpSection? _selectedHelpSection;

    /// <summary>True when the search finds nothing.</summary>
    public bool HasNoHelpSections => HelpSections.Count == 0;

    [RelayCommand]
    private void OpenHelp()
    {
        _logger.LogInformation("Opening the help pages");
        HelpSearch = string.Empty;
        FilterHelpSections();
        IsHelpOpen = true;
    }

    [RelayCommand]
    private void CloseHelp()
    {
        _logger.LogDebug("Closing the help pages");
        IsHelpOpen = false;
    }

    /// <summary>Opens the chosen section (or the whole guide) on GitHub.</summary>
    [RelayCommand]
    private void OpenHelpOnline()
    {
        var url = SelectedHelpSection?.OnlineUrl ?? HelpPages.GuideUrl;
        _logger.LogInformation("Opening the user guide online: {Url}", url);
        try
        {
            SystemShell.Start(new ProcessStartInfo { FileName = url, UseShellExecute = true });
        }
        catch (Exception ex)
        {
            _logger.LogWarning("Could not open the user guide online: {Error}", ex.Message);
        }
    }

    partial void OnHelpSearchChanged(string value) => FilterHelpSections();

    private void FilterHelpSections()
    {
        var keep = SelectedHelpSection;
        var found = HelpPages.Find(LoadHelpSections(), HelpSearch);
        HelpSections.Clear();
        foreach (var section in found)
            HelpSections.Add(section);
        SelectedHelpSection = keep != null && HelpSections.Contains(keep)
            ? keep
            : HelpSections.Count > 0 ? HelpSections[0] : null;
        OnPropertyChanged(nameof(HasNoHelpSections));
    }
}
