using NsfToMidi.Core.Apu;
using NsfToMidi.Core.Nsf;

namespace NsfToMidi.Core.Conversion;

/// <summary>A point inside a note: how far off the note's key it is, and how loud.</summary>
public readonly record struct NotePoint(double Seconds, double Pitch, int Volume);

/// <summary>A note found in a channel, with the pitch and volume detail inside it.</summary>
public sealed class ExtractedNote
{
    public required double Start { get; init; }
    public double End { get; set; }
    /// <summary>The MIDI key the note is written as.</summary>
    public int Key { get; set; }
    /// <summary>Loudest volume reached (0-15).</summary>
    public int PeakVolume { get; set; }
    /// <summary>Pitch and volume over the note's life (pitch in fractional MIDI semitones).</summary>
    public List<NotePoint> Points { get; } = new();
}

/// <summary>
/// Turns sampled channel states into notes. The rules:
///   - a note starts when a silent channel becomes audible;
///   - a new note starts on an abrupt pitch jump (at least <see cref="JumpThreshold"/> semitones
///     between two samples), which separates real note changes from vibrato and slides;
///   - a new note starts when the volume rises again after decaying (a re-attack; on a
///     channel with tremolo, a rise of one step doesn't count);
///   - optionally, a new note starts when the driver restarts the note on the chip (a write
///     to the high period register), which is how many drivers re-strike the same pitch;
///   - smaller pitch movement stays inside the note, as pitch bend;
///   - a fast sweep (a run of very short notes stepping the same way, like a hardware
///     sweep or a triangle kick drum) is merged back into one note that bends.
/// </summary>
public sealed class NoteExtractor
{
    public double JumpThreshold { get; init; } = 0.5;
    /// <summary>Notes shorter than this (seconds) can be part of a sweep. About 2.5 frames.</summary>
    public double SweepNoteMax { get; init; } = 0.042;
    /// <summary>How many short notes in a row, stepping one way, count as a sweep.</summary>
    public int SweepMinRun { get; init; } = 3;
    /// <summary>Treat a hardware note restart as a new note. See <see cref="RetriggersAreMeaningful"/>.</summary>
    public bool UseRetriggers { get; init; }
    /// <summary>On a tremolo channel, a silence this short (seconds, about 2 frames) inside a note is part of the wobble.</summary>
    public double TremoloGapMax { get; init; } = 0.034;
    /// <summary>A rise of one volume step is a tremolo wobble, not a re-attack. See <see cref="HasTremolo"/>.</summary>
    public bool IgnoreOneStepRises { get; init; }

    /// <summary>
    /// Some drivers (Metal Slader Glory's) shake the volume up and down a step as the note
    /// decays (9, 7, 8, 5, 6, 3, 4 ...). Each small rise would otherwise start a new note.
    /// A channel counts as tremolo when one-step rises come at least once per 10 audible frames;
    /// ordinary drivers have almost none.
    /// </summary>
    public static bool HasTremolo(IEnumerable<ChannelState> samples, int samplesPerFrame)
    {
        int audible = 0, rises = 0, last = 0;
        foreach (var s in samples)
        {
            if (!s.Audible) { last = 0; continue; }
            audible++;
            if (last > 0 && s.Volume == last + 1) rises++;
            last = s.Volume;
        }
        return audible > 0 && rises >= 0.1 * audible / samplesPerFrame;
    }

    /// <summary>
    /// Some drivers rewrite every register every frame, so a restart means nothing; others only
    /// restart for a new note. Restarts are trusted when they happen on fewer than half the
    /// frames the channel is sounding.
    /// </summary>
    public static bool RetriggersAreMeaningful(IEnumerable<ChannelState> samples, int samplesPerFrame)
    {
        int audible = 0, retriggers = 0;
        foreach (var s in samples)
        {
            if (!s.Audible) continue;
            audible++;
            if (s.Retriggered) retriggers++;
        }
        return audible > 0 && retriggers < 0.5 * audible / samplesPerFrame;
    }

    public List<ExtractedNote> Extract(IEnumerable<(double Seconds, ChannelState State)> samples, Func<int, double> pitchOf)
    {
        var notes = new List<ExtractedNote>();
        ExtractedNote? current = null;
        double lastPitch = 0;
        int lastVol = 0;

        double gapStart = -1; // tremolo: when the wobble last dipped to silence
        foreach (var (t, s) in samples)
        {
            if (!s.Audible)
            {
                if (current == null) continue;
                if (IgnoreOneStepRises)
                {
                    // The wobble can touch zero for a moment; wait to see whether it comes back.
                    if (gapStart < 0) gapStart = t;
                    if (t - gapStart <= TremoloGapMax) continue;
                }
                current.End = gapStart >= 0 ? gapStart : t;
                Finish(current, notes); current = null; gapStart = -1;
                continue;
            }

            double pitch = pitchOf(s.Period);
            if (current != null && gapStart >= 0)
            {
                // Back after a dip: the same note if the pitch held and it came back quiet (no louder
                // than before the dip, and at most half the note's peak). A staccato repeat comes back loud.
                bool resumes = Math.Abs(pitch - lastPitch) < JumpThreshold && s.Volume <= lastVol && 2 * s.Volume <= current.PeakVolume;
                if (!resumes) { current.End = gapStart; Finish(current, notes); current = null; }
                else lastVol = Math.Max(lastVol, s.Volume - 1);
                gapStart = -1;
            }
            if (current != null)
            {
                bool jump = Math.Abs(pitch - lastPitch) >= JumpThreshold;
                bool reattack = s.Volume > lastVol + (IgnoreOneStepRises ? 1 : 0) && lastVol < current.PeakVolume;
                bool restart = UseRetriggers && s.Retriggered;
                if (jump || reattack || restart)
                {
                    current.End = t;
                    Finish(current, notes);
                    current = null;
                }
            }

            current ??= new ExtractedNote { Start = t };
            current.Points.Add(new NotePoint(t, pitch, s.Volume));
            current.PeakVolume = Math.Max(current.PeakVolume, s.Volume);
            lastPitch = pitch;
            lastVol = s.Volume;
        }

        if (current != null)
        {
            current.End = gapStart >= 0 ? gapStart : current.Points[^1].Seconds;
            Finish(current, notes);
        }

        notes = MergeSweeps(notes);
        foreach (var n in notes) n.Key = MedianKey(n);
        return notes;
    }

