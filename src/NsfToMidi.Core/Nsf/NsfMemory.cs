using NsfToMidi.Core.Emulation;

namespace NsfToMidi.Core.Nsf;

/// <summary>
/// The memory map an NSF player provides:
///   $0000-$07FF  2 KB RAM (mirrored to $1FFF)
///   $4000-$4017  APU registers (writes are reported through <see cref="SoundWrite"/>)
///   $5FF8-$5FFF  bank registers (bankswitched NSFs)
///   $6000-$7FFF  8 KB work RAM
///   $8000-$FFFF  program ROM, as eight 4 KB banks
/// Expansion chip registers elsewhere are also reported through <see cref="SoundWrite"/>.
/// FDS rips run from RAM instead: all of $6000-$FFFF is writable, and a bank register
/// write ($5FF6-$5FFF) copies a 4 KB bank into that RAM. MMC5 rips also get the
/// MMC5's multiplier ($5205/$5206) and its 1 KB ExRAM ($5C00-$5FF5).
/// </summary>
public sealed class NsfMemory : IBus
{
    private const int BankSize = 0x1000;

    private readonly byte[] _ram = new byte[0x800];
    private readonly byte[] _workRam = new byte[0x2000];
    private readonly byte[] _rom;          // whole program image, padded to whole banks
    private readonly int _bankCount;
    private readonly int[] _bankOffset = new int[8];
    private readonly NsfFile _nsf;
    private readonly byte[] _apuRegs = new byte[0x18];
    private readonly bool _fds, _mmc5;
    private readonly byte[]? _fdsRam;      // $6000-$FFFF for FDS rips
    private readonly byte[] _exRam = new byte[0x400];
    private byte _mulA, _mulB;
    private readonly bool _n163;
    private readonly byte[] _n163Ram = new byte[0x80]; // Namco 163 sound RAM, readable through $4800
    private int _n163Addr;

    /// <summary>The CPU's cycle count, so $4015 can tell whether a DPCM sample is still playing.</summary>
    public Func<long>? Clock { get; set; }
    /// <summary>PAL timing for the DPCM rate table.</summary>
    public bool Pal { get; set; }
    private long _dmcEnd;

    /// <summary>Raised for every write to a sound register: (address, value).</summary>
    public event Action<ushort, byte>? SoundWrite;

    public NsfMemory(NsfFile nsf)
    {
        _nsf = nsf;
        _fds = nsf.Chips.HasFlag(ExpansionChips.Fds);
        _mmc5 = nsf.Chips.HasFlag(ExpansionChips.Mmc5);
        _n163 = nsf.Chips.HasFlag(ExpansionChips.Namco163);
        if (_fds) _fdsRam = new byte[0xA000];
        if (nsf.IsBankswitched)
        {
            // Data is placed so that its first byte lands at (load address & $0FFF) within bank 0.
            int pad = nsf.LoadAddress & 0x0FFF;
            int total = pad + nsf.Data.Length;
            _bankCount = Math.Max(1, (total + BankSize - 1) / BankSize);
            _rom = new byte[_bankCount * BankSize];
            Array.Copy(nsf.Data, 0, _rom, pad, nsf.Data.Length);
        }
        else if (_fds)
        {
            // Plain FDS rip: data loads straight into RAM at its load address ($6000 or above).
            int start = nsf.LoadAddress - 0x6000;
            if (start < 0) throw new InvalidDataException($"Load address ${nsf.LoadAddress:X4} is below $6000.");
            _bankCount = 1;
            _rom = new byte[Math.Min(nsf.Data.Length, 0xA000 - start)];
            Array.Copy(nsf.Data, _rom, _rom.Length);
            _fdsLoadStart = start;
        }
        else
        {
            // Plain NSF: data loads directly at its load address in a flat 32 KB image.
            _bankCount = 8;
            _rom = new byte[0x8000];
            int start = nsf.LoadAddress - 0x8000;
            if (start < 0) throw new InvalidDataException($"Load address ${nsf.LoadAddress:X4} is below $8000.");
            int len = Math.Min(nsf.Data.Length, _rom.Length - start);
            Array.Copy(nsf.Data, 0, _rom, start, len);
        }
        Reset();
    }

