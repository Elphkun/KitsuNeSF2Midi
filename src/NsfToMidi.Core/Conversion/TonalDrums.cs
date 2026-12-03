namespace NsfToMidi.Core.Conversion;

/// <summary>
/// Many drivers play drums on pitched channels: a kick or tom is a few frames of the triangle
/// (or a pulse) diving in pitch, often right on top of a noise or DPCM hit. Left alone these
/// blips become dozens of tiny, off-beat bass notes. This moves them to a drum channel.
/// </summary>
public static class TonalDrums
{
    public const string ChannelName = "Kicks & toms";

    /// <summary>Longest a blip lasts, in frames.</summary>
    public const double MaxFrames = 8;
    /// <summary>How far a blip's pitch must fall, in semitones.</summary>
    public const double MinDrop = 1.2;

    /// <summary>Move drum blips out of the tonal channels into one drum channel. Returns how many moved.</summary>
    public static int Separate(SongNotes song)
    {
        double rate = song.FrameRate;
        var hitTimes = song.Drums.SelectMany(d => d.Hits).Select(h => h.Start).OrderBy(t => t).ToArray();
        var moved = new List<DrumHit>();

        for (int c = 0; c < song.Tonal.Count; c++)
        {
            var ch = song.Tonal[c];
            bool triangle = ch.Name == "Triangle";
            if (!triangle && !ch.Name.StartsWith("Pulse")) continue;

            // Work on pitch segments: each note cut wherever its pitch jumps back up (a tom
            // fill can reach us as one note that dives, resets and dives again), and the note
            // finder's one-frame pieces of a dive chained back together.
            var segs = ch.Notes.SelectMany(n => Segments(n)).ToList();
            var blips = new List<List<Seg>>();
            for (int i = 0; i < segs.Count; i++)
            {
                var chain = new List<Seg> { segs[i] };
                int j = i;
                while (j + 1 < segs.Count
                       && (segs[j + 1].Start - chain[^1].End) * rate < 0.5
                       && segs[j + 1].FirstPitch <= chain[^1].LastPitch + 0.2
                       && segs[j + 1].FirstPitch >= chain[^1].LastPitch - 2.0   // a dive is continuous
                       && (segs[j + 1].End - chain[0].Start) * rate <= MaxFrames)
                    chain.Add(segs[++j]);
                if (!IsBlip(chain, rate)) continue;
                blips.Add(chain);
                i = j;
            }

            // A note leaves the channel only if all of it is drum; a blip that shares a note
            // with real music stays music.
            var segCount = segs.GroupBy(x => x.Note).ToDictionary(g => g.Key, g => g.Count());
            var used = blips.SelectMany(b => b).GroupBy(x => x.Note).ToDictionary(g => g.Key, g => g.Count());
            blips.RemoveAll(b => b.Any(x => used[x.Note] < segCount[x.Note]));

            // The triangle has no volume control, so a diving blip on it is a drum. On a pulse
            // channel it could be a melodic fall, so it counts only as a pattern: several of
            // them, most landing on a noise or DPCM hit or sounding the same pitch.
            if (blips.Count < (triangle ? 2 : 8)) continue;
            if (!triangle)
            {
                int onHits = blips.Count(b => NearHit(hitTimes, b[0].Start, 2.5 / rate));
                int samePitch = blips.GroupBy(b => (int)Math.Round(b[0].FirstPitch) / 2).Max(g => g.Count());
                if (onHits < blips.Count * 0.6 && samePitch < blips.Count * 0.6) continue;
            }

            var remove = blips.SelectMany(b => b).Select(x => x.Note).ToHashSet();
            foreach (var b in blips)
            {
                int peak = b.Max(x => x.Note.PeakVolume);
                // Drivers often start the pitched part of a drum a frame after its noise or
                // DPCM part. It's one stroke, so it starts when the stroke does.
                double start = b[0].Start;
                double? earlier = LatestHitBefore(hitTimes, start, 2.5 / rate);
                if (earlier is double e) start = e;
                moved.Add(new DrumHit(start, b[^1].End, DrumKey(triangle, (int)Math.Round(b[0].FirstPitch)), triangle ? 12 : Math.Max(peak, 1)));
            }
            song.Tonal[c] = ch with { Notes = ch.Notes.Where(n => !remove.Contains(n)).ToList() };
        }

        if (moved.Count > 0)
        {
            moved.Sort((a, b) => a.Start.CompareTo(b.Start));
            // Ahead of DPCM, after Noise: the drum channels stay "Noise", then this, then "DPCM".
            int at = song.Drums.FindIndex(d => d.Name == "DPCM");
            var drums = new DrumChannel(ChannelName, moved, moved.Select(h => h.Key).Distinct().Count());
            if (at < 0) song.Drums.Add(drums); else song.Drums.Insert(at, drums);
        }
        return moved.Count;
    }

    /// <summary>A stretch of one note between upward pitch jumps.</summary>
    private sealed record Seg(ExtractedNote Note, double Start, double End, List<NotePoint> Points)
    {
        public double FirstPitch => Points[0].Pitch;
        public double LastPitch => Points[^1].Pitch;
    }

    private static IEnumerable<Seg> Segments(ExtractedNote n)
    {
        int from = 0;
        for (int i = 1; i <= n.Points.Count; i++)
        {
            if (i < n.Points.Count && n.Points[i].Pitch <= n.Points[i - 1].Pitch + 0.3) continue;
            double end = i < n.Points.Count ? n.Points[i].Seconds : n.End;
            yield return new Seg(n, from == 0 ? n.Start : n.Points[from].Seconds, end, n.Points.GetRange(from, i - from));
            from = i;
        }
    }

    private static bool IsBlip(List<Seg> chain, double rate)
    {
        if ((chain[^1].End - chain[0].Start) * rate > MaxFrames) return false;
        var points = chain.SelectMany(x => x.Points).ToList();
        return points.Count >= 2 && points[0].Pitch - points[^1].Pitch >= MinDrop;
    }

    private static double? LatestHitBefore(double[] sorted, double t, double tolerance)
    {
        int i = Array.BinarySearch(sorted, t + 1e-6);
        if (i < 0) i = ~i;
        return i > 0 && t - sorted[i - 1] <= tolerance ? sorted[i - 1] : null;
    }

    private static bool NearHit(double[] sorted, double t, double tolerance)
    {
        int i = Array.BinarySearch(sorted, t);
        if (i < 0) i = ~i;
        return (i < sorted.Length && sorted[i] - t <= tolerance) || (i > 0 && t - sorted[i - 1] <= tolerance);
    }

    // GM drum keys by how high the blip starts.
    private static int DrumKey(bool triangle, int key) => triangle
        ? key switch { < 54 => 36, < 62 => 41, < 68 => 45, _ => 48 }   // kick, low / mid / high tom
        : key switch { < 60 => 45, < 70 => 48, _ => 50 };              // low, high-mid, high tom
}
