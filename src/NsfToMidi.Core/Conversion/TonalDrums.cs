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
    /// <summary>Longest a triangle "click" (a snare's pitched body) lasts, in frames.</summary>
    public const double ClickFrames = 2.5;
    /// <summary>Share of a pitch's clicks that must land on a noise or DPCM hit for them to be drums.</summary>
    public const double ClickShare = 0.7;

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
            var blips = FindBlips(segs, rate);

            // A note leaves the channel only if all of it is drum; a blip that shares a note
            // with real music stays music.
            var segCount = segs.GroupBy(x => x.Note).ToDictionary(g => g.Key, g => g.Count());
            var used = blips.SelectMany(b => b).GroupBy(x => x.Note).ToDictionary(g => g.Key, g => g.Count());
            blips.RemoveAll(b => b.Any(x => used[x.Note] < segCount[x.Note]));

            // The triangle has no volume control, so a diving blip on it is a drum. On a pulse
            // channel it could be a melodic fall, so it counts only as a pattern: several of
            // them, most landing on a noise or DPCM hit or sounding the same pitch.
            bool keepBlips = blips.Count >= (triangle ? 2 : 8);
            if (keepBlips && !triangle)
            {
                int onHits = blips.Count(b => NearHit(hitTimes, b[0].Start, 2.5 / rate));
                int samePitch = blips.GroupBy(b => (int)Math.Round(b[0].FirstPitch) / 2).Max(g => g.Count());
                keepBlips = onHits >= blips.Count * 0.6 || samePitch >= blips.Count * 0.6;
                // A pulse can play the kick and other things too (Lagrange Point's Pulse 1 also
                // plays hi-hat blips and quiet tails). Then each drum is a pattern of its own:
                // many dives on drum hits, all from one pitch. Those move, with the tail that
                // follows each one straight on.
                if (!keepBlips && KicksAmong(blips, ch.Notes, hitTimes, rate) is { } kicks)
                {
                    blips = kicks;
                    keepBlips = true;
                }
            }
            if (!keepBlips) blips.Clear();
            // Judged as a pattern, the falls that sound like music still go back to the channel.
            if (!triangle && blips.RemoveAll(b => !IsDive(b, rate)) > 0 && blips.Count < 8) blips.Clear();

            // Clicks: a triangle note too short to hear as a pitch (two or three frames), played
            // with a noise or DPCM hit, again and again at one pitch. That's the body of a snare.
            var clicks = new HashSet<ExtractedNote>();
            if (triangle)
            {
                var inBlips = blips.SelectMany(b => b).Select(x => x.Note).ToHashSet();
                foreach (var g in ch.Notes.Where(n => !inBlips.Contains(n) && (n.End - n.Start) * rate <= ClickFrames)
                                          .GroupBy(n => n.Key))
                {
                    var list = g.ToList();
                    int onHits = list.Count(n => NearHit(hitTimes, n.Start, 1.5 / rate));
                    if (list.Count >= 8 && onHits >= list.Count * ClickShare)
                        foreach (var n in list.Where(n => NearHit(hitTimes, n.Start, 1.5 / rate))) clicks.Add(n);
                }
            }
            if (blips.Count == 0 && clicks.Count == 0) continue;
            foreach (var n in clicks)
            {
                double start = NearestHit(hitTimes, n.Start);
                moved.Add(new DrumHit(start, n.End, 38, 12));
            }

            var remove = blips.SelectMany(b => b).Select(x => x.Note).ToHashSet();
            remove.UnionWith(clicks);
            foreach (var b in blips)
            {
                int peak = b.Max(x => x.Note.PeakVolume);
                // Drivers often start the pitched part of a drum a frame after its noise or
                // DPCM part. It's one stroke, so it starts when the stroke does.
                double start = b[0].Start;
                double? earlier = LatestHitBefore(hitTimes, start, 2.5 / rate);
                if (earlier is double e) start = e;
                moved.Add(new DrumHit(start, b[^1].End, DrumKey(triangle, Body(b)), triangle ? 12 : Math.Max(peak, 1)));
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

    /// <summary>
    /// The drums in a pulse's blips when the channel plays other blips too: for each pitch, at
    /// least 8 blips from it on a noise or DPCM hit, plus any blip that carries one
    /// straight on (its quiet tail, cut off because the whole dive is longer than a blip). Null
    /// when there's no such pattern.
    /// </summary>
    private static List<List<Seg>>? KicksAmong(List<List<Seg>> blips, List<ExtractedNote> notes, double[] hitTimes, double rate)
    {
        var onHit = blips.Where(b => NearHit(hitTimes, b[0].Start, 2.5 / rate) && !FallOff(b, notes, rate)).ToList();
        if (onHit.Count < 8) return null;
        // Each drum is its own pattern: a kick from one pitch, a hi-hat blip from another.
        var main = onHit.GroupBy(b => (int)Math.Round(b[0].FirstPitch) / 2).Where(g => g.Count() >= 8).SelectMany(g => g).ToList();
        if (main.Count == 0) return null;
        var kicks = new List<List<Seg>>(main);
        foreach (var b in blips)
        {
            if (kicks.Contains(b)) continue;
            var before = kicks.FirstOrDefault(k => Math.Abs(b[0].Start - k[^1].End) * rate < 0.5 && b[0].FirstPitch <= k[^1].LastPitch + 0.2);
            if (before != null) kicks.Add(b);
        }
        kicks.Sort((x, y) => x[0].Start.CompareTo(y[0].Start));
        return kicks;
    }

    /// <summary>
    /// A drum starts from silence (or another drum). A dive straight on from a held note is that
    /// note falling off at its end (Maniac Mansion's bass does this), not a kick.
    /// </summary>
    internal static bool FallOff(List<Seg> b, List<ExtractedNote> notes, double rate) =>
        notes.Any(n => n != b[0].Note && n.Points.Count > 0
            && Math.Abs(n.End - b[0].Start) * rate < 0.5 && (n.End - n.Start) * rate >= 3
            && Math.Abs(n.Points[^1].Pitch - b[0].FirstPitch) < 2);

    /// <summary>Chains of pitch segments that dive like a drum (before any of the pattern rules).</summary>
    internal static List<List<Seg>> FindBlips(List<Seg> segs, double rate)
    {
        var blips = new List<List<Seg>>();
        for (int i = 0; i < segs.Count; i++)
        {
            var chain = new List<Seg> { segs[i] };
            int j = i;
            while (j + 1 < segs.Count
                   && (segs[j + 1].Start - chain[^1].End) * rate < 0.5
                   && segs[j + 1].FirstPitch <= chain[^1].LastPitch + 0.2
                   // A dive is continuous, except right after the attack: some drivers
                   // start a kick with a frame or two high up, then drop straight to its body.
                   && (segs[j + 1].FirstPitch >= chain[^1].LastPitch - 2.0
                       || (chain[^1].End - chain[0].Start) * rate <= 2.5)
                   && (segs[j + 1].End - chain[0].Start) * rate <= MaxFrames)
                chain.Add(segs[++j]);
            if (!IsBlip(chain, rate)) continue;
            blips.Add(chain);
            i = j;
        }
        return blips;
    }

    /// <summary>A stretch of one note between upward pitch jumps.</summary>
    internal sealed record Seg(ExtractedNote Note, double Start, double End, List<NotePoint> Points)
    {
        public double FirstPitch => Points[0].Pitch;
        public double LastPitch => Points[^1].Pitch;
    }

    internal static IEnumerable<Seg> Segments(ExtractedNote n)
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

    /// <summary>
    /// On a pulse, a blip must sound like a drum's dive, not like music that happens to fall.
    /// Three things that look like a dive are music: a note that holds its pitch before the drop;
    /// a slow run of semitone steps (a chromatic run or slide played note by note; a drum's sweep
    /// falls faster than a semitone and a half per frame); and a quiet echo of one note jumping
    /// down to the next, louder note (Castlevania 3's pulses do this all the time).
    /// </summary>
    internal static bool IsDive(List<Seg> chain, double rate)
    {
        var points = chain.SelectMany(x => x.Points).ToList();
        double firstDrop = points.First(p => p.Pitch < points[0].Pitch - 0.5).Seconds;
        if ((firstDrop - chain[0].Start) * rate > ClickFrames) return false;

        var levels = new List<double> { points[0].Pitch };
        foreach (var p in points)
            if (Math.Abs(p.Pitch - levels[^1]) >= 0.3) levels.Add(p.Pitch);
        var steps = levels.Zip(levels.Skip(1), (a, b) => a - b).ToList();
        double perFrame = (points[0].Pitch - points[^1].Pitch) / ((chain[^1].End - chain[0].Start) * rate);
        if (steps.Count >= 3 && steps.All(d => d <= 1.5) && perFrame < 1.5) return false;

        // A kick can start with a click up high and jump down to its body. But a quiet "click"
        // followed by a louder body that holds its pitch is a note: Castlevania 3 plays a quiet
        // echo of the last note and then the next note, lower.
        int jump = 0;
        for (int i = 1; i < points.Count; i++)
            if (points[i - 1].Pitch - points[i].Pitch > (jump > 0 ? points[jump - 1].Pitch - points[jump].Pitch : 0.5)) jump = i;
        if (jump > 0)
        {
            int clickVolume = points.Take(jump).Max(p => p.Volume);
            // The body as it is heard: louder than the click (an echo can trail after it, too).
            var body = points.Skip(jump).Where(p => p.Volume > clickVolume + 1).ToList();
            if (body.Count > 0 && body[0].Pitch - body[^1].Pitch < MinDrop) return false;
        }
        return true;
    }

    // How deep a drum sounds: near the bottom of its dive (a kick can start with a high click).
    private static int Body(List<Seg> chain) => (int)Math.Round(chain.SelectMany(x => x.Points).Min(p => p.Pitch) + 2);

    private static double NearestHit(double[] sorted, double t)
    {
        int i = Array.BinarySearch(sorted, t);
        if (i >= 0) return sorted[i];
        i = ~i;
        double best = t, dist = double.MaxValue;
        if (i < sorted.Length && sorted[i] - t < dist) { best = sorted[i]; dist = sorted[i] - t; }
        if (i > 0 && t - sorted[i - 1] < dist) best = sorted[i - 1];
        return best;
    }

    private static double? LatestHitBefore(double[] sorted, double t, double tolerance)
    {
        int i = Array.BinarySearch(sorted, t + 1e-6);
        if (i < 0) i = ~i;
        return i > 0 && t - sorted[i - 1] <= tolerance ? sorted[i - 1] : null;
    }

    internal static bool NearHit(double[] sorted, double t, double tolerance)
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
