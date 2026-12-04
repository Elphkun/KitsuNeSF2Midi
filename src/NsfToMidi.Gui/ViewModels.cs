using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using Avalonia.Media;
using Avalonia.Threading;
using NsfToMidi.Core.Conversion;
using NsfToMidi.Core.Notation;
using NsfToMidi.Core.Nsf;

namespace NsfToMidi.Gui;

public abstract class Observable : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        OnPropertyChanged(name);
        return true;
    }

    protected void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public sealed class SongItem : Observable
{
    private bool _checked = true;
    private double? _seconds;
    public required int Index { get; init; }
    public string Label => _seconds is double t ? $"Song {Index + 1:D2}   {(int)(t / 60)}:{(int)(t % 60):D2}" : $"Song {Index + 1:D2}";
    public bool IsChecked { get => _checked; set => Set(ref _checked, value); }
    /// <summary>How long the song plays before it repeats or stops, once measured (null: not yet, or no loop found).</summary>
    public double? Seconds { get => _seconds; set { if (Set(ref _seconds, value)) OnPropertyChanged(nameof(Label)); } }
    public bool Measured { get; set; }
}

/// <summary>One channel's row in the channel table: what to export and how to lay it out.</summary>
public sealed class ChannelRow : Observable
{
    private bool _inMidi = true, _inSheet = true;
    private int _staff;
    private string _info = "";

    public required string Name { get; init; }
    public required bool IsDrums { get; init; }
    public required IBrush Color { get; init; }
    public required MainViewModel Owner { get; init; }
    public bool InMidi { get => _inMidi; set => Set(ref _inMidi, value); }
    public bool InSheet { get => _inSheet; set => Set(ref _inSheet, value); }
    /// <summary>Index into <see cref="StaffChoices"/>; same order as <see cref="StaffMode"/>.</summary>
    public int Staff { get => _staff; set => Set(ref _staff, value); }
    public bool CanChooseStaff => !IsDrums;
    /// <summary>Note count, and what Auto picked.</summary>
    public string Info { get => _info; set => Set(ref _info, value); }

    public static string[] StaffChoices { get; } = { "Auto", "Treble", "Treble 8va", "Bass", "Grand staff", "Bass 8vb" };

    /// <summary>Export only this channel (MIDI and score); pressed again, export every channel.</summary>
    public void Only() => Owner.SoloChannel(this);
}

/// <summary>A grid step the user can try with one click.</summary>
public sealed record StepSuggestion(double Frames, double Fit, MainViewModel Owner)
{
    public string Label => $"{Frames:0.##} frames ({Fit:P0})";
    public void Apply() => Owner.UseStep(Frames);
}

public sealed class MainViewModel : Observable
{
    private NsfFile? _nsf;
    private string _nsfPath = "";
    private string _info = "Open an NSF file (or drop one on the window) to start.";
    private SongItem? _selected;
    private decimal _seconds = 120;
    private bool _pal;
    private bool _detectLoop = true;
    private decimal _midiLoops = 2;

    private int _detail = 1;
    private bool _keepRunsTogether = true, _writePartFiles;
    private int _splitAt = 3;
    private bool _grace = true, _articulations = true, _arpeggioLast, _autoGrand = true, _trills = true, _triplets = true, _swing = true, _slips = true;
    private double _dynamics = 9;
    private bool _applyingPreset;

    private bool _autoGrid = true;
    private decimal _gridFrames = 6;
    private int _unitsPerBeat, _beats;
    private bool _autoBarOffset = true;
    private decimal _barOffset;

    private bool _bend = true, _expression = true;
    private string _outputFolder = "";
    private bool _writeMidi = true, _writeXml = true, _writeQMidi = true;

    private string _detected = "";
    private string _status = "";
    private bool _busy;
    private SongAnalysis? _analysis;

    // The emulation result is cached; changing score options only re-quantizes.
    private (int song, double seconds, bool pal, bool tonalDrums)? _cachedKey;
    // What decides the emulation: with loop finding on, the song is always played for the search length.
    private static (int, double, bool, bool) EmulationKey(int song, ExportSettings s) =>
        (song, s.DetectLoop ? ExportSettings.SearchSeconds : s.Seconds, s.Pal, s.Midi.TonalDrums);
    private SongAnalysis? _cached;
    private int _version;
    private readonly DispatcherTimer _debounce;