    private readonly int _fdsLoadStart;

    /// <summary>Clear RAM and restore the initial banks, as before each song's INIT call.</summary>
    public void Reset()
    {
        Array.Clear(_ram);
        Array.Clear(_workRam);
        Array.Clear(_apuRegs);
        Array.Clear(_exRam);
        Array.Clear(_n163Ram);
        _n163Addr = 0;
        if (_fdsRam != null)
        {
            Array.Clear(_fdsRam);
            if (_nsf.IsBankswitched)
            {
                // $5FF6/$5FF7 fill $6000-$7FFF from header bytes $76/$77; $5FF8-$5FFF the rest.
                FdsBank(0, _nsf.InitialBanks[6]);
                FdsBank(1, _nsf.InitialBanks[7]);
                for (int i = 0; i < 8; i++) FdsBank(i + 2, _nsf.InitialBanks[i]);
            }
            else Array.Copy(_rom, 0, _fdsRam, _fdsLoadStart, _rom.Length);
            return;
        }
        for (int i = 0; i < 8; i++)
            SetBank(i, _nsf.IsBankswitched ? _nsf.InitialBanks[i] : i);
    }

    private void SetBank(int slot, int bank) => _bankOffset[slot] = (bank % _bankCount) * BankSize;

    /// <summary>FDS: copy 4 KB bank <paramref name="bank"/> into RAM slot <paramref name="slot"/> (0 = $6000 ... 9 = $F000).</summary>
    private void FdsBank(int slot, int bank) =>
        Array.Copy(_rom, (bank % _bankCount) * BankSize, _fdsRam!, slot * BankSize, BankSize);

    public byte Read(ushort a)
    {
        if (a < 0x2000) return _ram[a & 0x7FF];
        if (_fdsRam != null && a >= 0x6000) return _fdsRam[a - 0x6000];
        if (_mmc5)
        {
            if (a == 0x5205) return (byte)(_mulA * _mulB);
            if (a == 0x5206) return (byte)((_mulA * _mulB) >> 8);
            if (a >= 0x5C00 && a <= 0x5FF5) return _exRam[a - 0x5C00];
        }
        if (_n163 && a >= 0x4800 && a <= 0x4FFF)
        {
            // Namco's driver reads $4800 to skip a byte (e.g. LDY $4800 steps over a channel's
            // phase byte between its frequency bytes). The read moves the auto-increment
            // address, so report the new address as a $F800 write to keep the log's
            // replay of sound RAM (N163Model) in step.
            byte r = _n163Ram[_n163Addr & 0x7F];
            if (N163Step())
                SoundWrite?.Invoke(0xF800, (byte)_n163Addr);
            return r;
        }
        if (a >= 0x8000) return _rom[_bankOffset[(a - 0x8000) >> 12] + (a & 0x0FFF)];
        if (a >= 0x6000) return _workRam[a - 0x6000];
        if (a == 0x4015) return ApuStatus();
        return 0;
    }

