using Avalonia;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Styling;
using MakeItOffline.Avalonia.Models;
using Microsoft.Extensions.Logging;
using System;
using System.Collections.Generic;
using System.Linq;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// Service for managing application themes with dynamic theme switching.
/// </summary>
public class ThemeService : IThemeService
{
    private readonly SettingsService _settingsService;
    private readonly ILogger<ThemeService> _logger;
    private string _currentTheme = "ClassicDark";

    /// <summary>
    /// Event raised when the theme changes.
    /// </summary>
    public event EventHandler<string>? ThemeChanged;

    /// <summary>
    /// Shared canonical list of built-in application themes.
    /// </summary>
    public static IReadOnlyList<ThemeInfo> DefaultThemes { get; } = new[]
    {
        new ThemeInfo("ClassicDark", "Classic Dark", "Neutral dark studio", "#1C222C", "#4CABFF"),
        new ThemeInfo("Jo3baGold", "Jo3ba Gold", "Black and gold, like the logo", "#1E1C17", "#E0B13C"),
        new ThemeInfo("DeepOcean", "Deep Ocean", "Professional dark blue", "#002438", "#30C5F1"),
        new ThemeInfo("ForestNight", "Forest Night", "Natural dark green", "#14251B", "#61C87C"),
        new ThemeInfo("PurpleHaze", "Purple Haze", "Creative dark violet", "#271D34", "#C996F6"),
        new ThemeInfo("CrimsonDark", "Crimson Dark", "Bold crimson dark", "#311C1D", "#FE7D94"),
        new ThemeInfo("LightModern", "Light Modern", "Clean light theme", "#F6F8FB", "#1D5FD1"),
        new ThemeInfo("HighContrast", "High Contrast", "Maximum accessibility", "#1A1C1E", "#FFD23F")
    };

    /// <summary>
    /// Gets the list of available themes.
    /// </summary>
    public IReadOnlyList<ThemeInfo> AvailableThemes => DefaultThemes;

    /// <summary>
    /// Gets the currently active theme ID.
    /// </summary>
    public string CurrentTheme => _currentTheme;

    /// <summary>
    /// Initializes a new instance of the <see cref="ThemeService"/> class.
    /// </summary>
    /// <param name="settingsService">Settings service for persisting theme preference</param>
    /// <param name="logger">Logger instance</param>
    public ThemeService(SettingsService settingsService, ILogger<ThemeService> logger)
    {
        _settingsService = settingsService ?? throw new ArgumentNullException(nameof(settingsService));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>
    /// Sets the active theme and persists the preference.
    /// </summary>
    /// <param name="themeName">The theme ID to activate</param>
    public void SetTheme(string themeName)
    {
        try
        {
            var app = Application.Current;
            if (app == null)
            {
                _logger.LogWarning("Cannot set theme: Application.Current is null");
                return;
            }

            // Validate theme exists
            if (!AvailableThemes.Any(t => t.Id == themeName))
            {
                _logger.LogWarning("Theme '{ThemeName}' not found, falling back to ClassicDark", themeName);
                themeName = "ClassicDark";
            }

            // Create resource include for the new theme
            var themeUri = new Uri($"avares://Jo3ba/Themes/{themeName}Theme.axaml");
            var theme = new ResourceInclude(themeUri)
            {
                Source = themeUri
            };

            // Find and remove existing color theme resource (not BaseTheme)
            // Color themes are named like "ClassicDarkTheme.axaml", "DeepOceanTheme.axaml", etc.
            var existingTheme = app.Resources.MergedDictionaries
                .OfType<ResourceInclude>()
                .FirstOrDefault(d => d.Source?.ToString().Contains("/Themes/") == true &&
                                     d.Source?.ToString().EndsWith("Theme.axaml") == true &&
                                     !d.Source?.ToString().Contains("BaseTheme") == true);

            if (existingTheme != null)
            {
                app.Resources.MergedDictionaries.Remove(existingTheme);
                _logger.LogDebug("Removed existing theme: {ExistingTheme}", existingTheme.Source);
            }

            // Add new theme to merged dictionaries
            app.Resources.MergedDictionaries.Add(theme);

            // Built-in controls pick their own colors from the variant, so it has to match the theme
            app.RequestedThemeVariant = themeName == "LightModern" ? ThemeVariant.Light : ThemeVariant.Dark;
            _currentTheme = themeName;

            // Persist theme preference
            _settingsService.Settings.Theme = themeName;
            _settingsService.SaveSettings();

            _logger.LogInformation("Theme changed to: {ThemeName}", themeName);

            // Notify subscribers
            ThemeChanged?.Invoke(this, themeName);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to set theme to '{ThemeName}'", themeName);
            throw;
        }
    }
}