    public static readonly IBrush[] Palette =
    {
        new SolidColorBrush(Color.Parse("#4E79A7")), new SolidColorBrush(Color.Parse("#E15759")),
        new SolidColorBrush(Color.Parse("#59A14F")), new SolidColorBrush(Color.Parse("#B07AA1")),
        new SolidColorBrush(Color.Parse("#F28E2B")), new SolidColorBrush(Color.Parse("#76B7B2")),
        new SolidColorBrush(Color.Parse("#EDC948")), new SolidColorBrush(Color.Parse("#9C755F")),
    };

    public MainViewModel()
    {
        _debounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _debounce.Tick += (_, _) => { _debounce.Stop(); Refresh(); };
    }

    public ObservableCollection<SongItem> Songs { get; } = new();
    /// <summary>The songs the list shows: all of them, or only the long ones when short tracks are hidden.</summary>
    public ObservableCollection<SongItem> VisibleSongs { get; } = new();

    private bool _hideShort;
    private decimal _shortSeconds = 15;
    private string _measureStatus = "";
    private CancellationTokenSource? _measureCancel;

    /// <summary>Hide songs shorter than <see cref="ShortSeconds"/> (sound effects), measured before they repeat.</summary>
    public bool HideShort
    {
        get => _hideShort;
        set { if (Set(ref _hideShort, value)) { if (value) MeasureSongs(); UpdateVisibleSongs(); } }
    }
    public decimal ShortSeconds { get => _shortSeconds; set { if (Set(ref _shortSeconds, value)) UpdateVisibleSongs(); } }
    public string MeasureStatus { get => _measureStatus; private set => Set(ref _measureStatus, value); }

    private bool IsHidden(SongItem s) => HideShort && SongExporter.IsShort(
        s.Seconds is double t ? new LoopInfo(LoopKind.Ends, 0, 0, t) : LoopInfo.NotFound, (double)ShortSeconds);

    private void UpdateVisibleSongs()
    {
        var keep = SelectedSong;
        var show = Songs.Where(s => !IsHidden(s)).ToList();
        int hidden = Songs.Count - show.Count;
        if (_measureCancel == null) MeasureStatus = hidden > 0 ? $"{hidden} short tracks hidden." : "";
        if (show.SequenceEqual(VisibleSongs)) return;
        // Change the list item by item: clearing it would also clear the selection.
        for (int i = VisibleSongs.Count - 1; i >= 0; i--)
            if (!show.Contains(VisibleSongs[i])) VisibleSongs.RemoveAt(i);
        for (int i = 0; i < show.Count; i++)
            if (i >= VisibleSongs.Count || VisibleSongs[i] != show[i]) VisibleSongs.Insert(i, show[i]);
        if (keep != null && !show.Contains(keep)) SelectedSong = show.FirstOrDefault();
    }

