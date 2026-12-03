namespace NsfToMidi.Core.Emulation;

/// <summary>
/// A cycle-counting emulator of the NES's 6502 (Ricoh 2A03: no decimal mode).
/// Implements all official opcodes and the stable unofficial ones that some
/// sound drivers use. Verified against nestest.
/// </summary>
public sealed class Cpu6502
{
    [Flags]
    public enum Flags : byte
    {
        C = 0x01, Z = 0x02, I = 0x04, D = 0x08, B = 0x10, U = 0x20, V = 0x40, N = 0x80,
    }

    private readonly IBus _bus;

    public byte A, X, Y;
    public byte SP = 0xFD;
    public ushort PC;
    public byte P = (byte)(Flags.I | Flags.U);

    /// <summary>Total CPU cycles executed since construction.</summary>
    public long Cycles;

    /// <summary>Set when the CPU hits a jam (KIL) opcode.</summary>
    public bool Jammed { get; private set; }

    public Cpu6502(IBus bus) => _bus = bus;

    // ---- helpers -------------------------------------------------------

    private byte Read(int addr) => _bus.Read((ushort)addr);
    private void Write(int addr, byte v) => _bus.Write((ushort)addr, v);

    private ushort Read16(int addr) => (ushort)(Read(addr) | (Read(addr + 1) << 8));

    // 6502 indirect-addressing bug: the high byte doesn't cross the page.
    private ushort Read16Wrap(int addr)
    {
        int hiAddr = (addr & 0xFF00) | ((addr + 1) & 0x00FF);
        return (ushort)(Read(addr) | (Read(hiAddr) << 8));
    }

    private byte Fetch() => Read(PC++);
    private ushort Fetch16() { ushort v = Read16(PC); PC += 2; return v; }

    public void Push(byte v) { Write(0x100 | SP, v); SP--; }
    public byte Pop() { SP++; return Read(0x100 | SP); }
    public void Push16(ushort v) { Push((byte)(v >> 8)); Push((byte)v); }
    public ushort Pop16() { byte lo = Pop(); byte hi = Pop(); return (ushort)(lo | (hi << 8)); }

    private bool Get(Flags f) => (P & (byte)f) != 0;
    private void Set(Flags f, bool on) => P = on ? (byte)(P | (byte)f) : (byte)(P & ~(byte)f);
    private void SetZN(byte v) { Set(Flags.Z, v == 0); Set(Flags.N, (v & 0x80) != 0); }

    private static bool PageCrossed(int a, int b) => (a & 0xFF00) != (b & 0xFF00);

    // ---- addressing modes (return effective address) --------------------

    private int Zp() => Fetch();
    private int ZpX() => (Fetch() + X) & 0xFF;
    private int ZpY() => (Fetch() + Y) & 0xFF;
    private int Abs() => Fetch16();

    private int AbsX(bool penalty)
    {
        int b = Fetch16(); int a = (b + X) & 0xFFFF;
        if (penalty && PageCrossed(a, b)) Cycles++;
        return a;
    }

    private int AbsY(bool penalty)
    {
        int b = Fetch16(); int a = (b + Y) & 0xFFFF;
        if (penalty && PageCrossed(a, b)) Cycles++;
        return a;
    }

    private int IndX()
    {
        int z = (Fetch() + X) & 0xFF;
        return Read(z) | (Read((z + 1) & 0xFF) << 8);
    }

    private int IndY(bool penalty)
    {
        int z = Fetch();
        int b = Read(z) | (Read((z + 1) & 0xFF) << 8);
        int a = (b + Y) & 0xFFFF;
        if (penalty && PageCrossed(a, b)) Cycles++;
        return a;
    }

    // ---- operations ----------------------------------------------------

    private void Adc(byte m)
    {
        int c = Get(Flags.C) ? 1 : 0;
        int r = A + m + c;
        Set(Flags.C, r > 0xFF);
        Set(Flags.V, (~(A ^ m) & (A ^ r) & 0x80) != 0);
        A = (byte)r;
        SetZN(A);
    }

    private void Sbc(byte m) => Adc((byte)~m);

