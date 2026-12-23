using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;

namespace MakeItOffline.Avalonia.ViewModels;

/// <summary>
/// Modal dialog ViewModel for FFmpeg format conversion of a downloaded Library video (S4).
/// </summary>
public partial class ConvertVideoDialogViewModel : ViewModelBase
{
    private readonly Func<IConversionService> _conversionServiceFactory;
    private readonly ILoggerService _logger;
    private CancellationTokenSource? _cts;
    private IReadOnlyList<Video> _targets = [];

    /// <summary>The built-in presets, then the saved option sets (Settings keeps them).</summary>
    public ObservableCollection<ConversionPreset> Presets { get; } = new(ConversionPreset.GetBuiltInPresets());

    /// <summary>The app's settings, which keep the saved option sets; replaced in tests.</summary>
    internal Func<AppSettings?> GetSettings { get; set; } = () => App.ServiceProvider?.GetService(typeof(AppSettings)) as AppSettings;

    /// <summary>Saves the settings after an option set is saved or deleted; replaced in tests.</summary>
    internal Func<AppSettings, Task> SaveSettings { get; set; } = settings =>
        (App.ServiceProvider?.GetService(typeof(ISettingsService)) as ISettingsService)?.SaveSettingsAsync(settings) ?? Task.CompletedTask;

    /// <summary>"As the preset" (its own -preset), then the encoder speeds from fastest to slowest.</summary>
    public IReadOnlyList<ShownLabel> EncoderSpeedChoices { get; } =
        [Loc.T("ConvertVideoDialog.SpeedOfThePreset"), .. FFmpegOptionSet.EncoderSpeeds.Select(name => new ShownLabel(name))];

    [ObservableProperty]
    private int _encoderSpeedIndex;

    /// <summary>What is added to the converted file's name; "{ext}" is the new extension. Empty adds "_{ext}".</summary>
    [ObservableProperty]
    private string _fileNameEnding = string.Empty;

    /// <summary>The name an option set is saved under.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveOptionSetCommand))]
    private string _optionSetName = string.Empty;

    /// <summary>The saved option set that is chosen, or null for a built-in preset.</summary>
    public FFmpegOptionSet? SelectedOptionSet => SelectedPreset == null || Presets.IndexOf(SelectedPreset) < BuiltInCount
        ? null
        : GetSettings()?.FFmpegOptionSets?.FirstOrDefault(set => string.Equals(set.Name, SelectedPreset.Name, StringComparison.Ordinal));

    /// <summary>How many built-in presets come before the saved option sets.</summary>
    private static readonly int BuiltInCount = ConversionPreset.GetBuiltInPresets().Length;

    public bool IsOptionSetSelected => SelectedOptionSet != null;

    [ObservableProperty]
    private bool _isOpen;

