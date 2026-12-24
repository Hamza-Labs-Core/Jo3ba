using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Services;

namespace MakeItOffline.Avalonia.ViewModels.Settings;

/// <summary>Mirror kind choice for the inline add-mirror ComboBox.</summary>
public sealed record MirrorKindOption(MirrorKind Kind, string Label) : ShownRecord
{
    public override string ToString() => Label;
}

/// <summary>A configured mirror instance row shown in Settings → Network → Mirrors.</summary>
public partial class MirrorInstanceRow : ShownObject
{
    public MirrorInstanceRow(MirrorInstance model, bool isActive)
    {
        Model = model;
        _isActive = isActive;
        _lastHealthy = model.LastHealthy;
        _lastLatencyMs = model.LastLatencyMs;
    }

    public MirrorInstance Model { get; }

    public string Id => Model.Id;
    public string Name => Model.Name;
    public string BaseUrl => Model.BaseUrl;
    public MirrorKind Kind => Model.Kind;

    public string KindLabel => Kind switch
    {
        MirrorKind.Invidious => "Invidious",
        MirrorKind.Piped => "Piped",
        _ => Loc.T("Common.Custom")
    };

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ActiveToolTip))]
    private bool _isActive;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNotTesting))]
    [NotifyPropertyChangedFor(nameof(TestButtonText))]
    [NotifyPropertyChangedFor(nameof(StatusBadgeText))]
    [NotifyPropertyChangedFor(nameof(IsHealthyBadge))]
    [NotifyPropertyChangedFor(nameof(IsUnhealthyBadge))]
    [NotifyPropertyChangedFor(nameof(IsUntestedBadge))]
    [NotifyPropertyChangedFor(nameof(StatusToolTip))]
    private bool _isTesting;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusBadgeText))]
    [NotifyPropertyChangedFor(nameof(IsHealthyBadge))]
    [NotifyPropertyChangedFor(nameof(IsUnhealthyBadge))]
    [NotifyPropertyChangedFor(nameof(IsUntestedBadge))]
    [NotifyPropertyChangedFor(nameof(StatusToolTip))]
    private bool? _lastHealthy;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusBadgeText))]
    [NotifyPropertyChangedFor(nameof(StatusToolTip))]
    private long? _lastLatencyMs;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusToolTip))]
    private string? _lastError;

    public bool IsNotTesting => !IsTesting;

    public string TestButtonText => IsTesting ? Loc.T("MirrorSettings.Testing2") : Loc.T("RulesTab.Test");

    public string ActiveToolTip => IsActive ? Loc.F("MirrorSettings.IsTheActiveMirror", Name) : Loc.F("MirrorSettings.SetAsTheActiveMirror", Name);

    public string TestToolTip => Loc.F("MirrorSettings.TestReachabilityAndLatencyOf", Name);

    public string RemoveToolTip => Loc.F("SubtitleLanguagePicker.RemoveFormat", Name);

    public string StatusBadgeText => IsTesting
        ? Loc.T("MirrorSettings.Testing2")
        : LastHealthy == true
            ? (LastLatencyMs.HasValue ? Loc.F("MirrorSettings.OnlineMs", LastLatencyMs.Value) : Loc.T("StatusBar.Online"))
            : LastHealthy == false
                ? Loc.T("StatusBar.Offline")
                : Loc.T("MirrorSettings.NotTested");

    public bool IsHealthyBadge => !IsTesting && LastHealthy == true;

    public bool IsUnhealthyBadge => !IsTesting && LastHealthy == false;

    public bool IsUntestedBadge => IsTesting || LastHealthy == null;

    public string StatusToolTip
    {
        get
        {
            if (IsTesting)
                return Loc.T("MirrorSettings.CheckingMirrorReachability");
            if (LastHealthy == true)
            {
                var checkedText = Model.LastHealthCheckUtc.HasValue
                    ? Loc.F("MirrorSettings.CheckedAt", $"{Model.LastHealthCheckUtc.Value.ToLocalTime():HH:mm:ss}")
                    : string.Empty;
                return LastLatencyMs.HasValue
                    ? Loc.F("MirrorSettings.HealthyMs", LastLatencyMs.Value, checkedText)
                    : Loc.F("MirrorSettings.Healthy", checkedText);
            }

            if (LastHealthy == false)
            {
                return string.IsNullOrWhiteSpace(LastError) ? Loc.T("MirrorSettings.LastHealthCheckFailed") : Loc.F("MirrorSettings.HealthCheckFailed", LastError);
            }

            return Loc.T("MirrorSettings.NotTestedYetClickTest");
        }
    }

    public void RefreshFromModel(string? activeMirrorId, string? error = null)
    {
        IsActive = string.Equals(Model.Id, activeMirrorId, StringComparison.Ordinal);
        LastHealthy = Model.LastHealthy;
        LastLatencyMs = Model.LastLatencyMs;
        LastError = error;
    }
}

