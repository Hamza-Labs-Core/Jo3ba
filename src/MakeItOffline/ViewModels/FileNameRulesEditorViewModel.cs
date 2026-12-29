using System;
using System.Collections.Generic;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Services;

namespace MakeItOffline.Avalonia.ViewModels;

/// <summary>
/// The file-name editor of Settings → Downloads, a download profile and a channel or playlist: a template with
/// presets, a sample name that follows every change, its problem, and the options for characters and length.
/// </summary>
public partial class FileNameRulesEditorViewModel : ShownObject
{
    private readonly ILoggerService _logger;
    private readonly Action<FileNameRules>? _changed;
    private bool _loading;

    /// <param name="changed">Run after every change by the user, with the rules as they are now.</param>
    public FileNameRulesEditorViewModel(Action<FileNameRules>? changed = null, ILoggerService? logger = null)
    {
        _changed = changed;
        _logger = logger ?? LoggerService.ForContext<FileNameRulesEditorViewModel>();
    }

    /// <summary>The presets the editor offers, "Title" first.</summary>
    public IReadOnlyList<OutputTemplatePreset> Presets { get; } = OutputTemplatePresets.All;

    /// <summary>The parts that can be added to the name.</summary>
    public IReadOnlyList<ShownLabel> Parts { get; } = OutputTemplatePresets.Parts.Select(part => new ShownLabel(part.Label)).ToList();

    [ObservableProperty]
    private int _partIndex;

    /// <summary>The yt-dlp file-name template; empty uses "%(title)s.%(ext)s".</summary>
    [ObservableProperty]
    private string? _template;

    private Dictionary<string, string> _types = new();
    private Dictionary<string, string> _folders = new();
    public IReadOnlyList<ShownLabel> TypeNames { get; } = FileTypeNames.FolderTypes.Select(type => new ShownLabel(FileTypeNames.Label(type))).ToList();

    [ObservableProperty]
    private int _typeIndex;

    private string SelectedType => FileTypeNames.FolderTypes[Math.Clamp(TypeIndex, 0, TypeNames.Count - 1)];

    public string? TypeTemplate
    {
        get => _types.GetValueOrDefault(SelectedType);
        set
        {
            if (TypeIndex < 0 || value == TypeTemplate)
                return;
            if (string.IsNullOrWhiteSpace(value))
                _types.Remove(SelectedType);
            else
                _types[SelectedType] = value;
            OnPropertyChanged();
            Changed();
        }
    }

    /// <summary>Unfinished downloads have a folder, but no name of their own.</summary>
    public bool CanNameType => SelectedType != FileTypeNames.Temporary;

    /// <summary>The selected type's folder: a sub-folder of the video's folder or a full path; empty is the video's folder.</summary>
    public string? TypeFolder
    {
        get => _folders.GetValueOrDefault(SelectedType);
        set
        {
            if (TypeIndex < 0 || value == TypeFolder)
                return;
            if (string.IsNullOrWhiteSpace(value))
                _folders.Remove(SelectedType);
            else
                _folders[SelectedType] = value;
            OnPropertyChanged();
            Changed();
        }
    }

    /// <summary>The templates by type are whole names, without the video's name in front.</summary>
    [ObservableProperty]
    private bool _exactTypeNames;

    public string TypeHint => !CanNameType ? "" : SelectedType == "chapter" ? "%(section_number)03d %(section_title)s.%(ext)s"
        : FileTypeNames.IsCompanion(SelectedType) ? "%(id)s.%(ext)s" : "%(playlist_title)s.%(ext)s";

    public string TypePreview
    {
        get
        {
            var rules = ToRules();
            if ((string.IsNullOrWhiteSpace(TypeTemplate) && string.IsNullOrWhiteSpace(TypeFolder)) || FileNameTemplate.ValidateRules(rules) != null)
                return "";
            var folder = TypeFolder?.Trim() ?? "";
            if (!CanNameType)
                return folder;
            if (!string.IsNullOrWhiteSpace(TypeTemplate))
                rules.Template = FileTypeNames.Output(SelectedType, TypeTemplate.Trim(), rules.EffectiveTemplate, rules.ExactTypeNames);
            var ext = SelectedType switch
            {
                "subtitle" => "en.srt",
                "thumbnail" or "pl_thumbnail" => "jpg",
                "description" or "pl_description" => "description",
                "infojson" or "pl_infojson" => "info.json",
                "annotation" => "annotations.xml",
                _ => Extension
            };
            return System.IO.Path.Combine(folder, FileNameTemplate.Preview(rules, ext));
        }
    }

    partial void OnTypeIndexChanged(int value)
    {
        OnPropertyChanged(nameof(TypeTemplate));
        OnPropertyChanged(nameof(TypeFolder));
        OnPropertyChanged(nameof(CanNameType));
        OnPropertyChanged(nameof(TypeHint));
        OnPropertyChanged(nameof(TypePreview));
    }

    /// <summary>ASCII letters, digits, '-' and '_' only (--restrict-filenames).</summary>
    [ObservableProperty]
    private bool _restrictToAscii;

