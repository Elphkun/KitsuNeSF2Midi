using NsfToMidi.Core.Apu;
using NsfToMidi.Core.Conversion;
using NsfToMidi.Core.Midi;
using NsfToMidi.Core.Nsf;

namespace NsfToMidi.Tests;

public class ConversionTests
{
    private static IEnumerable<(double, ChannelState)> Seq(params (double pitch, int vol)[] steps) =>
        steps.Select((s, i) => (i / 240.0, new ChannelState(s.vol > 0, (int)(s.pitch * 1000), s.vol, 2)));

    // Period field carries pitch * 1000 in these tests.
    private static double Pitch(int period) => period / 1000.0;

    [Fact]
    public void VibratoStaysOneNote()
    {
        var notes = new NoteExtractor().Extract(Seq((60, 10), (60.1, 10), (60.2, 10), (60.1, 10), (60, 10), (59.9, 10), (59.8, 10), (60, 10), (0, 0)), Pitch);
        Assert.Single(notes);
        Assert.Equal(60, notes[0].Key);
    }

    [Fact]
    public void PitchJumpStartsNewNote()
    {
        var notes = new NoteExtractor().Extract(Seq((60, 10), (60, 10), (60, 10), (64, 10), (64, 10), (64, 10), (0, 0)), Pitch);
        Assert.Equal(new[] { 60, 64 }, notes.Select(n => n.Key));
    }

    [Fact]
    public void ReattackAfterDecayStartsNewNote()
    {
        var notes = new NoteExtractor().Extract(Seq((60, 12), (60, 8), (60, 4), (60, 12), (60, 8), (0, 0)), Pitch);
        Assert.Equal(2, notes.Count);
    }

    [Fact]
    public void RisingAttackIsOneNote()
    {
        var notes = new NoteExtractor().Extract(Seq((60, 3), (60, 6), (60, 9), (60, 12), (60, 12), (0, 0)), Pitch);
        Assert.Single(notes);
        Assert.Equal(12, notes[0].PeakVolume);
    }

    [Fact]
    public void FastSweepMergesIntoOneNote()
    {
        // A drop of one semitone every sample, like a triangle kick drum.
        var steps = Enumerable.Range(0, 10).Select(i => (60.0 - i, 15)).Append((0.0, 0)).ToArray();
        var notes = new NoteExtractor().Extract(Seq(steps), Pitch);
        Assert.Single(notes);
    }

    [Fact]
    public void EnvelopeDecaysAtQuarterFrameRate()
    {
        var apu = new ApuModel();
        apu.Write(0x4015, 0x01, 0);
        apu.Write(0x4000, 0x00, 0);  // envelope mode, fastest decay
        apu.Write(0x4002, 0xFD, 0);
        apu.Write(0x4003, 0x08, 0);  // start note, load length counter
        apu.AdvanceTo(7457 * 2);     // two quarter frames: start, then one decay step
        Assert.Equal(14, apu.Pulse1.Envelope.Volume);
        Assert.True(apu.Pulse1.Audible);
    }

    [Fact]
    public void LengthCounterSilencesNote()
    {
        var apu = new ApuModel();
        apu.Write(0x4015, 0x01, 0);
        apu.Write(0x4000, 0x1F, 0);  // constant volume 15, length counter running
        apu.Write(0x4002, 0xFD, 0);
        apu.Write(0x4003, 0x18, 0);  // length index 3 = 2 half frames
        Assert.True(apu.Pulse1.Audible);
        apu.AdvanceTo(29830);        // one full 4-step sequence = 2 half frames
        Assert.False(apu.Pulse1.Audible);
    }

    [Fact]
    public void WritesValidMidiHeader()
    {
        var track = new MidiTrack("t");
        track.Events.Add(MidiEvent.NoteOn(0, 0, 60, 100));
        track.Events.Add(MidiEvent.NoteOff(480, 0, 60));
        var ms = new MemoryStream();
        MidiWriter.Write(ms, new[] { track }, 480);
        var b = ms.ToArray();
        Assert.Equal("MThd"u8.ToArray(), b[..4]);
        Assert.Equal(new byte[] { 0, 1, 0, 1, 0x01, 0xE0 }, b[8..14]);
        Assert.Equal("MTrk"u8.ToArray(), b[14..18]);
        Assert.Equal(new byte[] { 0x00, 0xFF, 0x2F, 0x00 }, b[^4..]);
    }
}
