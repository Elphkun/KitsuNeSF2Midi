using NsfToMidi.Core.Nsf;

namespace NsfToMidi.Core.Apu;

/// <summary>A channel on an expansion chip, as it is named and voiced in the MIDI file.</summary>
/// <param name="Name">Track and staff name, e.g. "FDS" or "VRC7 FM 2".</param>
/// <param name="Program">Default General MIDI program (0-based).</param>
/// <param name="CanRetrigger">The chip restarts notes in a way the driver controls (key-on, length reload).</param>
public sealed record ExpansionChannel(string Name, int Program, bool CanRetrigger);

/// <summary>
/// An expansion sound chip, modelled at register level like <see cref="ApuModel"/>.
/// For these chips <see cref="ChannelState.Period"/> holds the channel's frequency in
/// millihertz, since each chip has its own period formula. Use <see cref="Hz"/> to read it.
/// </summary>
public interface IExpansionChip
{
    IReadOnlyList<ExpansionChannel> Channels { get; }
    bool IsRegister(ushort address);
    void Write(ushort address, byte value, long cycle);
    void AdvanceTo(long cycle);
    /// <summary>The channel's state now. Clears its "retriggered" flag.</summary>
    ChannelState Take(int channel);
}

public static class ExpansionChip
{
    /// <summary>Frequency in Hz of an expansion channel's state.</summary>
    public static double Hz(ChannelState s) => s.Period / 1000.0;

    internal static int MilliHz(double hz) => (int)Math.Round(Math.Clamp(hz, 0, 1_000_000) * 1000);

    /// <summary>Convert a linear 0-1 amplitude to the 2A03's 0-15 volume scale.</summary>
    internal static int Volume15(double amplitude) =>
        amplitude <= 0 ? 0 : Math.Clamp((int)Math.Round(amplitude * 15), 1, 15);

    /// <summary>The chips a song actually wrote to, in a fixed order: MMC5, FDS, VRC7, Namco 163, Sunsoft 5B.</summary>
    public static List<IExpansionChip> Detect(SoundLog log)
    {
        var chips = new List<IExpansionChip>();
        var writes = log.Writes;
        bool Any(Func<ushort, bool> f) => writes.Any(w => f(w.Address));
        if (Any(Mmc5Model.IsRegisterAddress)) chips.Add(new Mmc5Model(log.CpuClock));
        if (Any(FdsModel.IsRegisterAddress)) chips.Add(new FdsModel(log.CpuClock));
        if (Any(Vrc7Model.IsRegisterAddress)) chips.Add(new Vrc7Model());
        if (Any(N163Model.IsRegisterAddress)) chips.Add(new N163Model(log.CpuClock));
        if (Any(Sunsoft5BModel.IsRegisterAddress)) chips.Add(new Sunsoft5BModel(log.CpuClock));
        return chips;
    }
}

/// <summary>
/// Nintendo MMC5: two pulse channels like the 2A03's, minus the sweep, at $5000-$5007
/// ($5015 enables them). Their envelopes and length counters run at a fixed 240 Hz.
/// The PCM channel ($5010/$5011) is not modelled. Reference: https://www.nesdev.org/wiki/MMC5_audio
/// </summary>
public sealed class Mmc5Model : IExpansionChip
{
    public readonly PulseChannel Pulse1 = new(true, hasSweep: false);
    public readonly PulseChannel Pulse2 = new(false, hasSweep: false);
    private readonly double _clock;
    private readonly double _tick;
    private double _nextTick;

    public Mmc5Model(double cpuClock)
    {
        _clock = cpuClock;
        _tick = cpuClock / 240.0;
        _nextTick = _tick;
    }

    public IReadOnlyList<ExpansionChannel> Channels { get; } = new[]
    {
        new ExpansionChannel("MMC5 Pulse 1", 80, true),
        new ExpansionChannel("MMC5 Pulse 2", 80, true),
    };

    public static bool IsRegisterAddress(ushort a) => (a >= 0x5000 && a <= 0x5007) || a == 0x5015;
    public bool IsRegister(ushort a) => IsRegisterAddress(a);

    public void Write(ushort a, byte v, long cycle)
    {
        AdvanceTo(cycle);
        if (a == 0x5015)
        {
            Pulse1.SetEnabled((v & 1) != 0);
            Pulse2.SetEnabled((v & 2) != 0);
        }
        else if (a <= 0x5003) Pulse1.Write(a - 0x5000, v);
        else Pulse2.Write(a - 0x5004, v);
    }

