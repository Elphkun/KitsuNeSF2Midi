using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using NsfToMidi.Core.Conversion;

namespace NsfToMidi.Gui;

/// <summary>
/// Shows what the converter heard (thin outlines: the raw notes, with their real timing)
/// against what it will write (filled blocks: the quantized notes on the grid), with bar
/// lines from the detected grid. Drum hits sit in a strip at the bottom.
/// </summary>
public sealed class PianoRoll : Control
{
    public static readonly StyledProperty<SongAnalysis?> AnalysisProperty =
        AvaloniaProperty.Register<PianoRoll, SongAnalysis?>(nameof(Analysis));
    public static readonly StyledProperty<double> PixelsPerSecondProperty =
        AvaloniaProperty.Register<PianoRoll, double>(nameof(PixelsPerSecond), 80);
    public static readonly StyledProperty<Func<string, IBrush>?> ColorOfProperty =
        AvaloniaProperty.Register<PianoRoll, Func<string, IBrush>?>(nameof(ColorOf));
    public static readonly StyledProperty<IReadOnlySet<string>?> HiddenProperty =
        AvaloniaProperty.Register<PianoRoll, IReadOnlySet<string>?>(nameof(Hidden));

    private const double KeyHeight = 4, DrumStrip = 30, Pad = 18;
    private const int LowKey = 24, HighKey = 108;

    static PianoRoll()
    {
        AffectsRender<PianoRoll>(AnalysisProperty, PixelsPerSecondProperty, ColorOfProperty, HiddenProperty);
        AffectsMeasure<PianoRoll>(AnalysisProperty, PixelsPerSecondProperty);
    }

    public SongAnalysis? Analysis { get => GetValue(AnalysisProperty); set => SetValue(AnalysisProperty, value); }
    public double PixelsPerSecond { get => GetValue(PixelsPerSecondProperty); set => SetValue(PixelsPerSecondProperty, value); }
    public Func<string, IBrush>? ColorOf { get => GetValue(ColorOfProperty); set => SetValue(ColorOfProperty, value); }
    public IReadOnlySet<string>? Hidden { get => GetValue(HiddenProperty); set => SetValue(HiddenProperty, value); }

    // What the MIDI covers, and the score if it runs a little past that.
    private double Duration => Analysis is not { } a ? 10
        : Math.Min(a.Log.Frames / a.Log.FrameRate, Math.Max(a.MidiEnd,
            a.Sheet.EndUnit is int eu ? a.Sheet.Grid.OriginSeconds + eu * a.Sheet.Grid.UnitSeconds : 0));
    private static double RollHeight => (HighKey - LowKey + 1) * KeyHeight;

    protected override Size MeasureOverride(Size availableSize) =>
        new(Duration * PixelsPerSecond + 2 * Pad, RollHeight + DrumStrip + 2 * Pad);