/// <summary>
/// ViewModel for Settings → Network → Mirrors (Invidious / Piped).
/// Supports inline adding, selecting active mirror, testing health/latency, and removing instances.
/// </summary>
public partial class MirrorSettingsViewModel : ViewModelBase
{
    private readonly Func<AppSettings> _getSettings;
    private readonly IMirrorService _mirrorService;
    private readonly ILoggerService _logger;
    private readonly Action? _onChanged;
    private readonly Dictionary<string, CancellationTokenSource> _activeChecks = new(StringComparer.Ordinal);

    public MirrorSettingsViewModel(
        Func<AppSettings> getSettings,
        IMirrorService? mirrorService = null,
        ILoggerService? logger = null,
        Action? onChanged = null)
    {
        _getSettings = getSettings ?? throw new ArgumentNullException(nameof(getSettings));
        _logger = logger ?? LoggerService.ForContext<MirrorSettingsViewModel>();
        _mirrorService = mirrorService ?? new MirrorService(getSettings, _logger);
        _onChanged = onChanged;
        _newKind = KindOptions[0];
        RefreshFromSettings();
    }

    private MirrorSettings Mirror
    {
        get
        {
            var settings = _getSettings();
            settings.Mirror ??= new MirrorSettings();
            settings.Mirror.Instances ??= [];
            return settings.Mirror;
        }
    }

    public static IReadOnlyList<MirrorKindOption> KindOptions { get; } =
    [
        new(MirrorKind.Invidious, "Invidious"),
        new(MirrorKind.Piped, "Piped"),
        new(MirrorKind.Custom, Loc.T("Common.Custom"))
    ];

    public ObservableCollection<MirrorInstanceRow> Instances { get; } = [];

    public bool HasInstances => Instances.Count > 0;

    public bool Enabled
    {
        get => Mirror.Enabled;
        set
        {
            if (Mirror.Enabled == value)
                return;
            Mirror.Enabled = value;
            _logger.LogInformation("YouTube mirrors turned {State}", value ? "on" : "off");
            OnPropertyChanged();
            _onChanged?.Invoke();
        }
    }

    public bool UseMirrorForOpenInBrowser
    {
        get => Mirror.UseMirrorForOpenInBrowser;
        set
        {
            if (Mirror.UseMirrorForOpenInBrowser == value)
                return;
            Mirror.UseMirrorForOpenInBrowser = value;
            _logger.LogInformation("Mirror open-in-browser rewriting set to {Enabled}", value);
            OnPropertyChanged();
            _onChanged?.Invoke();
        }
    }

    public bool UseMirrorFallbackForDownloads
    {
        get => Mirror.UseMirrorFallbackForDownloads;
        set
        {
            if (Mirror.UseMirrorFallbackForDownloads == value)
                return;
            Mirror.UseMirrorFallbackForDownloads = value;
            _logger.LogInformation("Mirror download fallback set to {Enabled}", value);
            OnPropertyChanged();
            _onChanged?.Invoke();
        }
    }

    // ===== Inline Add Instance Form =====

    [ObservableProperty]
    private string _newName = string.Empty;

    [ObservableProperty]
    private MirrorKindOption _newKind;

