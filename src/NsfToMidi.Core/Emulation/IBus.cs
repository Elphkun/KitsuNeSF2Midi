namespace NsfToMidi.Core.Emulation;

/// <summary>The 6502's view of memory: everything it reads or writes goes through here.</summary>
public interface IBus
{
    byte Read(ushort address);
    void Write(ushort address, byte value);
}