    public void AdvanceTo(long cycle)
    {
        while (_nextTick <= cycle)
        {
            foreach (var p in new[] { Pulse1, Pulse2 })
            {
                p.Envelope.Clock();
                p.ClockLengthAndSweep();
            }
            _nextTick += _tick;
        }
    }

    public ChannelState Take(int ch)
    {
        var p = ch == 0 ? Pulse1 : Pulse2;
        // The MMC5 doesn't mute periods below 8 the way the 2A03's sweep unit does, but those
        // are above 12 kHz: drivers park a channel there (Just Breed uses period 0) to silence it.
        bool on = p.Audible && p.Period >= 8;
        var s = new ChannelState(on, ExpansionChip.MilliHz(_clock / (16.0 * (p.Period + 1))), on ? p.Envelope.Volume : 0, p.Duty, p.Retriggered);
        p.Retriggered = false;
        return s;
    }
}

/// <summary>
/// The Famicom Disk System's wavetable channel ($4080-$408A): a 64-step wave at
/// clock * F / 2^22 Hz with a volume envelope. Frequency modulation (vibrato) is not
/// modelled; the pitch is the carrier's. Reference: https://www.nesdev.org/wiki/FDS_audio
/// </summary>
public sealed class FdsModel : IExpansionChip
{
    private readonly double _clock;
    public int Frequency;          // 12-bit F
    public bool Halted = true;     // $4083 bit 7
    public bool EnvelopesOff;      // $4083 bit 6
    public bool WaveWrite;         // $4089 bit 7: wave RAM writable, output held
    public int MasterVolume;       // $4089 bits 0-1
    public int MasterSpeed = 0xE8; // $408A
    public bool Direct = true;     // $4080 bit 7
    public bool Increase;
    public int Speed;
    public int Gain;
    private long _envTimer;
    private long _now;
    private bool _retrigger;
    public readonly byte[] Wave = new byte[64];

    public FdsModel(double cpuClock) => _clock = cpuClock;

    public IReadOnlyList<ExpansionChannel> Channels { get; } = new[] { new ExpansionChannel("FDS", 82, false) };

    public static bool IsRegisterAddress(ushort a) => a >= 0x4040 && a <= 0x408A;
    public bool IsRegister(ushort a) => IsRegisterAddress(a);

    private long EnvelopePeriod => 8L * (Speed + 1) * MasterSpeed;

    public void Write(ushort a, byte v, long cycle)
    {
        AdvanceTo(cycle);
        if (a < 0x4080) { if (WaveWrite) Wave[a - 0x4040] = (byte)(v & 0x3F); return; }
        switch (a)
        {
            case 0x4080:
                Direct = (v & 0x80) != 0;
                Increase = (v & 0x40) != 0;
                Speed = v & 0x3F;
                if (Direct) Gain = v & 0x3F;
                _envTimer = EnvelopePeriod;
                break;
            case 0x4082: Frequency = (Frequency & 0xF00) | v; break;
            case 0x4083:
                Frequency = (Frequency & 0x0FF) | ((v & 0x0F) << 8);
                bool wasHalted = Halted;
                Halted = (v & 0x80) != 0;
                EnvelopesOff = (v & 0x40) != 0;
                if (wasHalted && !Halted) _retrigger = true;
                break;
            case 0x4089:
                WaveWrite = (v & 0x80) != 0;
                MasterVolume = v & 3;
                break;
            case 0x408A: MasterSpeed = v; break;
        }
    }

    public void AdvanceTo(long cycle)
    {
        long elapsed = cycle - _now;
        _now = cycle;
        if (elapsed <= 0 || Direct || EnvelopesOff || Halted || MasterSpeed == 0) return;
        _envTimer -= elapsed;
        while (_envTimer <= 0)
        {
            _envTimer += EnvelopePeriod;
            if (Increase) { if (Gain < 32) Gain++; }
            else if (Gain > 0) Gain--;
        }
    }

    private static readonly double[] MasterScale = { 1.0, 2.0 / 3, 1.0 / 2, 2.0 / 5 };