    public override void Render(DrawingContext ctx)
    {
        var bg = new SolidColorBrush(Color.FromArgb(18, 128, 128, 128));
        ctx.FillRectangle(bg, new Rect(Bounds.Size));
        var a = Analysis;
        if (a == null) return;

        double pps = PixelsPerSecond;
        double X(double seconds) => Pad + seconds * pps;
        double Y(double key) => Pad + (HighKey - key) * KeyHeight;
        double rollBottom = Pad + RollHeight;
        var grid = a.Sheet.Grid;
        var text = new SolidColorBrush(Color.FromArgb(160, 128, 128, 128));

        // The loop as the score writes it (between repeat signs), and where the score stops.
        double UnitX(int u) => X(grid.OriginSeconds + u * grid.UnitSeconds);
        var q = a.Sheet;
        if (q.RepeatStartUnit is int rs && q.RepeatEndUnit is int re)
        {
            var loopBrush = new SolidColorBrush(Color.FromArgb(28, 242, 142, 43));
            ctx.FillRectangle(loopBrush, new Rect(UnitX(rs), Pad, UnitX(re) - UnitX(rs), RollHeight + DrumStrip));
            var repeatPen = new Pen(new SolidColorBrush(Color.FromArgb(200, 242, 142, 43)), 2);
            ctx.DrawLine(repeatPen, new Point(UnitX(rs), Pad), new Point(UnitX(rs), rollBottom + DrumStrip));
            ctx.DrawLine(repeatPen, new Point(UnitX(re), Pad), new Point(UnitX(re), rollBottom + DrumStrip));
            ctx.DrawText(Label("loop (repeat signs)", text), new Point(UnitX(rs) + 4, Pad + 2));
        }
        if (q.EndUnit is int eu && UnitX(eu) < X(Duration))
        {
            var after = new SolidColorBrush(Color.FromArgb(40, 128, 128, 128));
            ctx.FillRectangle(after, new Rect(UnitX(eu), Pad, X(Duration) - UnitX(eu), RollHeight + DrumStrip));
            ctx.DrawText(Label("MIDI only (the score stops here)", text), new Point(UnitX(eu) + 4, Pad + 2));
        }

        // C lines, so octaves are easy to follow.
        var cPen = new Pen(new SolidColorBrush(Color.FromArgb(40, 128, 128, 128)), 1);
        for (int k = 24; k <= HighKey; k += 12)
        {
            ctx.DrawLine(cPen, new Point(Pad, Y(k - 0.5)), new Point(X(Duration), Y(k - 0.5)));
            ctx.DrawText(Label($"C{k / 12 - 1}", text), new Point(2, Y(k) - 6));
        }

        // Beat and bar lines from the grid.
        var beatPen = new Pen(new SolidColorBrush(Color.FromArgb(30, 128, 128, 128)), 1);
        var barPen = new Pen(new SolidColorBrush(Color.FromArgb(110, 128, 128, 128)), 1);
        int upq = grid.UnitsPerBeat, upb = grid.UnitsPerBar;
        int lastUnit = (int)Math.Ceiling(grid.ToUnits(Duration));
        for (int u = grid.BarStartAtOrBefore(0); u <= lastUnit; u += upq)
        {
            double x = X(grid.OriginSeconds + u * grid.UnitSeconds);
            if (x < Pad) continue;
            bool isBar = ((u - grid.BarPhase) % upb + upb) % upb == 0;
            ctx.DrawLine(isBar ? barPen : beatPen, new Point(x, Pad), new Point(x, rollBottom + DrumStrip));
            // Numbered like the score's bars.
            if (isBar) ctx.DrawText(Label(q.BarNumber(u).ToString(CultureInfo.InvariantCulture), text), new Point(x + 2, 2));
        }

        var hidden = Hidden ?? new HashSet<string>();
        IBrush Brush(string name) => ColorOf?.Invoke(name) ?? Brushes.SteelBlue;

        // Raw notes: outlines at their real timing.
        foreach (var ch in a.Notes.Tonal)
        {
            if (hidden.Contains(ch.Name)) continue;
            var pen = new Pen(Brush(ch.Name), 1);
            foreach (var n in ch.Notes)
                ctx.DrawRectangle(null, pen, new Rect(X(n.Start), Y(n.Key + 0.5), Math.Max(1, (n.End - n.Start) * pps), KeyHeight));
        }

        // Quantized notes: filled blocks on the grid.
        foreach (var p in a.Sheet.Parts.Where(p => !p.IsDrums))
        {
            if (hidden.Contains(p.Name)) continue;
            var fill = Brush(p.Name);
            var brush = new SolidColorBrush(((ISolidColorBrush)fill).Color, 0.75);
            foreach (var n in p.Notes)
            {
                double x0 = X(grid.OriginSeconds + n.Start * grid.UnitSeconds);
                double w = Math.Max(1, n.Length * grid.UnitSeconds * pps - 1);
                foreach (int k in n.Keys)
                    ctx.FillRectangle(brush, new Rect(x0, Y(k + 0.5) + 0.5, w, KeyHeight - 1));
            }
        }

        // Drums: ticks in a strip under the roll.
        double y0 = rollBottom + 4;
        int lane = 0;
        foreach (var d in a.Notes.Drums.Where(d => d.Hits.Count > 0))
        {
            if (!hidden.Contains(d.Name))
            {
                var pen = new Pen(Brush(d.Name), 2);
                double y = y0 + lane * 12;
                foreach (var h in d.Hits) ctx.DrawLine(pen, new Point(X(h.Start), y), new Point(X(h.Start), y + 9));
            }
            lane++;
        }
    }

    private static FormattedText Label(string s, IBrush brush) =>
        new(s, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Typeface.Default, 10, brush);
}