    public void Write(ushort a, byte v)
    {
        if (a < 0x2000) { _ram[a & 0x7FF] = v; return; }
        if (_fdsRam != null)
        {
            if (a >= 0x6000) { _fdsRam[a - 0x6000] = v; return; }
            if (a >= 0x5FF6 && a <= 0x5FFF) { if (_nsf.IsBankswitched) FdsBank(a - 0x5FF6, v); return; }
        }
        if (_mmc5)
        {
            if (a == 0x5205) { _mulA = v; return; }
            if (a == 0x5206) { _mulB = v; return; }
            if (a >= 0x5C00 && a <= 0x5FF5) { _exRam[a - 0x5C00] = v; return; }
        }
        if (a >= 0x6000 && a < 0x8000) { _workRam[a - 0x6000] = v; return; }

        if (a >= 0x4000 && a <= 0x4017)
        {
            if (a == 0x4014 || a == 0x4016) return; // OAM DMA / controller strobe: not sound
            _apuRegs[a - 0x4000] = v;
            if (a == 0x4015) DmcControl(v);
            SoundWrite?.Invoke(a, v);
            return;
        }

        if (a >= 0x5FF8 && a <= 0x5FFF)
        {
            if (_nsf.IsBankswitched) SetBank(a - 0x5FF8, v);
            return;
        }

        if (_n163 && a >= 0x4800 && a <= 0x4FFF)
        {
            // Namco 163 data port ($4800-$4FFF, all mirrors). Reported as $4800.
            _n163Ram[_n163Addr & 0x7F] = v;
            N163Step();
            SoundWrite?.Invoke(0x4800, v);
            return;
        }
        if (_n163 && a >= 0xF800)
        {
            // Namco 163 address port ($F800-$FFFF). Reported as $F800.
            _n163Addr = v;
            SoundWrite?.Invoke(0xF800, v);
            return;
        }

        if (IsExpansionRegister(a)) SoundWrite?.Invoke(a, v);
    }

    // Drivers sometimes poll $4015 to see which channels are still playing. We don't
    // emulate length counters yet, so a tone channel counts as active if it's enabled.
    // DPCM is timed properly: some drivers (Sunsoft's) wait for a sample to finish, and
    // would wait forever if it never did.
    private byte ApuStatus()
    {
        long now = Clock?.Invoke() ?? 0;
        bool dmcActive = (_apuRegs[0x10] & 0x40) != 0 && (_apuRegs[0x15] & 0x10) != 0 || now < _dmcEnd;
        return (byte)((_apuRegs[0x15] & 0x0F) | (dmcActive ? 0x10 : 0));
    }

    private static readonly int[] NtscDmcRates = { 428, 380, 340, 320, 286, 254, 226, 214, 190, 160, 142, 128, 106, 84, 72, 54 };
    private static readonly int[] PalDmcRates = { 398, 354, 316, 298, 276, 236, 210, 198, 176, 148, 132, 118, 98, 78, 66, 50 };

    private void DmcControl(byte v)
    {
        long now = Clock?.Invoke() ?? 0;
        if ((v & 0x10) == 0) { _dmcEnd = 0; return; }
        if (now < _dmcEnd) return; // already playing: enabling again doesn't restart it
        int bytes = _apuRegs[0x13] * 16 + 1;
        int rate = (Pal ? PalDmcRates : NtscDmcRates)[_apuRegs[0x10] & 0x0F];
        _dmcEnd = now + (long)bytes * 8 * rate;
    }

    /// <summary>Namco 163 auto-increment after a data port access. The address stops at $7F
    /// rather than wrapping. Returns true if the address moved.</summary>
    private bool N163Step()
    {
        if ((_n163Addr & 0x80) == 0 || (_n163Addr & 0x7F) == 0x7F) return false;
        _n163Addr++;
        return true;
    }

    private bool IsExpansionRegister(ushort a)
    {
        var chips = _nsf.Chips;
        if (chips.HasFlag(ExpansionChips.Vrc6) && Apu.Vrc6Model.IsRegister(a)) return true;
        if (chips.HasFlag(ExpansionChips.Vrc7) && (a == 0x9010 || a == 0x9030)) return true;
        if (chips.HasFlag(ExpansionChips.Fds) && a >= 0x4040 && a <= 0x408A) return true;
        if (chips.HasFlag(ExpansionChips.Mmc5) && Apu.Mmc5Model.IsRegisterAddress(a)) return true;
        if (chips.HasFlag(ExpansionChips.Namco163) && (a == 0x4800 || a == 0xF800)) return true;
        if (chips.HasFlag(ExpansionChips.Sunsoft5B) && (a == 0xC000 || a == 0xE000)) return true;
        return false;
    }
}
