using System.Diagnostics;
using System.Runtime.InteropServices;

namespace NsfToMidi.Gui;

/// <summary>
/// Plays an in-memory WAV through Windows' built-in PlaySound, so a preview never touches the disk.
/// Only one sound plays at a time; starting a new one stops the old one.
/// </summary>
public sealed class WavPlayer : IDisposable
{
    private const uint SndAsync = 0x0001, SndNoDefault = 0x0002, SndMemory = 0x0004;

    [DllImport("winmm.dll", EntryPoint = "PlaySoundW")]
    private static extern bool PlaySound(IntPtr sound, IntPtr module, uint flags);

    private GCHandle _pin;
    private readonly Stopwatch _clock = new();

    public static bool Supported => OperatingSystem.IsWindows();

    /// <summary>Length of the sound playing now.</summary>
    public TimeSpan Length { get; private set; }
    public TimeSpan Position => _clock.Elapsed < Length ? _clock.Elapsed : Length;
    public bool Playing => _pin.IsAllocated && _clock.Elapsed < Length;

    public void Play(byte[] wav, TimeSpan length)
    {
        Stop();
        // PlaySound reads straight from this buffer while it plays, so it must not move.
        _pin = GCHandle.Alloc(wav, GCHandleType.Pinned);
        Length = length;
        if (!PlaySound(_pin.AddrOfPinnedObject(), IntPtr.Zero, SndMemory | SndAsync | SndNoDefault))
        {
            _pin.Free();
            throw new InvalidOperationException("Windows couldn't play the preview (no audio device?).");
        }
        _clock.Restart();
    }

    public void Stop()
    {
        if (!_pin.IsAllocated) return;
        // Stops synchronously, after which the buffer is no longer read.
        PlaySound(IntPtr.Zero, IntPtr.Zero, 0);
        _pin.Free();
        _clock.Reset();
        Length = TimeSpan.Zero;
    }

    public void Dispose() => Stop();
}
