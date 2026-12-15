using System.Diagnostics;
using System.Runtime.InteropServices;
using FluentAssertions;
using LibVLCSharp.Shared;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Tests.Helpers;

namespace MakeItOffline.Tests.Services;

public class PlayerSeekTests
{
    [Fact]
    public async Task SeekingWithExternalAudioKeepsTheClockAndSoundMoving()
    {
        using var player = new VideoPlayerService();
        if (!player.IsLibVLCAvailable)
            return;

        // The companion is a 15-second 660 Hz tone encoded as Opus in WebM.
        player.LoadMedia(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Player", "vp9.webm"));
        var native = (MediaPlayer)player.GetNativePlayer()!;
        using var media = native.Media!;
        media.AddOption(":no-video");
        var samples = 0;
        native.SetAudioFormat("S16N", 48000, 2);
        native.SetAudioCallbacks((_, buffer, count, _) =>
        {
            if (count >= 2 && Marshal.ReadInt64(buffer) != 0)
                Interlocked.Add(ref samples, (int)count);
        }, null, null, null, null);

        try
        {
            player.Play();
            await WaitUntil(() => player.Position > 0 && player.AudioTracks.Length == 2);
            native.AudioTrackDescription.Count(t => t.Id != -1).Should().Be(1, "unused dubs stay closed");
            player.TogglePlayPause();
            await WaitUntil(() => player.State == PlayerState.Paused);
            var paused = player.Position;
            player.TogglePlayPause();
            await CheckPlaybackAfterSeek(paused);

            player.SelectedAudioTrack = 1;
            await WaitUntil(() => player.SelectedAudioTrack == 1);
            player.Seek(6);
            await CheckPlaybackAfterSeek(6);
            player.SelectedAudioTrack = 0;
            await WaitUntil(() => player.SelectedAudioTrack == 0);
            player.Seek(10);
            await CheckPlaybackAfterSeek(10);

            player.Stop();
            player.Play();
            await WaitUntil(() => player.State == PlayerState.Playing && player.Position is > 0 and < 6);
            await CheckPlaybackAfterSeek(player.Position);
            player.AudioTracks.Should().HaveCount(2);
            native.AudioTrackDescription.Count(t => t.Id != -1).Should().Be(1);
        }
        finally
        {
            player.Stop();
        }

        async Task CheckPlaybackAfterSeek(double target)
        {
            // Wait for the native clock, then count fresh samples only.
            await WaitUntil(() => player.Position > target);
            Interlocked.Exchange(ref samples, 0);
            await WaitUntil(() => player.Position > target + 0.5 && Volatile.Read(ref samples) > 4800);
        }

        async Task WaitUntil(Func<bool> condition)
        {
            var elapsed = Stopwatch.StartNew();
            while (!condition() && elapsed.Elapsed < TestWait.Timeout)
                await Task.Delay(50);
            condition().Should().BeTrue("playback should advance (position {0}, track {1}, samples {2})",
                player.Position, player.SelectedAudioTrack, samples);
        }
    }
}
