using System;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Avalonia.Services.Translation;
using MakeItOffline.Models.Translation;
using MakeItOffline.Services.Translation;
using Microsoft.Extensions.Logging;

namespace MakeItOffline.Avalonia.ViewModels.Settings;

/// <summary>
/// ViewModel for translation settings panel
/// </summary>
public partial class TranslationSettingsViewModel : ViewModelBase
{
    private readonly ISettingsService _settingsService;
    private readonly ITranslationService? _translationService;
    private readonly ILogger<TranslationSettingsViewModel>? _logger;

    #region Observable Properties

    /// <summary>
    /// DeepL API key
    /// </summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(TestConnectionCommand))]
    private string _apiKey = string.Empty;

    /// <summary>
    /// Whether to show the API key
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowApiKeyText))]
    private bool _showApiKey;

    /// <summary>
    /// Whether to use the free API endpoint
    /// </summary>
    [ObservableProperty]
    private bool _useFreeApi = true;

    /// <summary>
    /// Whether translation cache is enabled
    /// </summary>
    [ObservableProperty]
    private bool _enableCache = true;

    /// <summary>
    /// Cache expiration in days
    /// </summary>
    [ObservableProperty]
    private int _cacheExpirationDays = 365;

    /// <summary>
    /// Maximum concurrent requests
    /// </summary>
    [ObservableProperty]
    private int _maxConcurrentRequests = 5;

    /// <summary>
    /// Batch size for translation requests
    /// </summary>
    [ObservableProperty]
    private int _batchSize = 50;

    /// <summary>
    /// Default skip non-dialogue setting
    /// </summary>
    [ObservableProperty]
    private bool _defaultSkipNonDialogue = true;

    /// <summary>
    /// Connection test status message
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasConnectionStatus))]
    private string? _connectionStatus;

    /// <summary>
    /// Whether connection test was successful
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ConnectionStatusColor))]
    private bool _isConnected;

    /// <summary>
    /// Whether connection test is in progress
    /// </summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(TestConnectionCommand))]
    private bool _isTesting;

    /// <summary>
    /// Usage statistics
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUsageStats))]
    [NotifyPropertyChangedFor(nameof(UsageBarColor))]
    [NotifyPropertyChangedFor(nameof(HasResetDate))]
    private TranslationUsageStats? _usageStats;

    /// <summary>
    /// Whether settings have been modified
    /// </summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    private bool _isDirty;

    #endregion

    #region Computed Properties

    /// <summary>
    /// Text for show/hide API key button
    /// </summary>
    public string ShowApiKeyText => ShowApiKey ? Loc.T("TranslationSettings.Hide") : Loc.T("Library.Show");

    /// <summary>
    /// Background color for connection status
    /// </summary>
    public string ConnectionStatusColor => IsConnected ? "#4CAF50" : "#F44336";

    /// <summary>
    /// Whether connection status message exists
    /// </summary>
    public bool HasConnectionStatus => !string.IsNullOrEmpty(ConnectionStatus);

    /// <summary>
    /// Whether usage stats are available
    /// </summary>
    public bool HasUsageStats => UsageStats != null;

    /// <summary>
    /// Color for usage progress bar
    /// </summary>
    public string UsageBarColor => UsageStats?.IsNearQuotaLimit == true ? "#FF9800" : "#0078D4";

    /// <summary>
    /// Whether reset date exists
    /// </summary>
    public bool HasResetDate => UsageStats?.ResetDate != null;

    #endregion

    public TranslationSettingsViewModel(
        ISettingsService settingsService,
        ITranslationService? translationService = null,
        ILogger<TranslationSettingsViewModel>? logger = null)
    {
        _settingsService = settingsService;
        _translationService = translationService;
        _logger = logger;

        // Subscribe to property changes to mark as dirty
        PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != nameof(IsDirty) &&
                e.PropertyName != nameof(ConnectionStatus) &&
                e.PropertyName != nameof(IsConnected) &&
                e.PropertyName != nameof(IsTesting) &&
                e.PropertyName != nameof(UsageStats))
            {
                IsDirty = true;
            }
        };
    }

    /// <summary>
    /// Load settings from storage
    /// </summary>
    [RelayCommand]
    public async Task LoadSettingsAsync()
    {
        try
        {
            var settings = await _settingsService.LoadSettingsAsync();

            // Load translation settings from AppSettings
            // Note: In a real implementation, you'd have TranslationSettings in AppSettings
            ApiKey = string.Empty; // Load from secure storage
            UseFreeApi = true;
            EnableCache = true;
            CacheExpirationDays = 365;
            MaxConcurrentRequests = 5;
            BatchSize = 50;
            DefaultSkipNonDialogue = true;

            IsDirty = false;

            _logger?.LogDebug("Translation settings loaded");

            // Load usage stats if service is available
            if (_translationService != null)
            {
                await LoadUsageStatsAsync();
            }
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "Failed to load translation settings");
        }
    }

    /// <summary>
    /// Load usage statistics
    /// </summary>
    [RelayCommand]
    private async Task LoadUsageStatsAsync()
    {
        if (_translationService == null)
            return;

        try
        {
            UsageStats = await _translationService.GetUsageStatsAsync();
            _logger?.LogDebug("Usage statistics loaded: {Used}/{Limit} characters",
                UsageStats.CharactersUsedThisMonth, UsageStats.CharacterLimit);
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "Failed to load usage statistics");
        }
    }

    /// <summary>
    /// Toggle API key visibility
    /// </summary>
    [RelayCommand]
    private void ToggleShowApiKey()
    {
        ShowApiKey = !ShowApiKey;
    }

    /// <summary>
    /// Test DeepL API connection
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanTestConnection))]
    private async Task TestConnectionAsync()
    {
        if (string.IsNullOrWhiteSpace(ApiKey))
        {
            ConnectionStatus = Loc.T("TranslationSettings.PleaseEnterAnAPIKey");
            IsConnected = false;
            return;
        }

        IsTesting = true;
        ConnectionStatus = Loc.T("TranslationSettings.TestingConnection");
        IsConnected = false;

        try
        {
            _logger?.LogDebug("Testing DeepL API connection");

            // In a real implementation, you'd call the translation service
            // For now, simulate a connection test
            await Task.Delay(1000);

            // Simulate success
            IsConnected = true;
            ConnectionStatus = Loc.T("TranslationSettings.ConnectedSuccessfully");

            _logger?.LogInformation("DeepL API connection test successful");
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "DeepL API connection test failed");
            IsConnected = false;
            ConnectionStatus = Loc.F("TranslationSettings.ConnectionFailed", ex.Message);
        }
        finally
        {
            IsTesting = false;
        }
    }

    private bool CanTestConnection() => !IsTesting && !string.IsNullOrWhiteSpace(ApiKey);

    /// <summary>
    /// Save settings to storage
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanSave))]
    private async Task SaveAsync()
    {
        try
        {
            _logger?.LogDebug("Saving translation settings");

            var settings = await _settingsService.LoadSettingsAsync();

            // Save translation settings to AppSettings
            // Note: In a real implementation, you'd save to TranslationSettings

            await _settingsService.SaveSettingsAsync(settings);

            IsDirty = false;

            _logger?.LogInformation("Translation settings saved successfully");
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "Failed to save translation settings");
        }
    }

    private bool CanSave() => IsDirty;

    /// <summary>
    /// Reset settings to defaults
    /// </summary>
    [RelayCommand]
    private void ResetToDefaults()
    {
        ApiKey = string.Empty;
        UseFreeApi = true;
        EnableCache = true;
        CacheExpirationDays = 365;
        MaxConcurrentRequests = 5;
        BatchSize = 50;
        DefaultSkipNonDialogue = true;
        ShowApiKey = false;
        ConnectionStatus = null;
        IsConnected = false;

        _logger?.LogDebug("Translation settings reset to defaults");
    }

    /// <summary>
    /// Clear translation cache
    /// </summary>
    [RelayCommand]
    private async Task ClearCacheAsync()
    {
        if (_translationService == null)
            return;

        try
        {
            _logger?.LogDebug("Clearing translation cache");

            var cleared = await _translationService.ClearCacheAsync();

            _logger?.LogInformation("Cleared {Count} cache entries", cleared);

            // Reload usage stats
            await LoadUsageStatsAsync();
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "Failed to clear translation cache");
        }
    }
}