    [ObservableProperty]
    private string _targetVideoTitle = string.Empty;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(StartConversionCommand))]
    private string _sourceFilePath = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PresetSummary), nameof(SelectedOptionSet), nameof(IsOptionSetSelected), nameof(MakesVideo), nameof(CanOptimise))]
    [NotifyCanExecuteChangedFor(nameof(DeleteOptionSetCommand))]
    private ConversionPreset _selectedPreset;

    [ObservableProperty]
    private string _additionalArgs = string.Empty;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(StartConversionCommand))]
    private bool _isConverting;

    [ObservableProperty]
    private double _progress;

    [ObservableProperty]
    private string? _statusText;

    [ObservableProperty]
    private bool _isError;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasOutputFile))]
    [NotifyCanExecuteChangedFor(nameof(RevealOutputCommand))]
    private string? _outputFilePath;

    public bool HasOutputFile => !string.IsNullOrWhiteSpace(OutputFilePath);

    public string PresetSummary => SelectedPreset == null
        ? string.Empty
        : string.IsNullOrEmpty(SelectedPreset.VideoCodec)
            ? $"{Loc.T("ConvertVideoDialog.AudioOnly")} · .{SelectedPreset.OutputFormat} · {SelectedPreset.AudioCodec ?? "copy"} {SelectedPreset.AudioBitrate ?? ""}".Trim()
            : $".{SelectedPreset.OutputFormat} · {SelectedPreset.VideoCodec} + {SelectedPreset.AudioCodec ?? "copy"}" +
              (string.IsNullOrEmpty(SelectedPreset.Resolution) ? "" : $" · {SelectedPreset.Resolution}");

    public ConvertVideoDialogViewModel(IConversionService conversionService)
        : this(() => conversionService)
    {
    }

    public ConvertVideoDialogViewModel(Func<IConversionService> conversionServiceFactory)
    {
        _conversionServiceFactory = conversionServiceFactory;
        _logger = LoggerService.ForContext<ConvertVideoDialogViewModel>();
        _selectedPreset = Presets.First();
        OptimisationChoices = MakeOptimisationChoices();
        ShowOptions(OptionsOf(_selectedPreset));
        UpdatePreview();
    }

    partial void OnSelectedPresetChanged(ConversionPreset value)
    {
        if (value == null)
            return;
        var set = SelectedOptionSet;
        ShowOptions(set ?? OptionsOf(value));
        if (set != null)
            OptionSetName = set.Name;
    }

    private static FFmpegOptionSet OptionsOf(ConversionPreset preset) =>
        FFmpegOptionSet.From(preset.Name, preset, preset.AdditionalArgs, null, null);

    /// <summary>The built-in presets and the saved option sets, as Settings has them now.</summary>
    internal void LoadOptionSets()
    {
        var selected = SelectedPreset?.Name;
        while (Presets.Count > BuiltInCount)
            Presets.RemoveAt(Presets.Count - 1);
        foreach (var set in GetSettings()?.FFmpegOptionSets ?? [])
            Presets.Add(set.ToPreset());
        SelectedPreset = Presets.LastOrDefault(p => p.Name == selected) ?? Presets.First();
    }

    private bool CanSaveOptionSet() => !string.IsNullOrWhiteSpace(OptionSetName) && SelectedPreset != null;

    /// <summary>
    /// Saves the preset with the arguments, encoder speed and file-name ending as they are now, under
    /// <see cref="OptionSetName"/>; a set with that name is replaced. A built-in preset's name can't be used.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanSaveOptionSet))]
    private async Task SaveOptionSetAsync()
    {
        var settings = GetSettings();
        var name = OptionSetName.Trim();
        if (settings == null || SelectedPreset == null || name.Length == 0)
            return;
        if (ConversionPreset.GetBuiltInPresets().Any(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)))
        {
            IsError = true;
            StatusText = Loc.F("ConvertVideoDialog.NameOfABuiltInPreset", name);
            return;
        }

        var set = CurrentOptions(name);
        if (FFmpegOptionProblems.Of(set) is { } problem)
        {
            IsError = true;
            StatusText = problem;
            return;
        }

        settings.FFmpegOptionSets ??= [];
        var replaced = settings.FFmpegOptionSets.RemoveAll(s => string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase)) > 0;
        settings.FFmpegOptionSets.Add(set);
        await SaveSettings(settings);
        _logger.LogInformation("FFmpeg option set {Change}: {Name}, Format={Format}, Speed={Speed}, Ending={Ending}, Args={Args}",
            replaced ? "replaced" : "saved", set.Name, set.OutputFormat, set.EncoderSpeed ?? "(preset's)", set.FileNameEnding ?? "(default)", set.AdditionalArgs ?? "");
        Presets.Add(set.ToPreset());
        if (replaced)
            for (var i = BuiltInCount; i < Presets.Count - 1; i++)
                if (string.Equals(Presets[i].Name, name, StringComparison.OrdinalIgnoreCase))
                    Presets.RemoveAt(i--);
        SelectedPreset = Presets[^1];
        IsError = false;
        StatusText = Loc.F("ConvertVideoDialog.OptionSetSaved", set.Name);
    }

    [RelayCommand]
    private async Task ExportOptionSetAsync()
    {
        if (SelectedOptionSet is not { } set || IsConverting)
            return;
        try
        {
            var json = SavedOptionFiles.Export(set);
            var path = await SavedOptionFiles.PickAsync(Loc.T("OptionFile.ExportFFmpeg"), "ffmpeg-options.json");
            if (string.IsNullOrWhiteSpace(path))
                return;
            await SavedOptionFiles.SaveAsync(path, json);
            IsError = false;
            StatusText = Loc.F("OptionFile.Exported", set.Name);
        }
        catch (Exception ex)
        {
            IsError = true;
            StatusText = Loc.F("Library.ExportFailed", ex.Message);
        }
    }

    [RelayCommand]
    private async Task ImportOptionSetAsync()
    {
        if (GetSettings() is not { } settings || IsConverting)
            return;
        try
        {
            var path = await SavedOptionFiles.PickAsync(Loc.T("OptionFile.ImportFFmpeg"));
            if (string.IsNullOrWhiteSpace(path))
                return;
            var set = SavedOptionFiles.ImportFFmpeg(await SavedOptionFiles.LoadAsync(path), settings);
            settings.FFmpegOptionSets ??= [];
            settings.FFmpegOptionSets.Add(set);
            try
            {
                await SaveSettings(settings);
            }
            catch
            {
                settings.FFmpegOptionSets.Remove(set);
                throw;
            }
            Presets.Add(set.ToPreset());
            SelectedPreset = Presets[^1];
            IsError = false;
            StatusText = Loc.F("OptionFile.Imported", set.Name);
            if (set.DeletesOriginal())
                StatusText = Loc.Together(StatusText, Environment.NewLine, Loc.T("OptionFile.DeletesOriginal"));
        }
        catch (Exception ex)
        {
            IsError = true;
            StatusText = Loc.F("DataTransfer.TheImportFailed", ex.Message);
        }
    }

    /// <summary>Deletes the chosen saved option set.</summary>
    [RelayCommand(CanExecute = nameof(IsOptionSetSelected))]
    private async Task DeleteOptionSetAsync()
    {
        var settings = GetSettings();
        var set = SelectedOptionSet;
        if (settings == null || set == null)
            return;
        settings.FFmpegOptionSets.RemoveAll(s => string.Equals(s.Name, set.Name, StringComparison.Ordinal));
        await SaveSettings(settings);
        _logger.LogInformation("FFmpeg option set deleted: {Name}", set.Name);
        Presets.Remove(SelectedPreset);
        SelectedPreset = Presets.First();
        OptionSetName = string.Empty;
        IsError = false;
        StatusText = Loc.F("ConvertVideoDialog.OptionSetDeleted", set.Name);
    }

    public void Open(Video? video)
    {
        if (video != null)
            Open([video]);
    }

    /// <summary>Opens the dialog for several videos, which are converted one after the other with the same options.</summary>
    public void Open(IReadOnlyList<Video> videos)
    {
        if (videos.Count == 0 || IsConverting)
            return;

        var video = videos[0];
        _targets = videos;
        TargetVideoTitle = videos.Count == 1 ? video.Title : Loc.F("ConvertVideoDialog.VideosTarget", videos.Count);
        ChangeSeveral(() =>
        {
            SourceFilePath = video.FilePath ?? string.Empty;
            LoadOptionSets();
            SelectedPreset = Presets.First();
            ShowOptions(OptionsOf(SelectedPreset));
        });
        UpdatePreview();
        OptionSetName = string.Empty;
        Progress = 0;
        StatusText = string.IsNullOrWhiteSpace(SourceFilePath)
            ? Loc.T("ConvertVideoDialog.ThisVideoHasNoLocal")
            : null;
        IsError = string.IsNullOrWhiteSpace(SourceFilePath);
        OutputFilePath = null;
        IsOpen = true;
        _logger.LogInformation("Opened Convert Format dialog for {Count} video(s), the first {VideoId}: {Title}", videos.Count, video.Id, video.Title);
    }

    public string BuildOutputPath() => BuildOutputPath(SourceFilePath);

    private string BuildOutputPath(string inputPath)
    {
        var dir = Path.GetDirectoryName(inputPath) ?? string.Empty;
        var name = FileNameFor(inputPath);
        var ext = Path.GetExtension(name).TrimStart('.');
        var candidate = Path.Combine(dir, name);

        // Never the source itself (an empty ending with the same extension), and never a file that is there
        var index = 2;
        while (File.Exists(candidate) || string.Equals(Path.GetFullPath(candidate), Path.GetFullPath(inputPath), StringComparison.OrdinalIgnoreCase))
        {
            candidate = Path.Combine(dir, $"{Path.GetFileNameWithoutExtension(name)} ({index}).{ext}");
            index++;
        }

        return candidate;
    }

    private string FileNameFor(string inputPath) => CurrentOptions(string.Empty).FileNameFor(inputPath);

    /// <summary>Keeps the library from being switched while it is used; replaced in tests.</summary>
    internal LibraryActivityTracker Activity { get; set; } = LibraryActivityTracker.Global;

    private bool CanStartConversion() => !IsConverting && !string.IsNullOrWhiteSpace(SourceFilePath);

    [RelayCommand(CanExecute = nameof(CanStartConversion))]
    private async Task StartConversionAsync()
    {
        if (string.IsNullOrWhiteSpace(SourceFilePath) || SelectedPreset == null)
            return;

        var set = CurrentOptions(SelectedPreset.Name);
        var inputPath = _targets.Count > 0 ? InputOf(_targets[0]) : SourceFilePath;
        var problem = FFmpegOptionProblems.Of(set) ??
                      (_targets.Count <= 1 && !File.Exists(inputPath) ? MissingInput(inputPath) : null);
        if (problem != null)
        {
            IsError = true;
            StatusText = problem;
            _logger.LogWarning("Cannot convert {FilePath}: {Problem}", inputPath, problem);
            return;
        }

        var preset = PresetToRun(set);

        // The library can't be switched until the original and the thumbnail are done, too
        using var activity = Activity.Enter();
        _cts?.Dispose();
        _cts = new CancellationTokenSource();
        if (_targets.Count > 1)
        {
            await ConvertSeveralAsync(preset, set, _cts.Token);
            return;
        }

        var target = _targets.FirstOrDefault();
        var outputPath = BuildOutputPath(inputPath);

        IsConverting = true;
        IsError = false;
        OutputFilePath = null;
        Progress = 0;
        StatusText = Loc.F("ConvertVideoDialog.ConvertingTo2", preset.Name);

        var op = OperationsHistoryService.Instance.AddOperation(
            OperationType.Conversion,
            Loc.F("ConvertVideoDialog.Convert", TargetVideoTitle),
            $"{preset.Name} → {Path.GetFileName(outputPath)}");

        _logger.LogInformation(
            "Starting format conversion: Input={Input}, Output={Output}, Preset={Preset}",
            inputPath, outputPath, preset.Name);

        try
        {
            var service = _conversionServiceFactory();
            var progressReporter = new InlineProgress<double>(pct =>
            {
                void Update()
                {
                    if (!IsConverting)
                        return;
                    Progress = Math.Clamp(pct, 0, 100);
                    StatusText = Loc.F("ConvertVideoDialog.ConvertingTo", preset.Name, Progress);
                }

                if (global::Avalonia.Application.Current != null && !Dispatcher.UIThread.CheckAccess())
                    Dispatcher.UIThread.Post(Update);
                else
                    Update();

                OperationsHistoryService.Instance.UpdateProgress(op, (int)Math.Round(pct), 100);
            });

            var resultPath = await Task.Run(
                () => service.ConvertVideoAsync(inputPath, outputPath, preset, progressReporter, _cts.Token),
                _cts.Token);

            Progress = 100;
            OutputFilePath = resultPath;
            StatusText = Loc.F("ConvertVideoDialog.ConvertedTo", Path.GetFileName(resultPath));
            if (target != null && await FinishAsync(target, inputPath, resultPath, set) is { Count: > 0 } left)
            {
                IsError = true;
                StatusText = string.Join(Environment.NewLine, left.Prepend(StatusText));
            }

            OperationsHistoryService.Instance.Complete(op, OperationStatus.Completed);
            _logger.LogInformation("Format conversion succeeded: Output={Output}", resultPath);
        }
        catch (OperationCanceledException)
        {
            IsError = false;
            StatusText = Loc.T("ConvertVideoDialog.ConversionCancelled");
            OperationsHistoryService.Instance.Complete(op, OperationStatus.Cancelled);
            _logger.LogInformation("Format conversion cancelled for {Title}", TargetVideoTitle);
        }
        catch (Exception ex)
        {
            IsError = true;
            StatusText = Loc.F("ConvertVideoDialog.ConversionFailed", ex.Message);
            OperationsHistoryService.Instance.Complete(op, OperationStatus.Failed, ex.Message);
            _logger.LogError(ex, "Format conversion failed for {Title}", TargetVideoTitle);
        }
        finally
        {
            IsConverting = false;
        }
    }

    private Task<IReadOnlyList<string>> FinishAsync(Video video, string input, string output, FFmpegOptionSet set) =>
        FinishConversion?.Invoke(video, input, output, set) ?? Task.FromResult<IReadOnlyList<string>>([]);

    /// <summary>Converts every target, one after the other. One that fails is named at the end and does not stop the rest.</summary>
    private async Task ConvertSeveralAsync(ConversionPreset preset, FFmpegOptionSet set, CancellationToken cancellationToken)
    {
        var targets = _targets;
        IsConverting = true;
        IsError = false;
        OutputFilePath = null;
        Progress = 0;
        var op = OperationsHistoryService.Instance.AddOperation(
            OperationType.Conversion, Loc.F("ConvertVideoDialog.Convert", TargetVideoTitle), preset.Name);
        _logger.LogInformation("Converting {Count} videos with preset {Preset}", targets.Count, preset.Name);

        var converted = 0;
        var failures = new List<string>();
        try
        {
            var service = _conversionServiceFactory();
            for (var i = 0; i < targets.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var (video, number) = (targets[i], i);
                void Show(double percent)
                {
                    if (!IsConverting)
                        return;
                    Progress = (number * 100 + Math.Clamp(percent, 0, 100)) / targets.Count;
                    StatusText = Loc.F("ConvertVideoDialog.ConvertingOneOf", number + 1, targets.Count, video.Title);
                }

                Show(0);
                var input = InputOf(video);
                try
                {
                    if (!File.Exists(input))
                        throw new FileNotFoundException(MissingInput(input));

                    var output = BuildOutputPath(input);
                    var progress = new InlineProgress<double>(percent =>
                    {
                        if (global::Avalonia.Application.Current != null && !Dispatcher.UIThread.CheckAccess())
                            Dispatcher.UIThread.Post(() => Show(percent));
                        else
                            Show(percent);
                        OperationsHistoryService.Instance.UpdateProgress(op, (int)((number * 100 + percent) / targets.Count), 100);
                    });
                    OutputFilePath = await Task.Run(() => service.ConvertVideoAsync(input, output, preset, progress, cancellationToken), cancellationToken);
                    converted++;
                    _logger.LogInformation("Format conversion succeeded ({Number} of {Count}): Output={Output}", number + 1, targets.Count, OutputFilePath);
                    failures.AddRange((await FinishAsync(video, input, OutputFilePath, set)).Select(left => $"{video.Title}: {left}"));
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    failures.Add($"{video.Title}: {ex.Message}");
                    _logger.LogError(ex, "Format conversion failed for {Title}", video.Title);
                }
            }

            Progress = 100;
            IsError = failures.Count > 0;
            StatusText = string.Join(Environment.NewLine,
                [Loc.F("ConvertVideoDialog.ConvertedSeveral", converted, targets.Count), .. failures.Take(MaxFailuresShown)]);
            OperationsHistoryService.Instance.Complete(op, failures.Count == 0 ? OperationStatus.Completed : OperationStatus.Failed,
                failures.Count == 0 ? null : string.Join(Environment.NewLine, failures));
        }
        catch (OperationCanceledException)
        {
            StatusText = Loc.F("ConvertVideoDialog.SeveralCancelled", converted, targets.Count);
            OperationsHistoryService.Instance.Complete(op, OperationStatus.Cancelled);
            _logger.LogInformation("Conversion of {Count} videos cancelled after {Converted}", targets.Count, converted);
        }
        catch (Exception ex)
        {
            IsError = true;
            StatusText = Loc.F("ConvertVideoDialog.ConversionFailed", ex.Message);
            OperationsHistoryService.Instance.Complete(op, OperationStatus.Failed, ex.Message);
            _logger.LogError(ex, "Conversion of {Count} videos failed", targets.Count);
        }
        finally
        {
            IsConverting = false;
        }
    }

    /// <summary>How many failed videos the dialog names; the operation in the queue screen has them all.</summary>
    private const int MaxFailuresShown = 5;

    [RelayCommand(CanExecute = nameof(HasOutputFile))]
    private void RevealOutput()
    {
        if (!string.IsNullOrWhiteSpace(OutputFilePath))
            SystemShell.RevealFile(OutputFilePath);
    }

    [RelayCommand]
    private void Close()
    {
        if (IsConverting)
        {
            _logger.LogInformation("Cancelling active conversion for {Title}", TargetVideoTitle);
            _cts?.Cancel();
            return;
        }

        IsOpen = false;
        _targets = [];
    }

    private sealed class InlineProgress<T>(Action<T> handler) : IProgress<T>
    {
        public void Report(T value) => handler(value);
    }
}
