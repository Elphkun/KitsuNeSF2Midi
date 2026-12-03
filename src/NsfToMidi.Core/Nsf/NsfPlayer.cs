using NsfToMidi.Core.Emulation;

namespace NsfToMidi.Core.Nsf;

/// <summary>
/// Runs an NSF's INIT and PLAY routines the way a real NSF player does, and records
/// every sound register write. No audio is produced: this is the raw material for MIDI.
/// </summary>
public sealed class NsfPlayer
{
    public const double NtscCpuClock = 1_789_773.0;
    public const double PalCpuClock = 1_662_607.0;

    // When a routine returns (RTS) to this address, we know it has finished.
    // It sits in unmapped space, so no real code lives there.
    private const ushort ReturnSentinel = 0x5FF6;

    /// <summary>Safety cap on INIT, in CPU cycles (about 1 second).</summary>
    public int MaxInitCycles { get; set; } = 1_800_000;

    private readonly NsfFile _nsf;

    public NsfPlayer(NsfFile nsf) => _nsf = nsf;

    /// <summary>
    /// Play one song for a number of frames and return its sound register log.
    /// </summary>
    /// <param name="song">0-based song index.</param>
    /// <param name="frames">How many PLAY frames to run.</param>
    /// <param name="pal">Use PAL timing instead of NTSC.</param>
    public SoundLog Run(int song, int frames, bool pal = false)
    {
        if (song < 0 || song >= _nsf.TotalSongs)
            throw new ArgumentOutOfRangeException(nameof(song), $"Song must be 0..{_nsf.TotalSongs - 1}.");

        double cpuClock = pal ? PalCpuClock : NtscCpuClock;
        ushort speed = pal ? _nsf.PalSpeedMicros : _nsf.NtscSpeedMicros;
        if (speed == 0) speed = pal ? (ushort)20000 : (ushort)16639;
        double cyclesPerFrame = cpuClock * speed / 1_000_000.0;
        double frameRate = 1_000_000.0 / speed;

        var memory = new NsfMemory(_nsf);
        _memory = memory;
        _crashed = false;
        var cpu = new Cpu6502(memory);
        var writes = new List<SoundWrite>();

        int currentFrame = -1;
        long frameStartCycle = 0;
        memory.Clock = () => cpu.Cycles;
        memory.Pal = pal;
        memory.SoundWrite += (addr, val) =>
            writes.Add(new SoundWrite(currentFrame, (int)(cpu.Cycles - frameStartCycle), addr, val, cpu.Cycles));

        // Standard APU reset done by NSF players before INIT.
        for (ushort a = 0x4000; a <= 0x4013; a++) memory.Write(a, 0);
        memory.Write(0x4015, 0x0F);
        memory.Write(0x4017, 0x40);
        writes.Clear(); // the reset isn't the song's own data

        // INIT: A = song, X = region (0 NTSC, 1 PAL).
        cpu.A = (byte)song;
        cpu.X = (byte)(pal ? 1 : 0);
        cpu.Y = 0;
        cpu.SP = 0xFD;
        Call(cpu, _nsf.InitAddress);
        bool initReturned = RunUntilReturn(cpu, MaxInitCycles);

        int overruns = 0;
        // A few rips never return from INIT and play the music from there instead.
        // In that case we just keep running INIT's code frame by frame.
        bool playRunning = !initReturned;
        double nextFrameAt = cpu.Cycles;
        long firstFrameCycle = cpu.Cycles;

        for (int f = 0; f < frames && !cpu.Jammed; f++)
        {
            currentFrame = f;
            frameStartCycle = (long)nextFrameAt;
            if (cpu.Cycles < frameStartCycle) cpu.Cycles = frameStartCycle; // CPU idles until the next frame
            nextFrameAt += cyclesPerFrame;

            if (!playRunning)
            {
                Call(cpu, _nsf.PlayAddress);
                playRunning = true;
            }

            // Run PLAY. If it doesn't finish this frame, it carries on into the next one.
            if (_crashed) continue; // silence for the rest of the song
            playRunning = !RunUntilReturn(cpu, (long)nextFrameAt - cpu.Cycles);
            if (playRunning && !_crashed) overruns++;
        }

        return new SoundLog
        {
            Song = song,
            Frames = frames,
            FrameRate = frameRate,
            CpuClock = cpuClock,
            FirstFrameCycle = firstFrameCycle,
            CyclesPerFrame = cyclesPerFrame,
            Pal = pal,
            Writes = writes,
            OverrunFrames = overruns,
            Jammed = cpu.Jammed,
            Crashed = _crashed,
        };
    }

    private static void Call(Cpu6502 cpu, ushort address)
    {
        cpu.Push16((ushort)(ReturnSentinel - 1));
        cpu.PC = address;
    }

    /// <summary>Execute until the routine returns to the sentinel. Returns false if it ran out of cycles.</summary>
    private bool _crashed;

    private bool RunUntilReturn(Cpu6502 cpu, long maxCycles)
    {
        long limit = cpu.Cycles + maxCycles;
        while (cpu.PC != ReturnSentinel)
        {
            if (cpu.Cycles >= limit || cpu.Jammed || _crashed) return false;
            // NSF code has no use for BRK; reaching one means the driver ran off into data
            // (a rip with an unused, broken track). The song stops there.
            if (_memory!.Read(cpu.PC) == 0x00) { _crashed = true; return false; }
            cpu.Step();
        }
        return true;
    }

    private NsfMemory? _memory;
}
