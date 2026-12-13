using System.Runtime.InteropServices;
using System.Text;

namespace KeylessHarness.Desktop;

/// <summary>P-23: Notification sound cues.</summary>
public enum SoundCue
{
    None = 0,
    Attention = 1, // approvals and interactive ask_user polls
    Reply = 2,     // model / agent reply
}

/// <summary>P-23: Pure cooldown/debounce tracker preventing bursts from spamming chimes.</summary>
public sealed class SoundCooldown
{
    public const long DefaultMinIntervalMs = 1200;
    readonly long _minMs;
    readonly Dictionary<SoundCue, long> _lastAt = new();

    public SoundCooldown(long minIntervalMs = DefaultMinIntervalMs) => _minMs = Math.Max(0, minIntervalMs);

    public bool Allow(SoundCue cue, long nowMs)
    {
        if (cue == SoundCue.None) return false;
        if (_lastAt.TryGetValue(cue, out var prev) && nowMs - prev < _minMs) return false;
        _lastAt[cue] = nowMs;
        return true;
    }
}

/// <summary>
/// P-23: Synthesizes tiny, pleasant 16-bit PCM WAV chimes in memory and plays them asynchronously on Windows
/// via winmm.dll PlaySound (SND_MEMORY | SND_ASYNC | SND_NODEFAULT). Zero external files, zero NuGet deps,
/// never blocks the UI thread, and clean no-op on non-Windows.
/// </summary>
public static class NotificationSounds
{
    const uint SND_ASYNC = 0x0001;
    const uint SND_NODEFAULT = 0x0002;
    const uint SND_MEMORY = 0x0004;

    [DllImport("winmm.dll", SetLastError = false)]
    static extern bool PlaySound(IntPtr pszSound, IntPtr hmod, uint fdwSound);

    static readonly SoundCooldown Cooldown = new();
    static readonly object Gate = new();
    static IntPtr _attentionPtr;
    static IntPtr _replyPtr;
    static GCHandle _attentionPin;
    static GCHandle _replyPin;
    static volatile bool _initialized;

    public static SoundCue CueForEvent(string eventType, bool live, bool replay, bool enabled)
    {
        if (!enabled || !live || replay) return SoundCue.None;
        return eventType switch
        {
            "approval" or "question" => SoundCue.Attention,
            "agent" => SoundCue.Reply,
            _ => SoundCue.None,
        };
    }

    public static byte[] BuildChimeWav(SoundCue cue)
    {
        if (cue == SoundCue.None) return Array.Empty<byte>();
        const int sampleRate = 22050;
        (double freq, double durSec, double amp)[] notes = cue == SoundCue.Attention
            ? new[] { (659.25, 0.085, 0.17), (880.00, 0.105, 0.19) }
            : new[] { (523.25, 0.065, 0.13), (783.99, 0.085, 0.14) };

        int totalSamples = 0;
        foreach (var n in notes) totalSamples += (int)(sampleRate * n.durSec);
        int dataBytes = totalSamples * 2;
        var wav = new byte[44 + dataBytes];

        void WriteAscii(int off, string s) => Encoding.ASCII.GetBytes(s, 0, s.Length, wav, off);
        void WriteInt32(int off, int v) => BitConverter.TryWriteBytes(wav.AsSpan(off, 4), v);
        void WriteInt16(int off, short v) => BitConverter.TryWriteBytes(wav.AsSpan(off, 2), v);

        WriteAscii(0, "RIFF");
        WriteInt32(4, 36 + dataBytes);
        WriteAscii(8, "WAVE");
        WriteAscii(12, "fmt ");
        WriteInt32(16, 16);
        WriteInt16(20, 1);
        WriteInt16(22, 1);
        WriteInt32(24, sampleRate);
        WriteInt32(28, sampleRate * 2);
        WriteInt16(32, 2);
        WriteInt16(34, 16);
        WriteAscii(36, "data");
        WriteInt32(40, dataBytes);

        int pos = 44;
        foreach (var (freq, durSec, amp) in notes)
        {
            int count = (int)(sampleRate * durSec);
            for (int i = 0; i < count; i++)
            {
                double t = (double)i / sampleRate;
                double env = 0.5 * (1.0 - Math.Cos(2.0 * Math.PI * i / Math.Max(1, count - 1)));
                double sample = Math.Sin(2.0 * Math.PI * freq * t) * env * amp;
                short pcm = (short)Math.Clamp(Math.Round(sample * 32767.0), short.MinValue, short.MaxValue);
                WriteInt16(pos, pcm);
                pos += 2;
            }
        }
        return wav;
    }

    static void EnsurePinned()
    {
        if (_initialized) return;
        lock (Gate)
        {
            if (_initialized) return;
            var att = BuildChimeWav(SoundCue.Attention);
            var rep = BuildChimeWav(SoundCue.Reply);
            _attentionPin = GCHandle.Alloc(att, GCHandleType.Pinned);
            _replyPin = GCHandle.Alloc(rep, GCHandleType.Pinned);
            _attentionPtr = _attentionPin.AddrOfPinnedObject();
            _replyPtr = _replyPin.AddrOfPinnedObject();
            _initialized = true;
        }
    }

    public static bool TryPlay(SoundCue cue, long? nowMs = null)
    {
        if (cue == SoundCue.None) return false;
        var ts = nowMs ?? DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        lock (Gate)
        {
            if (!Cooldown.Allow(cue, ts)) return false;
        }
        if (!OperatingSystem.IsWindows()) return true;
        try
        {
            EnsurePinned();
            var ptr = cue == SoundCue.Attention ? _attentionPtr : _replyPtr;
            if (ptr != IntPtr.Zero) PlaySound(ptr, IntPtr.Zero, SND_MEMORY | SND_ASYNC | SND_NODEFAULT);
            return true;
        }
        catch { return false; }
    }
}