    /// <summary>Names Windows accepts, also on Linux and macOS (--windows-filenames).</summary>
    [ObservableProperty]
    private bool _windowsSafe;

    /// <summary>The most characters before the extension (--trim-filenames); empty or 0 has no limit.</summary>
    [ObservableProperty]
    private decimal? _maxLength;

    /// <summary>Characters replaced in the title and the other text fields of the name.</summary>
    [ObservableProperty]
    private string? _replaceCharacters;

    /// <summary>What those characters become; empty removes them.</summary>
    [ObservableProperty]
    private string? _replaceWith = "_";

    /// <summary>The extension the sample name ends with, e.g. the profile's container.</summary>
    [ObservableProperty]
    private string _extension = "mp4";

    public decimal MinLength => FileNameTemplate.MinMaxLength;

    public decimal MaxLengthLimit => FileNameTemplate.MaxMaxLength;

    /// <summary>A sample file name made with these rules.</summary>
    public string Preview => FileNameTemplate.Preview(ToRules(), Extension);

    /// <summary>Why these rules cannot be used, or null.</summary>
    public string? Error => FileNameTemplate.ValidateRules(ToRules());

    public bool HasError => Error != null;

    /// <summary>True when the rules set anything (otherwise the next level decides).</summary>
    public bool HasAny => ToRules().HasAny;

    /// <summary>The rules as the editor shows them.</summary>
    public FileNameRules ToRules() => new FileNameRules
    {
        Template = Template,
        TypeTemplates = _types,
        TypeFolders = _folders,
        ExactTypeNames = ExactTypeNames,
        RestrictToAscii = RestrictToAscii,
        WindowsSafe = WindowsSafe,
        MaxLength = MaxLength is { } length && length > 0 ? (int)Math.Min(length, int.MaxValue) : null,
        ReplaceCharacters = ReplaceCharacters,
        ReplaceWith = ReplaceWith ?? string.Empty
    }.Normalized();

    /// <summary>Shows <paramref name="rules"/> (null shows the defaults) without counting it as a change.</summary>
    public void Load(FileNameRules? rules)
    {
        _loading = true;
        try
        {
            Template = rules?.Template;
            _types = rules?.NormalizedTemplates() ?? new();
            _folders = rules?.NormalizedFolders() ?? new();
            ExactTypeNames = rules?.ExactTypeNames ?? false;
            TypeIndex = Math.Max(0, Array.FindIndex(FileTypeNames.FolderTypes, type => _types.ContainsKey(type) || _folders.ContainsKey(type)));
            OnPropertyChanged(nameof(TypeTemplate));
            OnPropertyChanged(nameof(TypeFolder));
            RestrictToAscii = rules?.RestrictToAscii ?? false;
            WindowsSafe = rules?.WindowsSafe ?? false;
            MaxLength = rules?.MaxLength is > 0 ? rules.MaxLength : null;
            ReplaceCharacters = rules?.ReplaceCharacters;
            ReplaceWith = rules == null ? "_" : rules.ReplaceWith;
        }
        finally
        {
            _loading = false;
        }

        Refresh();
    }

    [RelayCommand]
    private void ApplyPreset(OutputTemplatePreset? preset)
    {
        if (preset == null)
            return;
        Template = preset.Template;
        _logger.LogInformation("Applied file-name template preset '{Label}': {Template}", preset.Label, preset.Template);
    }

    /// <summary>Puts the chosen part at the end of the name.</summary>
    [RelayCommand]
    private void AddPart()
    {
        if (PartIndex < 0 || PartIndex >= Parts.Count)
            return;
        Template = OutputTemplatePresets.AddPart(Template, OutputTemplatePresets.Parts[PartIndex].Field);
        _logger.LogInformation("Added a part to the file-name template: {Template}", Template);
    }

    partial void OnTemplateChanged(string? value) => Changed();

    partial void OnExactTypeNamesChanged(bool value) => Changed();

    partial void OnRestrictToAsciiChanged(bool value) => Changed();

    partial void OnWindowsSafeChanged(bool value) => Changed();

    partial void OnMaxLengthChanged(decimal? value) => Changed();

    partial void OnReplaceCharactersChanged(string? value) => Changed();

    partial void OnReplaceWithChanged(string? value) => Changed();

    partial void OnExtensionChanged(string value)
    {
        OnPropertyChanged(nameof(Preview));
        OnPropertyChanged(nameof(TypePreview));
    }

    private void Changed()
    {
        if (_loading)
            return;
        Refresh();
        var rules = ToRules();
        _logger.LogDebug("File names edited: {Rules}, Problem={Problem}", rules, Error ?? "(none)");
        _changed?.Invoke(rules);
    }

    private void Refresh()
    {
        OnPropertyChanged(nameof(TypePreview));
        OnPropertyChanged(nameof(Preview));
        OnPropertyChanged(nameof(Error));
        OnPropertyChanged(nameof(HasError));
        OnPropertyChanged(nameof(HasAny));
    }
}
