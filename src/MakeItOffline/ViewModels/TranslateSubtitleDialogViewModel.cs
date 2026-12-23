using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MakeItOffline.Avalonia.Services.Translation;
using MakeItOffline.Models.Translation;
using MakeItOffline.Services.Translation;
using Microsoft.Extensions.Logging;
using MakeItOffline.Avalonia.Services;

namespace MakeItOffline.Avalonia.ViewModels;

/// <summary>
/// ViewModel for the subtitle translation dialog
/// </summary>
public partial class TranslateSubtitleDialogViewModel : ViewModelBase
{
    private readonly ITranslationService _translationService;
    private readonly ILogger<TranslateSubtitleDialogViewModel>? _logger;
    private CancellationTokenSource? _cancellationTokenSource;

    #region Observable Properties

    /// <summary>
    /// Selected subtitle files to translate
    /// </summary>
    [ObservableProperty]
    private ObservableCollection<SubtitleFileViewModel> _selectedSubtitles = new();

    /// <summary>
    /// Available source languages (null = auto-detect)
    /// </summary>
    [ObservableProperty]
    private ObservableCollection<TranslationLanguage?> _sourceLanguages = new();

    /// <summary>
    /// Available target languages
    /// </summary>
    [ObservableProperty]
    private ObservableCollection<TranslationLanguage> _targetLanguages = new();

    /// <summary>
    /// Selected source language (null = auto-detect)
    /// </summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(EstimateCostCommand))]
    [NotifyCanExecuteChangedFor(nameof(TranslateCommand))]
    private TranslationLanguage? _selectedSourceLanguage;

    /// <summary>
    /// Selected target language
    /// </summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(EstimateCostCommand))]
    [NotifyCanExecuteChangedFor(nameof(TranslateCommand))]
    private TranslationLanguage? _selectedTargetLanguage;

    /// <summary>
    /// Skip non-dialogue text (e.g., [MUSIC], [APPLAUSE])
    /// </summary>
    [ObservableProperty]
    private bool _skipNonDialogue = true;

    /// <summary>
    /// Use translation cache
    /// </summary>
    [ObservableProperty]
    private bool _useCache = true;

