using System.Globalization;
using NsfToMidi.Core.Emulation;

namespace NsfToMidi.Tests;

/// <summary>
/// Runs the standard nestest ROM in "automation" mode (start at $C000) and compares
/// CPU registers and cycle counts against the reference log, instruction by instruction.
/// </summary>
public class CpuNestestTests
{
    private sealed class FlatBus : IBus
    {
        public readonly byte[] Mem = new byte[0x10000];
        public byte Read(ushort a) => (a >= 0x4000 && a < 0x4020) ? (byte)0xFF : Mem[a < 0x2000 ? a & 0x7FF : a];
        public void Write(ushort a, byte v) { if (a < 0x2000) Mem[a & 0x7FF] = v; else if (a < 0x8000) Mem[a] = v; }
    }

    [Fact]
    public void MatchesNestestLog()
    {
        string dir = Path.Combine(AppContext.BaseDirectory, "TestData");
        byte[] rom = File.ReadAllBytes(Path.Combine(dir, "nestest.nes"));
        string[] log = File.ReadAllLines(Path.Combine(dir, "nestest.log"));

        var bus = new FlatBus();
        Array.Copy(rom, 16, bus.Mem, 0x8000, 0x4000);
        Array.Copy(rom, 16, bus.Mem, 0xC000, 0x4000);

        var cpu = new Cpu6502(bus) { PC = 0xC000, P = 0x24, SP = 0xFD, Cycles = 7 };

        for (int i = 0; i < log.Length; i++)
        {
            string line = log[i];
            ushort pc = ushort.Parse(line[..4], NumberStyles.HexNumber);
            byte a = Hex(line, "A:"), x = Hex(line, "X:"), y = Hex(line, "Y:"), p = Hex(line, "P:"), sp = Hex(line, "SP:");
            long cyc = long.Parse(line[(line.IndexOf("CYC:", StringComparison.Ordinal) + 4)..].Trim());

            string actual = $"PC:{cpu.PC:X4} A:{cpu.A:X2} X:{cpu.X:X2} Y:{cpu.Y:X2} P:{cpu.P:X2} SP:{cpu.SP:X2} CYC:{cpu.Cycles}";
            string expected = $"PC:{pc:X4} A:{a:X2} X:{x:X2} Y:{y:X2} P:{p:X2} SP:{sp:X2} CYC:{cyc}";
            Assert.True(actual == expected, $"Line {i + 1}: expected {expected}, got {actual}\n  {line}");

            cpu.Step();
        }

        // nestest writes its error codes to $02/$03; both zero means every test passed.
        Assert.Equal(0, bus.Mem[2]);
        Assert.Equal(0, bus.Mem[3]);
    }

    private static byte Hex(string line, string key)
    {
        int i = line.IndexOf(" " + key, StringComparison.Ordinal) + key.Length + 1;
        return byte.Parse(line.AsSpan(i, 2), NumberStyles.HexNumber);
    }
}