    /// <summary>Find each song's length in the background (a second or so each, a few at a time).</summary>
    private void MeasureSongs()
    {
        if (_nsf == null || _measureCancel != null) return;
        var todo = Songs.Where(s => !s.Measured).ToList();
        if (todo.Count == 0) return;
        var nsf = _nsf;
        bool pal = Pal;
        var cancel = _measureCancel = new CancellationTokenSource();
        int done = 0;
        MeasureStatus = $"Measuring song lengths: 0 of {todo.Count}...";
        Task.Run(() =>
        {
            var options = new ParallelOptions { CancellationToken = cancel.Token, MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount - 1) };
            try
            {
                Parallel.ForEach(todo, options, song =>
                {
                    double? t;
                    try { t = SongExporter.MeasureSeconds(nsf, song.Index, pal); }
                    catch (Exception) { t = null; }
                    Dispatcher.UIThread.Post(() =>
                    {
                        if (cancel.IsCancellationRequested) return;
                        song.Seconds = t;
                        song.Measured = true;
                        MeasureStatus = $"Measuring song lengths: {++done} of {todo.Count}...";
                        UpdateVisibleSongs();
                    });
                });
            }
            catch (OperationCanceledException) { }
        }).ContinueWith(_ => Dispatcher.UIThread.Post(() =>
        {
            if (_measureCancel != cancel) return;
            _measureCancel = null;
            cancel.Dispose();
            MeasureStatus = "";
            UpdateVisibleSongs();
        }));
    }

    private void StopMeasuring()
    {
        _measureCancel?.Cancel();
        _measureCancel = null;
        MeasureStatus = "";
    }
    public ObservableCollection<ChannelRow> Channels { get; } = new();

    public string NsfPath { get => _nsfPath; private set => Set(ref _nsfPath, value); }
    public string Info { get => _info; private set => Set(ref _info, value); }
    public bool HasFile => _nsf != null;

    public SongItem? SelectedSong { get => _selected; set { if (Set(ref _selected, value)) { if (Listening) StopListening(); Schedule(); } } }
    public decimal Seconds { get => _seconds; set { if (Set(ref _seconds, Math.Clamp(value, 5, 900))) Schedule(); } }
    public bool Pal { get => _pal; set { if (Set(ref _pal, value)) Schedule(); } }
    public bool DetectLoop
    {
        get => _detectLoop;
        set { if (Set(ref _detectLoop, value)) { OnPropertyChanged(nameof(LengthLabel)); Schedule(); } }
    }
    public decimal MidiLoops { get => _midiLoops; set { if (Set(ref _midiLoops, Math.Clamp(value, 1, 4))) Schedule(); } }
    public string LengthLabel => DetectLoop ? "Length if no loop is found (seconds)" : "Length (seconds)";

    // Score detail.
    public static string[] DetailChoices { get; } = { "Readable", "Balanced", "Detailed", "Custom" };
    public int Detail
    {
        get => _detail;
        set
        {
            if (!Set(ref _detail, value) || value == 3) return;
            var o = value switch { 0 => NotationOptions.Readable, 2 => NotationOptions.Detailed, _ => NotationOptions.Balanced };
            _applyingPreset = true;
            GraceNotes = o.GraceNotes;
            Articulations = o.Articulations;
            Dynamics = o.DynamicsWindow;
            ArpeggioLastNote = value == 0;
            TrillMarks = value != 2;
            _applyingPreset = false;
            Schedule();
        }
    }
    public bool GraceNotes { get => _grace; set => SetDetail(ref _grace, value); }
    public bool Articulations { get => _articulations; set => SetDetail(ref _articulations, value); }
    public double Dynamics { get => _dynamics; set => SetDetail(ref _dynamics, Math.Round(value)); }
    public bool ArpeggioLastNote { get => _arpeggioLast; set => SetDetail(ref _arpeggioLast, value); }
    public bool TrillMarks { get => _trills; set => SetDetail(ref _trills, value); }
    public bool AutoGrandStaff { get => _autoGrand; set { if (Set(ref _autoGrand, value)) Schedule(); } }
    /// <summary>Where a grand staff splits: index into <see cref="SplitChoices"/>.</summary>
    public int SplitAt { get => _splitAt; set { if (Set(ref _splitAt, value)) Schedule(); } }
    public static string[] SplitChoices { get; } = { "G3", "A3", "B3", "C4 (middle C)", "D4", "E4" };
    private static readonly int[] SplitKeys = { 55, 57, 59, 60, 62, 64 };
    /// <summary>Notes near the split stay on the staff the line is on.</summary>
    public bool KeepRunsTogether { get => _keepRunsTogether; set { if (Set(ref _keepRunsTogether, value)) Schedule(); } }
    public bool Triplets { get => _triplets; set { if (Set(ref _triplets, value)) Schedule(); } }
    public bool Swing { get => _swing; set { if (Set(ref _swing, value)) Schedule(); } }
    public bool Slips { get => _slips; set { if (Set(ref _slips, value)) Schedule(); } }

    private void SetDetail<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (!Set(ref field, value, name)) return;
        OnPropertyChanged(nameof(DynamicsText));
        if (!_applyingPreset) { _detail = 3; OnPropertyChanged(nameof(Detail)); Schedule(); }
    }

    public string DynamicsText => Dynamics == 0 ? "off" : Dynamics == 1 ? "every change" : $"smoothed over {Dynamics} notes";

    // Rhythm grid.
    public bool AutoGrid { get => _autoGrid; set { if (Set(ref _autoGrid, value)) Schedule(); } }
    /// <summary>
    /// The grid step in frames. While AutoGrid is on it shows what was detected; typing a
    /// value (or picking a suggestion) turns AutoGrid off and forces that step.
    /// </summary>
    public decimal GridFrames
    {
        get => _gridFrames;
        set
        {
            if (!Set(ref _gridFrames, value) || _showingDetected) return;
            if (AutoGrid) { _autoGrid = false; OnPropertyChanged(nameof(AutoGrid)); }
            Schedule();
        }
    }
    private bool _showingDetected;

    /// <summary>Other grid steps worth trying, with how well they fit.</summary>
    public ObservableCollection<StepSuggestion> Suggestions { get; } = new();

    public void UseStep(double frames) => GridFrames = Math.Round((decimal)frames, 3);
    public static string[] UnitsPerBeatChoices { get; } = { "Auto", "1 (quarter)", "2 (eighth)", "4 (sixteenth)", "8 (32nd)" };
    public int UnitsPerBeat { get => _unitsPerBeat; set { if (Set(ref _unitsPerBeat, value)) Schedule(); } }
    public static string[] BeatChoices { get; } = { "Auto", "2/4", "3/4", "4/4", "5/4", "6/4", "7/4", "6/8", "9/8", "12/8" };
    private static readonly (int beats, int type)[] Meters = { (0, 4), (2, 4), (3, 4), (4, 4), (5, 4), (6, 4), (7, 4), (6, 8), (9, 8), (12, 8) };
    public int Beats { get => _beats; set { if (Set(ref _beats, value)) Schedule(); } }
    public bool AutoBarOffset { get => _autoBarOffset; set { if (Set(ref _autoBarOffset, value)) Schedule(); } }
    /// <summary>Where bars start, in steps. Shows the detected value until the user changes it.</summary>
    public decimal BarOffset
    {
        get => _barOffset;
        set
        {
            if (!Set(ref _barOffset, value) || _showingDetected) return;
            if (AutoBarOffset) { _autoBarOffset = false; OnPropertyChanged(nameof(AutoBarOffset)); }
            Schedule();
        }
    }

    public bool HasSuggestions => Suggestions.Count > 0;

    /// <summary>Go back to detecting the step, steps per beat, time signature and bar lines.</summary>
    public void ResetGrid()
    {
        _autoGrid = true; _autoBarOffset = true; _unitsPerBeat = 0; _beats = 0;
        OnPropertyChanged(nameof(AutoGrid)); OnPropertyChanged(nameof(UnitsPerBeat)); OnPropertyChanged(nameof(Beats));
        Schedule();
    }

    // MIDI.
    public bool PitchBend { get => _bend; set => Set(ref _bend, value); }
    public bool Expression { get => _expression; set => Set(ref _expression, value); }
    private bool _tonalDrums = true;
    /// <summary>Move kicks and toms played on the triangle or pulses to the drum part (needs the song played again).</summary>
    public bool TonalDrums { get => _tonalDrums; set { if (Set(ref _tonalDrums, value)) Schedule(); } }

    // Output.
    public string OutputFolder { get => _outputFolder; set => Set(ref _outputFolder, value); }
    public bool WriteMidi { get => _writeMidi; set => Set(ref _writeMidi, value); }
    public bool WriteMusicXml { get => _writeXml; set => Set(ref _writeXml, value); }
    public bool WriteQuantizedMidi { get => _writeQMidi; set => Set(ref _writeQMidi, value); }
    /// <summary>Also write each part of the score as its own file.</summary>
    public bool WritePartFiles { get => _writePartFiles; set => Set(ref _writePartFiles, value); }

    /// <summary>Export only this channel; if it already is the only one, export them all again.</summary>
    public void SoloChannel(ChannelRow row)
    {
        bool alreadyAlone = Channels.All(c => (c == row) == c.InSheet && (c == row) == c.InMidi);
        foreach (var c in Channels)
        {
            c.InMidi = alreadyAlone || c == row;
            c.InSheet = alreadyAlone || c == row;
        }
    }

    /// <summary>Every channel back into both outputs.</summary>
    public void AllChannels()
    {
        foreach (var c in Channels) { c.InMidi = true; c.InSheet = true; }
    }

    public string Detected { get => _detected; private set => Set(ref _detected, value); }
    public string Status { get => _status; set => Set(ref _status, value); }
    public bool Busy { get => _busy; private set => Set(ref _busy, value); }
    private CancellationTokenSource? _exportCancel;
    /// <summary>True while songs are being exported; the export button becomes a cancel button.</summary>
    public bool Exporting => _exportCancel != null;
    public string ExportButtonText => Exporting ? "Cancel export" : "Export checked songs";

    /// <summary>Stop the export after the song being written now.</summary>
    public void CancelExport()
    {
        if (_exportCancel is not { IsCancellationRequested: false } c) return;
        c.Cancel();
        Status = "Cancelling after this song...";
    }
    /// <summary>The selected song as it will be exported, for the piano roll.</summary>
    public SongAnalysis? Analysis { get => _analysis; private set => Set(ref _analysis, value); }
    public string? LastScorePath { get; private set; }

    public void Open(string path)
    {
        if (Listening) StopListening();
        try { _nsf = NsfFile.Load(path); }
        catch (Exception e) { Status = $"Can't read {Path.GetFileName(path)}: {e.Message}"; return; }

        NsfPath = path;
        var n = _nsf;
        string chips = n.Chips == ExpansionChips.None ? "2A03" : $"2A03 + {n.Chips}";
        Info = string.Join("   ·   ", new[] { n.Title, n.Artist, n.Copyright }.Where(x => x.Length > 0 && x != "<?>").Append($"{n.TotalSongs} songs").Append(chips));
        if (OutputFolder.Length == 0) OutputFolder = Path.GetDirectoryName(Path.GetFullPath(path)) ?? "";
        _cached = null; _cachedKey = null;
        Channels.Clear();
        StopMeasuring();
        Songs.Clear();
        for (int i = 0; i < n.TotalSongs; i++) Songs.Add(new SongItem { Index = i });
        VisibleSongs.Clear();
        foreach (var s in Songs) VisibleSongs.Add(s);
        if (HideShort) MeasureSongs();
        OnPropertyChanged(nameof(HasFile));
        SelectedSong = Songs.Count > 0 ? Songs[Math.Clamp(n.StartingSong - 1, 0, Songs.Count - 1)] : null;
        Status = $"Opened {Path.GetFileName(path)}.";
    }

    public void SelectAll(bool on) { foreach (var s in VisibleSongs) s.IsChecked = on; }

    private void Schedule() { _debounce.Stop(); _debounce.Start(); }

    private void ChannelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ChannelRow.InSheet) or nameof(ChannelRow.Staff)) Schedule();
    }

    public ExportSettings BuildSettings()
    {
        var s = new ExportSettings
        {
            Seconds = (double)Seconds,
            DetectLoop = DetectLoop,
            MidiLoops = (int)MidiLoops,
            Pal = Pal,
            Midi = new ConversionOptions
            {
                PitchBend = PitchBend,
                Expression = Expression,
                TonalDrums = TonalDrums,
                ExcludeChannels = Channels.Where(c => !c.InMidi).Select(c => c.Name).ToHashSet(),
            },
            Sheet = new Quantizer.Options
            {
                UnitFrames = AutoGrid ? null : (double)GridFrames,
                UnitsPerQuarter = UnitsPerBeat == 0 ? null : new[] { 0, 1, 2, 4, 8 }[UnitsPerBeat],
                BeatsPerBar = Beats == 0 ? null : Meters[Beats].beats,
                BeatType = Meters[Beats].type,
                BarPhase = AutoBarOffset ? null : (int)BarOffset,
                Arpeggios = ArpeggioLastNote ? ArpeggioStyle.LastNote : ArpeggioStyle.Chord,
                Trills = TrillMarks,
                Triplets = Triplets,
                Swing = Swing,
                Slips = Slips,
            },
            Notation = new NotationOptions
            {
                GraceNotes = GraceNotes,
                Articulations = Articulations,
                DynamicsWindow = (int)Dynamics,
                AutoGrandStaff = AutoGrandStaff,
                GrandStaffSplit = SplitKeys[Math.Clamp(SplitAt, 0, SplitKeys.Length - 1)],
                GrandStaffBand = KeepRunsTogether ? 4 : 0,
            },
            WriteMidi = WriteMidi,
            WriteMusicXml = WriteMusicXml,
            WriteQuantizedMidi = WriteQuantizedMidi,
            WritePartFiles = WritePartFiles && WriteMusicXml,
        };
        foreach (var c in Channels)
        {
            if (!c.InSheet) s.SheetExclude.Add(c.Name);
            if (c.Staff != 0) s.Staves[c.Name] = (StaffMode)c.Staff;
        }
        return s;
    }

    /// <summary>Re-run the selected song with the current settings, off the UI thread.</summary>
    private void Refresh()
    {
        if (_nsf == null || SelectedSong == null) return;
        var nsf = _nsf;
        int song = SelectedSong.Index;
        var settings = BuildSettings();
        var key = EmulationKey(song, settings);
        var cached = _cachedKey == key ? _cached : null;
        int version = ++_version;
        Busy = true;
        Status = cached == null ? $"Playing song {song + 1}..." : "Updating the score...";

        Task.Run(() =>
        {
            var a = cached == null ? SongExporter.Analyze(nsf, song, settings) : SongExporter.Requantize(nsf, cached, settings);
            return a;
        }).ContinueWith(t => Dispatcher.UIThread.Post(() =>
        {
            if (version != _version) return;
            Busy = false;
            if (t.Exception != null) { Status = "Analysis failed: " + t.Exception.GetBaseException().Message; return; }
            var a = t.Result;
            _cached = a; _cachedKey = key;
            UpdateChannels(a, settings);
            Analysis = a;
            var q = a.Sheet;
            _showingDetected = true;
            if (AutoGrid) GridFrames = Math.Round((decimal)q.Grid.StepFrames, 3);
            // In grid steps (a grid with triplets counts finer units inside).
            int stepsPerBar = q.Grid.UnitsPerBar / q.Grid.StraightStep;
            if (AutoBarOffset) BarOffset = ((q.Grid.BarPhase / q.Grid.StraightStep % stepsPerBar) + stepsPerBar) % stepsPerBar;
            _showingDetected = false;
            if (AutoGrid)
            {
                // Suggestions only make sense against a detected step; keep them while the user tries one.
                Suggestions.Clear();
                foreach (var (frames, fit) in q.Grid.Alternatives.Take(4))
                    if (Math.Abs(frames - q.Grid.StepFrames) > 0.01)
                        Suggestions.Add(new StepSuggestion(frames, fit, this));
                OnPropertyChanged(nameof(HasSuggestions));
            }
            var tempo = SongExporter.TempoChanges(q);
            string bpm = tempo == null
                ? $"{q.Grid.BeatBpm:F1} BPM"
                : $"{q.Grid.Sections.Select(x => q.Grid.BeatBpmAt(x.FromUnit)).Min():F0}-{q.Grid.Sections.Select(x => q.Grid.BeatBpmAt(x.FromUnit)).Max():F0} BPM";
            Detected = $"{bpm}{(q.Grid.IsCompound ? " (dotted quarter)" : "")}   ·   {q.Grid.Meter}   ·   key {SongExporter.KeyName(q.KeyFifths, q.KeyIsMinor)}   ·   " +
                       $"grid step {q.Grid.StepFrames:F2} frames{(tempo != null ? " at the start" : "")} (1/{q.Grid.StraightUnitsPerQuarter * 4} note)" +
                       (q.Grid.HasTriplets ? $"   ·   triplets in {q.Grid.TripletBeats.Count} beats" : "") +
                       (q.Grid.HasSwing ? $"   ·   swing {q.Grid.SwingNoteName}s (late note at {q.Grid.SwingRatio:P0} of the pair)" : "") +
                       (q.Grid.HasSlips ? $"   ·   follows {q.Grid.SlipCount} timing slips" : "") + $"   ·   fit {q.Grid.Fit:P0}" +
                       (q.Grid.Fit < 0.85 ? "   ·   poor fit: try another grid step (right-hand panel)" : "") +
                       (tempo != null ? $"\nTempo changes {q.Grid.Sections.Count - 1} times: {tempo}" : "") +
                       (settings.DetectLoop ? "\n" + LoopText(a) : "");
            Status = $"Song {song + 1} ready.";
        }));
    }

    private static string LoopText(SongAnalysis a)
    {
        var q = a.Sheet;
        string where = a.Loop.Kind switch
        {
            LoopKind.Loops => $"Loops after a {a.Loop.StartSeconds:F1} s intro; one pass of the loop is {a.Loop.LengthSeconds:F1} s",
            LoopKind.Ends => $"Ends at {a.Loop.EndSeconds:F1} s",
            _ => "No loop found in 10 minutes; using the length on the left",
        };
        string score = q.RepeatStartUnit is int rs && q.RepeatEndUnit is int re
            ? $"score repeats bars {q.BarNumber(rs)} to {q.BarNumber(re - 1)}" +
              (RepeatMarks.ShortLastBar(q) is { } sb ? $" (the loop isn't whole bars, so the last bar is {sb.Beats}/{sb.BeatType})" : "")
            : q.EndText != null ? $"score ends with \"{q.EndText}\" (the loop is shorter than a bar)" : "";
        return $"{where}   ·   MIDI is {a.MidiEnd:F1} s" + (score.Length > 0 ? "   ·   " + score : "");
    }

    private void UpdateChannels(SongAnalysis a, ExportSettings settings)
    {
        var names = a.Notes.Tonal.Where(t => t.Notes.Count > 0).Select(t => (t.Name, Drums: false, Count: t.Notes.Count))
            .Concat(a.Notes.Drums.Where(d => d.Hits.Count > 0).Select(d => (d.Name, Drums: true, Count: d.Hits.Count)))
            .ToList();

        // Keep the user's choices when the set of channels is the same.
        if (!Channels.Select(c => c.Name).SequenceEqual(names.Select(n => n.Name)))
        {
            foreach (var c in Channels) c.PropertyChanged -= ChannelChanged;
            Channels.Clear();
            int i = 0;
            foreach (var n in names)
            {
                var row = new ChannelRow { Name = n.Name, IsDrums = n.Drums, Color = Palette[i++ % Palette.Length], Owner = this };
                row.PropertyChanged += ChannelChanged;
                Channels.Add(row);
            }
        }
        foreach (var row in Channels)
        {
            var n = names.First(x => x.Name == row.Name);
            var part = a.Sheet.Parts.FirstOrDefault(p => p.Name == row.Name);
            string staff = part == null || row.IsDrums ? "" :
                "   ·   " + MusicXmlWriter.ResolveStaff(part, settings.Notation.AutoGrandStaff) switch
                {
                    StaffMode.Grand => "grand staff",
                    StaffMode.Treble8va => "treble 8va",
                    StaffMode.Bass => "bass clef",
                    StaffMode.Bass8vb => "bass 8vb",
                    _ => "treble clef",
                };
            row.Info = $"{n.Count} {(n.Drums ? "hits" : "notes")}{staff}";
        }
    }

    public IBrush ColorOf(string name) => Channels.FirstOrDefault(c => c.Name == name)?.Color ?? Palette[0];

    /// <summary>Export the checked songs. Returns the files written.</summary>
    public async Task<List<string>> ExportAsync()
    {
        var written = new List<string>();
        if (_nsf == null) return written;
        var nsf = _nsf;
        var settings = BuildSettings();
        var songs = VisibleSongs.Where(s => s.IsChecked).Select(s => s.Index).ToList();
        if (songs.Count == 0 && SelectedSong != null) songs.Add(SelectedSong.Index);
        string folder = OutputFolder;
        string baseName = Path.GetFileNameWithoutExtension(NsfPath);
        var cached = _cached;
        var cachedKey = _cachedKey;
        if (_exportCancel != null) return written;
        var cancel = _exportCancel = new CancellationTokenSource();
        OnPropertyChanged(nameof(Exporting));
        OnPropertyChanged(nameof(ExportButtonText));
        Busy = true;
        int done = 0;
        try
        {
            Directory.CreateDirectory(folder);
            for (int i = 0; i < songs.Count; i++)
            {
                if (cancel.IsCancellationRequested) break;
                int s = songs[i];
                Status = $"Exporting song {s + 1} ({i + 1} of {songs.Count})...";
                var files = await Task.Run(() =>
                {
                    var a = cached != null && cachedKey == EmulationKey(s, settings)
                        ? SongExporter.Requantize(nsf, cached, settings)
                        : SongExporter.Analyze(nsf, s, settings);
                    return SongExporter.Export(nsf, a, Path.Combine(folder, $"{baseName} - {s + 1:D2}"), settings);
                });
                written.AddRange(files);
                if (SelectedSong?.Index == s) LastScorePath = files.FirstOrDefault(f => f.EndsWith(".musicxml"));
                done++;
            }
            Status = cancel.IsCancellationRequested
                ? $"Cancelled: exported {done} of {songs.Count} songs ({written.Count} files) to {folder}."
                : $"Wrote {written.Count} files to {folder}.";
        }
        catch (Exception e) { Status = "Export failed: " + e.Message; }
        finally
        {
            Busy = false;
            _exportCancel = null;
            cancel.Dispose();
            OnPropertyChanged(nameof(Exporting));
            OnPropertyChanged(nameof(ExportButtonText));
        }
        return written;
    }

    /// <summary>Write the selected song's score to a temp file, for opening in a notation app.</summary>
    public string? WriteTempScore()
    {
        if (_nsf == null || Analysis == null) return null;
        string path = Path.Combine(Path.GetTempPath(), $"{Path.GetFileNameWithoutExtension(NsfPath)} - {Analysis.Song + 1:D2} (preview).musicxml");
        MusicXmlWriter.Write(Analysis.Sheet, path, BuildSettings().Notation);
        return path;
    }

    // Listening.
    private readonly WavPlayer _player = new();
    private CancellationTokenSource? _renderCancel;
    private DispatcherTimer? _playTimer;
    private double _listenProgress;
    private string _listenText = "";

    /// <summary>True while the preview is being rendered or played; the Listen button then cancels or stops it.</summary>
    public bool Listening => _renderCancel != null || _playTimer != null;
    public string ListenButtonText => _renderCancel != null ? "Cancel" : _playTimer != null ? "Stop" : "Listen";
    /// <summary>Rendering, then playback, progress in percent.</summary>
    public double ListenProgress { get => _listenProgress; private set => Set(ref _listenProgress, value); }
    public string ListenText { get => _listenText; private set => Set(ref _listenText, value); }

    private void ListenChanged()
    {
        OnPropertyChanged(nameof(Listening));
        OnPropertyChanged(nameof(ListenButtonText));
    }

    /// <summary>
    /// The Listen button: render the selected song in memory (showing progress), then play it.
    /// Pressing it again while rendering cancels; while playing, stops.
    /// </summary>
    public async Task ListenAsync()
    {
        if (_renderCancel != null) { _renderCancel.Cancel(); return; }
        if (_playTimer != null) { StopListening(); return; }
        if (Analysis == null) return;
        var analysis = Analysis;
        const int rate = 44100;
        var cancel = _renderCancel = new CancellationTokenSource();
        ListenProgress = 0;
        ListenText = "Rendering 0%";
        ListenChanged();
        var progress = new Progress<double>(f =>
        {
            if (_renderCancel != cancel) return;
            ListenProgress = f * 100;
            ListenText = $"Rendering {f * 100:F0}%";
        });
        byte[]? wav = null;
        try
        {
            wav = await Task.Run(() => PreviewSynth.ToWav(
                PreviewSynth.Render(analysis.Log, rate, analysis.MidiEnd, progress, cancel.Token), rate));
        }
        catch (OperationCanceledException) { ListenText = ""; }
        catch (Exception e) { ListenText = ""; Status = "Preview failed: " + e.Message; }
        finally
        {
            _renderCancel = null;
            cancel.Dispose();
            ListenChanged();
        }
        if (wav == null) return;

        var length = TimeSpan.FromSeconds((wav.Length - 44) / 2.0 / rate);
        if (!WavPlayer.Supported)
        {
            // No built-in player here: fall back to a temp file in the default audio app.
            string path = Path.Combine(Path.GetTempPath(), $"{Path.GetFileNameWithoutExtension(NsfPath)} - {analysis.Song + 1:D2} (preview).wav");
            File.WriteAllBytes(path, wav);
            ListenText = "";
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path) { UseShellExecute = true }); }
            catch (Exception e) { Status = $"Couldn't open {Path.GetFileName(path)}: {e.Message}"; }
            return;
        }
        try { _player.Play(wav, length); }
        catch (Exception e) { ListenText = ""; Status = e.Message; return; }
        string total = Clock(length);
        _playTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        _playTimer.Tick += (_, _) =>
        {
            if (!_player.Playing) { StopListening(); return; }
            ListenProgress = _player.Position / length * 100;
            ListenText = $"Song {analysis.Song + 1}: {Clock(_player.Position)} / {total}";
        };
        _playTimer.Start();
        ListenProgress = 0;
        ListenText = $"Song {analysis.Song + 1}: 0:00 / {total}";
        ListenChanged();
    }

    /// <summary>Stop the preview (rendering or playing).</summary>
    public void StopListening()
    {
        _renderCancel?.Cancel();
        _player.Stop();
        if (_playTimer != null) { _playTimer.Stop(); _playTimer = null; }
        ListenText = "";
        ListenProgress = 0;
        ListenChanged();
    }

    private static string Clock(TimeSpan t) => $"{(int)t.TotalMinutes}:{t.Seconds:D2}";
}