    /// <summary>
    /// Cost estimate for translation
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCostEstimate))]
    private TranslationCostEstimate? _costEstimate;

    /// <summary>
    /// Progress percentage (0-100)
    /// </summary>
    [ObservableProperty]
    private double _progressPercentage;

    /// <summary>
    /// Progress message
    /// </summary>
    [ObservableProperty]
    private string? _progressMessage;

    /// <summary>
    /// Current file being translated
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCurrentFile))]
    private string? _currentFile;

    /// <summary>
    /// Whether translation is in progress
    /// </summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(EstimateCostCommand))]
    [NotifyCanExecuteChangedFor(nameof(TranslateCommand))]
    [NotifyCanExecuteChangedFor(nameof(CancelCommand))]
    [NotifyCanExecuteChangedFor(nameof(CloseCommand))]
    private bool _isTranslating;

    /// <summary>
    /// Whether cost estimation is in progress
    /// </summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(EstimateCostCommand))]
    [NotifyCanExecuteChangedFor(nameof(TranslateCommand))]
    private bool _isEstimating;

    /// <summary>
    /// Error message if operation failed
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasErrorMessage))]
    private string? _errorMessage;

    /// <summary>
    /// Success message after translation
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSuccessMessage))]
    private string? _successMessage;

    /// <summary>
    /// Translation complete flag
    /// </summary>
    [ObservableProperty]
    private bool _isComplete;

    #endregion

    #region Computed Properties

    /// <summary>
    /// Whether the user can translate
    /// </summary>
    public bool CanTranslate =>
        !IsTranslating &&
        !IsEstimating &&
        SelectedSubtitles.Count > 0 &&
        SelectedTargetLanguage != null;

    /// <summary>
    /// Display text for selected files count
    /// </summary>
    public string SelectedFilesText =>
        SelectedSubtitles.Count == 1
            ? Loc.T("TranslateSubtitleDialog.T1SubtitleFileSelected")
            : Loc.F("TranslateSubtitleDialog.SubtitleFilesSelected", SelectedSubtitles.Count);

    /// <summary>
    /// Whether cost estimate exists
    /// </summary>
    public bool HasCostEstimate => CostEstimate != null;

    /// <summary>
    /// Whether current file is set
    /// </summary>
    public bool HasCurrentFile => !string.IsNullOrEmpty(CurrentFile);

    /// <summary>
    /// Whether error message exists
    /// </summary>
    public bool HasErrorMessage => !string.IsNullOrEmpty(ErrorMessage);

    /// <summary>
    /// Whether success message exists
    /// </summary>
    public bool HasSuccessMessage => !string.IsNullOrEmpty(SuccessMessage);

    #endregion

    public TranslateSubtitleDialogViewModel(
        ITranslationService translationService,
        ILogger<TranslateSubtitleDialogViewModel>? logger = null)
    {
        _translationService = translationService;
        _logger = logger;
    }

    /// <summary>
    /// Initialize the dialog with subtitle files
    /// </summary>
    public async Task InitializeAsync(IEnumerable<SubtitleFileViewModel> subtitles)
    {
        SelectedSubtitles.Clear();
        foreach (var subtitle in subtitles)
        {
            SelectedSubtitles.Add(subtitle);
        }

        await LoadLanguagesAsync();
        OnPropertyChanged(nameof(SelectedFilesText));
    }

    /// <summary>
    /// Load available languages from translation service
    /// </summary>
    [RelayCommand]
    private async Task LoadLanguagesAsync()
    {
        try
        {
            _logger?.LogDebug("Loading available translation languages");

            var languages = await _translationService.GetAvailableLanguagesAsync();
            var languageList = languages.ToList();

            SourceLanguages.Clear();
            SourceLanguages.Add(null); // Auto-detect option
            foreach (var lang in languageList)
            {
                SourceLanguages.Add(lang);
            }

            TargetLanguages.Clear();
            foreach (var lang in languageList)
            {
                TargetLanguages.Add(lang);
            }

            // Set defaults
            SelectedSourceLanguage = null; // Auto-detect
            SelectedTargetLanguage = TargetLanguages.FirstOrDefault(l => l.Code == "en");

            _logger?.LogInformation("Loaded {Count} translation languages", languageList.Count);
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "Failed to load translation languages");
            ErrorMessage = Loc.F("TranslateSubtitleDialog.FailedToLoadLanguages", ex.Message);
        }
    }

    /// <summary>
    /// Estimate translation cost
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanEstimate))]
    private async Task EstimateCostAsync()
    {
        if (SelectedTargetLanguage == null || SelectedSubtitles.Count == 0)
            return;

        IsEstimating = true;
        ErrorMessage = null;
        CostEstimate = null;

        try
        {
            _logger?.LogDebug("Estimating translation cost for {Count} files", SelectedSubtitles.Count);

            // For batch estimation, we'll estimate each file and aggregate
            int totalChars = 0;
            int cachedChars = 0;
            int billableChars = 0;
            decimal totalCost = 0;
            decimal totalSavings = 0;

            foreach (var subtitle in SelectedSubtitles)
            {
                var estimate = await _translationService.EstimateCostAsync(
                    subtitle.Id,
                    SelectedTargetLanguage.Code);

                totalChars += estimate.TotalCharacters;
                cachedChars += estimate.CachedCharacters;
                billableChars += estimate.BillableCharacters;
                totalCost += estimate.EstimatedCost;
                totalSavings += estimate.CacheSavings;
            }

            CostEstimate = new TranslationCostEstimate
            {
                TotalCharacters = totalChars,
                CachedCharacters = cachedChars,
                BillableCharacters = billableChars,
                EstimatedCost = totalCost,
                CacheSavings = totalSavings,
                FileCount = SelectedSubtitles.Count
            };

            _logger?.LogInformation(
                "Cost estimate: {Total} chars, {Cached} cached, ${Cost:F2}",
                totalChars, cachedChars, totalCost);
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "Failed to estimate translation cost");
            ErrorMessage = Loc.F("TranslateSubtitleDialog.FailedToEstimateCost", ex.Message);
        }
        finally
        {
            IsEstimating = false;
        }
    }

    private bool CanEstimate() => !IsTranslating && !IsEstimating && CanTranslate;

    /// <summary>
    /// Start translation
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanTranslate))]
    private async Task TranslateAsync()
    {
        if (SelectedTargetLanguage == null || SelectedSubtitles.Count == 0)
            return;

        IsTranslating = true;
        IsComplete = false;
        ErrorMessage = null;
        SuccessMessage = null;
        ProgressPercentage = 0;
        ProgressMessage = Loc.T("TranslateSubtitleDialog.StartingTranslation");

        _cancellationTokenSource = new CancellationTokenSource();

        try
        {
            _logger?.LogInformation(
                "Starting translation of {Count} files to {Language}",
                SelectedSubtitles.Count, SelectedTargetLanguage.Code);

            var subtitleIds = SelectedSubtitles.Select(s => s.Id).ToList();
            var options = new MakeItOffline.Models.Translation.TranslationOptions
            {
                SourceLanguage = SelectedSourceLanguage?.Code,
                SkipNonDialogue = SkipNonDialogue,
                UseCache = UseCache
            };

            var progress = new Progress<BatchTranslationProgress>(UpdateProgress);

            var result = await _translationService.TranslateSubtitleBatchAsync(
                subtitleIds,
                SelectedTargetLanguage.Code,
                options,
                progress,
                _cancellationTokenSource.Token);

            // Update subtitle statuses
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                foreach (var translationResult in result.Results)
                {
                    var subtitle = SelectedSubtitles.FirstOrDefault(s => s.Id == translationResult.SubtitleFileId);
                    if (subtitle != null)
                    {
                        subtitle.Status = translationResult.Success
                            ? TranslationStatus.Completed
                            : TranslationStatus.Failed;
                        subtitle.ErrorMessage = translationResult.ErrorMessage;
                        subtitle.Progress = 100;
                    }
                }
            });

            ProgressPercentage = 100;
            ProgressMessage = Loc.T("TranslateSubtitleDialog.TranslationComplete");
            IsComplete = true;

            SuccessMessage = Loc.Together(
                Loc.F("TranslateSubtitleDialog.SuccessfullyTranslatedOfFiles", result.SuccessCount, result.Results.Count),
                Loc.F("TranslateSubtitleDialog.TotalCost", result.TotalEstimatedCost));

            _logger?.LogInformation(
                "Translation complete: {Success}/{Total} successful, ${Cost:F2}",
                result.SuccessCount, result.Results.Count, result.TotalEstimatedCost);
        }
        catch (OperationCanceledException)
        {
            _logger?.LogInformation("Translation cancelled by user");
            ProgressMessage = Loc.T("TranslateSubtitleDialog.TranslationCancelled");
            ErrorMessage = Loc.T("TranslateSubtitleDialog.TranslationWasCancelled");

            // Update all to cancelled
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                foreach (var subtitle in SelectedSubtitles.Where(s => s.Status == TranslationStatus.InProgress))
                {
                    subtitle.Status = TranslationStatus.Cancelled;
                }
            });
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "Translation failed");
            ErrorMessage = Loc.F("TranslateSubtitleDialog.TranslationFailed2", ex.Message);
            ProgressMessage = Loc.T("TranslateSubtitleDialog.TranslationFailed");
        }
        finally
        {
            IsTranslating = false;
            _cancellationTokenSource?.Dispose();
            _cancellationTokenSource = null;
        }
    }

    private void UpdateProgress(BatchTranslationProgress progress)
    {
        Dispatcher.UIThread.Post(() =>
        {
            ProgressPercentage = progress.PercentComplete;
            ProgressMessage = Loc.Shown(progress.Message);
            CurrentFile = progress.CurrentFile;

            // Update current file progress
            if (!string.IsNullOrEmpty(progress.CurrentFile))
            {
                var subtitle = SelectedSubtitles.FirstOrDefault(s =>
                    s.FileName.Equals(progress.CurrentFile, StringComparison.OrdinalIgnoreCase));

                if (subtitle != null)
                {
                    subtitle.Status = TranslationStatus.InProgress;
                    subtitle.Progress = progress.CurrentFileProgress;
                }
            }
        });
    }

    /// <summary>
    /// Cancel translation
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanCancel))]
    private void Cancel()
    {
        _logger?.LogInformation("Cancelling translation");
        _cancellationTokenSource?.Cancel();
    }

    private bool CanCancel() => IsTranslating;

    /// <summary>
    /// Close dialog
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanClose))]
    private void Close()
    {
        // Dialog close will be handled by the view
    }

    private bool CanClose() => !IsTranslating;

    // Cleanup method instead of Dispose override
    public void Cleanup()
    {
        _cancellationTokenSource?.Cancel();
        _cancellationTokenSource?.Dispose();
    }
}
