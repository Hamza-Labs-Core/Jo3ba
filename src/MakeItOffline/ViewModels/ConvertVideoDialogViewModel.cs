using System;
using System.Collections.Generic;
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
    private Video? _targetVideo;

    public IReadOnlyList<ConversionPreset> Presets { get; } = ConversionPreset.GetBuiltInPresets();

    [ObservableProperty]
    private bool _isOpen;

    [ObservableProperty]
    private string _targetVideoTitle = string.Empty;

    [ObservableProperty]
    private string _sourceFilePath = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PresetSummary))]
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
            ? $"Audio-only · .{SelectedPreset.OutputFormat} · {SelectedPreset.AudioCodec ?? "copy"} {SelectedPreset.AudioBitrate ?? ""}".Trim()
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
        _additionalArgs = _selectedPreset.AdditionalArgs ?? string.Empty;
    }

    partial void OnSelectedPresetChanged(ConversionPreset value)
    {
        if (value != null)
            AdditionalArgs = value.AdditionalArgs ?? string.Empty;
    }

    public void Open(Video? video)
    {
        if (video == null)
            return;

        _targetVideo = video;
        TargetVideoTitle = video.Title;
        SourceFilePath = video.FilePath ?? string.Empty;
        SelectedPreset = Presets.First();
        AdditionalArgs = SelectedPreset.AdditionalArgs ?? string.Empty;
        Progress = 0;
        StatusText = string.IsNullOrWhiteSpace(SourceFilePath)
            ? Loc.T("ConvertVideoDialog.ThisVideoHasNoLocal")
            : null;
        IsError = string.IsNullOrWhiteSpace(SourceFilePath);
        OutputFilePath = null;
        IsOpen = true;
        _logger.LogInformation("Opened Convert Format dialog for video {VideoId}: {Title}", video.Id, video.Title);
    }

    public string BuildOutputPath()
    {
        var inputPath = SourceFilePath;
        var dir = Path.GetDirectoryName(inputPath) ?? string.Empty;
        var stem = Path.GetFileNameWithoutExtension(inputPath);
        var ext = (SelectedPreset?.OutputFormat ?? "mp4").TrimStart('.');
        var candidate = Path.Combine(dir, $"{stem}_{ext}.{ext}");

        var index = 2;
        while (File.Exists(candidate))
        {
            candidate = Path.Combine(dir, $"{stem}_{ext} ({index}).{ext}");
            index++;
        }

        return candidate;
    }

    private bool CanStartConversion() => !IsConverting && !string.IsNullOrWhiteSpace(SourceFilePath);

    [RelayCommand(CanExecute = nameof(CanStartConversion))]
    private async Task StartConversionAsync()
    {
        if (string.IsNullOrWhiteSpace(SourceFilePath) || SelectedPreset == null)
            return;

        if (!File.Exists(SourceFilePath))
        {
            IsError = true;
            StatusText = Loc.F("ConvertVideoDialog.SourceFileWasNotFound", SourceFilePath);
            _logger.LogWarning("Cannot convert missing file: {FilePath}", SourceFilePath);
            return;
        }

        var preset = new ConversionPreset
        {
            Name = SelectedPreset.Name,
            OutputFormat = SelectedPreset.OutputFormat,
            VideoCodec = SelectedPreset.VideoCodec,
            AudioCodec = SelectedPreset.AudioCodec,
            VideoBitrate = SelectedPreset.VideoBitrate,
            AudioBitrate = SelectedPreset.AudioBitrate,
            Resolution = SelectedPreset.Resolution,
            CRF = SelectedPreset.CRF,
            AdditionalArgs = string.IsNullOrWhiteSpace(AdditionalArgs) ? null : AdditionalArgs.Trim()
        };

        var outputPath = BuildOutputPath();
        _cts?.Dispose();
        _cts = new CancellationTokenSource();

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
            SourceFilePath, outputPath, preset.Name);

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
                () => service.ConvertVideoAsync(SourceFilePath, outputPath, preset, progressReporter, _cts.Token),
                _cts.Token);

            Progress = 100;
            OutputFilePath = resultPath;
            StatusText = Loc.F("ConvertVideoDialog.ConvertedTo", Path.GetFileName(resultPath));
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
        _targetVideo = null;
    }

    private sealed class InlineProgress<T>(Action<T> handler) : IProgress<T>
    {
        public void Report(T value) => handler(value);
    }
}