    /// <summary>How many times the wave repeats within its 64 steps (2 = it sounds an octave up).</summary>
    public int WaveRepeats()
    {
        if (Wave.All(b => b == Wave[0])) return 1;
        foreach (int k in new[] { 8, 4, 2 })
        {
            int len = 64 / k;
            bool same = true;
            for (int i = len; i < 64 && same; i++) same = Wave[i] == Wave[i % len];
            if (same) return k;
        }
        return 1;
    }

    public ChannelState Take(int ch)
    {
        double amp = Math.Min(Gain, 32) / 32.0 * MasterScale[MasterVolume];
        bool on = !Halted && !WaveWrite && Frequency > 0 && amp > 0;
        double hz = _clock * Frequency / 4194304.0 * WaveRepeats();
        var s = new ChannelState(on, ExpansionChip.MilliHz(hz), on ? ExpansionChip.Volume15(amp) : 0, 0, on && _retrigger);
        if (on) _retrigger = false;
        return s;
    }
}

/// <summary>
/// Konami VRC7: six FM channels on a YM2413 (OPLL) core. $9010 selects a register and
/// $9030 writes it. Pitch and key-on come straight from the registers; the FM envelopes
/// themselves aren't synthesized. Duty holds the instrument number (0 = custom, 1-15 preset).
/// Reference: https://www.nesdev.org/wiki/VRC7_audio
/// </summary>
public sealed class Vrc7Model : IExpansionChip
{
    private readonly byte[] _regs = new byte[0x40];
    private int _select;
    private readonly bool[] _keyOn = new bool[6];
    private readonly bool[] _retrigger = new bool[6];

    public IReadOnlyList<ExpansionChannel> Channels { get; } =
        Enumerable.Range(1, 6).Select(i => new ExpansionChannel($"VRC7 FM {i}", 80, true)).ToArray();

    /// <summary>The preset instruments' nearest General MIDI programs (0 = the custom patch).</summary>
    public static readonly int[] InstrumentPrograms =
    {
        80, 40, 24, 0, 73, 71, 68, 56, 16, 60, 81, 6, 11, 38, 32, 26,
    };

    public static readonly string[] InstrumentNames =
    {
        "Custom", "Bell/Violin", "Guitar", "Piano", "Flute", "Clarinet", "Oboe", "Trumpet",
        "Organ", "Horn", "Synthesizer", "Harpsichord", "Vibraphone", "Synth Bass", "Wood Bass", "Electric Guitar",
    };

    public static bool IsRegisterAddress(ushort a) => a == 0x9010 || a == 0x9030;
    public bool IsRegister(ushort a) => IsRegisterAddress(a);

    public void Write(ushort a, byte v, long cycle)
    {
        if (a == 0x9010) { _select = v & 0x3F; return; }
        _regs[_select] = v;
        if (_select is >= 0x20 and <= 0x25)
        {
            int ch = _select - 0x20;
            bool on = (v & 0x10) != 0;
            if (on && !_keyOn[ch]) _retrigger[ch] = true;
            _keyOn[ch] = on;
        }
    }

    public void AdvanceTo(long cycle) { }

    /// <summary>Frequency of an OPLL fnum/block pair: 49716 Hz * fnum * 2^block / 2^19.</summary>
    public static double Frequency(int fnum, int block) => 49716.0 * fnum * (1 << block) / 524288.0;

    public ChannelState Take(int ch)
    {
        int fnum = _regs[0x10 + ch] | ((_regs[0x20 + ch] & 1) << 8);
        int block = (_regs[0x20 + ch] >> 1) & 7;
        int inst = _regs[0x30 + ch] >> 4;
        int att = _regs[0x30 + ch] & 0x0F;
        // Volume is attenuation in 3 dB steps. Like the 5B's, it's written as a loudness
        // scale (15 = loudest), not as amplitude, so it is reported as 15 - attenuation.
        bool on = _keyOn[ch] && fnum > 0 && att < 15;
        var s = new ChannelState(on, ExpansionChip.MilliHz(Frequency(fnum, block)),
            on ? 15 - att : 0, inst, on && _retrigger[ch]);
        _retrigger[ch] = false;
        return s;
    }
}

/// <summary>
/// Sunsoft 5B (FME-7): three square-wave channels of an AY-3-8910-style PSG. $C000
/// selects a register and $E000 writes it. Tone frequency is clock / (32 * period).
/// Noise and the hardware envelope's shape are not modelled (envelope mode counts as full volume).
/// Reference: https://www.nesdev.org/wiki/Sunsoft_5B_audio
/// </summary>
public sealed class Sunsoft5BModel : IExpansionChip
{
    private readonly double _clock;
    private readonly byte[] _regs = new byte[16];
    private int _select;
    private readonly bool[] _retrigger = new bool[3];