    private void Cmp(byte reg, byte m)
    {
        int r = reg - m;
        Set(Flags.C, reg >= m);
        SetZN((byte)r);
    }

    private void Bit(byte m)
    {
        Set(Flags.Z, (A & m) == 0);
        Set(Flags.V, (m & 0x40) != 0);
        Set(Flags.N, (m & 0x80) != 0);
    }

    private byte Asl(byte v) { Set(Flags.C, (v & 0x80) != 0); v <<= 1; SetZN(v); return v; }
    private byte Lsr(byte v) { Set(Flags.C, (v & 0x01) != 0); v >>= 1; SetZN(v); return v; }
    private byte Rol(byte v) { int c = Get(Flags.C) ? 1 : 0; Set(Flags.C, (v & 0x80) != 0); v = (byte)((v << 1) | c); SetZN(v); return v; }
    private byte Ror(byte v) { int c = Get(Flags.C) ? 0x80 : 0; Set(Flags.C, (v & 0x01) != 0); v = (byte)((v >> 1) | c); SetZN(v); return v; }

    private void Modify(int addr, Func<byte, byte> op)
    {
        byte v = Read(addr);
        Write(addr, op(v));
    }

    private void Branch(bool cond)
    {
        sbyte off = (sbyte)Fetch();
        if (!cond) return;
        Cycles++;
        int target = (PC + off) & 0xFFFF;
        if (PageCrossed(PC, target)) Cycles++;
        PC = (ushort)target;
    }

    /// <summary>Simulate an interrupt request (unused by NSF playback, kept for completeness).</summary>
    public void Irq()
    {
        if (Get(Flags.I)) return;
        Push16(PC);
        Push((byte)((P | (byte)Flags.U) & ~(byte)Flags.B));
        Set(Flags.I, true);
        PC = Read16(0xFFFE);
        Cycles += 7;
    }

    // Base cycle counts per opcode (page-cross and branch penalties added separately).
    private static readonly byte[] BaseCycles =
    {
        //0 1 2 3 4 5 6 7 8 9 A B C D E F
        7,6,2,8,3,3,5,5,3,2,2,2,4,4,6,6, // 0
        2,5,2,8,4,4,6,6,2,4,2,7,4,4,7,7, // 1
        6,6,2,8,3,3,5,5,4,2,2,2,4,4,6,6, // 2
        2,5,2,8,4,4,6,6,2,4,2,7,4,4,7,7, // 3
        6,6,2,8,3,3,5,5,3,2,2,2,3,4,6,6, // 4
        2,5,2,8,4,4,6,6,2,4,2,7,4,4,7,7, // 5
        6,6,2,8,3,3,5,5,4,2,2,2,5,4,6,6, // 6
        2,5,2,8,4,4,6,6,2,4,2,7,4,4,7,7, // 7
        2,6,2,6,3,3,3,3,2,2,2,2,4,4,4,4, // 8
        2,6,2,6,4,4,4,4,2,5,2,5,5,5,5,5, // 9
        2,6,2,6,3,3,3,3,2,2,2,2,4,4,4,4, // A
        2,5,2,5,4,4,4,4,2,4,2,4,4,4,4,4, // B
        2,6,2,8,3,3,5,5,2,2,2,2,4,4,6,6, // C
        2,5,2,8,4,4,6,6,2,4,2,7,4,4,7,7, // D
        2,6,2,8,3,3,5,5,2,2,2,2,4,4,6,6, // E
        2,5,2,8,4,4,6,6,2,4,2,7,4,4,7,7, // F
    };

