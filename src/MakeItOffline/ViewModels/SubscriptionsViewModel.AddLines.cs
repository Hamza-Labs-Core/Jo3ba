using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Models.Import;
using MakeItOffline.Avalonia.Services;

namespace MakeItOffline.Avalonia.ViewModels;

/// <summary>A library folder to choose from, with the folders it is in: "Music / Jazz". No ID is no folder.</summary>
public sealed record LibraryFolderChoice(int? Id, string Path) : ShownRecord
{
    public static LibraryFolderChoice None => new(null, Loc.T("Subscriptions.NoLibraryFolder"));

    /// <summary>"No library folder", then every folder by its path.</summary>
    public static IReadOnlyList<LibraryFolderChoice> From(IReadOnlyCollection<Folder> folders)
    {
        var byId = folders.ToDictionary(f => f.Id);
        return
        [
            None,
            .. folders.Select(f => new LibraryFolderChoice(f.Id, PathOf(f)))
                .OrderBy(c => c.Path, StringComparer.CurrentCultureIgnoreCase)
        ];

        string PathOf(Folder folder)
        {
            var names = new List<string> { folder.Name };
            var seen = new HashSet<int> { folder.Id };
            while (folder.ParentFolderId is { } parent && byId.TryGetValue(parent, out var above) && seen.Add(parent))
            {
                names.Insert(0, above.Name);
                folder = above;
            }

            return string.Join(" / ", names);
        }
    }

    public override string ToString() => Path;
}

/// <summary>One of several addresses in + Add: a channel or a playlist, with its own name and library folder.</summary>
public sealed partial class NewSubscriptionLine : ShownObject
{
    public NewSubscriptionLine(string url)
    {
        Url = url;
        _kindIndex = SubscriptionUrls.IsPlaylistUrl(url) ? (int)SubscriptionKind.Playlist : (int)SubscriptionKind.Channel;
    }

    public string Url { get; }

    /// <summary>What it is added as: a <see cref="SubscriptionKind"/>, chosen from its address at first.</summary>
    [ObservableProperty] private int _kindIndex;

    /// <summary>Its name in the library; blank keeps the name the site gives it.</summary>
    [ObservableProperty] private string _name = string.Empty;

    [ObservableProperty] private LibraryFolderChoice? _folder = LibraryFolderChoice.None;

    public SubscriptionCandidate ToCandidate() => Services.Import.SubscriptionListParser.FromLine(Url,
        KindIndex == (int)SubscriptionKind.Playlist ? SubscriptionKind.Playlist : SubscriptionKind.Channel,
        string.IsNullOrWhiteSpace(Name) ? null : Name.Trim(), Folder?.Id);
}

/// <summary>
/// Several addresses in + Add, each on its own line with a type, a name and a library folder (Tartube's "Add many
/// channels/playlists").
/// </summary>
public partial class SubscriptionsViewModel
{
    /// <summary>The addresses typed, when there are several, or the one left of them; one address typed alone needs no list.</summary>
    public ObservableCollection<NewSubscriptionLine> NewSubscriptionLines { get; } = [];

    public bool HasNewSubscriptionLines => NewSubscriptionLines.Count > 0;

    public ObservableCollection<LibraryFolderChoice> NewSubscriptionFolderChoices { get; } = [LibraryFolderChoice.None];

    /// <summary>The library folder chosen for all lines at once.</summary>
    [ObservableProperty] private LibraryFolderChoice? _newSubscriptionFolder;

    /// <summary>The library folders + Add offers have been read (the dialog opens at once); awaited in tests.</summary>
    internal Task FolderChoicesLoaded { get; private set; } = Task.CompletedTask;

    partial void OnNewSubscriptionFolderChanged(LibraryFolderChoice? value)
    {
        if (value == null)
            return;
        foreach (var line in NewSubscriptionLines)
            line.Folder = value;
    }

    /// <summary>Follows the addresses typed: a line whose address is still there keeps its type, name and folder.</summary>
    private void SyncNewSubscriptionLines()
    {
        var urls = Channel.ParseUrls(NewSubscriptionUrl);
        var known = NewSubscriptionLines.ToDictionary(l => l.Url, StringComparer.OrdinalIgnoreCase);
        // One address typed alone needs no list, but the last line of a list keeps what was chosen for it
        var lines = urls.Count == 0 || (urls.Count == 1 && !known.ContainsKey(urls[0]))
            ? []
            : urls.Select(url => known.GetValueOrDefault(url) ?? new NewSubscriptionLine(url) { Folder = NewSubscriptionFolder ?? LibraryFolderChoice.None }).ToList();
        if (lines.SequenceEqual(NewSubscriptionLines))
            return;

        NewSubscriptionLines.Clear();
        foreach (var line in lines)
            NewSubscriptionLines.Add(line);
        OnPropertyChanged(nameof(HasNewSubscriptionLines));
        OnPropertyChanged(nameof(ShowNewChannelSourceChoices));
    }

    /// <summary>Takes one address out, of the list and of the box it was typed in.</summary>
    [RelayCommand]
    private void RemoveNewSubscriptionLine(NewSubscriptionLine? line)
    {
        if (line == null)
            return;
        NewSubscriptionUrl = string.Join(Environment.NewLine,
            Channel.ParseUrls(NewSubscriptionUrl).Where(url => !string.Equals(url, line.Url, StringComparison.OrdinalIgnoreCase)));
    }

    private async Task LoadFolderChoicesAsync()
    {
        try
        {
            var choices = LibraryFolderChoice.From(await ReadLibraryFoldersAsync());
            foreach (var gone in NewSubscriptionFolderChoices.Except(choices).ToList())
                NewSubscriptionFolderChoices.Remove(gone);
            for (var i = 0; i < choices.Count; i++)
            {
                if (i >= NewSubscriptionFolderChoices.Count || NewSubscriptionFolderChoices[i] != choices[i])
                    NewSubscriptionFolderChoices.Insert(i, choices[i]);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not read the library folders for + Add");
        }
    }
}
