using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using FluentAssertions;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Avalonia.ViewModels.Settings;
using Xunit;

namespace MakeItOffline.Tests.Services;

/// <summary>
/// The livestream alarm (Tartube's sound when a livestream starts): once per stream, only when its setting is on, with
/// a built-in sound or a chosen file. The player is a fake: nothing ever sounds in a test.
/// </summary>
public sealed class LivestreamAlarmTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "MakeItOfflineTests", "Alarm", Guid.NewGuid().ToString("N"));
    private readonly FakePlayer _player = new();

    public void Dispose()
    {
        if (Directory.Exists(_folder))
            Directory.Delete(_folder, true);
    }

    internal sealed class FakePlayer : IAlarmSoundPlayer
    {
        public List<string> Played { get; } = [];

        public bool Play(string file)
        {
            Played.Add(file);
            return true;
        }
    }

    private LivestreamAlarm Alarm() => new(_player, () => _folder);

    [Fact]
    public void AlarmOff_ShouldPlayNothing()
    {
        var settings = new LivestreamSettings { AlarmOnStart = false };

        Alarm().StreamStarted(1, settings).Should().BeFalse();

        _player.Played.Should().BeEmpty();
    }

    [Fact]
    public void AlarmIsOffAtFirst_AsInTartube()
    {
        new LivestreamSettings().AlarmOnStart.Should().BeFalse();
        new LivestreamSettings().AlarmSound.Should().Be(LivestreamAlarmSound.Chime);
    }

    [Fact]
    public void AlarmOn_ShouldPlayOncePerStream()
    {
        var settings = new LivestreamSettings { AlarmOnStart = true };
        var alarm = Alarm();

        alarm.StreamStarted(7, settings).Should().BeTrue();
        alarm.StreamStarted(7, settings).Should().BeFalse("the same stream going live again is not a new stream");
        alarm.StreamStarted(8, settings).Should().BeTrue();

        _player.Played.Should().HaveCount(2);
    }

    [Theory]
    [InlineData(LivestreamAlarmSound.Chime)]
    [InlineData(LivestreamAlarmSound.Bell)]
    [InlineData(LivestreamAlarmSound.Beep)]
    public void BuiltInSound_ShouldBeWrittenOnceAsAWaveFile(LivestreamAlarmSound sound)
    {
        var settings = new LivestreamSettings { AlarmOnStart = true, AlarmSound = sound };
        var alarm = Alarm();

        alarm.PlayChosen(settings).Should().BeTrue();
        alarm.PlayChosen(settings).Should().BeTrue();

        _player.Played.Should().HaveCount(2).And.OnlyContain(f => f == Path.Combine(_folder, $"alarm-{sound.ToString().ToLowerInvariant()}.wav"));
        Encoding.ASCII.GetString(File.ReadAllBytes(_player.Played[0]), 0, 4).Should().Be("RIFF");
    }

    [Fact]
    public void ChosenFile_ShouldBePlayed()
    {
        Directory.CreateDirectory(_folder);
        var file = Path.Combine(_folder, "my alarm.mp3");
        File.WriteAllBytes(file, [1, 2, 3]);

        Alarm().StreamStarted(1, new LivestreamSettings { AlarmOnStart = true, AlarmSound = LivestreamAlarmSound.File, AlarmSoundFile = file });

        _player.Played.Should().Equal(file);
    }

    [Fact]
    public void MissingFile_ShouldPlayTheChimeInstead()
    {
        Alarm().StreamStarted(1, new LivestreamSettings
        {
            AlarmOnStart = true,
            AlarmSound = LivestreamAlarmSound.File,
            AlarmSoundFile = Path.Combine(_folder, "gone.wav")
        });

        _player.Played.Should().Equal(Path.Combine(_folder, "alarm-chime.wav"));
    }

    [Fact]
    public void PlayerThatFails_ShouldNotThrow()
    {
        var alarm = new LivestreamAlarm(new ThrowingPlayer(), () => _folder);

        alarm.StreamStarted(1, new LivestreamSettings { AlarmOnStart = true }).Should().BeFalse();
    }

    private sealed class ThrowingPlayer : IAlarmSoundPlayer
    {
        public bool Play(string file) => throw new IOException("no sound card");
    }

    [Theory]
    [InlineData(LivestreamAlarmSound.Chime)]
    [InlineData(LivestreamAlarmSound.Bell)]
    [InlineData(LivestreamAlarmSound.Beep)]
    public void Wave_ShouldBeAShortMono16BitPcmFile(LivestreamAlarmSound sound)
    {
        var wave = AlarmSounds.Wave(sound);

        Encoding.ASCII.GetString(wave, 8, 4).Should().Be("WAVE");
        BitConverter.ToInt16(wave, 20).Should().Be(1, "PCM");
        BitConverter.ToInt16(wave, 22).Should().Be(1, "mono");
        BitConverter.ToInt32(wave, 24).Should().Be(AlarmSounds.SampleRate);
        BitConverter.ToInt16(wave, 34).Should().Be(16);
        var dataBytes = BitConverter.ToInt32(wave, 40);
        dataBytes.Should().Be(wave.Length - 44);
        var seconds = dataBytes / 2.0 / AlarmSounds.SampleRate;
        seconds.Should().BeInRange(0.5, 2.5);
        BitConverter.ToInt32(wave, 4).Should().Be(wave.Length - 8);
    }

    [Fact]
    public void SettingsChoice_ShouldSetTheSound_AndPlayShouldUseTheChosenOne()
    {
        var settings = new LivestreamSettings { AlarmOnStart = true };
        var options = new LivestreamOptions(settings, Alarm());

        options.IsAlarmFile.Should().BeFalse();
        options.SelectedAlarmSound = options.AlarmSounds[1];
        options.PlayAlarmCommand.Execute(null);
        options.SelectedAlarmSound = options.AlarmSounds[3];

        settings.AlarmSound.Should().Be(LivestreamAlarmSound.File);
        options.IsAlarmFile.Should().BeTrue();
        options.AlarmSounds.Should().HaveCount(4);
        _player.Played.Should().Equal(Path.Combine(_folder, "alarm-bell.wav"));
    }
}