    /// <summary>Execute one instruction. Returns the cycles it took.</summary>
    public int Step()
    {
        if (Jammed) { Cycles += 2; return 2; }
        long start = Cycles;
        byte op = Fetch();
        Cycles += BaseCycles[op];

        switch (op)
        {
            // --- loads / stores
            case 0xA9: A = Fetch(); SetZN(A); break;
            case 0xA5: A = Read(Zp()); SetZN(A); break;
            case 0xB5: A = Read(ZpX()); SetZN(A); break;
            case 0xAD: A = Read(Abs()); SetZN(A); break;
            case 0xBD: A = Read(AbsX(true)); SetZN(A); break;
            case 0xB9: A = Read(AbsY(true)); SetZN(A); break;
            case 0xA1: A = Read(IndX()); SetZN(A); break;
            case 0xB1: A = Read(IndY(true)); SetZN(A); break;

            case 0xA2: X = Fetch(); SetZN(X); break;
            case 0xA6: X = Read(Zp()); SetZN(X); break;
            case 0xB6: X = Read(ZpY()); SetZN(X); break;
            case 0xAE: X = Read(Abs()); SetZN(X); break;
            case 0xBE: X = Read(AbsY(true)); SetZN(X); break;

            case 0xA0: Y = Fetch(); SetZN(Y); break;
            case 0xA4: Y = Read(Zp()); SetZN(Y); break;
            case 0xB4: Y = Read(ZpX()); SetZN(Y); break;
            case 0xAC: Y = Read(Abs()); SetZN(Y); break;
            case 0xBC: Y = Read(AbsX(true)); SetZN(Y); break;

            case 0x85: Write(Zp(), A); break;
            case 0x95: Write(ZpX(), A); break;
            case 0x8D: Write(Abs(), A); break;
            case 0x9D: Write(AbsX(false), A); break;
            case 0x99: Write(AbsY(false), A); break;
            case 0x81: Write(IndX(), A); break;
            case 0x91: Write(IndY(false), A); break;

            case 0x86: Write(Zp(), X); break;
            case 0x96: Write(ZpY(), X); break;
            case 0x8E: Write(Abs(), X); break;
            case 0x84: Write(Zp(), Y); break;
            case 0x94: Write(ZpX(), Y); break;
            case 0x8C: Write(Abs(), Y); break;

            // --- transfers
            case 0xAA: X = A; SetZN(X); break;
            case 0xA8: Y = A; SetZN(Y); break;
            case 0x8A: A = X; SetZN(A); break;
            case 0x98: A = Y; SetZN(A); break;
            case 0xBA: X = SP; SetZN(X); break;
            case 0x9A: SP = X; break;

            // --- stack
            case 0x48: Push(A); break;
            case 0x08: Push((byte)(P | (byte)(Flags.B | Flags.U))); break;
            case 0x68: A = Pop(); SetZN(A); break;
            case 0x28: P = (byte)((Pop() & ~(byte)Flags.B) | (byte)Flags.U); break;

            // --- logic
            case 0x29: A &= Fetch(); SetZN(A); break;
            case 0x25: A &= Read(Zp()); SetZN(A); break;
            case 0x35: A &= Read(ZpX()); SetZN(A); break;
            case 0x2D: A &= Read(Abs()); SetZN(A); break;
            case 0x3D: A &= Read(AbsX(true)); SetZN(A); break;
            case 0x39: A &= Read(AbsY(true)); SetZN(A); break;
            case 0x21: A &= Read(IndX()); SetZN(A); break;
            case 0x31: A &= Read(IndY(true)); SetZN(A); break;

            case 0x09: A |= Fetch(); SetZN(A); break;
            case 0x05: A |= Read(Zp()); SetZN(A); break;
            case 0x15: A |= Read(ZpX()); SetZN(A); break;
            case 0x0D: A |= Read(Abs()); SetZN(A); break;
            case 0x1D: A |= Read(AbsX(true)); SetZN(A); break;
            case 0x19: A |= Read(AbsY(true)); SetZN(A); break;
            case 0x01: A |= Read(IndX()); SetZN(A); break;
            case 0x11: A |= Read(IndY(true)); SetZN(A); break;

            case 0x49: A ^= Fetch(); SetZN(A); break;
            case 0x45: A ^= Read(Zp()); SetZN(A); break;
            case 0x55: A ^= Read(ZpX()); SetZN(A); break;
            case 0x4D: A ^= Read(Abs()); SetZN(A); break;
            case 0x5D: A ^= Read(AbsX(true)); SetZN(A); break;
            case 0x59: A ^= Read(AbsY(true)); SetZN(A); break;
            case 0x41: A ^= Read(IndX()); SetZN(A); break;
            case 0x51: A ^= Read(IndY(true)); SetZN(A); break;

            case 0x24: Bit(Read(Zp())); break;
            case 0x2C: Bit(Read(Abs())); break;

            // --- arithmetic
            case 0x69: Adc(Fetch()); break;
            case 0x65: Adc(Read(Zp())); break;
            case 0x75: Adc(Read(ZpX())); break;
            case 0x6D: Adc(Read(Abs())); break;
            case 0x7D: Adc(Read(AbsX(true))); break;
            case 0x79: Adc(Read(AbsY(true))); break;
            case 0x61: Adc(Read(IndX())); break;
            case 0x71: Adc(Read(IndY(true))); break;

            case 0xE9: case 0xEB: Sbc(Fetch()); break;
            case 0xE5: Sbc(Read(Zp())); break;
            case 0xF5: Sbc(Read(ZpX())); break;
            case 0xED: Sbc(Read(Abs())); break;
            case 0xFD: Sbc(Read(AbsX(true))); break;
            case 0xF9: Sbc(Read(AbsY(true))); break;
            case 0xE1: Sbc(Read(IndX())); break;
            case 0xF1: Sbc(Read(IndY(true))); break;

            case 0xC9: Cmp(A, Fetch()); break;
            case 0xC5: Cmp(A, Read(Zp())); break;
            case 0xD5: Cmp(A, Read(ZpX())); break;
            case 0xCD: Cmp(A, Read(Abs())); break;
            case 0xDD: Cmp(A, Read(AbsX(true))); break;
            case 0xD9: Cmp(A, Read(AbsY(true))); break;
            case 0xC1: Cmp(A, Read(IndX())); break;
            case 0xD1: Cmp(A, Read(IndY(true))); break;

            case 0xE0: Cmp(X, Fetch()); break;
            case 0xE4: Cmp(X, Read(Zp())); break;
            case 0xEC: Cmp(X, Read(Abs())); break;
            case 0xC0: Cmp(Y, Fetch()); break;
            case 0xC4: Cmp(Y, Read(Zp())); break;
            case 0xCC: Cmp(Y, Read(Abs())); break;

            // --- increments / decrements
            case 0xE6: Modify(Zp(), v => { v++; SetZN(v); return v; }); break;
            case 0xF6: Modify(ZpX(), v => { v++; SetZN(v); return v; }); break;
            case 0xEE: Modify(Abs(), v => { v++; SetZN(v); return v; }); break;
            case 0xFE: Modify(AbsX(false), v => { v++; SetZN(v); return v; }); break;
            case 0xC6: Modify(Zp(), v => { v--; SetZN(v); return v; }); break;
            case 0xD6: Modify(ZpX(), v => { v--; SetZN(v); return v; }); break;
            case 0xCE: Modify(Abs(), v => { v--; SetZN(v); return v; }); break;
            case 0xDE: Modify(AbsX(false), v => { v--; SetZN(v); return v; }); break;
            case 0xE8: X++; SetZN(X); break;
            case 0xC8: Y++; SetZN(Y); break;
            case 0xCA: X--; SetZN(X); break;
            case 0x88: Y--; SetZN(Y); break;

            // --- shifts
            case 0x0A: A = Asl(A); break;
            case 0x06: Modify(Zp(), Asl); break;
            case 0x16: Modify(ZpX(), Asl); break;
            case 0x0E: Modify(Abs(), Asl); break;
            case 0x1E: Modify(AbsX(false), Asl); break;
            case 0x4A: A = Lsr(A); break;
            case 0x46: Modify(Zp(), Lsr); break;
            case 0x56: Modify(ZpX(), Lsr); break;
            case 0x4E: Modify(Abs(), Lsr); break;
            case 0x5E: Modify(AbsX(false), Lsr); break;
            case 0x2A: A = Rol(A); break;
            case 0x26: Modify(Zp(), Rol); break;
            case 0x36: Modify(ZpX(), Rol); break;
            case 0x2E: Modify(Abs(), Rol); break;
            case 0x3E: Modify(AbsX(false), Rol); break;
            case 0x6A: A = Ror(A); break;
            case 0x66: Modify(Zp(), Ror); break;
            case 0x76: Modify(ZpX(), Ror); break;
            case 0x6E: Modify(Abs(), Ror); break;
            case 0x7E: Modify(AbsX(false), Ror); break;

            // --- jumps / calls
            case 0x4C: PC = Fetch16(); break;
            case 0x6C: PC = Read16Wrap(Fetch16()); break;
            case 0x20: { ushort t = Fetch16(); Push16((ushort)(PC - 1)); PC = t; break; }
            case 0x60: PC = (ushort)(Pop16() + 1); break;
            case 0x40:
                P = (byte)((Pop() & ~(byte)Flags.B) | (byte)Flags.U);
                PC = Pop16();
                break;
            case 0x00:
                PC++;
                Push16(PC);
                Push((byte)(P | (byte)(Flags.B | Flags.U)));
                Set(Flags.I, true);
                PC = Read16(0xFFFE);
                break;

            // --- branches
            case 0x10: Branch(!Get(Flags.N)); break;
            case 0x30: Branch(Get(Flags.N)); break;
            case 0x50: Branch(!Get(Flags.V)); break;
            case 0x70: Branch(Get(Flags.V)); break;
            case 0x90: Branch(!Get(Flags.C)); break;
            case 0xB0: Branch(Get(Flags.C)); break;
            case 0xD0: Branch(!Get(Flags.Z)); break;
            case 0xF0: Branch(Get(Flags.Z)); break;

            // --- flags
            case 0x18: Set(Flags.C, false); break;
            case 0x38: Set(Flags.C, true); break;
            case 0x58: Set(Flags.I, false); break;
            case 0x78: Set(Flags.I, true); break;
            case 0xB8: Set(Flags.V, false); break;
            case 0xD8: Set(Flags.D, false); break;
            case 0xF8: Set(Flags.D, true); break;

            // --- NOPs (official and unofficial)
            case 0xEA: case 0x1A: case 0x3A: case 0x5A: case 0x7A: case 0xDA: case 0xFA: break;
            case 0x80: case 0x82: case 0x89: case 0xC2: case 0xE2: PC++; break;
            case 0x04: case 0x44: case 0x64: PC++; break;
            case 0x14: case 0x34: case 0x54: case 0x74: case 0xD4: case 0xF4: PC++; break;
            case 0x0C: PC += 2; break;
            case 0x1C: case 0x3C: case 0x5C: case 0x7C: case 0xDC: case 0xFC: AbsX(true); break;

            // --- unofficial combined opcodes
            case 0xA7: A = X = Read(Zp()); SetZN(A); break;            // LAX
            case 0xB7: A = X = Read(ZpY()); SetZN(A); break;
            case 0xAF: A = X = Read(Abs()); SetZN(A); break;
            case 0xBF: A = X = Read(AbsY(true)); SetZN(A); break;
            case 0xA3: A = X = Read(IndX()); SetZN(A); break;
            case 0xB3: A = X = Read(IndY(true)); SetZN(A); break;
            case 0xAB: A = X = Fetch(); SetZN(A); break;              // LAX #imm (unstable; common approximation)

            case 0x87: Write(Zp(), (byte)(A & X)); break;              // SAX
            case 0x97: Write(ZpY(), (byte)(A & X)); break;
            case 0x8F: Write(Abs(), (byte)(A & X)); break;
            case 0x83: Write(IndX(), (byte)(A & X)); break;

            case 0xC7: Dcp(Zp()); break;                               // DCP
            case 0xD7: Dcp(ZpX()); break;
            case 0xCF: Dcp(Abs()); break;
            case 0xDF: Dcp(AbsX(false)); break;
            case 0xDB: Dcp(AbsY(false)); break;
            case 0xC3: Dcp(IndX()); break;
            case 0xD3: Dcp(IndY(false)); break;

            case 0xE7: Isb(Zp()); break;                               // ISB
            case 0xF7: Isb(ZpX()); break;
            case 0xEF: Isb(Abs()); break;
            case 0xFF: Isb(AbsX(false)); break;
            case 0xFB: Isb(AbsY(false)); break;
            case 0xE3: Isb(IndX()); break;
            case 0xF3: Isb(IndY(false)); break;

            case 0x07: Slo(Zp()); break;                               // SLO
            case 0x17: Slo(ZpX()); break;
            case 0x0F: Slo(Abs()); break;
            case 0x1F: Slo(AbsX(false)); break;
            case 0x1B: Slo(AbsY(false)); break;
            case 0x03: Slo(IndX()); break;
            case 0x13: Slo(IndY(false)); break;

            case 0x27: Rla(Zp()); break;                               // RLA
            case 0x37: Rla(ZpX()); break;
            case 0x2F: Rla(Abs()); break;
            case 0x3F: Rla(AbsX(false)); break;
            case 0x3B: Rla(AbsY(false)); break;
            case 0x23: Rla(IndX()); break;
            case 0x33: Rla(IndY(false)); break;

            case 0x47: Sre(Zp()); break;                               // SRE
            case 0x57: Sre(ZpX()); break;
            case 0x4F: Sre(Abs()); break;
            case 0x5F: Sre(AbsX(false)); break;
            case 0x5B: Sre(AbsY(false)); break;
            case 0x43: Sre(IndX()); break;
            case 0x53: Sre(IndY(false)); break;

            case 0x67: Rra(Zp()); break;                               // RRA
            case 0x77: Rra(ZpX()); break;
            case 0x6F: Rra(Abs()); break;
            case 0x7F: Rra(AbsX(false)); break;
            case 0x7B: Rra(AbsY(false)); break;
            case 0x63: Rra(IndX()); break;
            case 0x73: Rra(IndY(false)); break;

            case 0x0B: case 0x2B: A &= Fetch(); SetZN(A); Set(Flags.C, (A & 0x80) != 0); break; // ANC
            case 0x4B: A &= Fetch(); A = Lsr(A); break;                                          // ALR
            case 0x6B:                                                                           // ARR
                A &= Fetch();
                A = (byte)((A >> 1) | (Get(Flags.C) ? 0x80 : 0));
                SetZN(A);
                Set(Flags.C, (A & 0x40) != 0);
                Set(Flags.V, (((A >> 6) ^ (A >> 5)) & 1) != 0);
                break;
            case 0xCB: { int t = (A & X) - Fetch(); Set(Flags.C, t >= 0); X = (byte)t; SetZN(X); break; } // AXS

            // --- jams
            case 0x02: case 0x12: case 0x22: case 0x32: case 0x42: case 0x52:
            case 0x62: case 0x72: case 0x92: case 0xB2: case 0xD2: case 0xF2:
                Jammed = true; PC--; break;

            default:
                // Remaining unstable opcodes (SHA, SHX, SHY, TAS, LAS, XAA): treat as NOPs
                // with their operand length. Real sound drivers don't use them.
                PC = (ushort)(PC + OperandLength(op));
                break;
        }

        return (int)(Cycles - start);
    }

    private static int OperandLength(byte op) => op switch
    {
        0x9F or 0x9E or 0x9C or 0x9B or 0xBB => 2,
        0x93 or 0x8B => 1,
        _ => 0,
    };

    private void Dcp(int addr) { byte v = (byte)(Read(addr) - 1); Write(addr, v); Cmp(A, v); }
    private void Isb(int addr) { byte v = (byte)(Read(addr) + 1); Write(addr, v); Sbc(v); }
    private void Slo(int addr) { byte v = Asl(Read(addr)); Write(addr, v); A |= v; SetZN(A); }
    private void Rla(int addr) { byte v = Rol(Read(addr)); Write(addr, v); A &= v; SetZN(A); }
    private void Sre(int addr) { byte v = Lsr(Read(addr)); Write(addr, v); A ^= v; SetZN(A); }
    private void Rra(int addr) { byte v = Ror(Read(addr)); Write(addr, v); Adc(v); }
}
