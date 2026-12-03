namespace NsfToMidi.Core.Nsf;

/// <summary>One write to a sound register.</summary>
/// <param name="Frame">Play frame number (0 = the first PLAY call; -1 = during INIT).</param>
/// <param name="Cycle">CPU cycle within that frame when the write happened.</param>
/// <param name="Address">Register address, e.g. $4000.</param>
/// <param name="Value">Byte written.</param>
/// <param name="Time">Absolute CPU cycle of the write, counted from the start of INIT.</param>
public readonly record struct SoundWrite(int Frame, int Cycle, ushort Address, byte Value, long Time);

/// <summary>Everything a song wrote to the sound chips, frame by frame.</summary>
public sealed class SoundLog
{
    public required int Song { get; init; }
    public required int Frames { get; init; }
    /// <summary>Frames per second the PLAY routine was called at.</summary>
    public required double FrameRate { get; init; }
    public required double CpuClock { get; init; }
    /// <summary>Absolute CPU cycle where frame 0 started.</summary>
    public required long FirstFrameCycle { get; init; }
    public required double CyclesPerFrame { get; init; }
    /// <summary>Absolute CPU cycle where the last frame ends.</summary>
    public long EndCycle => FirstFrameCycle + (long)(Frames * CyclesPerFrame);
    public bool Pal { get; init; }
    public required IReadOnlyList<SoundWrite> Writes { get; init; }
    /// <summary>Frames where PLAY didn't return in time and kept running into the next frame.</summary>
    public int OverrunFrames { get; init; }
    /// <summary>True if the CPU hit a jam opcode, which usually means a bad rip or an emulator bug.</summary>
    public bool Jammed { get; init; }
    /// <summary>The driver hit a BRK (ran into data) and the song stopped there.</summary>
    public bool Crashed { get; init; }
}
