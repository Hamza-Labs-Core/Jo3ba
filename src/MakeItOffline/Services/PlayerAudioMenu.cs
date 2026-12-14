using System;
using System.Collections.Generic;
using System.Linq;
using LibVLCSharp.Shared;
using LibVLCSharp.Shared.Structures;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// VLC opens and synchronizes every attached audio file, including unselected languages.
/// Keep the menu in filename order and open a companion only when it is selected.
/// </summary>
internal sealed class PlayerAudioMenu(PlayerTrackLabels labels, IReadOnlyList<string> dubs)
{
    private readonly Dictionary<int, int> _dubByTrackId = new();
    private HashSet<int>? _beforeAttach;
    private int _pendingDub;
    private long _requestedAt;

    // AddSlave returns before VLC publishes the track. Its ID is not a menu index.
    private TrackDescription[] Embedded(TrackDescription[] tracks)
    {
        if (_beforeAttach != null)
        {
            foreach (var track in tracks)
            {
                if (_beforeAttach.Contains(track.Id))
                    continue;
                _dubByTrackId[track.Id] = _pendingDub;
                _beforeAttach = null;
                break;
            }
        }
        return _dubByTrackId.Count == 0 ? tracks : tracks.Where(t => !_dubByTrackId.ContainsKey(t.Id)).ToArray();
    }

    internal string[] Names(TrackDescription[] tracks) =>
        labels.Audio(Embedded(tracks).Select(t => t.Name).ToArray());

    internal int Selected(TrackDescription[] tracks, int? id)
    {
        var embedded = Embedded(tracks);
        if (id is not int selected || selected < 0)
            return -1;
        return _dubByTrackId.TryGetValue(selected, out var dub)
            ? embedded.Length + dub
            : Array.FindIndex(embedded, t => t.Id == selected);
    }

    internal void Select(TrackDescription[] tracks, int index, MediaPlayer player)
    {
        var embedded = Embedded(tracks);
        if (index < 0 || index >= embedded.Length + dubs.Count)
            return;
        if (index < embedded.Length)
        {
            player.SetAudioTrack(embedded[index].Id);
            return;
        }
        var dub = index - embedded.Length;
        foreach (var track in _dubByTrackId)
        {
            if (track.Value == dub)
            {
                player.SetAudioTrack(track.Key);
                return;
            }
        }
        // Only one new track can be identified at a time. Allow retry if VLC
        // accepted the request but couldn't decode the file.
        if (_beforeAttach != null && Environment.TickCount64 - _requestedAt < 5000)
            return;
        _pendingDub = dub;
        _beforeAttach = tracks.Select(t => t.Id).ToHashSet();
        _requestedAt = Environment.TickCount64;
        if (!player.AddSlave(MediaSlaveType.Audio, new Uri(dubs[dub]).AbsoluteUri, true))
            _beforeAttach = null;
    }

    internal PlayerAudioMenu ForReplay(Media media)
    {
        if (_beforeAttach == null && _dubByTrackId.Count == 0)
            return this;
        // VLC retains attachments across Stop, but assigns fresh IDs on Play.
        var captions = media.Slaves.Where(s => s.Type == MediaSlaveType.Subtitle).ToArray();
        media.ClearSlaves();
        foreach (var caption in captions)
            media.AddSlave(caption.Type, caption.Priority, caption.Uri);
        return new PlayerAudioMenu(labels, dubs);
    }
}