    private static void Finish(ExtractedNote n, List<ExtractedNote> notes)
    {
        if (n.End <= n.Start) return;
        n.Key = MedianKey(n);
        notes.Add(n);
    }

    // The key is the median pitch, so a slide into a note or vibrato around it
    // still lands on the note you'd hear.
    private static int MedianKey(ExtractedNote n)
    {
        var sorted = n.Points.Select(p => p.Pitch).OrderBy(p => p).ToList();
        return (int)Math.Round(sorted[sorted.Count / 2]);
    }

    private List<ExtractedNote> MergeSweeps(List<ExtractedNote> notes)
    {
        var result = new List<ExtractedNote>();
        int i = 0;
        while (i < notes.Count)
        {
            // Find the longest run starting at i of back-to-back short notes moving one way.
            int j = i;
            int dir = 0;
            while (j + 1 < notes.Count)
            {
                var a = notes[j]; var b = notes[j + 1];
                if (a.End - a.Start > SweepNoteMax || Math.Abs(b.Start - a.End) > 1e-9) break;
                int d = Math.Sign(b.Key - a.Key);
                if (d == 0 || (dir != 0 && d != dir)) break;
                dir = d;
                j++;
            }

            if (j - i + 1 >= SweepMinRun)
            {
                var merged = new ExtractedNote { Start = notes[i].Start, End = notes[j].End };
                for (int k = i; k <= j; k++)
                {
                    merged.Points.AddRange(notes[k].Points);
                    merged.PeakVolume = Math.Max(merged.PeakVolume, notes[k].PeakVolume);
                }
                result.Add(merged);
                i = j + 1;
            }
            else
            {
                result.Add(notes[i]);
                i++;
            }
        }
        return result;
    }
}

/// <summary>A drum hit (noise or DPCM).</summary>
public readonly record struct DrumHit(double Start, double End, int Key, int Velocity);

public static class DrumExtractor
{
    /// <summary>Noise channel hits. The key comes from <paramref name="keyOf"/>(period index, short mode).</summary>
    /// <param name="minRetrigger">A re-attack this soon after a hit starts is part of the same sound
    /// (drivers build one drum from a few frames of different settings, restarting the envelope).</param>
    public static List<DrumHit> Noise(IEnumerable<(double Seconds, ChannelState State)> samples, Func<int, bool, int> keyOf, double minRetrigger = 2.5 / 60.0988)
    {
        var hits = new List<DrumHit>();
        double start = -1; int key = 0, peak = 0, lastVol = 0;

        void Close(double t) { if (start >= 0) hits.Add(new DrumHit(start, t, key, peak)); start = -1; }

        foreach (var (t, s) in samples)
        {
            if (!s.Audible) { Close(t); lastVol = 0; continue; }
            // A new hit is a start from silence or a re-attack. Period changes inside a
            // decaying sound (rattles, shakers) stay part of the same hit.
            bool newHit = start < 0 || (s.Volume > lastVol && lastVol < peak && t - start >= minRetrigger);
            if (newHit)
            {
                Close(t);
                start = t; key = keyOf(s.Period, s.Duty == 1); peak = 0;
            }
            peak = Math.Max(peak, s.Volume);
            lastVol = s.Volume;
        }
        return hits;
    }

    /// <summary>DPCM sample hits, with each distinct sample given its own drum key.</summary>
    public static List<DrumHit> Dpcm(IEnumerable<(double Seconds, DmcTrigger Trigger)> triggers, double cpuClock, bool pal, Func<ushort, int, int> keyOf)
    {
        int[] rates = pal
            ? new[] { 398, 354, 316, 298, 276, 236, 210, 198, 176, 148, 132, 118, 98, 78, 66, 50 }
            : new[] { 428, 380, 340, 320, 286, 254, 226, 214, 190, 160, 142, 128, 106, 84, 72, 54 };
        var hits = new List<DrumHit>();
        foreach (var (t, trig) in triggers)
        {
            double length = trig.Length * 8.0 * rates[trig.RateIndex] / cpuClock;
            hits.Add(new DrumHit(t, t + Math.Max(length, 0.05), keyOf(trig.Address, trig.Length), 100));
        }
        return hits;
    }
}
