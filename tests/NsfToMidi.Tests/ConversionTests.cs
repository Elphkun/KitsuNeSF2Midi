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
    public void NoiseDrumBuiltFromAFewFramesIsOneHit()
    {
        // Sunsoft style: constant volume 14, then the envelope restarted twice, one frame apart.
        var vols = new[] { 14, 14, 14, 14, 15, 13, 11, 9, 15, 12, 9, 6, 4, 3, 2, 1, 0, 0, 0, 0, 14, 12, 0 };
        var samples = vols.Select((v, i) => (i / 240.0, new ChannelState(v > 0, 1, v, 0)));
        var hits = DrumExtractor.Noise(samples, (p, s) => 38, 2.5 / 60);
        Assert.Equal(2, hits.Count);
        Assert.Equal(20 / 240.0, hits[1].Start, 6);
    }

    [Fact]
    public void TriangleKicksMoveToTheDrumPart()
    {
        string path = TestFiles.Find("Gremlins_2.nsf");
        if (!File.Exists(path)) return;
        var log = new NsfPlayer(NsfFile.Load(path)).Run(4, 60 * 20);
        var kept = new MidiConverter(new ConversionOptions { TonalDrums = false }).ExtractNotes(log);
        var moved = new MidiConverter().ExtractNotes(log);

        var drums = moved.Drums.Single(d => d.Name == TonalDrums.ChannelName);
        Assert.True(drums.Hits.Count > 40);
        Assert.True(moved.Tonal.Single(t => t.Name == "Triangle").Notes.Count <
                    kept.Tonal.Single(t => t.Name == "Triangle").Notes.Count - 40);
        // Each kick lines up with the noise or DPCM hit it belongs to.
        var others = moved.Drums.Where(d => d.Name != TonalDrums.ChannelName).SelectMany(d => d.Hits).Select(h => h.Start).ToList();
        int aligned = drums.Hits.Count(h => others.Any(t => Math.Abs(t - h.Start) < 0.5 / 60));
        Assert.True(aligned >= drums.Hits.Count * 0.8, $"{aligned} of {drums.Hits.Count} aligned");
        // Melody stays: the pulses are untouched.
        Assert.Equal(kept.Tonal[0].Notes.Count, moved.Tonal[0].Notes.Count);
    }

    [Fact]
    public void TriangleSnareClicksAndHighAttackKicksMoveToTheDrumPart()
    {
        // Fester's Quest song 6: the triangle plays a two-frame click under each snare, and
        // kicks that start a frame high before dropping to their body.
        string path = TestFiles.Find("Addams_Family_-_Festers_Quest.nsf");
        if (!File.Exists(path)) return;
        var log = new NsfPlayer(NsfFile.Load(path)).Run(5, 60 * 30);
        var kept = new MidiConverter(new ConversionOptions { TonalDrums = false }).ExtractNotes(log);
        var moved = new MidiConverter().ExtractNotes(log);

        int before = kept.Tonal.Single(t => t.Name == "Triangle").Notes.Count;
        int after = moved.Tonal.Single(t => t.Name == "Triangle").Notes.Count;
        Assert.True(after < before / 10, $"triangle kept {after} of {before} notes");
        var drums = moved.Drums.Single(d => d.Name == TonalDrums.ChannelName);
        Assert.Contains(drums.Hits, h => h.Key == 38);   // snare clicks
        Assert.Contains(drums.Hits, h => h.Key == 36);   // kicks
    }

    [Fact]
    public void PulseEchoesAreNotTakenForKicks()
    {
        // Castlevania 3 song 1: the pulses play a quiet echo of each note just before the next
        // one. A high echo followed by a lower note looked like a kick's click and body, so notes
        // went missing from the melody (bar 16's last D4 on Pulse 1, at frame 1694).
        string path = TestFiles.Find("Castlevania_3_US.nsf");
        if (!File.Exists(path)) return;
        var log = new NsfPlayer(NsfFile.Load(path)).Run(0, 60 * 30);
        var song = new MidiConverter().ExtractNotes(log);

        Assert.DoesNotContain(song.Drums, d => d.Name == TonalDrums.ChannelName);
        var pulse1 = song.Tonal.Single(t => t.Name == "Pulse 1").Notes;
        Assert.Contains(pulse1, n => n.Key == 62 && Math.Abs(n.Start * log.FrameRate - 1694) < 1.5);
    }

    [Fact]
    public void PulseKicksStillMoveToTheDrumPart()
    {
        // Fester's Quest song 2: real pulse kicks (a fast dive, sometimes from a high click).
        string path = TestFiles.Find("Addams_Family_-_Festers_Quest.nsf");
        if (!File.Exists(path)) return;
        var log = new NsfPlayer(NsfFile.Load(path)).Run(1, 60 * 60);
        var song = new MidiConverter().ExtractNotes(log);
        Assert.True(song.Drums.Single(d => d.Name == TonalDrums.ChannelName).Hits.Count > 100);
    }

    [Fact]
    public void DrumScanFlagsOnlyDrumsLeftAsNotes()
    {
        // Strider song 14 keeps a few triangle tom dives as notes; Fester's Quest song 6 is clean
        // after the split; Metroid song 12's two-frame triangle notes are an arpeggio, not snares.
        string strider = TestFiles.Find("Strider.nsf");
        string fester = TestFiles.Find("Addams_Family_-_Festers_Quest.nsf");
        string metroid = TestFiles.Find("Metroid_FDS.nsf");
        if (!File.Exists(strider) || !File.Exists(fester) || !File.Exists(metroid)) return;
        var (flagged, _) = DrumScan.Scan(NsfFile.Load(strider), 13);
        Assert.Contains(flagged, c => c.Channel == "Triangle" && c.Flagged && c.Dives > 0);
        var (clean, _) = DrumScan.Scan(NsfFile.Load(fester), 5);
        Assert.DoesNotContain(clean, c => c.Flagged);
        var (arpeggio, _) = DrumScan.Scan(NsfFile.Load(metroid), 11);
        Assert.DoesNotContain(arpeggio, c => c.Flagged);
    }

    [Fact]
    public void PulseKicksAmongOtherBlipsMove()
    {
        // Lagrange Point song 3: Pulse 1 plays the kick (a dive from C4 on each noise hit) and
        // hi-hat blips and quiet tails too, so the kicks alone weren't most of its blips.
        string path = TestFiles.Find("Lagrange_Point_VRC7.nsf");
        if (!File.Exists(path)) return;
        var log = new NsfPlayer(NsfFile.Load(path)).Run(2, 60 * 30);
        var song = new MidiConverter().ExtractNotes(log);
        Assert.True(song.Drums.Single(d => d.Name == TonalDrums.ChannelName).Hits.Count > 40);
    }

    [Fact]
    public void BassFallOffsStayNotes()
    {
        // Maniac Mansion song 9: the bass holds a note, then falls off it on a noise hit. The
        // fall is part of the note, not a kick, however often it lands on the drums.
        string path = TestFiles.Find("Maniac_Mansion.nsf");
        if (!File.Exists(path)) return;
        var log = new NsfPlayer(NsfFile.Load(path)).Run(8, 60 * 60);
        var song = new MidiConverter().ExtractNotes(log);
        Assert.DoesNotContain(song.Drums, d => d.Name == TonalDrums.ChannelName && d.Hits.Count > 5);
    }

    [Fact]
    public void TriangleKickClicksMostlyOnHitsMove()
    {
        // Gimmick! song 19: one-frame low triangle clicks, three in four of them on a drum hit.
        string path = TestFiles.Find("Gimmick_FME7.nsf");
        if (!File.Exists(path)) return;
        var log = new NsfPlayer(NsfFile.Load(path)).Run(18, 60 * 150);
        var kept = new MidiConverter(new ConversionOptions { TonalDrums = false }).ExtractNotes(log);
        var moved = new MidiConverter().ExtractNotes(log);
        int lowBefore = kept.Tonal.Single(t => t.Name == "Triangle").Notes.Count(n => n.Key == 29);
        int lowAfter = moved.Tonal.Single(t => t.Name == "Triangle").Notes.Count(n => n.Key == 29);
        Assert.True(lowAfter < lowBefore / 2, $"{lowAfter} of {lowBefore} low clicks kept");
    }

    [Theory]
    [InlineData(LoopKind.Loops, 2.0, 1.0, 0.0, 15, true)]     // a looping alarm: 3 s before it repeats
    [InlineData(LoopKind.Loops, 5.0, 40.0, 0.0, 15, false)]   // a song with a 40 s loop
    [InlineData(LoopKind.Ends, 0.0, 0.0, 4.0, 15, true)]      // a jingle that stops
    [InlineData(LoopKind.None, 0.0, 0.0, 0.0, 15, false)]     // no loop found: keep it
    [InlineData(LoopKind.Loops, 2.0, 1.0, 0.0, 0, false)]     // option off
    public void ShortSongsAreJudgedBeforeTheyRepeat(LoopKind kind, double start, double length, double end, double min, bool skip)
    {
        Assert.Equal(skip, SongExporter.IsShort(new LoopInfo(kind, start, length, end), min));
    }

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

    [Fact]
    public void Vrc6RegistersDecode()
    {
        var v = new Vrc6Model();
        v.Write(0x9000, 0x7A);  // duty 7, volume 10
        v.Write(0x9001, 0xFD);
        v.Write(0x9002, 0x80);  // enable, period $0FD (A4 on a pulse)
        v.Write(0xB000, 0x2A);  // rate 42: full clean volume
        v.Write(0xB001, 0x00);
        v.Write(0xB002, 0x81);
        Assert.True(v.Pulse1.Audible);
        Assert.Equal(0x0FD, v.Pulse1.Period);
        Assert.Equal(7, v.Pulse1.Duty);
        Assert.Equal(10, v.Pulse1.Volume);
        Assert.Equal(15, v.Saw.Volume);
        Assert.Equal(69, (int)Math.Round(ApuFrameDecoder.MidiNote(ApuFrameDecoder.PulseFrequency(0x0FD))));
        v.Write(0x9000, 0xFA);  // constant ("digitized") mode: no tone
        Assert.False(v.Pulse1.Audible);
        v.Write(0x9003, 0x01);  // halt
        Assert.True(v.Halted);
    }

    [Fact]
    public void Vrc6SongGetsVrc6Channels()
    {
        string path = Path.Combine(AppContext.BaseDirectory, "test-files", "Akumajou_Densetsu_VRC6.nsf");
        if (!File.Exists(path)) path = TestFiles.Find("Akumajou_Densetsu_VRC6.nsf");
        if (!File.Exists(path)) return;
        var nsf = NsfFile.Load(path);
        var log = new NsfPlayer(nsf).Run(1, 600, false);
        var song = new MidiConverter().ExtractNotes(log);
        var names = song.Tonal.Select(t => t.Name).ToList();
        Assert.Contains("Sawtooth", names);
        Assert.True(song.Tonal.Single(t => t.Name == "Sawtooth").Notes.Count > 20);
        Assert.True(song.Tonal.Single(t => t.Name == "VRC6 Pulse 1").Notes.Count > 20);
    }

    [Fact]
    public void TremoloStaysOneNote()
    {
        // Metal Slader Glory's wobble: down two, up one, even touching zero for a frame.
        int[] vols = { 9, 7, 8, 5, 6, 3, 4, 1, 2, 0, 1, 0, 0, 0, 0, 9, 7, 8, 5, 6, 0, 0, 0, 0 };
        var steps = vols.SelectMany(v => Enumerable.Repeat((60.0, v), 4)).ToArray();
        Assert.True(NoteExtractor.HasTremolo(Seq(steps).Select(x => x.Item2), 4));
        var notes = new NoteExtractor { IgnoreOneStepRises = true }.Extract(Seq(steps), Pitch);
        Assert.Equal(2, notes.Count);    // the jump back to 9 is a real new note
        Assert.Equal(2, new NoteExtractor { IgnoreOneStepRises = true }
            .Extract(Seq(new[] { 8, 8, 0, 8, 8, 0 }.SelectMany(v => Enumerable.Repeat((60.0, v), 4)).ToArray()), Pitch).Count); // staccato repeats stay apart
    }

    private static double Note(ChannelState s) => ApuFrameDecoder.MidiNote(ExpansionChip.Hz(s));

    [Fact]
    public void Mmc5PulsesDecode()
    {
        var m = new Mmc5Model(NsfPlayer.NtscCpuClock);
        m.Write(0x5015, 0x03, 0);
        m.Write(0x5000, 0xBA, 0);   // duty 2, constant volume 10
        m.Write(0x5002, 0xFD, 0);
        m.Write(0x5003, 0x08, 0);   // period $0FD = A4, length loaded
        var s = m.Take(0);
        Assert.True(s.Audible);
        Assert.Equal(10, s.Volume);
        Assert.True(s.Retriggered);
        Assert.Equal(69, (int)Math.Round(Note(s)));
        Assert.False(m.Take(1).Audible);
        m.Write(0x5002, 0x00, 0);
        m.Write(0x5003, 0x08, 0);   // period 0: ultrasonic, the way drivers park a channel
        Assert.False(m.Take(0).Audible);
    }

    [Fact]
    public void N163ReadsStepTheAddress()
    {
        // Namco's N106 driver writes a channel's frequency as STA $4800 / LDY $4800 / STA $4800:
        // the read skips the phase byte. Without it the frequency's middle byte lands in the
        // phase register and the wave length stays 256, so the lead played as a low drone
        // (Megami Tensei II song 11). Reads must also return what was written.
        var header = new byte[NsfFile.HeaderSize + 0x10];
        "NESM\x1A"u8.ToArray().CopyTo(header, 0);
        header[5] = 1; header[6] = 1; header[7] = 1;
        header[0x09] = 0x80; header[0x0B] = 0x80; header[0x0D] = 0x80;  // load/init/play $8000
        header[0x6E] = 0x1A; header[0x6F] = 0x41;
        header[0x7B] = (byte)ExpansionChips.Namco163;
        var mem = new NsfMemory(NsfFile.Parse(header));
        var model = new N163Model(NsfPlayer.NtscCpuClock);
        mem.SoundWrite += (a, v) => model.Write(a, v, 0);
        mem.Write(0xF800, 0x80 | 0x7F); mem.Write(0x4800, 0x00);         // one channel, volume 0 for now
        mem.Write(0xF800, 0x80 | 0x7C); mem.Write(0x4800, 0xF0);         // wave length 16
        mem.Write(0xF800, 0x80 | 0x78);
        mem.Write(0x4800, 0x34);                                          // freq low
        Assert.Equal(0, mem.Read(0x4800));                                // skip phase low
        mem.Write(0x4800, 0x12);                                          // freq middle
        mem.Write(0xF800, 0x80 | 0x7C);
        Assert.Equal(0xF0, mem.Read(0x4800));                             // reads return the RAM
        mem.Write(0xF800, 0x7F); mem.Write(0x4800, 0x0F);                 // volume 15
        var s = model.Take(0);
        Assert.True(s.Audible);
        double hz = 0x1234 * NsfPlayer.NtscCpuClock / (15.0 * 65536 * 1 * 16);
        Assert.Equal(hz, ExpansionChip.Hz(s), 0);
    }

    [Fact]
    public void MegamiTenseiLeadIsHigh()
    {
        // Megami Tensei II song 11: the lead whistle (N163 waves 3 and 4) enters on C#5.
        string path = TestFiles.Find("Megami_Tensei_2_N106.nsf");
        if (!File.Exists(path)) return;
        var log = new NsfPlayer(NsfFile.Load(path)).Run(10, 60 * 40);
        var song = new MidiConverter().ExtractNotes(log);
        var lead = song.Tonal.Single(t => t.Name == "N163 Wave 3").Notes;
        Assert.True(lead.Count > 30);
        Assert.Equal(73, lead[0].Key);
    }

    [Fact]
    public void FdsChannelDecodes()
    {
        var f = new FdsModel(NsfPlayer.NtscCpuClock);
        f.Write(0x4089, 0x80, 0);                                     // wave RAM writable
        for (int i = 0; i < 64; i++) f.Write((ushort)(0x4040 + i), (byte)(i < 32 ? 63 : 0), 0);
        f.Write(0x4089, 0x00, 0);                                     // play, master volume 100%
        f.Write(0x4080, 0x80 | 32, 0);                                // direct gain 32
        // A4: F = 440 * 2^22 / clock = 1031
        f.Write(0x4082, 1031 & 0xFF, 0);
        f.Write(0x4083, 1031 >> 8, 0);
        var s = f.Take(0);
        Assert.True(s.Audible);
        Assert.Equal(15, s.Volume);
        Assert.Equal(69, Note(s), 1);
        Assert.Equal(1, f.WaveRepeats());
        f.Write(0x4080, 0x00, 0);                                     // envelope: decrease, speed 0
        f.AdvanceTo(8 * 0xE8 * 40);
        Assert.False(f.Take(0).Audible);                              // faded out
    }

    [Fact]
    public void Vrc7ChannelDecodes()
    {
        var v = new Vrc7Model();
        void W(int reg, int val) { v.Write(0x9010, (byte)reg, 0); v.Write(0x9030, (byte)val, 0); }
        // A4 = 440 Hz: fnum 288 at block 4 (49716 * 288 * 16 / 2^19 = 437 Hz, as in the YM2413 tables).
        W(0x30, 0x52);              // clarinet, attenuation 2
        W(0x10, 288 & 0xFF);
        W(0x20, 0x10 | (4 << 1) | (288 >> 8));
        var s = v.Take(0);
        Assert.True(s.Audible);
        Assert.True(s.Retriggered);
        Assert.Equal(5, s.Duty);
        Assert.Equal(13, s.Volume);
        Assert.Equal(69, (int)Math.Round(Note(s)));
        Assert.False(v.Take(0).Retriggered);
        W(0x20, (4 << 1) | (288 >> 8));  // key off
        Assert.False(v.Take(0).Audible);
    }

    [Fact]
    public void Sunsoft5BChannelDecodes()
    {
        var b = new Sunsoft5BModel(NsfPlayer.NtscCpuClock);
        void W(int reg, int val) { b.Write(0xC000, (byte)reg, 0); b.Write(0xE000, (byte)val, 0); }
        // A4: clock / (32 * 127) = 440.4 Hz
        W(0, 127); W(1, 0);
        W(8, 12);
        Assert.False(b.Take(0).Audible);   // the mixer starts with all tones off
        W(7, 0x3E);                        // tone A on
        var s = b.Take(0);
        Assert.True(s.Audible);
        Assert.Equal(12, s.Volume);
        Assert.Equal(69, (int)Math.Round(Note(s)));
    }

    [Theory]
    [InlineData("Metroid_FDS.nsf", 11, "FDS")]
    [InlineData("Lagrange_Point_VRC7.nsf", 1, "VRC7 FM 1")]
    [InlineData("Gimmick_FME7.nsf", 1, "5B Square A")]
    public void ExpansionSongsGetTheirChannels(string file, int song, string channel)
    {
        string path = TestFiles.Find(file);
        if (!File.Exists(path)) return;
        var nsf = NsfFile.Load(path);
        var log = new NsfPlayer(nsf).Run(song, 900, false);
        var notes = new MidiConverter().ExtractNotes(log);
        var ch = notes.Tonal.Single(t => t.Name == channel);
        Assert.True(ch.Notes.Count >= 5, $"{channel}: {ch.Notes.Count} notes");
        Assert.All(ch.Notes, n => Assert.InRange(n.Key, 24, 108));
        Assert.NotEqual(9, ch.MidiChannel);
    }

    [Theory]
    [InlineData(-2, true, 66, null, "F", 1)]   // G minor: leading tone F#, not Gb
    [InlineData(-2, true, 64, null, "E", 0)]   // G minor: raised 6th E natural
    [InlineData(-2, true, 61, 62, "C", 1)]     // C# rising to D
    [InlineData(-2, true, 68, 69, "G", 1)]     // G# rising to A
    [InlineData(-2, true, 68, 67, "A", -1)]    // Ab falling to G
    [InlineData(-2, true, 70, null, "B", -1)]  // Bb is in the key
    [InlineData(0, false, 66, null, "F", 1)]   // C major default: sharps
    [InlineData(-1, false, 71, null, "B", 0)]  // F major: B natural
    public void SpellsLikeAMusician(int fifths, bool minor, int key, int? next, string step, int alter)
    {
        var (s, a, _) = new NsfToMidi.Core.Notation.PitchSpeller(fifths, minor).Spell(key, next);
        Assert.Equal((step, alter), (s, a));
    }

    private static string FindRoot()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d != null && !File.Exists(Path.Combine(d.FullName, "NsfToMidi.sln"))) d = d.Parent;
        return d?.FullName ?? ".";
    }
}
