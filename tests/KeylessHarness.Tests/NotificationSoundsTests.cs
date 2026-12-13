using System.Text;
using System.Text.Json.Nodes;
using KeylessHarness.Core;
using KeylessHarness.Desktop;
using Xunit;

namespace KeylessHarness.Tests;

/// <summary>P-23: Notification sounds — event mapping, cooldown debounce, WAV PCM synthesis &amp; Desktop/Web wiring.</summary>
public class NotificationSoundsTests
{
    [Fact]
    public void CueForEvent_maps_attention_and_reply_and_respects_replay_and_mute()
    {
        Assert.Equal(SoundCue.Attention, NotificationSounds.CueForEvent("approval", live: true, replay: false, enabled: true));
        Assert.Equal(SoundCue.Attention, NotificationSounds.CueForEvent("question", live: true, replay: false, enabled: true));
        Assert.Equal(SoundCue.Reply, NotificationSounds.CueForEvent("agent", live: true, replay: false, enabled: true));

        Assert.Equal(SoundCue.None, NotificationSounds.CueForEvent("tool", live: true, replay: false, enabled: true));
        Assert.Equal(SoundCue.None, NotificationSounds.CueForEvent("agent", live: true, replay: true, enabled: true));
        Assert.Equal(SoundCue.None, NotificationSounds.CueForEvent("agent", live: false, replay: false, enabled: true));
        Assert.Equal(SoundCue.None, NotificationSounds.CueForEvent("approval", live: true, replay: false, enabled: false));
    }

    [Fact]
    public void SoundCooldown_debounces_bursts_per_cue_independently()
    {
        var cd = new SoundCooldown(1200);
        Assert.True(cd.Allow(SoundCue.Attention, 1000));
        Assert.False(cd.Allow(SoundCue.Attention, 1500));
        Assert.True(cd.Allow(SoundCue.Reply, 1500));
        Assert.True(cd.Allow(SoundCue.Attention, 2200));
        Assert.False(cd.Allow(SoundCue.None, 5000));
    }

    [Fact]
    public void BuildChimeWav_generates_valid_16bit_pcm_wave_buffers()
    {
        Assert.Empty(NotificationSounds.BuildChimeWav(SoundCue.None));
        foreach (var cue in new[] { SoundCue.Attention, SoundCue.Reply })
        {
            var wav = NotificationSounds.BuildChimeWav(cue);
            Assert.True(wav.Length > 44);
            Assert.Equal("RIFF", Encoding.ASCII.GetString(wav, 0, 4));
            Assert.Equal("WAVE", Encoding.ASCII.GetString(wav, 8, 4));
            Assert.Equal("fmt ", Encoding.ASCII.GetString(wav, 12, 4));
            Assert.Equal("data", Encoding.ASCII.GetString(wav, 36, 4));
            Assert.Equal(1, BitConverter.ToInt16(wav, 20));
            Assert.Equal(16, BitConverter.ToInt16(wav, 34));
            Assert.Contains(wav.Skip(44), b => b != 0);
        }
    }

    [Fact]
    public void SoundNotifications_setting_defaults_true_and_roundtrips_in_App()
    {
        using var env = new TestApp();
        Assert.True(Js.Truthy(env.CurrentSettings()["soundNotifications"]));

        env.ApplySettings(new JsonObject { ["soundNotifications"] = false }, persist: true, silent: true);
        Assert.False(env.soundNotifications);
        Assert.False(Js.Truthy(env.CurrentSettings()["soundNotifications"]));

        env.ApplySettings(new JsonObject { ["soundNotifications"] = true }, persist: true, silent: true);
        Assert.True(env.soundNotifications);
    }

    [Fact]
    public void Desktop_and_Web_wire_notification_sounds_toggle_and_chime_triggers()
    {
        var mw = File.ReadAllText(T.RepoFile("src/KeylessHarness/Desktop/MainWindow.cs"));
        var panels = File.ReadAllText(T.RepoFile("src/KeylessHarness/Desktop/Panels.cs"));
        var ui = File.ReadAllText(T.RepoFile("src/KeylessHarness/Web/ui.html"));
        var ru = File.ReadAllText(T.RepoFile("src/KeylessHarness/Resources/ru.json"));

        Assert.Contains("NotificationSounds.TryPlay(NotificationSounds.CueForEvent(", mw);
        Assert.Contains("soundNotifications", panels);
        Assert.Contains("id=\"s_sound\"", ui);
        Assert.Contains("function playChime(kind)", ui);
        Assert.Contains("playChime('reply')", ui);
        Assert.Contains("playChime('attention')", ui);
        Assert.Contains("Notification sounds (approvals, polls, replies)", ru);
    }
}