    public Sunsoft5BModel(double cpuClock) { _clock = cpuClock; _regs[7] = 0xFF; }

    public IReadOnlyList<ExpansionChannel> Channels { get; } =
        new[] { "A", "B", "C" }.Select(n => new ExpansionChannel($"5B Square {n}", 80, false)).ToArray();

    public static bool IsRegisterAddress(ushort a) => a == 0xC000 || a == 0xE000;
    public bool IsRegister(ushort a) => IsRegisterAddress(a);

    public void Write(ushort a, byte v, long cycle)
    {
        if (a == 0xC000) { _select = v & 0x0F; return; }
        if (_select is >= 8 and <= 10 && (_regs[_select] & 0x1F) == 0 && (v & 0x1F) != 0) _retrigger[_select - 8] = true;
        _regs[_select] = v;
    }

    public void AdvanceTo(long cycle) { }

    public ChannelState Take(int ch)
    {
        int period = _regs[ch * 2] | ((_regs[ch * 2 + 1] & 0x0F) << 8);
        bool tone = (_regs[7] & (1 << ch)) == 0;
        int vreg = _regs[8 + ch];
        // The volume register is logarithmic (3 dB a step), so it is already a loudness
        // scale; it is reported as is. Envelope mode counts as full volume.
        int vol = (vreg & 0x10) != 0 ? 15 : vreg & 0x0F;
        bool on = tone && period > 0 && vol > 0;
        var s = new ChannelState(on, ExpansionChip.MilliHz(_clock / (32.0 * Math.Max(period, 1))),
            on ? vol : 0, 0, on && _retrigger[ch]);
        _retrigger[ch] = false;
        return s;
    }
}

/// <summary>
/// Namco 163: up to eight wavetable channels sharing 128 bytes of sound RAM. $F800 sets
/// the RAM address (bit 7 = auto-increment) and $4800 reads/writes it. The number of
/// channels in use is set by $7F bits 4-6. Checked against Megami Tensei II (N106 rip).
/// Reference: https://www.nesdev.org/wiki/Namco_163_audio
/// </summary>
public sealed class N163Model : IExpansionChip
{
    private readonly double _clock;
    private readonly byte[] _ram = new byte[128];
    private int _addr;
    private bool _autoInc;
    private readonly int[] _prevVol = new int[8];

    public N163Model(double cpuClock) => _clock = cpuClock;

    public IReadOnlyList<ExpansionChannel> Channels { get; } =
        Enumerable.Range(1, 8).Select(i => new ExpansionChannel($"N163 Wave {i}", 80, false)).ToArray();

    public static bool IsRegisterAddress(ushort a) => a == 0x4800 || a == 0xF800;
    public bool IsRegister(ushort a) => IsRegisterAddress(a);

    public void Write(ushort a, byte v, long cycle)
    {
        if (a == 0xF800) { _addr = v & 0x7F; _autoInc = (v & 0x80) != 0; return; }
        _ram[_addr] = v;
        if (_autoInc && _addr < 0x7F) _addr++; // stops at $7F, doesn't wrap
        // Reads of $4800 also step the address; NsfMemory logs those as $F800 writes.
    }

    public void AdvanceTo(long cycle) { }

    private int ActiveChannels => ((_ram[0x7F] >> 4) & 7) + 1;

    public ChannelState Take(int ch)
    {
        // Channel 8 (index 7) uses $78-$7F, channel 7 $70-$77, and so on downward.
        int active = ActiveChannels;
        int slot = 7 - ch;
        if (ch >= active) return default;
        int b = 0x40 + slot * 8;
        int freq = _ram[b] | (_ram[b + 2] << 8) | ((_ram[b + 4] & 3) << 16);
        int length = 256 - (_ram[b + 4] & 0xFC);
        int vol = _ram[b + 7] & 0x0F;
        // Each channel gets a turn every 15 CPU cycles * active channels.
        double hz = freq * _clock / (15.0 * 65536 * active * length);
        bool on = vol > 0 && freq > 0;
        var s = new ChannelState(on, ExpansionChip.MilliHz(hz), on ? vol : 0, 0, false);
        _prevVol[ch] = vol;
        return s;
    }
}