    [ObservableProperty]
    private string _newBaseUrl = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasFormError))]
    private string? _formError;

    public bool HasFormError => !string.IsNullOrEmpty(FormError);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStatusMessage))]
    private string? _statusMessage;

    public bool HasStatusMessage => !string.IsNullOrEmpty(StatusMessage);

    /// <summary>Reloads rows and toggle bindings from the underlying AppSettings.</summary>
    public void RefreshFromSettings()
    {
        CancelAllActiveChecks();
        var mirror = Mirror;
        EnsureValidActiveId(mirror);

        Instances.Clear();
        foreach (var instance in mirror.Instances)
        {
            var isActive = string.Equals(instance.Id, mirror.ActiveMirrorId, StringComparison.Ordinal);
            Instances.Add(new MirrorInstanceRow(instance, isActive));
        }

        OnPropertyChanged(nameof(Enabled));
        OnPropertyChanged(nameof(UseMirrorForOpenInBrowser));
        OnPropertyChanged(nameof(UseMirrorFallbackForDownloads));
        OnPropertyChanged(nameof(HasInstances));
    }

    [RelayCommand]
    private void AddInstance()
    {
        FormError = null;
        StatusMessage = null;

        if (!_mirrorService.IsValidBaseUrl(NewBaseUrl, out var normalizedBaseUrl, out var validationError))
        {
            FormError = validationError ?? Loc.T("MirrorSettings.EnterAValidMirrorURL");
            _logger.LogWarning("Rejected new mirror instance URL: {Url} ({Reason})", NewBaseUrl, FormError);
            return;
        }

        var mirror = Mirror;
        if (mirror.Instances.Any(i =>
                _mirrorService.IsValidBaseUrl(i.BaseUrl, out var existingNormalized, out _)
                && string.Equals(existingNormalized, normalizedBaseUrl, StringComparison.OrdinalIgnoreCase)))
        {
            FormError = Loc.T("MirrorSettings.AMirrorWithThisBase");
            return;
        }

        var name = NewName.Trim();
        if (string.IsNullOrWhiteSpace(name))
        {
            name = Uri.TryCreate(normalizedBaseUrl, UriKind.Absolute, out var uri)
                ? uri.Host
                : normalizedBaseUrl;
        }

        var kind = NewKind?.Kind ?? MirrorKind.Invidious;
        var instance = new MirrorInstance
        {
            Id = Guid.NewGuid().ToString("N"),
            Name = name,
            BaseUrl = normalizedBaseUrl,
            Kind = kind,
            IsEnabled = true
        };

        mirror.Instances.Add(instance);
        if (string.IsNullOrWhiteSpace(mirror.ActiveMirrorId))
        {
            mirror.ActiveMirrorId = instance.Id;
        }

        NewName = string.Empty;
        NewBaseUrl = string.Empty;
        FormError = null;
        StatusMessage = Loc.F("MirrorSettings.AddedMirror", instance.Name, instance.BaseUrl);

        _logger.LogInformation("Added mirror instance: Id={Id}, Name={Name}, Kind={Kind}, BaseUrl={BaseUrl}",
            instance.Id, instance.Name, instance.Kind, instance.BaseUrl);

        RefreshFromSettings();
        _onChanged?.Invoke();
    }

    [RelayCommand]
    private void SelectActiveMirror(MirrorInstanceRow? row)
    {
        if (row == null)
            return;

        CancelActiveCheck(row.Id);
        var mirror = Mirror;
        row.Model.IsEnabled = true;
        mirror.ActiveMirrorId = row.Id;

        foreach (var item in Instances)
        {
            item.IsActive = string.Equals(item.Id, mirror.ActiveMirrorId, StringComparison.Ordinal);
        }

        StatusMessage = Loc.F("MirrorSettings.ActiveMirrorSetTo", row.Name);
        _logger.LogInformation("Active mirror changed: Id={Id}, Name={Name}, BaseUrl={BaseUrl}",
            row.Id, row.Name, row.BaseUrl);
        _onChanged?.Invoke();
    }

    [RelayCommand]
    private void RemoveInstance(MirrorInstanceRow? row)
    {
        if (row == null)
            return;

        CancelActiveCheck(row.Id);
        var mirror = Mirror;
        var removed = mirror.Instances.RemoveAll(i => string.Equals(i.Id, row.Id, StringComparison.Ordinal));
        if (removed == 0)
            return;

        if (string.Equals(mirror.ActiveMirrorId, row.Id, StringComparison.Ordinal))
        {
            mirror.ActiveMirrorId = mirror.Instances.FirstOrDefault(i => i.IsEnabled)?.Id;
        }

        StatusMessage = Loc.F("MirrorSettings.RemovedMirror", row.Name);
        _logger.LogInformation("Removed mirror instance: Id={Id}, Name={Name}, BaseUrl={BaseUrl}",
            row.Id, row.Name, row.BaseUrl);

        RefreshFromSettings();
        _onChanged?.Invoke();
    }

    [RelayCommand]
    private async Task TestInstanceAsync(MirrorInstanceRow? row)
    {
        if (row == null || row.IsTesting)
            return;

        var targetId = row.Id;
        var targetName = row.Name;
        var model = row.Model;

        CancelActiveCheck(targetId);
        var cts = new CancellationTokenSource();
        _activeChecks[targetId] = cts;

        RunOnUiThread(() =>
        {
            row.IsTesting = true;
            StatusMessage = Loc.F("MirrorSettings.Testing", targetName);
        });

        try
        {
            var result = await _mirrorService.TestMirrorAsync(model, cts.Token);
            if (cts.IsCancellationRequested)
                return;

            RunOnUiThread(() =>
            {
                var liveRow = Instances.FirstOrDefault(r => string.Equals(r.Id, targetId, StringComparison.Ordinal));
                if (liveRow == null)
                    return;

                liveRow.RefreshFromModel(Mirror.ActiveMirrorId, result.ErrorMessage);
                StatusMessage = result.IsHealthy
                    ? Loc.F("MirrorSettings.IsOnline", liveRow.Name, result.LatencyMs)
                    : Loc.F("MirrorSettings.CheckFailed", liveRow.Name, result.ErrorMessage ?? Loc.T("MirrorSettings.Unreachable"));
                _onChanged?.Invoke();
            });
        }
        catch (OperationCanceledException)
        {
            // Cancelled because the mirror row was removed or settings were refreshed.
        }
        finally
        {
            if (_activeChecks.TryGetValue(targetId, out var current) && ReferenceEquals(current, cts))
            {
                _activeChecks.Remove(targetId);
            }
            cts.Dispose();

            RunOnUiThread(() =>
            {
                row.IsTesting = false;
                var liveRow = Instances.FirstOrDefault(r => string.Equals(r.Id, targetId, StringComparison.Ordinal));
                if (liveRow != null && !ReferenceEquals(liveRow, row))
                    liveRow.IsTesting = false;
            });
        }
    }

    private void CancelActiveCheck(string id)
    {
        if (_activeChecks.Remove(id, out var existing))
        {
            try { existing.Cancel(); } catch (ObjectDisposedException) { }
            existing.Dispose();
        }
    }

    private void CancelAllActiveChecks()
    {
        foreach (var existing in _activeChecks.Values)
        {
            try { existing.Cancel(); } catch (ObjectDisposedException) { }
            existing.Dispose();
        }
        _activeChecks.Clear();
    }

    private static void RunOnUiThread(Action action)
    {
        if (Application.Current == null || Dispatcher.UIThread.CheckAccess())
            action();
        else
            Dispatcher.UIThread.Post(action);
    }

    private static void EnsureValidActiveId(MirrorSettings mirror)
    {
        if (mirror.Instances.Count == 0)
        {
            mirror.ActiveMirrorId = null;
            return;
        }

        if (string.IsNullOrWhiteSpace(mirror.ActiveMirrorId)
            || !mirror.Instances.Any(i => string.Equals(i.Id, mirror.ActiveMirrorId, StringComparison.Ordinal) && i.IsEnabled))
        {
            mirror.ActiveMirrorId = mirror.Instances.FirstOrDefault(i => i.IsEnabled)?.Id;
        }
    }
}
