using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Diagnostics;
using System.Text.RegularExpressions;
using System.Windows.Forms;

// One track on a timeline that starts at 0. The clip can be slid along it and trimmed at either end;
// whatever is left of 0 is cut off, and a gap between 0 and the clip is silence.
class WaveView : Control {
    public float[] Peaks;
    public double Length, Start, End; // times within the audio file; Start and End are the trim handles
    public double Pos; // where the file's beginning sits on the timeline
    public double From { get { return Math.Max(Start, -Pos); } } // first time in the file that is heard
    public double Span, View; // seconds across the full width; time at the left edge
    public double Head = -1, Mark = -1; // where the bar is drawn; where it was last put
    public double FadeIn, FadeOut; // seconds, drawn as ramps
    public bool Locked; // no handles, for the original
    public event Action Changed, SeekStart, SeekEnd, Scrolled;
    public event Action<double, int> Zoom; // factor, mouse x
    enum Mode { None, StartHandle, EndHandle, Audio, Seek, Scroll }
    Mode mode;
    int downX;
    double downPos, downView;
    const int Edge = 8; // room for the handles at both sides
    const int Ruler = 18;
    const double MaxSilence = 30;

    public WaveView() { DoubleBuffered = true; ResizeRedraw = true; SetStyle(ControlStyles.Selectable, true); }

    float Plot { get { return Math.Max(1, Width - 2 * Edge); } }
    float X(double seconds) { return Edge + (float)((seconds - View) / Span) * Plot; }
    double T(int x) { return View + (x - Edge) * Span / Plot; }

    void ClampView() {
        View = Math.Max(0, Math.Min(View, Math.Max(0, Math.Max(Length, Pos + End) - Span)));
    }
    public void ZoomTo(double span, int x) {
        double at = T(x);
        Span = span;
        View = at - (x - Edge) * Span / Plot;
        ClampView();
        Invalidate();
    }
    public void ShowRange(double view, double span) { View = view; Span = span; Invalidate(); }

    protected override void OnPaint(PaintEventArgs e) {
        var g = e.Graphics;
        g.Clear(Theme.Card);
        if (Peaks == null || Span <= 0 || Width <= 2 * Edge) return;
        float left = X(Pos + From), right = X(Pos + End), middle = Ruler + (Height - Ruler) / 2f;

        double step = 0.01;
        foreach (var s in new[] { 0.05, 0.1, 0.25, 0.5, 1, 2, 5, 10, 15, 30, 60, 120, 300 }) {
            if (step * Plot / Span >= 60) break;
            step = s;
        }
        using (var tickPen = new Pen(Color.FromArgb(90, Theme.Fore)))
        using (var text = new SolidBrush(Theme.Fore))
        using (var small = new Font(Font.FontFamily, 7f))
            for (double t = Math.Ceiling(View / step) * step; t <= View + Span; t += step) {
                g.DrawLine(tickPen, X(t), 0, X(t), Ruler);
                g.DrawString(Math.Round(t, 2).ToString("0.##", CultureInfo.InvariantCulture) + "s", small, text, X(t) + 1, 2);
            }

        // The clip itself, as a block that moves with its audio
        if (!Locked)
            using (var block = new SolidBrush(Color.FromArgb(40, Theme.Accent)))
                g.FillRectangle(block, Math.Max(Edge, left), Ruler, Math.Max(0, Math.Min(Width - Edge, right) - Math.Max(Edge, left)), Height - Ruler);
        using (var kept = new Pen(Theme.Accent))
        using (var dropped = new Pen(Color.FromArgb(90, Theme.Fore)))
            for (int x = Edge; x < Width - Edge; x++) {
                double at = T(x) - Pos, to = T(x + 1) - Pos;
                if (at < 0 || at >= Length) continue;
                int i = (int)(at / Length * Peaks.Length), last = (int)Math.Min(Peaks.Length - 1, to / Length * Peaks.Length);
                float peak = Peaks[i];
                for (i++; i <= last; i++) peak = Math.Max(peak, Peaks[i]);
                float h = Math.Max(1, peak * ((Height - Ruler) / 2f - 4));
                g.DrawLine(x >= left && x <= right ? kept : dropped, x, middle - h, x, middle + h);
            }
        using (var ramp = new Pen(Theme.Fore, 2)) {
            if (FadeIn > 0) g.DrawLine(ramp, left, Height - 1, Math.Min(right, X(Pos + From + FadeIn)), Ruler);
            if (FadeOut > 0) g.DrawLine(ramp, Math.Max(left, X(Pos + End - FadeOut)), Ruler, right, Height - 1);
        }
        if (!Locked)
            using (var b = new SolidBrush(Theme.Fore))
                foreach (var x in new[] { left, right }) {
                    g.FillRectangle(b, x - 1, Ruler, 2, Height - Ruler);
                    g.FillRectangle(b, x - 6, Ruler, 12, 18);
                    g.FillRectangle(b, x - 6, Height - 18, 12, 18);
                }
        if (Head >= 0) {
            float h = X(Head);
            using (var line = new Pen(Color.Orange, 2)) g.DrawLine(line, h, 0, h, Height);
            using (var b = new SolidBrush(Color.Orange))
                g.FillPolygon(b, new[] { new PointF(h - 7, 0), new PointF(h + 7, 0), new PointF(h, 12) });
        }
    }

    Mode Under(int x, int y) {
        if (y < Ruler) return Mode.Seek;
        float toStart = Math.Abs(x - X(Pos + From)), toEnd = Math.Abs(x - X(Pos + End));
        if (!Locked && Math.Min(toStart, toEnd) <= 8) return toStart <= toEnd ? Mode.StartHandle : Mode.EndHandle;
        if (Head >= 0 && Math.Abs(x - X(Head)) <= 5) return Mode.Seek;
        return Locked ? Mode.Seek : Mode.Audio;
    }

    protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); Focus(); }

    protected override void OnMouseWheel(MouseEventArgs e) {
        base.OnMouseWheel(e);
        if (Span <= 0 || mode != Mode.None) return;
        if ((ModifierKeys & Keys.Shift) != 0) {
            View -= Math.Sign(e.Delta) * Span / 10;
            ClampView();
            Invalidate();
        }
        else if (Zoom != null) Zoom(e.Delta > 0 ? 0.8 : 1.25, e.X);
    }

    protected override void OnMouseDown(MouseEventArgs e) {
        base.OnMouseDown(e);
        if (Length <= 0 || Span <= 0 || mode != Mode.None) return;
        downX = e.X; downPos = Pos; downView = View;
        if (e.Button != MouseButtons.Left) { mode = Mode.Scroll; return; }
        mode = Under(e.X, e.Y);
        if (mode == Mode.Seek && SeekStart != null) SeekStart();
        if (mode != Mode.Audio) Drag(e.X);
    }
    protected override void OnMouseMove(MouseEventArgs e) {
        base.OnMouseMove(e);
        if (mode != Mode.None) { Drag(e.X); return; }
        var over = Under(e.X, e.Y);
        Cursor = over == Mode.Audio ? Cursors.Hand : over == Mode.Seek ? Cursors.Default : Cursors.SizeWE;
    }
    protected override void OnMouseUp(MouseEventArgs e) {
        base.OnMouseUp(e);
        var was = mode;
        mode = Mode.None;
        if (was == Mode.Seek && SeekEnd != null) SeekEnd();
    }

    void Drag(int x) {
        double moved = (x - downX) * Span / Plot, at = T(x);
        if (mode == Mode.Scroll) { View = downView - moved; ClampView(); if (Scrolled != null) Scrolled(); }
        else if (mode == Mode.Seek) Mark = Head = Math.Max(0, Math.Min(Locked ? Length : Pos + End, at));
        else if (mode == Mode.StartHandle) Start = Math.Max(Math.Max(0, -Pos), Math.Min(at - Pos, End - 0.05));
        else if (mode == Mode.EndHandle) End = Math.Min(Length, Math.Max(at - Pos, From + 0.05));
        else if (mode == Mode.Audio) {
            // Slides the whole clip. The timeline stays where it is.
            double pos = Math.Max(0.05 - End, Math.Min(MaxSilence - Start, downPos + moved));
            if (Math.Abs(pos + Start) < 4 * Span / Plot) pos = -Start; // snaps to 0
            Pos = pos;
            Mark = -1;
        }
        Invalidate();
        if (mode != Mode.Scroll && mode != Mode.Seek && Changed != null) Changed();
    }
}

// One file in the bulk assign window
class BulkRow {
    public string File, How;
    public Track Target;
    public List<KeyValuePair<Track, double>> Close;
}

// Right-click and Menu lists in the app's colors
class MenuColors : ToolStripProfessionalRenderer {
    protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e) {
        using (var b = new SolidBrush(Theme.Field)) e.Graphics.FillRectangle(b, e.AffectedBounds);
    }
    protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e) {
        using (var b = new SolidBrush(e.Item.Selected ? Theme.Accent : Theme.Field)) e.Graphics.FillRectangle(b, new Rectangle(Point.Empty, e.Item.Size));
    }
    protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e) {
        e.TextColor = e.Item.Selected ? Theme.On(Theme.Accent) : Theme.Fore;
        base.OnRenderItemText(e);
    }
}

// Saved projects, the replaced list, editing sounds and matching volume
partial class App {
    // "language:soundId" -> "start|end" in seconds, so each track has its own trim
    Dictionary<string, string> trims = new Dictionary<string, string>();
    // "language:soundId" -> "effect|fadeIn|fadeOut"
    Dictionary<string, string> edits = new Dictionary<string, string>();
    // Name, then ffmpeg filters. No spaces allowed: the chain is passed to ffmpeg as one argument.
    static readonly string[,] Effects = {
        { "None", "" },
        { "Deep voice", "aresample=48000,asetrate=38400,aresample=48000,atempo=1.25" },
        { "Chipmunk", "aresample=48000,asetrate=67200,aresample=48000,atempo=0.714286" },
        { "Demon", "aresample=48000,asetrate=33600,aresample=48000,atempo=1.428571,apad=pad_dur=0.3,aecho=0.8:0.8:30|55:0.5|0.35,volume=2.5,alimiter=limit=0.9" },
        { "Robot", "aresample=48000,afftfilt=real='hypot(re,im)*sin(0)':imag='hypot(re,im)*cos(0)':win_size=512:overlap=0.75,volume=2.5,alimiter=limit=0.9" },
        { "Whisper", "aresample=48000,afftfilt=real='hypot(re,im)*cos((random(0)*2-1)*2*3.14)':imag='hypot(re,im)*sin((random(1)*2-1)*2*3.14)':win_size=128:overlap=0.8" },
        { "Radio", "highpass=f=400,lowpass=f=3000,acompressor=threshold=0.1:ratio=6:makeup=2" },
        { "Megaphone", "highpass=f=500,lowpass=f=4000,volume=4,alimiter=limit=0.9" },
        { "Muffled", "lowpass=f=600" },
        { "Echo", "apad=pad_dur=0.6,aecho=0.8:0.8:200|400:0.4|0.2" },
        { "Cave", "apad=pad_dur=0.8,aecho=0.8:0.7:60|130|250:0.45|0.3|0.2" }
    };
    static void Put(Dictionary<string, string> d, string key, string value) { if (value == null) d.Remove(key); else d[key] = value; }
    // Effect name, fade in and fade out for a track; "None", 0, 0 when it has no edit
    void EditOf(string slot, out string effect, out double fadeIn, out double fadeOut) {
        effect = "None"; fadeIn = fadeOut = 0; string saved;
        if (!edits.TryGetValue(slot, out saved)) return;
        var v = saved.Split('|');
        effect = v[0]; Num(v[1], out fadeIn); Num(v[2], out fadeOut);
    }
    static string AutoFile { get { return Path.Combine(Data, "autosave.amm.json"); } }

    void InitExtras(Control top, Control bottom) {
        top.Controls.AddRange(new Control[] { Button("New project", NewProject), Button("Projects", OpenProject), Button("Save as", SaveAs), Button("Project info", ProjectInfo) });
        bottom.Controls.AddRange(new Control[] { Button("Edit...", EditSound), Button("Favorite", ToggleFavorite), Button("Favorites", () => Review(true)), Button("Replaced", ShowReplaced) });
        grid.KeyDown += (s, e) => { if (!e.Control && !e.Alt && e.KeyCode == Keys.F) { e.Handled = e.SuppressKeyPress = true; Safe(ToggleFavorite); } };
        top.Controls.Add(Button("Search all", SearchAll));
        filter.KeyDown += (s, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; Safe(SearchAll); } };
        grid.Columns.Add("w", "Where"); grid.Columns["w"].Visible = false;
        grid.KeyDown += (s, e) => { if (e.Control && e.KeyCode == Keys.Z) { e.Handled = true; if (e.Shift) Safe(Redo); else Safe(Undo); } };
        self = this;
        Declutter(top, bottom);
        // One button for everything that changes a line, to keep the bottom bar short
        var edit = Popup();
        Item(edit, "Edit audio...", EditSound); Item(edit, "Edit subtitle...", EditSubtitle);
        Item(edit, "Bulk assign...", () => BulkAssign(null));
        Button editButton = null;
        editButton = Button("Edit \u25BE", () => edit.Show(editButton, Point.Empty, ToolStripDropDownDirection.AboveRight));
        bottom.Controls.Add(editButton);
        InitStrings(top, bottom);
        var assign = bottom.Controls.Cast<Control>().First(c => c.Text == "Assign file...");
        bottom.Controls.SetChildIndex(editButton, bottom.Controls.GetChildIndex(assign) + 1);
#if DEV
        AddScreenshotButton(top);
#endif
        // Added last so the other column numbers don't change; shown second
        grid.Columns.Add("t", "Subtitle");
        grid.Columns["t"].DisplayIndex = 1; grid.Columns["t"].FillWeight = 140; grid.Columns["t"].Visible = false;
        AddPlaybackBar();
        AddProgressBar();
        var lengths = new Timer { Interval = 30 };
        lengths.Tick += (s, e) => FillLength();
        lengths.Start();
        // After the sort has finished, since the list may need filling again
        grid.Sorted += (s, e) => BeginInvoke(new Action(() => Safe(SortByLength)));
        FormClosing += (s, e) => { if (busy) e.Cancel = true; };
        Shown += (s, e) => Safe(() => {
            title = Text;
            try { StartProject(); }
            finally {
                install.CheckedChanged += (a, b) => Autosave();
                modName.TextChanged += (a, b) => Autosave();
            }
        });
    }

    string projectPath, notes = "", created = Now(), title;
    bool loading;
    static string Projects { get { return Path.Combine(Root, "Projects"); } }
    static string Now() { return DateTime.Now.ToString("yyyy-MM-dd HH:mm"); }
    static string ProjectName(string path) { return Regex.Replace(Path.GetFileName(path), @"\.amm(\.json)?$", "", RegexOptions.IgnoreCase); }
    static string InFolder(string name) { return Path.Combine(Projects, name, name + ".amm"); }
    static string Unused(string name) {
        var free = name;
        for (int i = 2; File.Exists(InFolder(free)) || File.Exists(Path.Combine(Projects, free + ".amm")); i++) free = name + " " + i;
        return InFolder(free);
    }

    // A project saved straight into Projects gets a folder of its own
    static string Foldered(string path) {
        if (!string.Equals(Path.GetDirectoryName(path), Projects, StringComparison.OrdinalIgnoreCase)) return path;
        var dest = InFolder(ProjectName(path));
        if (File.Exists(path)) {
            if (File.Exists(dest)) return path;
            Directory.CreateDirectory(Path.GetDirectoryName(dest));
            File.Move(path, dest);
        }
        return dest;
    }

    bool Muted(Track t) {
        var file = Picked(t);
        return file != null && Regex.IsMatch(Path.GetFileName(file), @"^mute( \d+)?\.wav$", RegexOptions.IgnoreCase);
    }

    // Muting is replacing with silence, so saving, building and undo all work on it as usual
    void Mute() {
        if (Selected().Count == 0) { status.Text = "Select the sounds to mute first."; return; }
        if (Selected().All(Muted)) { Clear(); return; } // unmute
        Directory.CreateDirectory(Temp);
        var file = Path.Combine(Temp, "mute.wav");
        const int rate = 48000, bytes = rate / 10 * 2; // 0.1 seconds, 16-bit mono
        using (var w = new BinaryWriter(File.Create(file))) {
            w.Write("RIFF".ToCharArray()); w.Write(36 + bytes); w.Write("WAVEfmt ".ToCharArray());
            w.Write(16); w.Write((short)1); w.Write((short)1); w.Write(rate); w.Write(rate * 2); w.Write((short)2); w.Write((short)16);
            w.Write("data".ToCharArray()); w.Write(bytes); w.Write(new byte[bytes]);
        }
        Assign(file);
    }

    // Copies a clip into the project's Audio folder and returns the copy. The file you picked is never changed.
    string Import(string file) {
        var dir = Path.Combine(Path.GetDirectoryName(projectPath), "Audio");
        var dest = Path.Combine(dir, Path.GetFileName(file));
        if (!File.Exists(file)) return File.Exists(dest) ? dest : file;
        if (string.Equals(Path.GetDirectoryName(file), dir, StringComparison.OrdinalIgnoreCase)) return file;
        Directory.CreateDirectory(dir);
        for (int i = 2; File.Exists(dest); i++) {
            if (File.ReadAllBytes(dest).SequenceEqual(File.ReadAllBytes(file))) return dest;
            dest = Path.Combine(dir, Path.GetFileNameWithoutExtension(file) + " " + i + Path.GetExtension(file));
        }
        File.Copy(file, dest);
        return dest;
    }

    // "language:soundId" -> extra dB for that sound
    Dictionary<string, string> gains = new Dictionary<string, string>();
    Stack<Action> undo = new Stack<Action>(), redo = new Stack<Action>();
    string lastPak;
    // Returns an action that puts the replacements back as they are now
    Action Snapshot() {
        var a = picks.ToDictionary(p => p.Key, p => new Dictionary<uint, string>(p.Value));
        var b = new Dictionary<string, string>(voicePicks);
        var c = new Dictionary<string, string>(trims);
        var d = new Dictionary<string, string>(gains);
        var e = new Dictionary<string, string>(edits);
        var f = new Dictionary<string, string>(subEdits);
        var g = new Dictionary<string, string>(heroNames);
        return () => { picks = a; voicePicks = b; trims = c; gains = d; edits = e; subEdits = f; heroNames = g; };
    }
    // Call before changing replacements, so Undo can put them back
    void Checkpoint() {
        undo.Push(Snapshot());
        redo.Clear(); // a new change replaces whatever was undone
        lastPak = null;
    }
    void Undo() { MoveHistory(undo, redo, "Nothing to undo."); }
    void Redo() { MoveHistory(redo, undo, "Nothing to redo."); }
    void MoveHistory(Stack<Action> from, Stack<Action> to, string none) {
        if (from.Count == 0) { status.Text = none; return; }
        to.Push(Snapshot());
        from.Pop()(); lastPak = null;
        Show_(); Autosave();
    }

    void SetGain() {
        var sel = Selected().Where(t => Picked(t) != null).ToList();
        if (sel.Count == 0) throw new Exception("Select tracks that have a replacement first.");
        string now; double start = 0;
        if (gains.TryGetValue(Slot(sel[0]), out now)) Num(now, out start);
        using (var f = new Form { Text = "Volume for " + sel.Count + " sound(s), in dB", ClientSize = new Size(300, 90), StartPosition = FormStartPosition.CenterParent, Font = Font }) {
            var box = new NumericUpDown { Left = 12, Top = 12, Width = 276, Minimum = -30, Maximum = 30, DecimalPlaces = 1, Value = (decimal)Math.Max(-30, Math.Min(30, start)) };
            var ok = new RoundButton { Text = "Save", Left = 198, Top = 48, Width = 90, Height = 32, DialogResult = DialogResult.OK };
            f.Controls.Add(box); f.Controls.Add(ok); f.AcceptButton = ok;
            Theme.Apply(f);
            if (f.ShowDialog(this) != DialogResult.OK) return;
            Checkpoint();
            foreach (var t in sel)
                if (box.Value == 0) gains.Remove(Slot(t)); else gains[Slot(t)] = box.Value.ToString(CultureInfo.InvariantCulture);
        }
        Show_(); Autosave();
    }

    // Zips the last built pak with install notes
    void Share() {
        if (lastPak == null || !File.Exists(lastPak)) throw new Exception("Build the mod first, then use Share export.");
        var notesFile = Path.Combine(Temp, "INSTALL.txt");
        File.WriteAllText(notesFile, "Copy the .pak into MarvelRivals\\MarvelGame\\Marvel\\Content\\Paks\\~mods\r\nClose the game first. Audio mods may also need a mod loader such as the Unmount Blocker.\r\n");
        var zip = Path.ChangeExtension(lastPak, ".zip");
        Func<string, string> ps = x => "'" + x.Replace("'", "''") + "'";
        Run(Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"),
            "-NoProfile -Command " + Q("$ErrorActionPreference='Stop'; Compress-Archive -LiteralPath " + ps(lastPak) + "," + ps(notesFile) + " -DestinationPath " + ps(zip) + " -Force"));
        Process.Start("explorer.exe", "/select," + Q(zip));
    }

    // Writes beside the file first, so a crash can't leave it half written. The previous copy is kept as .bak.
    static void WriteSafe(string path, string text) {
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        File.WriteAllText(path + ".tmp", text);
        if (!File.Exists(path)) { File.Move(path + ".tmp", path); return; }
        try { File.Replace(path + ".tmp", path, path + ".bak"); }
        // Drives that aren't NTFS (exFAT, FAT32) can't do that, so back up and copy over instead
        catch (Exception ex) {
            if (!(ex is IOException || ex is UnauthorizedAccessException || ex is PlatformNotSupportedException)) throw;
            if (File.Exists(path)) File.Copy(path, path + ".bak", true);
            File.Copy(path + ".tmp", path, true);
            File.Delete(path + ".tmp");
        }
    }

    // Paths inside the app's folder (or a project's) are saved relative to it, so a new drive letter doesn't break them
    static readonly string[] PathSettings = { "Project", "Ffmpeg", "Vgmstream", "XzoundWave", "RepakGui", "BnkSourceDir", "GamePaksDir" };
    static string Short(string path, string folder) {
        folder = folder.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        return path.StartsWith(folder, StringComparison.OrdinalIgnoreCase) && path.Length > folder.Length ? path.Substring(folder.Length) : path;
    }
    static string Full(string path, string folder) {
        if (path == "" || path.IndexOfAny(Path.GetInvalidPathChars()) >= 0 || Path.IsPathRooted(path)) return path;
        return Path.Combine(folder, path);
    }
    void SaveConfig() {
        var saved = new Dictionary<string, object>(cfg);
        foreach (var k in PathSettings) if (saved.ContainsKey(k)) saved[k] = Short(Cfg(k), Root);
        WriteSafe(Path.Combine(Data, "config.json"), json.Serialize(saved));
    }

    void Use(string path) {
        path = Foldered(path);
        projectPath = path;
        Text = title + " - " + ProjectName(path);
        cfg["Project"] = path;
        SaveConfig();
        undo.Clear(); redo.Clear(); lastPak = null;
        foreach (var k in voicePicks.Keys.ToList()) voicePicks[k] = Import(voicePicks[k]);
        foreach (var bankPicks in picks.Values)
            foreach (var k in bankPicks.Keys.ToList()) bankPicks[k] = Import(bankPicks[k]);
        Autosave();
    }

    // Reopens the last project. The first time, the old single autosave becomes a project.
    void StartProject() {
        var last = Cfg("Project");
        // A full path saved before the drive letter changed: look for the same project beside the app
        int at = last.LastIndexOf(@"\Projects\", StringComparison.OrdinalIgnoreCase);
        if (at >= 0 && !File.Exists(last) && File.Exists(Path.Combine(Root, last.Substring(at + 1)))) last = Path.Combine(Root, last.Substring(at + 1));
        try {
            // Projects used to end in .amm.json
            if (Directory.Exists(Projects))
                foreach (var file in Directory.GetFiles(Projects, "*.amm.json")) {
                    var renamed = file.Substring(0, file.Length - 5);
                    if (!File.Exists(renamed)) File.Move(file, renamed);
                }
            if (last.EndsWith(".amm.json") && !File.Exists(last) && File.Exists(last.Substring(0, last.Length - 5))) last = last.Substring(0, last.Length - 5);
            if (File.Exists(last) || File.Exists(last + ".bak")) { LoadProject(last); Use(last); return; }
            if (last == "" && File.Exists(AutoFile)) LoadProject(AutoFile);
        }
        catch {
            Use(Unused("Recovered")); // leaves the unreadable file untouched
            throw;
        }
        if (AnyProjects()) Use(Unused("My mod"));
        else {
            // Ask for a name. Closing the box still needs a project to save into.
            var name = AskName();
            var path = name == null ? Unused("My mod") : InFolder(name);
            loading = true; modName.Text = ProjectName(path); loading = false;
            Use(path);
        }
        Autosave();
    }

    static bool AnyProjects() {
        return Directory.Exists(Projects) && Directory.GetFiles(Projects, "*", SearchOption.AllDirectories)
            .Any(f => f.EndsWith(".amm", StringComparison.OrdinalIgnoreCase));
    }

    // Box for naming a new project. Returns null if it is closed or cancelled.
    string AskName(string title = "New project", string action = "Create", string initial = "") {
        using (var f = new Form { Text = title, ClientSize = new Size(360, 130), StartPosition = FormStartPosition.CenterParent,
                FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false, ShowInTaskbar = false, Font = Font }) {
            f.SuspendLayout();
            f.AutoScaleDimensions = new SizeF(96F, 96F); f.AutoScaleMode = AutoScaleMode.Dpi;
            var label = new Label { Text = "Project name", Left = 12, Top = 10, AutoSize = true };
            var box = new TextBox { Left = 12, Top = 32, Width = 336, MaxLength = 60, Text = initial };
            var error = new Label { Left = 12, Top = 62, Width = 336, Height = 20 };
            var ok = new RoundButton { Text = action, Left = 162, Top = 88, Width = 90, Height = 32 };
            var cancel = new RoundButton { Text = "Cancel", Left = 258, Top = 88, Width = 90, Height = 32, DialogResult = DialogResult.Cancel };
            ok.Click += (s, e) => {
                var name = box.Text.Trim();
                if (name == "") error.Text = "Type a name.";
                else if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) error.Text = "A name can't contain \\ / : * ? \" < > |";
                else if (name.EndsWith(".") || Regex.IsMatch(name, @"^(CON|PRN|AUX|NUL|COM\d|LPT\d)(\.|$)", RegexOptions.IgnoreCase)) error.Text = "Windows doesn't allow that name.";
                else if (!name.Equals(initial, StringComparison.OrdinalIgnoreCase) && (File.Exists(InFolder(name)) || File.Exists(Path.Combine(Projects, name + ".amm")))) error.Text = "A project with that name already exists.";
                else f.DialogResult = DialogResult.OK;
            };
            f.Controls.AddRange(new Control[] { label, box, error, ok, cancel });
            f.AcceptButton = ok; f.CancelButton = cancel;
            f.ResumeLayout(false);
            Theme.Apply(f);
            return f.ShowDialog(this) == DialogResult.OK ? box.Text.Trim() : null;
        }
    }

    void SaveProject(string path) {
        var dir = Path.GetDirectoryName(path);
        var banks = picks.ToDictionary(b => b.Key, b => b.Value.ToDictionary(t => t.Key.ToString(), t => Short(t.Value, dir)));
        var voices = voicePicks.ToDictionary(t => t.Key, t => Short(t.Value, dir));
        WriteSafe(path, json.Serialize(new Dictionary<string, object> {
            { "mod", modName.Text }, { "created", created }, { "modified", Now() }, { "notes", notes }, { "install", install.Checked },
            { "banks", banks }, { "files", voices }, { "trims", trims }, { "edits", edits }, { "gains", gains }, { "subtitles", subEdits }, { "names", heroNames } }));
    }
    void Autosave() {
        if (loading || projectPath == null) return;
        try { SaveProject(projectPath); }
        catch (Exception ex) { Log("Autosave: " + ex); status.Text = "Couldn't autosave. Use Save as."; }
    }
    // Falls back to the previous save if the project file is damaged or missing
    void LoadProject(string path) {
        try { ReadProject(path); }
        catch (Exception ex) {
            var backup = path + ".bak";
            // A file that is only locked or blocked is not damaged
            bool blocked = ex is UnauthorizedAccessException || (ex is IOException && !(ex is FileNotFoundException));
            if (blocked || !File.Exists(backup)) { loading = false; throw; }
            Log("Restoring " + path + " from its backup: " + ex);
            try { ReadProject(backup); }
            catch { loading = false; throw; }
            if (File.Exists(path)) File.Copy(path, path + ".bad", true);
            File.Copy(backup, path, true);
            MessageBox.Show("The project \"" + ProjectName(path) + "\" couldn't be read, so the previous save was restored. Your last change may be missing.", "Project restored");
        }
    }
    void ReadProject(string path) {
        var p = json.Deserialize<Dictionary<string, object>>(File.ReadAllText(path));
        var banks = ((Dictionary<string, object>)p["banks"]).ToDictionary(b => b.Key,
            b => ((Dictionary<string, object>)b.Value).ToDictionary(t => uint.Parse(t.Key), t => (string)t.Value));
        var files = ((Dictionary<string, object>)p["files"]).ToDictionary(t => t.Key, t => (string)t.Value);
        var cut = ((Dictionary<string, object>)p["trims"]).ToDictionary(t => t.Key, t => (string)t.Value);
        // Older projects saved trims by audio file: give each track using that file its own copy
        var old = new HashSet<string>();
        Action<string, string> move = (slot, file) => { string v; if (cut.TryGetValue(file, out v)) { if (!cut.ContainsKey(slot)) cut[slot] = v; old.Add(file); } };
        foreach (var b in banks) foreach (var t in b.Value) move(Slot(b.Key, t.Key), t.Value);
        foreach (var v in files) move(Slot(v.Key), v.Value);
        foreach (var k in old) cut.Remove(k);
        var dir = Path.GetDirectoryName(path);
        foreach (var b in banks.Values) foreach (var k in b.Keys.ToList()) b[k] = Full(b[k], dir);
        foreach (var k in files.Keys.ToList()) files[k] = Full(files[k], dir);
        picks = banks; voicePicks = files; trims = cut;
        gains = p.ContainsKey("gains") ? ((Dictionary<string, object>)p["gains"]).ToDictionary(t => t.Key, t => (string)t.Value) : new Dictionary<string, string>();
        edits = p.ContainsKey("edits") ? ((Dictionary<string, object>)p["edits"]).ToDictionary(t => t.Key, t => (string)t.Value) : new Dictionary<string, string>();
        subEdits = p.ContainsKey("subtitles") ? ((Dictionary<string, object>)p["subtitles"]).ToDictionary(t => t.Key, t => (string)t.Value) : new Dictionary<string, string>();
        heroNames = p.ContainsKey("names") ? ((Dictionary<string, object>)p["names"]).ToDictionary(t => t.Key, t => (string)t.Value) : new Dictionary<string, string>();
        loading = true;
        modName.Text = (string)p["mod"];
        install.Checked = p.ContainsKey("install") && (bool)p["install"];
        notes = Str(p, "notes");
        created = p.ContainsKey("created") ? Str(p, "created") : Now();
        loading = false;
        Show_();
        int gone = files.Values.Concat(banks.Values.SelectMany(b => b.Values)).Distinct().Count(f => !File.Exists(f) && !File.Exists(Path.Combine(Path.GetDirectoryName(path), "Audio", Path.GetFileName(f))));
        if (gone > 0) MessageBox.Show(gone + " audio file(s) in this project have moved or been deleted. Check Replaced.");
    }
    string AskPath(FileDialog d) {
        Directory.CreateDirectory(Projects);
        using (d) {
            d.Filter = "Audio mod project|*.amm;*.amm.json"; d.InitialDirectory = Projects;
            if (d.ShowDialog(this) != DialogResult.OK) return null;
            // A name with a dot in it would otherwise be saved without the ending
            if (!(d is SaveFileDialog)) return d.FileName;
            var picked = d.FileName.EndsWith(".amm", StringComparison.OrdinalIgnoreCase) ? d.FileName : d.FileName + ".amm";
            if (File.Exists(InFolder(ProjectName(picked))) && MessageBox.Show("A project with that name exists. Replace it?", "Replace", MessageBoxButtons.YesNo) != DialogResult.Yes) return null;
            return picked;
        }
    }
    void NewProject() {
        var name = AskName();
        if (name != null) StartNew(name);
    }
    void StartNew(string name) {
        var path = InFolder(name);
        picks = new Dictionary<string, Dictionary<uint, string>>();
        voicePicks = new Dictionary<string, string>(); trims = new Dictionary<string, string>(); gains = new Dictionary<string, string>();
        edits = new Dictionary<string, string>();
        subEdits = new Dictionary<string, string>();
        heroNames = new Dictionary<string, string>();
        loading = true; modName.Text = ProjectName(path); loading = false;
        notes = ""; created = Now();
        Use(path); Autosave(); Show_();
    }
    void SaveAs() {
        var path = AskPath(new SaveFileDialog { FileName = ProjectName(projectPath) });
        if (path == null) return;
        Use(path); Autosave();
    }
    void OpenProject() {
        var path = PickProject();
        if (path == null) return;
        LoadProject(path); Use(path);
    }

    // The list of projects, with rename and delete. Returns the one to open, or null.
    string PickProject() {
        string picked = null; bool browse = false;
        using (var f = new Form { Text = "Projects", ClientSize = new Size(520, 360), StartPosition = FormStartPosition.CenterParent,
                MinimizeBox = false, ShowInTaskbar = false, Font = Font }) {
            f.SuspendLayout();
            f.AutoScaleDimensions = new SizeF(96F, 96F); f.AutoScaleMode = AutoScaleMode.Dpi;
            var list = new ListView { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, MultiSelect = false, HideSelection = false,
                BackColor = Theme.Card, ForeColor = Theme.Fore };
            list.Columns.Add("Project", 320); list.Columns.Add("Last saved", 160);
            Action fill = () => {
                list.Items.Clear();
                if (!Directory.Exists(Projects)) return;
                // A project whose file is gone but has a backup is listed too, so it can be restored
                var found = Directory.GetFiles(Projects, "*", SearchOption.AllDirectories)
                    .Select(p => p.EndsWith(".amm.bak", StringComparison.OrdinalIgnoreCase) ? p.Substring(0, p.Length - 4) : p)
                    .Where(p => p.EndsWith(".amm", StringComparison.OrdinalIgnoreCase))
                    .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(p => ProjectName(p));
                foreach (var p in found) {
                    var saved = File.GetLastWriteTime(File.Exists(p) ? p : p + ".bak").ToString("yyyy-MM-dd HH:mm");
                    var item = list.Items.Add(new ListViewItem(new[] { ProjectName(p), saved }) { Tag = p });
                    item.Selected = string.Equals(p, projectPath, StringComparison.OrdinalIgnoreCase);
                }
            };
            Func<string> selected = () => list.SelectedItems.Count == 0 ? null : (string)list.SelectedItems[0].Tag;
            Action open = () => { if (selected() == null) return; picked = selected(); f.DialogResult = DialogResult.OK; };
            Action rename = () => { if (selected() == null) return; RenameProject(selected()); fill(); };
            Action delete = () => { if (selected() == null) return; DeleteProject(selected()); fill(); };
            list.DoubleClick += (s, e) => Safe(open);
            list.KeyDown += (s, e) => {
                if (e.KeyCode == Keys.Enter) Safe(open);
                else if (e.KeyCode == Keys.F2) Safe(rename);
                else if (e.KeyCode == Keys.Delete) Safe(delete);
            };
            var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true };
            var cancel = Button("Cancel", () => f.DialogResult = DialogResult.Cancel);
            buttons.Controls.AddRange(new Control[] { Button("Open", open), Button("Rename", rename), Button("Delete", delete),
                Button("Browse...", () => { browse = true; f.DialogResult = DialogResult.OK; }), cancel });
            f.Controls.Add(list); f.Controls.Add(buttons);
            f.CancelButton = cancel;
            fill();
            f.ResumeLayout(false);
            Theme.Apply(f);
            if (f.ShowDialog(this) != DialogResult.OK) return null;
        }
        return browse ? AskPath(new OpenFileDialog()) : picked;
    }

    // True when the project has the usual folder of its own, Projects\name\name.amm
    static bool OwnFolder(string path) { return string.Equals(path, InFolder(ProjectName(path)), StringComparison.OrdinalIgnoreCase); }

    void RenameProject(string path) {
        var old = ProjectName(path);
        var name = AskName("Rename project", "Rename", old);
        if (name == null || name.Equals(old, StringComparison.OrdinalIgnoreCase)) return;
        bool current = string.Equals(path, projectPath, StringComparison.OrdinalIgnoreCase);
        if (current) SaveProject(path);
        var dir = Path.GetDirectoryName(path);
        if (OwnFolder(path)) {
            var moved = Path.Combine(Projects, name);
            if (Directory.Exists(moved)) throw new Exception("There is already a folder called " + name + " in Projects.");
            Directory.Move(dir, moved);
            path = Path.Combine(moved, old + ".amm"); dir = moved;
        }
        var dest = Path.Combine(dir, name + ".amm");
        foreach (var end in new[] { "", ".bak" }) if (File.Exists(path + end)) File.Move(path + end, dest + end);
        Log("Renamed project " + old + " to " + name);
        if (!current) return;
        bool sameModName = modName.Text == old;
        LoadProject(dest);
        if (sameModName) { loading = true; modName.Text = name; loading = false; }
        Use(dest);
    }

    // Moved aside rather than erased: removable drives have no Recycle Bin
    void DeleteProject(string path) {
        if (string.Equals(path, projectPath, StringComparison.OrdinalIgnoreCase)) throw new Exception("This project is open. Open another one first, then delete it.");
        var name = ProjectName(path);
        var bin = Path.Combine(Root, "Deleted projects");
        if (MessageBox.Show("Delete \"" + name + "\"?\n\nIt will be moved to the \"Deleted projects\" folder next to the app.", "Delete project", MessageBoxButtons.YesNo) != DialogResult.Yes) return;
        var dest = Path.Combine(bin, name);
        for (int i = 2; Directory.Exists(dest); i++) dest = Path.Combine(bin, name + " " + i);
        var dir = Path.GetDirectoryName(path);
        Directory.CreateDirectory(bin);
        // The whole folder goes, audio included, unless another project shares it
        if (OwnFolder(path) && Directory.GetFiles(dir, "*.amm").All(p => p.Equals(path, StringComparison.OrdinalIgnoreCase)))
            Directory.Move(dir, dest);
        else {
            Directory.CreateDirectory(dest);
            foreach (var end in new[] { "", ".bak" }) if (File.Exists(path + end)) File.Move(path + end, Path.Combine(dest, name + ".amm" + end));
        }
        Log("Deleted project " + name);
    }
    void ProjectInfo() {
        using (var f = new Form { Text = ProjectName(projectPath), ClientSize = new Size(460, 300), StartPosition = FormStartPosition.CenterParent, Font = Font }) {
            var info = new Label { Dock = DockStyle.Top, Height = 90, Text = "Created: " + created + "\nLast saved: " + File.GetLastWriteTime(projectPath).ToString("yyyy-MM-dd HH:mm")
                + "\nReplacements: " + PickCount() + "\nNotes:" };
            var box = new TextBox { Dock = DockStyle.Fill, Multiline = true, Text = notes, BackColor = Theme.Field, ForeColor = Theme.Fore };
            box.TextChanged += (s, e) => { notes = box.Text; Autosave(); };
            f.Controls.Add(box); f.Controls.Add(info);
            Theme.Apply(f);
            f.ShowDialog(this);
        }
    }

    // Loudness and peak in dB. Silence is left out, so a long quiet tail doesn't count against a sound.
    bool Level(string source, string filters, out double loud, out double peak) {
        loud = peak = 0;
        var wav = Path.Combine(Temp, "level.wav");
        Run(Cfg("Ffmpeg"), "-y -i " + Q(source) + " -af " + filters + " -ac 1 -ar 48000 -c:a pcm_s16le " + Q(wav));
        var b = File.ReadAllBytes(wav);
        int p = 12;
        while (p + 8 <= b.Length && Tag(b, p) != "data") p += 8 + (int)U(b, p + 4) + ((int)U(b, p + 4) & 1);
        int count = p + 8 <= b.Length ? Math.Min((int)U(b, p + 4), b.Length - p - 8) / 2 : 0;
        var blocks = new List<double>(); double top = 0;
        for (int i = 0; i < count; i += 960) { // 20 ms
            double sum = 0; int n = Math.Min(960, count - i);
            for (int j = 0; j < n; j++) {
                double v = BitConverter.ToInt16(b, p + 8 + (i + j) * 2) / 32768.0;
                sum += v * v; top = Math.Max(top, Math.Abs(v));
            }
            blocks.Add(sum / n);
        }
        if (top <= 0) return false;
        double gate = blocks.Max() / 1000; // 30 dB under the loudest block
        loud = 10 * Math.Log10(blocks.Where(x => x >= gate).Average());
        peak = 20 * Math.Log10(top);
        return true;
    }

    // The dB that brings a clip to the original's loudness without its peak going over -1 dB.
    // filters are the clip's trim and effect; original is a wav.
    double MatchGain(string file, string filters, string original) {
        double want, wantPeak, have, havePeak;
        if (!Level(original, "anull", out want, out wantPeak)) throw new Exception("The original sound is silent, so there is nothing to match.");
        if (!Level(file, filters, out have, out havePeak)) throw new Exception("Your clip is silent, so it can't be matched.");
        double gain = Math.Min(want - have, -1 - havePeak);
        Log("Volume match for " + Path.GetFileName(file) + ": " + gain.ToString("0.0", CultureInfo.InvariantCulture) + " dB");
        return gain;
    }

    // The ffmpeg filters for one replacement: trim, voice effect, its own volume, then fades
    string Volume(string slot) {
        var chain = ""; string cut; double delay = 0;
        if (trims.TryGetValue(slot, out cut)) {
            // "start|end|position"; older projects have only "start|end", where a negative start is silence first
            var v = cut.Split('|');
            double start = double.Parse(v[0], CultureInfo.InvariantCulture);
            double pos = v.Length > 2 ? double.Parse(v[2], CultureInfo.InvariantCulture) : -start;
            double from = Math.Max(Math.Max(0, start), -pos);
            delay = Math.Max(0, pos + from);
            chain = "atrim=start=" + from.ToString("0.###", CultureInfo.InvariantCulture) + (v[1] == "0" ? "" : ":end=" + v[1]) + ",asetpts=PTS-STARTPTS,";
        }
        string effect; double fadeIn, fadeOut;
        EditOf(slot, out effect, out fadeIn, out fadeOut);
        for (int i = 0; i < Effects.GetLength(0); i++)
            if (Effects[i, 0] == effect && Effects[i, 1] != "") chain += Effects[i, 1] + ",";
        string extra;
        if (gains.TryGetValue(slot, out extra)) chain += "volume=" + extra + "dB,";
        chain += "anull"; // the chain can't be empty or end in a comma
        // Fades come last so volume matching does not undo them
        if (fadeIn > 0) chain += ",afade=t=in:d=" + fadeIn.ToString("0.###", CultureInfo.InvariantCulture);
        // Reversed, faded in and reversed back: a fade out without needing to know the clip's length
        if (fadeOut > 0) chain += ",areverse,afade=t=in:d=" + fadeOut.ToString("0.###", CultureInfo.InvariantCulture) + ",areverse";
        // The silence before the clip is added last, so fades and effects apply to the clip itself
        if (delay >= 0.001) chain += ",adelay=" + ((int)Math.Round(delay * 1000)).ToString(CultureInfo.InvariantCulture) + ":all=1";
        return chain;
    }

    void EditSound() {
        var t = Selected().FirstOrDefault();
        var file = t == null ? null : Picked(t);
        if (file == null) throw new Exception("Select a track that has a replacement first.");
        var slot = Slot(t);
        var wave = new WaveView { Left = 12, Top = 186, Width = 696, Height = 150 };
        LoadWave(wave, file);
        var original = new WaveView { Left = 12, Top = 30, Width = 696, Height = 130, Locked = true };
        string originalWav = Path.Combine(Temp, "original.wav"), originalTitle = "Original";
        try {
            var source = t.Wem != null ? FindWem(t.Wem) : BankAudio(t);
            if (source == null) throw new Exception("not found in the game files");
            File.Delete(originalWav);
            Run(Cfg("Vgmstream"), "-o " + Q(originalWav) + " " + Q(source));
            LoadWave(original, originalWav);
        }
        catch (Exception ex) { Log("Original waveform: " + ex); originalTitle = "Original (couldn't be loaded)"; }
        // Same time scale, so the two lengths can be compared
        wave.Span = original.Span = Math.Max(wave.Length, original.Length);
        string cut;
        if (trims.TryGetValue(slot, out cut)) {
            var v = cut.Split('|');
            double a = double.Parse(v[0], CultureInfo.InvariantCulture), z = double.Parse(v[1], CultureInfo.InvariantCulture);
            if (v.Length > 2) { wave.Start = Math.Min(a, wave.Length); wave.Pos = double.Parse(v[2], CultureInfo.InvariantCulture); }
            else wave.Pos = -Math.Min(a, wave.Length);
            if (z > 0) wave.End = Math.Min(z, wave.Length);
        }
        // The clip as the saved "start|end|position" text, or null when it is untouched
        Func<string> chosen = () => {
            bool wholeEnd = wave.End >= wave.Length - 0.005;
            if (Math.Abs(wave.Pos) <= 0.005 && wave.Start <= 0.005 && wholeEnd) return null;
            return wave.Start.ToString("0.###", CultureInfo.InvariantCulture) + "|" + (wholeEnd ? "0" : wave.End.ToString("0.###", CultureInfo.InvariantCulture))
                + "|" + wave.Pos.ToString("0.###", CultureInfo.InvariantCulture);
        };
        using (var f = new Form { Text = "Edit " + Path.GetFileName(file), ClientSize = new Size(720, 502), StartPosition = FormStartPosition.CenterParent, FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false })
        using (var tick = new Timer { Interval = 30 }) {
            f.SuspendLayout();
            f.AutoScaleDimensions = new SizeF(96F, 96F); f.AutoScaleMode = AutoScaleMode.Dpi; f.Font = Font;
            var times = new Label { Left = 12, Top = 344, AutoSize = true };
            Action show = () => times.Text = string.Format("Starts at {0:0.00}s     Ends at {1:0.00}s     Cut from front {2:0.00}s     Original {3:0.00}s",
                wave.Pos + wave.From, wave.Pos + wave.End, wave.From, original.Length);
            wave.Changed += show; show();
            string effect; double fadeIn, fadeOut;
            EditOf(slot, out effect, out fadeIn, out fadeOut);
            var effectBox = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Left = 110, Top = 374, Width = 180 };
            for (int i = 0; i < Effects.GetLength(0); i++) effectBox.Items.Add(Effects[i, 0]);
            effectBox.SelectedIndex = Math.Max(0, effectBox.Items.IndexOf(effect));
            var inBox = new NumericUpDown { Left = 420, Top = 374, Width = 80, Minimum = 0, Maximum = 10, DecimalPlaces = 2, Increment = 0.1m, Value = (decimal)Math.Max(0, Math.Min(10, fadeIn)) };
            var outBox = new NumericUpDown { Left = 628, Top = 374, Width = 80, Minimum = 0, Maximum = 10, DecimalPlaces = 2, Increment = 0.1m, Value = (decimal)Math.Max(0, Math.Min(10, fadeOut)) };
            Action ramps = () => { wave.FadeIn = (double)inBox.Value; wave.FadeOut = (double)outBox.Value; wave.Invalidate(); };
            inBox.ValueChanged += (s, e) => ramps(); outBox.ValueChanged += (s, e) => ramps(); ramps();
            string savedGain; double startGain = 0;
            if (gains.TryGetValue(slot, out savedGain)) Num(savedGain, out startGain);
            var volumeBox = new NumericUpDown { Left = 110, Top = 408, Width = 180, Minimum = -30, Maximum = 30, DecimalPlaces = 1, Value = (decimal)Math.Max(-30, Math.Min(30, startGain)) };
            Func<string> loudness = () => volumeBox.Value == 0 ? null : volumeBox.Value.ToString(CultureInfo.InvariantCulture);
            // The controls as the saved text, or null when there is no effect or fade
            Func<string> edited = () => effectBox.SelectedIndex == 0 && inBox.Value == 0 && outBox.Value == 0 ? null
                : (string)effectBox.SelectedItem + "|" + inBox.Value.ToString(CultureInfo.InvariantCulture) + "|" + outBox.Value.ToString(CultureInfo.InvariantCulture);
            WaveView playing = null; double offset = 0;
            tick.Tick += (s, e) => {
                double done = Progress();
                foreach (var view in new[] { original, wave }) {
                    double head = view == playing && done >= 0 ? offset + done * playLength
                        : view.Mark >= 0 ? view.Mark : 0;
                    if (view.Head != head) { view.Head = head; view.Invalidate(); }
                }
            };
            tick.Start();
            Action startOriginal = () => {
                if (original.Peaks == null) return;
                StopSound();
                double from = original.Mark >= 0 && original.Mark < original.Length - 0.05 ? original.Mark : 0;
                playing = original; offset = from;
                PlayFrom(originalWav, from);
            };
            var playOriginal = Button("Play original", startOriginal);
            // The filters for what the window shows right now, leaving the saved values as they were
            Func<decimal, string> preview = db => {
                string cutBefore, editBefore, gainBefore;
                trims.TryGetValue(slot, out cutBefore); edits.TryGetValue(slot, out editBefore); gains.TryGetValue(slot, out gainBefore);
                Put(trims, slot, chosen()); Put(edits, slot, edited()); Put(gains, slot, db == 0 ? null : db.ToString(CultureInfo.InvariantCulture));
                try { return Volume(slot); }
                finally { Put(trims, slot, cutBefore); Put(edits, slot, editBefore); Put(gains, slot, gainBefore); }
            };
            // Works out the volume for this clip and puts it in the box, where it can still be changed
            var autoButton = Button("Auto volume", () => {
                if (original.Peaks == null) throw new Exception("The original sound couldn't be loaded, so there is nothing to match.");
                double gain = MatchGain(file, preview(0), originalWav);
                // Rounded down, so the peak limit still holds
                volumeBox.Value = (decimal)(Math.Floor(Math.Max(-30, Math.Min(30, gain)) * 10) / 10);
            });
            autoButton.AutoSize = false; autoButton.SetBounds(320, 406, 140, 32);
            // Plays what the build would use: these handles, edits and volume
            Action startMine = () => {
                StopSound();
                var filters = preview(volumeBox.Value);
                var wav = Path.Combine(Temp, "edit.wav");
                Run(Cfg("Ffmpeg"), "-y -i " + Q(file) + " -af " + filters + " -c:a pcm_s16le " + Q(wav));
                // The file starts at 0 on the timeline, so the bar's time is the time in the file
                double from = wave.Mark > 0 && wave.Mark < wave.Pos + wave.End - 0.05 ? wave.Mark : 0;
                playing = wave; offset = from;
                PlayFrom(wav, from);
            };
            var play = Button("Play mine", startMine);
            // Stopping leaves the bar where it got to, so Play carries on from there
            Action halt = () => {
                double done = Progress();
                if (playing != null && done >= 0) playing.Mark = offset + done * playLength;
                StopSound();
            };
            var stop = Button("Stop", halt);
            foreach (var each in new[] { original, wave }) {
                var view = each;
                bool resume = false;
                view.SeekStart += () => { resume = playing == view && Progress() >= 0; StopSound(); };
                view.SeekEnd += () => {
                    if (!resume) return;
                    try { if (view == wave) startMine(); else startOriginal(); }
                    catch (Exception ex) { Log("Seek: " + ex); MessageBox.Show(f, ex.Message); }
                };
            }
            // Both views zoom together, so their lengths can still be compared
            Func<double> full = () => 1.15 * Math.Max(Math.Max(wave.Length, wave.Pos + wave.End), original.Length);
            Func<double, double> limit = span => Math.Max(0.25, Math.Min(full(), span));
            Action<WaveView, double, int> zoom = (under, factor, x) => {
                under.ZoomTo(limit(under.Span * factor), x);
                (under == wave ? original : wave).ShowRange(under.View, under.Span);
            };
            wave.Zoom += (factor, x) => zoom(wave, factor, x);
            original.Zoom += (factor, x) => zoom(original, factor, x);
            wave.Scrolled += () => original.ShowRange(wave.View, wave.Span);
            original.Scrolled += () => wave.ShowRange(original.View, original.Span);
            Action fit = () => { double all = full(); original.ShowRange(0, all); wave.ShowRange(0, all); };
            fit();
            var zoomOut = Button("-", () => zoom(wave, 1.6, wave.Width / 2));
            var zoomIn = Button("+", () => zoom(wave, 0.625, wave.Width / 2));
            var zoomKept = Button("Selection", () => {
                double size = wave.End - wave.From, span = limit(size * 1.2), view = Math.Max(0, wave.Pos + wave.From - (span - size) / 2);
                wave.ShowRange(view, span);
                original.ShowRange(view, span);
            });
            var zoomFit = Button("Fit", fit);
            foreach (var b in new Control[] { zoomOut, zoomIn, zoomKept, zoomFit }) { b.AutoSize = false; b.Size = new Size(36, 24); b.Top = 160; }
            zoomKept.Width = 90; zoomFit.Width = 50;
            zoomOut.Left = 486; zoomIn.Left = 526; zoomKept.Left = 566; zoomFit.Left = 658;
            var hint = new Label { Text = "Drag: slide clip   Edges: trim   Wheel: zoom", Left = 60, Top = 164, AutoSize = true };

            var ok = new RoundButton { Text = "Save", DialogResult = DialogResult.OK };
            foreach (var b in new Control[] { playOriginal, play, stop, ok }) { b.AutoSize = false; b.Size = new Size(110, 34); b.Top = 454; }
            playOriginal.Left = 12; play.Left = 130; stop.Left = 248; ok.Left = 598;
            f.Controls.AddRange(new Control[] { new Label { Text = originalTitle, Left = 12, Top = 8, AutoSize = true }, original,
                new Label { Text = "Yours", Left = 12, Top = 164, AutoSize = true }, wave, times, playOriginal, play, stop, ok,
                new Label { Text = "Voice effect", Left = 12, Top = 378, AutoSize = true }, effectBox,
                new Label { Text = "Volume (dB)", Left = 12, Top = 412, AutoSize = true }, volumeBox, autoButton,
                new Label { Text = "Fade in (s)", Left = 320, Top = 378, AutoSize = true }, inBox,
                new Label { Text = "Fade out (s)", Left = 524, Top = 378, AutoSize = true }, outBox,
                hint, zoomOut, zoomIn, zoomKept, zoomFit });
            Theme.Apply(f);
            f.ResumeLayout(false); f.PerformLayout();
            var result = f.ShowDialog(this);
            StopSound();
            if (result != DialogResult.OK) return;
            Checkpoint();
            Put(trims, slot, chosen()); Put(edits, slot, edited()); Put(gains, slot, loudness());
            Show_(); // the list shows each sound's volume
            Autosave();
        }
    }

    // A sound an old mod changes. Bank is null for a loose file, which is then WemPath.
    class Found { public string Bank, WemPath, Source, Wav; public uint Id; }

    // Takes the changed sounds out of an old mod's pak into a new project, to be built against the current game
    void ImportMod() {
        string note = ""; // whether the mod carries our marker
        if (game == null) throw new Exception("Set the game Paks folder in Settings first. The mod is compared with the current game files.");
        var repak = Repak();
        if (repak == null) throw new Exception("repak.exe is missing from the Tools folder.");
        string pak;
        using (var d = new OpenFileDialog { Title = "Pick the old mod", Filter = "Mod paks|*.pak" }) {
            var mods = Path.Combine(Cfg("GamePaksDir"), "~mods");
            if (Directory.Exists(mods)) d.InitialDirectory = mods;
            if (d.ShowDialog(this) != DialogResult.OK) return;
            pak = d.FileName;
        }
        if (allFiles == null) allFiles = Background(() => game.All());
        var work = Path.Combine(Temp, Guid.NewGuid().ToString("N"));
        var found = new List<Found>();
        var spare = new List<Found>(); // readable audio with nothing to match it to, for bulk assign
        var spareFiles = new List<string>();
        var spareBanks = new List<string>();
        var newSubs = new Dictionary<string, string>();
        int lost = 0, unreadable = 0, lostSubs = 0;
        BeginJob();
        try {
            Step("Unpacking " + Path.GetFileName(pak) + "...", 0, 1);
            var unpacked = Path.Combine(work, "pak");
            Directory.CreateDirectory(work); // repak makes the output folder, but not its parent
            Run(repak, "--aes-key " + Cfg("AesKey") + " --variant marvel-rivals unpack " + Q(pak) + " -o " + Q(unpacked));
            var markers = Path.Combine(unpacked, "Marvel", "Content", "AudioModMaker");
            var marker = Directory.Exists(markers) ? Directory.GetFiles(markers, "*.txt").FirstOrDefault() : null;
            var made = marker == null ? null : Regex.Replace(File.ReadAllText(marker).Trim(), @" (?=\d+\.\d+\.\d+$)", " v");
            Log("Import, " + Path.GetFileName(pak) + ": " + (made ?? "no Audio Mod Maker marker"));
            note = made ?? "No tool info included with this mod";
            var banks = new Dictionary<string, string>(); // path under WwiseAudio -> unpacked file
            var loose = new Dictionary<string, KeyValuePair<string, string>>(); // slot -> WemPath, unpacked file
            foreach (var file in Directory.GetFiles(unpacked, "*", SearchOption.AllDirectories)) {
                var full = file.Replace('\\', '/');
                int at = full.LastIndexOf("/WwiseAudio/", StringComparison.OrdinalIgnoreCase);
                if (at < 0) continue;
                var rel = full.Substring(at + "/WwiseAudio/".Length);
                if (rel.EndsWith(".bnk", StringComparison.OrdinalIgnoreCase)) banks[rel] = file;
                else if (rel.EndsWith(".wem", StringComparison.OrdinalIgnoreCase)) {
                    var wemPath = "Marvel/Content/WwiseAudio/" + rel;
                    loose[Slot(wemPath)] = new KeyValuePair<string, string>(wemPath, file);
                }
            }
            var voiceFiles = new HashSet<string>();
            foreach (System.Collections.IEnumerable lines in VoiceDb().Values)
                foreach (Dictionary<string, object> line in lines)
                    foreach (var k in new[] { "WemPath", Langs[1], Langs[2] }) voiceFiles.Add(Str(line, k));

            var inBank = new HashSet<string>(); // loose files that a bank replacement already covers
            int n = 0;
            foreach (var pair in banks) {
                Step("Comparing banks, " + (n + 1) + " of " + banks.Count, n++, banks.Count);
                var old = BankSounds(File.ReadAllBytes(pair.Value));
                Dictionary<uint, byte[]> now;
                try { now = BankSounds(File.ReadAllBytes(FindBank(pair.Key))); }
                catch (Exception ex) {
                    Log("Import, " + pair.Key + ": " + ex.Message);
                    lost += old.Count;
                    foreach (var sound in old.Where(s => !Truncated(s.Value))) {
                        var source = Path.Combine(work, "spare" + spare.Count + ".wem");
                        File.WriteAllBytes(source, sound.Value);
                        spare.Add(new Found { Id = sound.Key, Source = source });
                    }
                    continue;
                }
                Dictionary<uint, uint> moved = null; // old sound ID -> the one the game uses now
                foreach (var sound in old) {
                    var slot = Slot(pair.Key, sound.Key);
                    uint id = sound.Key;
                    KeyValuePair<string, string> wem;
                    bool hasWem = loose.TryGetValue(slot, out wem);
                    if (hasWem && voiceFiles.Contains(wem.Key)) continue; // a voice line, taken from its loose file below
                    byte[] current;
                    if (!now.TryGetValue(id, out current)) {
                        if (now.Values.Any(v => v.SequenceEqual(sound.Value))) continue; // the game's own sound, renumbered
                        if (moved == null) moved = Renumbered(File.ReadAllBytes(pair.Value), File.ReadAllBytes(FindBank(pair.Key)));
                        if (!moved.TryGetValue(sound.Key, out id) || !now.TryGetValue(id, out current)) {
                            lost++;
                            if (!Truncated(sound.Value)) {
                                var extra = Path.Combine(work, "spare" + spare.Count + ".wem");
                                File.WriteAllBytes(extra, sound.Value);
                                spare.Add(new Found { Id = sound.Key, Source = extra });
                                if (!spareBanks.Contains(pair.Key)) spareBanks.Add(pair.Key);
                            }
                            continue;
                        }
                        Log("Import, sound " + sound.Key + " is now " + id);
                    }
                    if (sound.Value.SequenceEqual(current)) continue;
                    string source = wem.Value;
                    if (!hasWem) {
                        if (Truncated(sound.Value)) { unreadable++; continue; }
                        Directory.CreateDirectory(work);
                        source = Path.Combine(work, found.Count + ".wem");
                        File.WriteAllBytes(source, sound.Value);
                    }
                    found.Add(new Found { Bank = pair.Key, Id = id, Source = source });
                    inBank.Add(slot);
                    inBank.Add(Slot(pair.Key, id));
                }
            }
            var files = new HashSet<string>(allFiles, StringComparer.OrdinalIgnoreCase);
            foreach (var pair in loose.Where(p => !inBank.Contains(p.Key))) {
                var wemPath = pair.Value.Key;
                if (!files.Contains(wemPath.Substring("Marvel/Content/WwiseAudio/".Length))) {
                    lost++;
                    uint gone; uint.TryParse(Path.GetFileNameWithoutExtension(wemPath), out gone);
                    spare.Add(new Found { Id = gone, Source = pair.Value.Value });
                    continue;
                }
                var current = FindWem(wemPath);
                if (current != null && File.ReadAllBytes(current).SequenceEqual(File.ReadAllBytes(pair.Value.Value))) continue;
                uint id; uint.TryParse(Path.GetFileNameWithoutExtension(wemPath), out id);
                found.Add(new Found { WemPath = wemPath, Id = id, Source = pair.Value.Value });
            }
            newSubs = ChangedSubtitles(unpacked, ref lostSubs);
            for (int i = 0; i < found.Count; i++) {
                Step("Extracting sound " + (i + 1) + " of " + found.Count, i, found.Count);
                var dir = Path.Combine(work, "wav", i.ToString()); Directory.CreateDirectory(dir);
                found[i].Wav = Path.Combine(dir, found[i].Id + ".wav");
                Run(Cfg("Vgmstream"), "-o " + Q(found[i].Wav) + " " + Q(found[i].Source));
            }
            for (int i = 0; i < spare.Count; i++) {
                Step("Extracting unmatched sound " + (i + 1) + " of " + spare.Count, i, spare.Count);
                var dir = Path.Combine(work, "unmatched", i.ToString()); Directory.CreateDirectory(dir);
                var wav = Path.Combine(dir, spare[i].Id + ".wav");
                try { Run(Cfg("Vgmstream"), "-o " + Q(wav) + " " + Q(spare[i].Source)); spareFiles.Add(wav); }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex) { Log("Import, unmatched sound " + spare[i].Id + ": " + ex.Message); }
            }
        }
        catch (OperationCanceledException) { status.Text = "Import cancelled."; return; }
        finally { EndJob(); }

        var missed = (lost > 0 ? "\n" + lost + " sound(s) in the mod are no longer in the game." : "")
            + (unreadable > 0 ? "\n" + unreadable + " sound(s) had no complete audio in the mod." : "")
            + (lostSubs > 0 ? "\n" + lostSubs + " subtitle(s) in the mod are no longer in the game." : "");
        if (found.Count == 0 && newSubs.Count == 0 && spareFiles.Count == 0) throw new Exception("No changed sounds or subtitles could be imported from this mod." + missed + (note == "" ? "" : "\n\n" + note));
        var suggested = ProjectName(Unused(Regex.Replace(Path.GetFileNameWithoutExtension(pak), @"(_\d+)?_P$", "")));
        var name = AskName(note == "" ? "Import mod" : note, "Import", suggested);
        if (name == null) return;
        StartNew(name);
        foreach (var f in found) {
            var copy = Import(f.Wav);
            if (f.Bank == null) voicePicks[f.WemPath] = copy;
            else {
                if (!picks.ContainsKey(f.Bank)) picks[f.Bank] = new Dictionary<uint, string>();
                picks[f.Bank][f.Id] = copy;
            }
        }
        foreach (var sub in newSubs) subEdits[sub.Key] = sub.Value;
        Autosave(); Show_();
        Log("Imported " + found.Count + " sounds and " + newSubs.Count + " subtitles from " + pak + ", " + lost + " not in the game, " + unreadable + " unreadable");
        MessageBox.Show(found.Count + " changed sound(s) and " + newSubs.Count + " subtitle(s) imported into \"" + name + "\"." + missed + (note == "" ? "" : "\n\n" + note)
            + "\n\nCheck them under Replaced: a sound the game itself has changed since the mod was made also shows up as changed. Then click Build mod, and remove the old pak from ~mods."
            + (spareFiles.Count == 0 ? "" : "\n\n" + spareFiles.Count + " sound(s) couldn't be matched. Bulk assign opens next so you can place them."));
        if (spareFiles.Count == 0) return;
        // The mod's own soundbanks as they are now, so there are tracks to assign to
        var list = new List<Track>();
        foreach (var bankName in spareBanks) list.AddRange(BankRows(bankName));
        if (list.Count > 0) ShowResults(list, "Tracks from the soundbanks this mod changes.");
        if (tracks.Count == 0) {
            MessageBox.Show("Open the hero these sounds belong to, then drag the files from this folder onto the list:\n\n" + Path.Combine(work, "unmatched"));
            return;
        }
        BulkAssign(spareFiles.ToArray());
    }

    // "culture|vo_12345678" -> text, for each voice subtitle the mod's text files change
    Dictionary<string, string> ChangedSubtitles(string unpacked, ref int lost) {
        var changed = new Dictionary<string, string>();
        foreach (var file in Directory.GetFiles(unpacked, "*.locres", SearchOption.AllDirectories)) {
            var path = file.Substring(unpacked.Length + 1).Replace('\\', '/');
            var folder = Regex.Match(path, @"/(en|en-US|ja|ja-JP|zh|zh-CN|zh-Hans)/", RegexOptions.IgnoreCase);
            if (!folder.Success) continue;
            var culture = folder.Groups[1].Value.Substring(0, 2).ToLowerInvariant();
            var mine = ReadLocres(File.ReadAllBytes(file));
            var original = FromGame(path, "Text");
            var theirs = original == null ? null : ReadLocres(File.ReadAllBytes(original));
            foreach (var pair in mine) {
                var m = Regex.Match(pair.Key, @"\t(?:(?:\d+_)?\d{7}_HeroVoice_|MarvelHeroVoiceTable_)(\d{8})_Lines$", RegexOptions.IgnoreCase);
                // Speaker names are the other text a mod can change here
                var label = Regex.Match(pair.Key, @"^(102_Subtitle_ST)\t(Kanata|TokyoDrone|PoliceComm|CorpAd|Drone|MoonGirl|Loki)$|^([^\t]+)\t([^\t]*(?i:NPCName)|2216_UIHeroInfoTable_4402_HeroName)$");
                if (!m.Success && !label.Success) continue;
                string now;
                if (theirs == null || !theirs.TryGetValue(pair.Key, out now)) { lost++; continue; }
                if (now != pair.Value) changed[culture + "|" + (m.Success ? "vo_" + m.Groups[1].Value : "label:" + pair.Key.Replace('\t', '/'))] = pair.Value.Replace("\r", " ").Replace("\n", " ").Replace("\t", " ").Trim();
            }
        }
        return changed;
    }

    // "namespace<tab>key" -> text of a game text file (same layout BnkGet writes)
    static Dictionary<string, string> ReadLocres(byte[] data) {
        var r = new BinaryReader(new MemoryStream(data));
        Func<string> str = () => {
            int n = r.ReadInt32();
            var s = n < 0 ? System.Text.Encoding.Unicode.GetString(r.ReadBytes(-n * 2)) : System.Text.Encoding.UTF8.GetString(r.ReadBytes(n));
            return s.TrimEnd('\0');
        };
        var magic = r.ReadBytes(16);
        if (magic.Length < 16 || BitConverter.ToUInt32(magic, 0) != 0x7574140E) throw new Exception("The mod has a text file in an unknown format.");
        int version = r.ReadByte();
        if (version < 1 || version > 3) throw new Exception("The mod has a text file of unknown version " + version + ".");
        long array = r.ReadInt64();
        if (version >= 2) r.ReadInt32();
        var entries = new Dictionary<string, int>();
        for (int spaces = r.ReadInt32(); spaces > 0; spaces--) {
            if (version >= 2) r.ReadUInt32();
            var space = str();
            for (int count = r.ReadInt32(); count > 0; count--) {
                if (version >= 2) r.ReadUInt32();
                var key = str();
                r.ReadUInt32(); // hash of the source text
                entries[space + "\t" + key] = r.ReadInt32();
            }
        }
        r.BaseStream.Position = array;
        var texts = new string[r.ReadInt32()];
        for (int i = 0; i < texts.Length; i++) { texts[i] = str(); if (version >= 2) r.ReadInt32(); }
        return entries.Where(e => e.Value >= 0 && e.Value < texts.Length).ToDictionary(e => e.Key, e => texts[e.Value]);
    }

    // Game updates give sounds new IDs but events keep theirs, so an event that
    // plays one sound in both banks tells which new ID replaced which old one
    static Dictionary<uint, uint> Renumbered(byte[] oldBank, byte[] newBank) {
        var before = EventSounds(oldBank);
        var after = EventSounds(newBank);
        var moved = new Dictionary<uint, uint>();
        foreach (var e in before) {
            List<uint> now;
            if (e.Value.Count == 1 && after.TryGetValue(e.Key, out now) && now.Count == 1) moved[e.Value[0]] = now[0];
        }
        return moved;
    }

    // Event ID -> the sound IDs it can play
    static Dictionary<uint, List<uint>> EventSounds(byte[] data) {
        var events = new Dictionary<uint, List<uint>>();
        var s = Sections(data);
        if (!s.ContainsKey("HIRC")) return events;
        var items = new Dictionary<uint, KeyValuePair<int, int>>(); // ID -> type, where its body starts
        int p = s["HIRC"] + 12;
        for (uint i = 0, count = U(data, s["HIRC"] + 8); i < count; i++) {
            items[U(data, p + 5)] = new KeyValuePair<int, int>(data[p], p + 9);
            p += 5 + (int)U(data, p + 1);
        }
        foreach (var item in items.Where(x => x.Value.Key == 4)) {
            var sounds = new HashSet<uint>();
            CollectSounds(data, items, item.Key, sounds, new HashSet<uint>());
            events[item.Key] = sounds.ToList();
        }
        return events;
    }

    static void CollectSounds(byte[] data, Dictionary<uint, KeyValuePair<int, int>> items, uint id, HashSet<uint> sounds, HashSet<uint> seen) {
        KeyValuePair<int, int> item;
        if (!seen.Add(id) || !items.TryGetValue(id, out item)) return;
        int type = item.Key, at = item.Value;
        int end = at - 4 + (int)U(data, at - 8);
        var children = new List<uint>();
        if (type == 2) sounds.Add(U(data, at + 5));
        else if (type == 3) children.Add(U(data, at + 2)); // action: its target
        else if (type == 4) for (int k = 0; k < data[at]; k++) children.Add(U(data, at + 1 + 4 * k));
        else // a container: a count followed by that many sounds or containers
            for (int o = at; o + 8 <= end && children.Count == 0; o++) {
                uint n = U(data, o);
                if (n == 0 || n > 200 || o + 4 + 4 * n > end) continue;
                var list = Enumerable.Range(0, (int)n).Select(k => U(data, o + 4 + 4 * k)).ToList();
                if (list.All(c => items.ContainsKey(c) && new[] { 2, 5, 6, 7, 9 }.Contains(items[c].Key))) children = list;
            }
        foreach (var child in children) CollectSounds(data, items, child, sounds, seen);
    }

    // Sound ID -> the audio stored in a soundbank
    static Dictionary<uint, byte[]> BankSounds(byte[] data) {
        var sounds = new Dictionary<uint, byte[]>();
        var s = Sections(data);
        if (!s.ContainsKey("DIDX") || !s.ContainsKey("DATA")) return sounds;
        for (int i = 0; i < (int)U(data, s["DIDX"] + 4); i += 12) {
            int at = s["DIDX"] + 8 + i;
            sounds[U(data, at)] = data.Skip(s["DATA"] + 8 + (int)U(data, at + 4)).Take((int)U(data, at + 8)).ToArray();
        }
        return sounds;
    }

    // Bulk assign: matches a set of files to the tracks in the open list by name or ID
    static readonly string[] AudioTypes = { ".wav", ".mp3", ".ogg", ".m4a", ".flac" };

    // The audio files among these paths, looking inside folders
    static string[] AudioFiles(IEnumerable<string> paths) {
        return paths.SelectMany(p => Directory.Exists(p) ? Directory.GetFiles(p, "*", SearchOption.AllDirectories) : new[] { p })
            .Where(p => AudioTypes.Contains(Path.GetExtension(p).ToLowerInvariant()))
            .OrderBy(p => Path.GetFileName(p), StringComparer.OrdinalIgnoreCase).ToArray();
    }

    static string Letters(string text) {
        return text == null ? "" : new string(text.ToLowerInvariant().Where(c => char.IsLetterOrDigit(c)).ToArray());
    }

    // 0 to 1: how many neighbouring letter pairs two names share
    static double Alike(string a, string b) {
        if (a.Length < 2 || b.Length < 2) return 0;
        var left = new Dictionary<string, int>();
        for (int i = 0; i < a.Length - 1; i++) {
            var pair = a.Substring(i, 2); int n;
            left.TryGetValue(pair, out n); left[pair] = n + 1;
        }
        int shared = 0;
        for (int j = 0; j < b.Length - 1; j++) {
            var pair = b.Substring(j, 2); int n;
            if (left.TryGetValue(pair, out n) && n > 0) { shared++; left[pair] = n - 1; }
        }
        return 2.0 * shared / (a.Length + b.Length - 2);
    }

    // 1 when the file name holds the track's ID, 0.99 for the same name, lower for similar names or subtitles
    static double Score(string file, Track t) {
        var name = Path.GetFileNameWithoutExtension(file);
        var id = t.Id.ToString();
        if (t.Id != 0 && Regex.Matches(name, @"\d{4,}").Cast<System.Text.RegularExpressions.Match>().Any(m => m.Value == id)) return 1;
        var key = Letters(name);
        if (key != "" && key == Letters(t.Name)) return 0.99;
        return Math.Min(0.98, Math.Max(Alike(key, Letters(t.Name)), Alike(key, Letters(t.Sub))));
    }

    string Describe(Track t) {
        var text = t.Name + "  (" + t.Id + ")";
        if (t.Sub != null) text += "  " + (t.Sub.Length > 60 ? t.Sub.Substring(0, 60) + "..." : t.Sub);
        var now = Picked(t);
        if (now != null) text += "  [replaces " + Path.GetFileName(now) + "]";
        return text;
    }

    static DataGridView Table(params string[] columns) {
        var table = new DataGridView { ReadOnly = true, AllowUserToAddRows = false, AllowUserToDeleteRows = false, AllowUserToResizeRows = false,
            RowHeadersVisible = false, MultiSelect = false, SelectionMode = DataGridViewSelectionMode.FullRowSelect,
            AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
            // Rows grow to fit the text at any display scaling
            AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.AllCells };
        foreach (var column in columns) table.Columns[table.Columns.Add(column, column)].SortMode = DataGridViewColumnSortMode.NotSortable;
        return table;
    }

    void PlayFile(string file) {
        StopSound();
        var wav = Path.Combine(Temp, "bulk.wav");
        Run(Cfg("Ffmpeg"), "-y -i " + Q(file) + " -c:a pcm_s16le " + Q(wav));
        player = new System.Media.SoundPlayer(wav); player.Play(); StartClock(wav);
    }

    // Searchable list of every track that is open; null if cancelled
    Track PickTrack(string file) {
        using (var f = new Form { Text = "Choose a track for " + Path.GetFileName(file), ClientSize = new Size(760, 460), StartPosition = FormStartPosition.CenterParent, FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false }) {
            f.SuspendLayout();
            f.AutoScaleDimensions = new SizeF(96F, 96F); f.AutoScaleMode = AutoScaleMode.Dpi; f.Font = Font;
            var box = new TextBox { Left = 12, Top = 32, Width = 736 };
            var found = Table("Track", "Seconds");
            found.Left = 12; found.Top = 68; found.Width = 736; found.Height = 334;
            found.Columns[0].FillWeight = 600;
            Action fill = () => {
                var q = box.Text.Trim();
                found.Rows.Clear();
                foreach (var t in tracks) {
                    var text = Describe(t);
                    if (HasWords(text, q)) found.Rows[found.Rows.Add(text, t.Secs)].Tag = t;
                }
            };
            box.TextChanged += (s, e) => fill();
            found.CellDoubleClick += (s, e) => { if (e.RowIndex >= 0) f.DialogResult = DialogResult.OK; };
            var play = Button("Play original", () => { if (found.CurrentRow != null) Play((Track)found.CurrentRow.Tag, false); });
            var ok = new RoundButton { Text = "Choose", DialogResult = DialogResult.OK };
            var cancel = new RoundButton { Text = "Cancel", DialogResult = DialogResult.Cancel };
            foreach (var b in new Control[] { play, ok, cancel }) { b.AutoSize = false; b.Size = new Size(120, 34); b.Top = 414; }
            play.Left = 12; cancel.Left = 500; ok.Left = 628;
            f.Controls.AddRange(new Control[] { new Label { Text = "Search by name, ID or subtitle", Left = 12, Top = 8, AutoSize = true }, box, found, play, cancel, ok });
            f.AcceptButton = ok; f.CancelButton = cancel;
            fill();
            Theme.Apply(f);
            f.ResumeLayout(false); f.PerformLayout();
            f.ActiveControl = box;
            var result = f.ShowDialog(this);
            StopSound();
            return result == DialogResult.OK && found.CurrentRow != null ? (Track)found.CurrentRow.Tag : null;
        }
    }

    void BulkAssign(string[] paths) {
        if (tracks.Count == 0) throw new Exception("Open a hero or soundbank first. Files are matched to the tracks in the open list.");
        if (paths == null)
            using (var d = new OpenFileDialog { Title = "Pick the files to import", Multiselect = true, Filter = "Audio|*.wav;*.mp3;*.ogg;*.m4a;*.flac", InitialDirectory = Path.Combine(Root, "Input_Audio") }) {
                if (d.ShowDialog(this) != DialogResult.OK) return;
                paths = d.FileNames;
            }
        var files = AudioFiles(paths);
        if (files.Length == 0) throw new Exception("No wav, mp3, ogg, m4a or flac files found there.");

        var rows = files.Select(file => new BulkRow {
            File = file, How = "Not matched, click to choose",
            Close = tracks.Select(t => new KeyValuePair<Track, double>(t, Score(file, t))).Where(p => p.Value >= 0.3).OrderByDescending(p => p.Value).Take(8).ToList()
        }).ToList();
        // Best matches claim their tracks first, one file per track
        var used = new HashSet<Track>();
        foreach (var found in rows.SelectMany(r => r.Close.Select(c => new { Row = r, Target = c.Key, Score = c.Value })).Where(x => x.Score >= 0.6).OrderByDescending(x => x.Score)) {
            if (found.Row.Target != null || used.Contains(found.Target)) continue;
            found.Row.Target = found.Target; used.Add(found.Target);
            int same = tracks.Count(t => t.Name == found.Target.Name);
            found.Row.How = found.Score >= 1 ? "ID match" : found.Score < 0.99 ? "Close, check" : same > 1 ? "Same name on " + same + " tracks, check" : "Name match";
        }

        using (var f = new Form { Text = "Bulk assign " + files.Length + " file(s)", ClientSize = new Size(960, 500), StartPosition = FormStartPosition.CenterParent, FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false }) {
            f.SuspendLayout();
            f.AutoScaleDimensions = new SizeF(96F, 96F); f.AutoScaleMode = AutoScaleMode.Dpi; f.Font = Font;
            var table = Table("Importing", "Assign to", "Match");
            table.Left = 12; table.Top = 36; table.Width = 936; table.Height = 406;
            table.Columns[0].FillWeight = 80; table.Columns[1].FillWeight = 150; table.Columns[2].FillWeight = 70;
            foreach (var row in rows) table.Rows.Add(Path.GetFileName(row.File), "", "");
            Action refresh = () => {
                for (int i = 0; i < rows.Count; i++) {
                    table.Rows[i].Cells[1].Value = rows[i].Target == null ? "-" : Describe(rows[i].Target);
                    table.Rows[i].Cells[2].Value = rows[i].How;
                }
            };
            Action<BulkRow, Track> give = (row, target) => {
                if (target != null)
                    foreach (var other in rows.Where(o => o != row && o.Target == target)) { other.Target = null; other.How = "Its track went to another file"; }
                row.Target = target; row.How = target == null ? "Skipped" : "Chosen by you";
                refresh();
            };
            table.CellClick += (s, e) => {
                if (e.RowIndex < 0) return;
                var row = rows[e.RowIndex];
                var menu = Popup();
                foreach (var close in row.Close) {
                    var target = close.Key;
                    Item(menu, (Math.Floor(close.Value * 100) + "%   " + Describe(target)).Replace("&", "&&"), () => give(row, target));
                }
                if (row.Close.Count > 0) menu.Items.Add(new ToolStripSeparator());
                Item(menu, "Choose from all tracks...", () => { var target = PickTrack(row.File); if (target != null) give(row, target); });
                Item(menu, "Don't import this file", () => give(row, null));
                menu.Show(Cursor.Position);
            };
            var playFile = Button("Play file", () => { if (table.CurrentRow != null) PlayFile(rows[table.CurrentRow.Index].File); });
            var playOriginal = Button("Play original", () => {
                if (table.CurrentRow != null && rows[table.CurrentRow.Index].Target != null) Play(rows[table.CurrentRow.Index].Target, false);
            });
            var stop = Button("Stop", StopSound);
            var ok = new RoundButton { Text = "Assign", DialogResult = DialogResult.OK };
            var cancel = new RoundButton { Text = "Cancel", DialogResult = DialogResult.Cancel };
            foreach (var b in new Control[] { playFile, playOriginal, stop, ok, cancel }) { b.AutoSize = false; b.Size = new Size(120, 34); b.Top = 454; }
            playFile.Left = 12; playOriginal.Left = 140; stop.Left = 268; cancel.Left = 700; ok.Left = 828;
            f.Controls.AddRange(new Control[] { new Label { Text = "Click a row to change where the file goes.", Left = 12, Top = 10, AutoSize = true }, table, playFile, playOriginal, stop, cancel, ok });
            f.CancelButton = cancel;
            refresh();
            Theme.Apply(f);
            f.ResumeLayout(false); f.PerformLayout();
            var result = f.ShowDialog(this);
            StopSound();
            if (result != DialogResult.OK) return;
        }
        var chosen = rows.Where(r => r.Target != null).ToList();
        if (chosen.Count == 0) return;
        Checkpoint();
        try { foreach (var row in chosen) AssignTrack(row.Target, Import(row.File)); }
        finally { Show_(); Autosave(); }
        status.Text = chosen.Count + " of " + rows.Count + " files assigned. Ctrl+Z undoes all of them.";
    }

    Stopwatch clock;
    double playLength;
    // Bytes 28-31 of a wav are its bytes per second
    void StartClock(string wav) {
        var w = File.ReadAllBytes(wav);
        playLength = w.Length > 44 && U(w, 28) > 0 ? (w.Length - 44) / (double)U(w, 28) : 0;
        clock = Stopwatch.StartNew();
    }
    // 0 to 1 while something is playing, otherwise -1
    double Progress() {
        if (player == null || clock == null || playLength <= 0) return -1;
        double done = clock.Elapsed.TotalSeconds / playLength;
        return done > 1 ? -1 : done;
    }
#if DEV
    // Only in builds made here: BuildApp.bat defines DEV when MakeRelease.ps1 is next to it
    [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
    static extern int DwmGetWindowAttribute(IntPtr window, int attribute, out Frame frame, int size);
    struct Frame { public int Left, Top, Right, Bottom; }
    delegate bool WindowFound(IntPtr window, IntPtr data);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern bool EnumThreadWindows(uint thread, WindowFound found, IntPtr data);
    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    static extern uint GetCurrentThreadId();
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern bool IsWindowVisible(IntPtr window);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern bool GetWindowRect(IntPtr window, out Frame frame);
    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Auto)]
    static extern int GetClassName(IntPtr window, System.Text.StringBuilder name, int size);

    // Widens the picture to take in open menus and lists that stick out of the window
    static Rectangle WithPopups(Rectangle area) {
        EnumThreadWindows(GetCurrentThreadId(), (window, data) => {
            var name = new System.Text.StringBuilder(64);
            GetClassName(window, name, name.Capacity);
            Frame r;
            if (IsWindowVisible(window) && (Control.FromHandle(window) is ToolStripDropDown || name.ToString() == "ComboLBox") && GetWindowRect(window, out r))
                area = Rectangle.Union(area, Rectangle.FromLTRB(r.Left, r.Top, r.Right, r.Bottom));
            return true;
        }, IntPtr.Zero);
        return area;
    }

    // F12 takes it at once, also while a menu or dialog is open
    class ScreenshotKey : IMessageFilter {
        public Action Take;
        public bool PreFilterMessage(ref Message m) {
            if (m.Msg != 0x100 || (int)m.WParam != (int)Keys.F12) return false;
            Take();
            return true;
        }
    }

    void AddScreenshotButton(Control bar) {
        Control button = null;
        Action take = () => {
            var window = Form.ActiveForm ?? this;
            try {
                button.Visible = false; // keeps it out of the picture
                window.Refresh(); Application.DoEvents(); System.Threading.Thread.Sleep(150);
                // The window as seen, without its invisible resize borders
                Frame r;
                var area = DwmGetWindowAttribute(window.Handle, 9, out r, 16) == 0 ? Rectangle.FromLTRB(r.Left, r.Top, r.Right, r.Bottom) : window.Bounds;
                area = WithPopups(area);
                var folder = Path.Combine(Root, "Screenshots");
                Directory.CreateDirectory(folder);
                var file = Path.Combine(folder, DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss-fff") + ".png");
                using (var picture = new Bitmap(area.Width, area.Height)) {
                    using (var g = Graphics.FromImage(picture)) g.CopyFromScreen(area.Location, Point.Empty, area.Size);
                    picture.Save(file, System.Drawing.Imaging.ImageFormat.Png);
                }
                status.Text = "Screenshot saved: " + file;
            }
            catch (Exception ex) { Log("Screenshot: " + ex); MessageBox.Show(window, ex.Message); }
            finally { button.Visible = true; }
        };
        // The button waits 3 seconds: clicking it closes menus, so they are opened during the count
        var countdown = new System.Windows.Forms.Timer { Interval = 1000 };
        int left = 0;
        string before = "";
        countdown.Tick += (s, e) => {
            if (--left > 0) { status.Text = "Screenshot in " + left + "..."; return; }
            countdown.Stop();
            status.Text = before;
            take();
        };
        button = Button("Save screenshot", () => {
            if (!countdown.Enabled) before = status.Text;
            left = 3;
            status.Text = "Screenshot in 3... open your menu now";
            countdown.Stop(); countdown.Start();
        });
        bar.Controls.Add(button);
        Application.AddMessageFilter(new ScreenshotKey { Take = take });
    }
#endif

    // Plays a wav from that many seconds in, by cutting off what comes before
    void PlayFrom(string wav, double skip) {
        if (skip > 0.005) {
            var w = File.ReadAllBytes(wav);
            int p = 12;
            while (p + 8 <= w.Length && Tag(w, p) != "data") p += 8 + (int)U(w, p + 4) + ((int)U(w, p + 4) & 1);
            int head = p + 8, block = w.Length > 33 ? BitConverter.ToUInt16(w, 32) : 0;
            if (head < w.Length && block > 0) {
                int size = (int)Math.Min(U(w, p + 4), w.Length - head);
                int cut = (int)Math.Min(size, (long)(skip * U(w, 28)) / block * block);
                var part = new byte[head + size - cut];
                Array.Copy(w, part, head);
                Array.Copy(w, head + cut, part, head, size - cut);
                BitConverter.GetBytes(part.Length - 8).CopyTo(part, 4);
                BitConverter.GetBytes(size - cut).CopyTo(part, p + 4);
                wav = Path.Combine(Temp, "seek.wav");
                File.WriteAllBytes(wav, part);
            }
        }
        player = new System.Media.SoundPlayer(wav); player.Play(); StartClock(wav);
    }
    void AddPlaybackBar() {
        var bar = new Panel { Dock = DockStyle.Bottom, Height = 6 };
        double shown = -1;
        bar.Paint += (s, e) => {
            if (shown < 0) return;
            using (var b = new SolidBrush(Theme.Accent)) e.Graphics.FillRectangle(b, 0, 0, (float)(bar.Width * shown), bar.Height);
        };
        var tick = new Timer { Interval = 30 };
        tick.Tick += (s, e) => { var now = Progress(); if (now != shown) { shown = now; bar.Invalidate(); } };
        tick.Start();
        Controls.Add(bar);
    }

    // Decodes to a small mono copy and keeps the loudest sample of each slice
    void LoadWave(WaveView wave, string file) {
        var wav = Path.Combine(Temp, "wave.wav");
        Run(Cfg("Ffmpeg"), "-y -i " + Q(file) + " -ac 1 -ar 8000 -c:a pcm_s16le " + Q(wav));
        var b = File.ReadAllBytes(wav);
        int p = 12;
        while (p + 8 <= b.Length && Tag(b, p) != "data") p += 8 + (int)U(b, p + 4) + ((int)U(b, p + 4) & 1);
        int count = p + 8 <= b.Length ? Math.Min((int)U(b, p + 4), b.Length - p - 8) / 2 : 0;
        if (count == 0) throw new Exception("There is no audio in " + Path.GetFileName(file));
        var peaks = new float[Math.Max(1, count / 8)]; // one per millisecond, for zooming in
        const float top = 32768; // full scale for both, so loudness can be compared too
        for (int i = 0; i < count; i++) {
            int slice = (int)((long)i * peaks.Length / count);
            float level = Math.Abs((int)BitConverter.ToInt16(b, p + 8 + i * 2));
            peaks[slice] = Math.Max(peaks[slice], level);
        }
        for (int i = 0; i < peaks.Length; i++) peaks[i] /= top;
        wave.Peaks = peaks;
        wave.Length = wave.End = count / 8000.0;
    }

    // Keeps everyday controls on screen. The rest go in the Menu button or the list's right-click menu.
    void Declutter(Control top, Control bottom) {
        foreach (var panel in new[] { top, bottom })
            foreach (var c in panel.Controls.Cast<Control>().ToList()) {
                if (c == format || new[] { "Settings", "Log", "New project", "Projects", "Save as", "Project info", "Autoplay", "Clear", "Export selected...", "Edit...", "Favorite" }.Contains(c.Text))
                    panel.Controls.Remove(c);
                else if (c.Text.StartsWith("Search (")) c.Text = "Search";
                else if (c.Text == "Favorites" || c.Text == "Replaced") top.Controls.Add(c);
            }

        var main = Popup();
        Item(main, "New project", NewProject); Item(main, "Projects", OpenProject);
        Item(main, "Save as", SaveAs); Item(main, "Project info", ProjectInfo);
        main.Items.Add(new ToolStripSeparator());
        Item(main, "Undo  (Ctrl+Z)", Undo); Item(main, "Redo  (Ctrl+Shift+Z)", Redo);
        Item(main, "Import old mod...", ImportMod);
        Item(main, "Share export...", Share);
        Item(main, "Clear cache", ClearCache);
        Item(main, "Settings", Settings); Item(main, "Log", OpenLog);
        Button menuButton = null;
        menuButton = Button("Menu", () => main.Show(menuButton, 0, menuButton.Height));
        top.Controls.Add(menuButton);

        var rows = Popup();
        Item(rows, "Play original", () => Play(false)); Item(rows, "Play mine", () => Play(true)); Item(rows, "Autoplay from here", Autoplay);
        rows.Items.Add(new ToolStripSeparator());
        Item(rows, "Assign file...", () => Assign(null));
        var mute = Item(rows, "Mute", Mute);
        rows.Opening += (s, e) => mute.Text = Selected().Count > 0 && Selected().All(Muted) ? "Unmute" : "Mute";
        Item(rows, "Edit...", EditSound); Item(rows, "Edit subtitle...", EditSubtitle);
        Item(rows, "Clear audio replacement", Clear); Item(rows, "Clear subtitle edit", ClearSubtitle);
        Item(rows, "Favorite on/off  (F)", ToggleFavorite);
        rows.Items.Add(new ToolStripSeparator());
        var export = new ToolStripMenuItem("Export as");
        var kinds = (ToolStripDropDownMenu)export.DropDown;
        kinds.ShowImageMargin = false; kinds.Renderer = new MenuColors();
        kinds.Opening += (s, e) => kinds.BackColor = Theme.Field;
        foreach (string kind in format.Items) {
            var ext = kind;
            export.DropDownItems.Add(ext, null, (s, e) => { Log("Clicked: Export as " + ext); Safe(() => { format.SelectedItem = ext; Export(); }); });
        }
        rows.Items.Add(export);
        grid.ContextMenuStrip = rows;
        grid.CellMouseDown += (s, e) => {
            if (e.Button != MouseButtons.Right || e.RowIndex < 0 || grid.Rows[e.RowIndex].Selected) return;
            grid.ClearSelection(); grid.CurrentCell = grid[0, e.RowIndex]; grid.Rows[e.RowIndex].Selected = true;
        };

        // Boxes are greyed out, not hidden, so nothing on the top row shifts.
        Action fit = () => {
            hero.Enabled = !Everything;
            skin.Enabled = !Everything && skin.Items.Count > 0;
            lang.Enabled = Voice || Everything;
            area.Enabled = !Everything;
        };
        mode.SelectedIndexChanged += (s, e) => fit();
        fit();
    }

    static ContextMenuStrip Popup() {
        var m = new ContextMenuStrip { ShowImageMargin = false, Renderer = new MenuColors() };
        m.Opening += (s, e) => m.BackColor = Theme.Field;
        return m;
    }
    ToolStripItem Item(ContextMenuStrip menu, string text, Action act) {
        return menu.Items.Add(text, null, (s, e) => { Log("Clicked: " + text); Safe(act); });
    }

    // Length filter: 0 means no limit on that side
    double minSecs, maxSecs;
    Button lengthButton;
    bool InLength(Track t) {
        if (minSecs <= 0 && maxSecs <= 0) return true;
        return t.Secs > 0 && t.Secs >= minSecs && (maxSecs <= 0 || t.Secs <= maxSecs);
    }
    void SetLengthFilter(double min, double max) {
        minSecs = min; maxSecs = max;
        var from = min.ToString("0.##", CultureInfo.InvariantCulture); var to = max.ToString("0.##", CultureInfo.InvariantCulture);
        lengthButton.Text = min <= 0 && max <= 0 ? "Filter" : max <= 0 ? "Filter: " + from + "s+" : "Filter: " + from + "-" + to + "s";
    }
    // Lengths are normally read only for rows on screen, so the filter needs the rest read first
    void MeasureForFilter() {
        if (minSecs <= 0 && maxSecs <= 0) return;
        if (!MeasureLengths()) SetLengthFilter(0, 0); // half-read lengths would hide the wrong tracks
    }
    // Rows get their lengths as they scroll into view, so sorting by Seconds has to read the rest first
    void SortByLength() {
        if (grid.SortedColumn != grid.Columns["s"] || !tracks.Any(t => t.Wem != null && t.Secs <= 0 && !measured.Contains(t))) return;
        if (MeasureLengths()) Show_(); // fills the list again in the right order
        else foreach (DataGridViewRow row in grid.Rows) row.Cells["s"].Value = ((Track)row.Tag).Secs; // cancelled
    }
    // false if cancelled
    bool MeasureLengths() {
        if (busy || game == null) return true;
        var missing = tracks.Where(t => t.Wem != null && t.Secs <= 0 && !measured.Contains(t)).ToList();
        if (missing.Count == 0) return true;
        BeginJob();
        try {
            for (int i = 0; i < missing.Count; i++) {
                Step("Reading lengths, " + (i + 1) + " of " + missing.Count, i, missing.Count);
                var t = missing[i];
                try {
                    var file = FindWem(t.Wem);
                    if (file != null) t.Secs = WemSeconds(File.ReadAllBytes(file));
                }
                catch (Exception ex) { Log("Length of " + t.Wem + ": " + ex.Message); }
                measured.Add(t);
            }
        }
        catch (OperationCanceledException) { return false; }
        finally { EndJob(); }
        return true;
    }
    void LengthFilter() {
        using (var f = new Form { Text = "Filter by length", ClientSize = new Size(300, 140), StartPosition = FormStartPosition.CenterParent, FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false }) {
            f.SuspendLayout();
            f.AutoScaleDimensions = new SizeF(96F, 96F); f.AutoScaleMode = AutoScaleMode.Dpi; f.Font = Font;
            var min = new NumericUpDown { Left = 170, Top = 14, Width = 110, Maximum = 3600, DecimalPlaces = 2, Increment = 0.5m, Value = (decimal)minSecs };
            var max = new NumericUpDown { Left = 170, Top = 50, Width = 110, Maximum = 3600, DecimalPlaces = 2, Increment = 0.5m, Value = (decimal)maxSecs };
            var apply = new RoundButton { Text = "Apply", DialogResult = DialogResult.OK, Left = 170, Top = 94, Size = new Size(110, 34) };
            var clear = new RoundButton { Text = "Clear", DialogResult = DialogResult.No, Left = 20, Top = 94, Size = new Size(110, 34) };
            f.Controls.AddRange(new Control[] { new Label { Text = "Min seconds", Left = 20, Top = 18, AutoSize = true }, min,
                new Label { Text = "Max seconds (0 = any)", Left = 20, Top = 54, AutoSize = true }, max, clear, apply });
            f.AcceptButton = apply;
            Theme.Apply(f);
            f.ResumeLayout(false); f.PerformLayout();
            var result = f.ShowDialog(this);
            if (result == DialogResult.OK) {
                double a = (double)min.Value, z = (double)max.Value;
                if (z > 0 && z < a) { var swap = a; a = z; z = swap; }
                SetLengthFilter(a, z);
            }
            else if (result == DialogResult.No) SetLengthFilter(0, 0);
            else return;
        }
        Show_();
    }

    HashSet<Track> measured = new HashSet<Track>();
    // Reads one missing length per tick, only for rows on screen, so big folders stay quick
    void FillLength() {
        if (busy || game == null || !CanFocus) return;
        int first = grid.FirstDisplayedScrollingRowIndex;
        if (first < 0) return;
        int last = Math.Min(grid.Rows.Count, first + grid.DisplayedRowCount(true));
        for (int i = first; i < last; i++) {
            var t = grid.Rows[i].Tag as Track;
            if (t == null || t.Wem == null || t.Secs > 0 || !measured.Add(t)) continue;
            try {
                var file = FindWem(t.Wem);
                if (file != null) grid.Rows[i].Cells[1].Value = t.Secs = WemSeconds(File.ReadAllBytes(file));
            }
            catch (Exception ex) { Log("Length of " + t.Wem + ": " + ex.Message); }
            return;
        }
    }

    static double WemSeconds(byte[] b) {
        double bytesPerSec = 0;
        for (int p = 12; p + 8 <= b.Length; ) {
            var tag = Tag(b, p); int n = (int)U(b, p + 4);
            if (tag == "fmt " && p + 24 <= b.Length) {
                double rate = U(b, p + 12); bytesPerSec = U(b, p + 16);
                // Vorbis stores the sample count, which is exact
                if (BitConverter.ToUInt16(b, p + 8) == 0xFFFF && n >= 28 && p + 36 <= b.Length && rate > 0) return Math.Round(U(b, p + 32) / rate, 2);
            }
            if (tag == "data" && bytesPerSec > 0) return Math.Round(n / bytesPerSec, 2);
            if (n < 0) break;
            p += 8 + n + (n & 1);
        }
        return 0;
    }

    // Stops a build before it starts if any replacement file is gone
    void CheckFiles() {
        var gone = voicePicks.Values.Concat(picks.Values.SelectMany(b => b.Values)).Distinct().Where(f => !File.Exists(f)).ToList();
        if (gone.Count > 0) throw new Exception(gone.Count + " audio file(s) are missing. Assign them again or clear them:\n\n"
            + string.Join("\n", gone.Take(15).ToArray()) + (gone.Count > 15 ? "\n..." : ""));
    }

    // Favorites and where each sound lives ("bank or wem|path|original name"), shared by every project
    Dictionary<string, object> favorites, places;
    Dictionary<string, object> Favorites() { return favorites ?? (favorites = Load("favorites.json")); }
    Dictionary<string, object> Places() { return places ?? (places = Load("places.json")); }
    bool IsFavorite(Track t) { return Favorites().ContainsKey(t.Id.ToString()); }

    void Remember(Track t) {
        var path = t.Wem ?? t.Bank;
        if (t.Id == 0 || string.IsNullOrEmpty(path)) return;
        var place = (t.Wem != null ? "wem|" : "bank|") + path + "|" + t.Name;
        if (Str(Places(), t.Id.ToString()) == place) return;
        Places()[t.Id.ToString()] = place;
        WriteSafe(Path.Combine(Data, "places.json"), json.Serialize(Places()));
    }

    void SaveFavorites() { WriteSafe(Path.Combine(Data, "favorites.json"), json.Serialize(Favorites())); }

    void ToggleFavorite() {
        var sel = Selected().Where(t => t.Id != 0).ToList();
        if (sel.Count == 0) throw new Exception("Select a track to favorite first.");
        bool add = !sel.All(IsFavorite);
        foreach (var t in sel) {
            if (add) { Remember(t); Favorites()[t.Id.ToString()] = true; }
            else Favorites().Remove(t.Id.ToString());
        }
        SaveFavorites();
        Show_();
    }

    string HeroKey(string bankPath) {
        var n = SkinNumber(Path.GetFileName(bankPath));
        return n == "" ? null : map.Keys.FirstOrDefault(k => !SkinOf.ContainsKey(k) && HeroId(k) == n.Substring(0, 4));
    }
    string WhereIs(string[] place) {
        if (place[0] == "bank") { var key = HeroKey(place[1]); return key == null ? Path.GetFileName(place[1]) : "SFX: " + Display(key); }
        foreach (var voice in VoiceDb())
            foreach (Dictionary<string, object> line in (System.Collections.IEnumerable)voice.Value)
                if (Str(line, "WemPath") == place[1] || Str(line, Langs[1]) == place[1] || Str(line, Langs[2]) == place[1]) return "Voice: " + Display(voice.Key);
        return "Streamed file";
    }
    // Goes to a voice line the way you would by hand: drop-downs, tree, then the row
    void OpenVoice(string name, string wem) {
        var voice = VoiceDb().FirstOrDefault(v => ((System.Collections.IEnumerable)v.Value).Cast<Dictionary<string, object>>()
            .Any(l => Str(l, "WemPath") == wem || Str(l, Langs[1]) == wem || Str(l, Langs[2]) == wem)).Key;
        if (voice == null) { ShowOne(name, wem); return; } // not a voice line
        var owner = VoiceHero(voice);
        syncing = true;
        try {
            SetLengthFilter(0, 0); filter.Text = "";
            mode.SelectedIndex = 1; area.SelectedIndex = 0;
            for (int i = 0; i < Langs.Length; i++) if (wem.Contains("/" + Langs[i] + "/")) lang.SelectedIndex = i;
            hero.SelectedItem = hero.Items.Contains(voice) ? voice : owner;
            if (skin.Items.Contains(voice)) skin.SelectedItem = voice;
            LoadVoice();

            var number = Regex.Match(name, @"vo_(\d{4})").Groups[1].Value;
            var bankName = number == "" ? null : Banks().Where(b => b.StartsWith("bnk_vo_" + number)).OrderBy(b => b.EndsWith("001.bnk") ? 0 : 1).FirstOrDefault();
            var node = bankName == null ? null : tree.Nodes.Find(bankName, true).FirstOrDefault();
            if (node == null) node = tree.Nodes.Cast<TreeNode>().FirstOrDefault(n => n.Text == Display(owner));
            tree.SelectedNode = node;
            if (node != null) node.EnsureVisible();
        }
        finally { syncing = false; }
        foreach (DataGridViewRow row in grid.Rows)
            if (((Track)row.Tag).Wem == wem) { grid.ClearSelection(); grid.CurrentCell = row.Cells[0]; row.Selected = true; break; }
    }

    void OpenPlace(string[] place, string id) {
        if (place[0] == "wem") { OpenVoice(place[2], place[1]); return; }
        SetLengthFilter(0, 0); filter.Text = "";
        LoadFile(place[1], HeroKey(place[1]));
        foreach (DataGridViewRow row in grid.Rows)
            if (((Track)row.Tag).Id.ToString() == id) { grid.ClearSelection(); grid.CurrentCell = row.Cells[0]; row.Selected = true; break; }
    }

    // Either the favorites or what this project replaces. Double-click opens, Delete removes from that list.
    void Review(bool favoritesOnly) {
        Action open = null;
        var heading = (favoritesOnly ? "Favorites" : "Replaced in this project") + " (double-click opens, Delete removes)";
        using (var f = new Form { Text = heading, ClientSize = new Size(900, 440), StartPosition = FormStartPosition.CenterParent, Font = Font }) {
            var list = new ListView { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, BackColor = Theme.Card, ForeColor = Theme.Fore };
            list.Columns.Add("Name", favoritesOnly ? 420 : 320); list.Columns.Add("Where", favoritesOnly ? 180 : 150);
            if (!favoritesOnly) { list.Columns.Add("Replaced with", 200); list.Columns.Add("Subtitle", 200); }
            Action<string[], string, string, Action> add = (place, id, file, remove) => {
                list.Items.Add(new ListViewItem(new[] { place[2], WhereIs(place), file })
                    { Tag = new Action[] { () => OpenPlace(place, id), remove } });
            };
            Func<string, string, string, string[]> placeFor = (id, kind, path) => {
                var known = Str(Places(), id).Split('|');
                return new[] { kind, path, known.Length == 3 ? known[2] : id };
            };
            if (favoritesOnly) {
                foreach (var id in Favorites().Keys.ToList()) {
                    var place = Str(Places(), id).Split('|');
                    var key = id;
                    if (place.Length == 3) add(place, key, "", () => { Favorites().Remove(key); SaveFavorites(); });
                }
            } else {
                foreach (var bankPicks in picks)
                    foreach (var t in bankPicks.Value) {
                        var b = bankPicks.Key; var key = t.Key;
                        add(placeFor(key.ToString(), "bank", b), key.ToString(), Path.GetFileName(t.Value), () => picks[b].Remove(key));
                    }
                var rows = new Dictionary<string, ListViewItem>(); // wem path -> its row
                foreach (var t in voicePicks) {
                    var wem = t.Key; var id = Path.GetFileNameWithoutExtension(wem);
                    add(placeFor(id, "wem", wem), id, Path.GetFileName(t.Value), () => voicePicks.Remove(wem));
                    rows[wem] = list.Items[list.Items.Count - 1];
                    rows[wem].SubItems.Add("");
                }
                // Edited subtitles, keyed "culture|vo_12345678". A line with replaced audio shows both on one row.
                var byNumber = LinesByNumber();
                foreach (var group in subEdits.Keys.ToList().GroupBy(k => k.Split('|')[1])) {
                    var number = group.Key; var keys = group.ToList();
                    var shown = string.Join("  |  ", keys.Select(k => (keys.Count > 1 ? k.Split('|')[0] + ": " : "") + subEdits[k]).ToArray());
                    Action remove = () => { foreach (var k in keys) subEdits.Remove(k); };
                    // The replaced audio can be in any language, whichever language the subtitle is in
                    var wems = byNumber[number]
                        .SelectMany(l => new[] { Str(l, "WemPath"), Str(l, Langs[1]), Str(l, Langs[2]) })
                        .Where(rows.ContainsKey).Distinct().ToList();
                    foreach (var wem in wems) {
                        rows[wem].SubItems[3].Text = shown;
                        var actions = (Action[])rows[wem].Tag; var removeAudio = actions[1];
                        // the subtitle goes with the last audio row that shows it
                        actions[1] = () => { removeAudio(); if (!wems.Any(voicePicks.ContainsKey)) remove(); };
                    }
                    if (wems.Count > 0) continue;
                    var column = Math.Max(0, Array.IndexOf(Cultures, keys[0].Split('|')[0]));
                    var line = SubtitleLine(byNumber[number], column == 0 ? "WemPath" : Langs[column]);
                    var item = line != null
                        ? new ListViewItem(new[] { line[0], WhereIs(new[] { "wem", line[1], line[0] }), "", shown })
                        : new ListViewItem(new[] { number, number.StartsWith("label:") ? "Speaker name" : "Voice", "", shown }); // no voice list has this line any more
                    item.Tag = new Action[] { line == null ? (Action)null : () => OpenPlace(new[] { "wem", line[1], line[0] }, ""), remove };
                    list.Items.Add(item);
                }
            }
            list.KeyDown += (s, e) => {
                if (e.KeyCode != Keys.Delete) return;
                // Favorites aren't part of the mod, so removing one leaves undo, redo and the last build alone
                if (!favoritesOnly) Checkpoint();
                foreach (ListViewItem item in list.SelectedItems) { ((Action[])item.Tag)[1](); item.Remove(); }
                if (!favoritesOnly) Autosave();
            };
            list.DoubleClick += (s, e) => {
                if (list.SelectedItems.Count == 0) return;
                open = ((Action[])list.SelectedItems[0].Tag)[0]; f.DialogResult = DialogResult.OK;
            };
            f.Controls.Add(list);
            Theme.Apply(f); f.Padding = new Padding(0);
            f.ShowDialog(this);
        }
        Show_();
        if (open != null) open();
    }

    static App self;
    static bool busy;
    // Ignores clicks and keys while a tool runs, so the window can repaint without starting a second job
    class InputBlock : IMessageFilter {
        public IntPtr Allow; // the Cancel button still gets clicks
        public bool PreFilterMessage(ref Message m) {
            return m.HWnd != Allow && ((m.Msg >= 0x100 && m.Msg <= 0x109) || (m.Msg >= 0x201 && m.Msg <= 0x20A)); // 0x20A is the mouse wheel
        }
    }
    static void AwaitTool(Process p) {
        if (self != null && self.job != null) { while (!p.WaitForExit(30)) Application.DoEvents(); return; }
        if (busy || self == null) { p.WaitForExit(); return; }
        var block = new InputBlock();
        busy = true; self.auto.Stop(); self.grid.AllowDrop = false; self.UseWaitCursor = true;
        Application.AddMessageFilter(block);
        try { while (!p.WaitForExit(30)) Application.DoEvents(); }
        finally { Application.RemoveMessageFilter(block); busy = false; self.grid.AllowDrop = true; self.UseWaitCursor = false; }
    }

    // Runs slow work on another thread so the window keeps repainting. Clicks and keys are ignored meanwhile.
    // The work must not touch the window.
    static T Background<T>(Func<T> work) {
        if (busy || self == null) return work();
        var block = new InputBlock();
        busy = true; self.auto.Stop(); self.grid.AllowDrop = false; Application.UseWaitCursor = true;
        Application.AddMessageFilter(block);
        try {
            var task = System.Threading.Tasks.Task.Factory.StartNew(work);
            while (!((IAsyncResult)task).AsyncWaitHandle.WaitOne(30)) Application.DoEvents();
            return task.GetAwaiter().GetResult(); // rethrows what the work threw
        }
        finally { Application.RemoveMessageFilter(block); busy = false; self.grid.AllowDrop = true; Application.UseWaitCursor = false; }
    }

    static string Slot(string path, uint id) { return Regex.Match(path, LanguageFolder).Value + ":" + id; }
    static string Slot(string wem) { uint id; uint.TryParse(Path.GetFileNameWithoutExtension(wem), out id); return Slot(wem, id); }
    string Slot(Track t) { return t.Wem != null ? Slot(t.Wem) : Slot(t.Bank, t.Id); }

    // Progress bar and Cancel button for long jobs
    Panel progress; ProgressBar meter; Button cancel; InputBlock job; bool cancelled;
    void AddProgressBar() {
        progress = new Panel { Dock = DockStyle.Bottom, Height = 34, Visible = false };
        meter = new ProgressBar { Dock = DockStyle.Fill };
        cancel = new RoundButton { Text = "Cancel", Dock = DockStyle.Right, Width = 90 };
        cancel.Click += (s, e) => { cancelled = true; status.Text = "Cancelling..."; };
        progress.Controls.Add(meter); progress.Controls.Add(cancel);
        Controls.Add(progress);
    }
    void BeginJob() {
        cancelled = false; meter.Value = 0; // the bar appears at the first Step, so a job with nothing to do doesn't move the window around
        job = new InputBlock { Allow = cancel.Handle };
        busy = true; auto.Stop(); grid.AllowDrop = false;
        Application.AddMessageFilter(job);
    }
    // Safe to call twice
    void EndJob() {
        if (job == null) return;
        Application.RemoveMessageFilter(job); job = null;
        busy = false; grid.AllowDrop = true;
        if (!progress.Visible) return;
        progress.Visible = false;
        Invalidate(true); // repaints what was left behind where the buttons sat while the bar was up
    }
    // Shows where a job is up to, and stops it here if Cancel was clicked
    void Step(string text, int done, int total) {
        if (!cancelled) status.Text = text;
        progress.Visible = true;
        meter.Maximum = Math.Max(1, total); meter.Value = Math.Min(done, meter.Maximum);
        Application.DoEvents();
        if (cancelled) throw new OperationCanceledException();
    }

    // A streamed sound's opening is also stored in a soundbank, which has to be replaced too
    void AddOpenings(Dictionary<string, Dictionary<uint, string>> all) {
        var voices = new HashSet<string>();
        foreach (System.Collections.IEnumerable lines in VoiceDb().Values)
            foreach (Dictionary<string, object> line in lines)
                foreach (var k in new[] { "WemPath", Langs[1], Langs[2] }) voices.Add(Str(line, k));
        var wanted = new Dictionary<uint, KeyValuePair<string, string>>(); // id -> language, audio file
        foreach (var pick in voicePicks) {
            uint id;
            if (!voices.Contains(pick.Key) && uint.TryParse(Path.GetFileNameWithoutExtension(pick.Key), out id))
                wanted[id] = new KeyValuePair<string, string>(Regex.Match(pick.Key, LanguageFolder).Value, pick.Value);
        }
        if (wanted.Count == 0 || game == null) return;
        if (allFiles == null) allFiles = Background(() => game.All());
        var languages = new HashSet<string>(wanted.Values.Select(v => v.Key));
        var banks = allFiles.Where(f => f.EndsWith(".bnk", StringComparison.OrdinalIgnoreCase) && languages.Contains(Regex.Match(f, LanguageFolder).Value)).ToList();
        for (int n = 0; n < banks.Count; n++) {
            Step("Looking for sound openings, bank " + (n + 1) + " of " + banks.Count, n, banks.Count);
            byte[] data;
            try { data = File.ReadAllBytes(FindBank(banks[n])); }
            catch (Exception ex) { Log("Opening search " + banks[n] + ": " + ex.Message); continue; }
            var s = Sections(data);
            if (!s.ContainsKey("DIDX") || !s.ContainsKey("DATA")) continue;
            for (int i = 0; i < (int)U(data, s["DIDX"] + 4); i += 12) {
                int at = s["DIDX"] + 8 + i;
                uint id = U(data, at); KeyValuePair<string, string> pick;
                if (!wanted.TryGetValue(id, out pick) || pick.Key != Regex.Match(banks[n], LanguageFolder).Value) continue;
                string wemPath;
                if (!Truncated(data.Skip(s["DATA"] + 8 + (int)U(data, at + 4)).Take((int)U(data, at + 8)).ToArray()) || FullWem(banks[n], id, out wemPath) == null) continue;
                if (!all.ContainsKey(banks[n])) all[banks[n]] = new Dictionary<uint, string>();
                all[banks[n]][id] = pick.Value;
            }
        }
    }

    // language -> subtitles, read from the game once each
    Dictionary<string, Dictionary<string, string>> subtitles = new Dictionary<string, Dictionary<string, string>>();
    // The recording's own ID first, then the event's
    string Subtitle(Dictionary<string, object> line) {
        if (game == null) return null;
        var culture = new[] { "en", "zh", "ja" }[Math.Max(0, lang.SelectedIndex)];
        var subs = LoadSubtitles(culture);
        foreach (var name in new[] { Str(line, "DebugName"), Str(line, "EventName") }) {
            var key = Regex.Match(name.ToLowerInvariant(), @"vo_\d{8}").Value;
            string text;
            if (key != "" && subs.TryGetValue(key, out text)) return text;
        }
        return null;
    }
    Dictionary<string, string> LoadSubtitles(string culture) {
        Dictionary<string, string> subs;
        if (!subtitles.TryGetValue(culture, out subs)) {
            status.Text = "Reading subtitles from the game..."; status.Refresh();
            var saved = culture.EndsWith("+all") ? Path.Combine(Root, "logs", "textcache_" + culture + ".tsv") : null;
            var stamp = saved == null ? null : TextStamp();
            subs = ReadTextCache(saved, stamp);
            if (subs == null) {
                try {
                    subs = Background(() => game.Subtitles(culture, Path.Combine(Root, "logs", "subtitles_" + culture + ".txt")));
                    // Kept on disk so the next launch doesn't read all of it again
                    if (saved != null && subs.Count > 0) try { File.WriteAllLines(saved, new[] { stamp }.Concat(subs.Select(s => s.Key + "\t" + s.Value))); }
                        catch (Exception ex) { Log("Text cache: " + ex.Message); }
                }
                catch (Exception ex) { Log("Subtitles: " + ex.Message); subs = new Dictionary<string, string>(); }
            }
            status.Text = "Read " + subs.Count + " pieces of text.";
            subtitles[culture] = subs;
            Log("Subtitle entries read (" + culture + "): " + subs.Count);
        }
        return subs;
    }
    // Changes whenever the game's paks or this app do, so an old text cache isn't used
    string TextStamp() {
        try {
            return File.GetLastWriteTimeUtc(Application.ExecutablePath).Ticks + ";" + string.Join(";", Directory.GetFiles(Cfg("GamePaksDir")).OrderBy(p => p)
                .Select(p => new FileInfo(p)).Select(i => i.Name + "," + i.Length + "," + i.LastWriteTimeUtc.Ticks).ToArray());
        }
        catch (Exception ex) { Log("Text cache: " + ex.Message); return Guid.NewGuid().ToString(); }
    }
    Dictionary<string, string> ReadTextCache(string file, string stamp) {
        try {
            if (file == null || !File.Exists(file) || File.ReadLines(file).FirstOrDefault() != stamp) return null;
            return File.ReadLines(file).Skip(1).Select(l => l.Split(new[] { '\t' }, 2)).ToDictionary(a => a[0], a => a[1]);
        }
        catch (Exception ex) { Log("Text cache: " + ex.Message); return null; }
    }
    static readonly string[] Cultures = { "en", "zh", "ja" };
    // "culture|vo_12345678" -> the new subtitle text
    Dictionary<string, string> subEdits = new Dictionary<string, string>();

    // The key of the subtitle Subtitle() shows for this line, or null if it has none
    string SubKeyOf(Dictionary<string, object> line) {
        var culture = Cultures[Math.Max(0, lang.SelectedIndex)];
        Dictionary<string, string> subs;
        if (!subtitles.TryGetValue(culture, out subs)) return null;
        foreach (var name in new[] { Str(line, "DebugName"), Str(line, "EventName") }) {
            var key = Regex.Match(name.ToLowerInvariant(), @"vo_\d{8}").Value;
            if (key != "" && subs.ContainsKey(key)) return culture + "|" + key;
        }
        return null;
    }

    // The "Strings" view: every piece of the game's text in one table, in place of the tree and the sound list
    Panel textPanel;
    DataGridView textGrid = new DataGridView { Dock = DockStyle.Fill, VirtualMode = true, AllowUserToAddRows = false, AllowUserToDeleteRows = false,
        RowHeadersVisible = false, AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill, SelectionMode = DataGridViewSelectionMode.FullRowSelect };
    TextBox textSearch = new TextBox { Width = 240, MinimumSize = new Size(240, 0) };
    CheckBox textChanged = new CheckBox { Text = "Changed only", AutoSize = true };
    Label textCount = new Label { AutoSize = true };
    List<KeyValuePair<string, string>> textRows = new List<KeyValuePair<string, string>>();
    readonly List<Control> textHidden = new List<Control>();

    bool Strings { get { return mode.SelectedIndex == 3; } }
    string TextCulture { get { return Cultures[lang.SelectedIndex]; } }

    void InitStrings(Control top, Control bottom) {
        var bar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true };
        bar.Controls.AddRange(new Control[] { new Label { Text = "Search text", AutoSize = true }, textSearch, textChanged,
            Button("Change hero names...", RenameHeroes), Button("Find and replace...", ReplaceText), Button("Revert selected", RevertText), textCount });
        textGrid.Columns.Add("k", "Key"); textGrid.Columns.Add("o", "Original"); textGrid.Columns.Add("y", "Yours");
        textGrid.Columns[0].FillWeight = 35; textGrid.Columns[0].ReadOnly = textGrid.Columns[1].ReadOnly = true;
        textGrid.CellValueNeeded += (s, e) => {
            var row = textRows[e.RowIndex];
            e.Value = e.ColumnIndex == 0 ? (row.Key.StartsWith("label:") ? row.Key.Substring(6) : row.Key) : e.ColumnIndex == 1 ? row.Value : TextNow(row);
        };
        textGrid.CellValuePushed += (s, e) => Safe(() => {
            var row = textRows[e.RowIndex];
            var text = Convert.ToString(e.Value).Replace("\r", " ").Replace("\n", " ").Replace("\t", " ").Trim();
            if (text == "") text = row.Value;
            if (text == TextNow(row)) return;
            Checkpoint(); SetText(row, text); Autosave();
        });
        textGrid.KeyDown += (s, e) => { if (e.Control && e.KeyCode == Keys.Z) { e.Handled = true; if (e.Shift) Safe(Redo); else Safe(Undo); } };
        textSearch.TextChanged += (s, e) => Safe(ShowStrings);
        textChanged.CheckedChanged += (s, e) => Safe(ShowStrings);
        textPanel = new Panel { Dock = DockStyle.Fill, Visible = false };
        textPanel.Controls.Add(textGrid); textPanel.Controls.Add(bar);
        Controls.Add(textPanel); textPanel.BringToFront();
        lang.SelectedIndexChanged += (s, e) => Safe(ShowStrings);
        mode.SelectedIndexChanged += (s, e) => Safe(() => {
            // Only the sound controls are swapped out; building the mod stays where it is
            foreach (var c in textHidden) c.Visible = true;
            textHidden.Clear();
            textPanel.Visible = Strings;
            if (Strings) {
                var sound = new List<Control> { tree, grid, area, hero, skin, filter, lengthButton };
                sound.AddRange(top.Controls.Cast<Control>().Where(c => c.Text == "Search" || c.Text == "Search all" || c.Text == "Favorites" || c.Text == "Replaced"));
                sound.AddRange(bottom.Controls.Cast<Control>().Where(c => c != modName && c != install && c.Text != "Mod name" && c.Text != "Build mod"));
                sound.AddRange(Controls.Cast<Control>().Where(c => c is Panel && c.Cursor == Cursors.VSplit)); // the tree's splitter
                foreach (var c in sound.Where(x => x.Visible)) { textHidden.Add(c); c.Visible = false; }
                lang.Enabled = true;
            }
            ShowStrings();
        });
    }

    string TextNow(KeyValuePair<string, string> row) {
        string text;
        return subEdits.TryGetValue(TextCulture + "|" + row.Key, out text) ? text : row.Value;
    }
    void SetText(KeyValuePair<string, string> row, string text) {
        if (text == row.Value) subEdits.Remove(TextCulture + "|" + row.Key);
        else subEdits[TextCulture + "|" + row.Key] = text;
    }

    void ShowStrings() {
        if (textPanel == null || !Strings) return;
        var all = game == null ? new Dictionary<string, string>() : LoadSubtitles(TextCulture + "+all");
        var find = textSearch.Text.Trim();
        Func<string, bool> has = s => s.IndexOf(find, StringComparison.OrdinalIgnoreCase) >= 0;
        textGrid.CancelEdit();
        textGrid.RowCount = 0;
        // Tall enough for a line of text and the theme's padding at any display scale
        textGrid.RowTemplate.Height = TextRenderer.MeasureText("Ag", textGrid.Font).Height + 12;
        textRows = all.Where(r => r.Value.Any(char.IsLetterOrDigit) // leaves out placeholders such as ####
            && (!textChanged.Checked || subEdits.ContainsKey(TextCulture + "|" + r.Key))
            && (find == "" || has(r.Key) || has(r.Value) || has(TextNow(r)))).ToList();
        textGrid.RowCount = textRows.Count;
        textGrid.Invalidate();
        textCount.Text = game == null ? "Set the game Paks folder in Settings to read its text." : textRows.Count + " of " + all.Count;
    }

    void RevertText() {
        var rows = textGrid.SelectedRows.Cast<DataGridViewRow>().Select(r => textRows[r.Index]).ToList();
        if (!rows.Any(r => TextNow(r) != r.Value)) return;
        Checkpoint();
        foreach (var row in rows) SetText(row, row.Value);
        Autosave(); ShowStrings();
    }

    // Replaces in all the text of the chosen language, not only what the search lists
    void ReplaceText() {
        if (game == null) throw new Exception("Set the game Paks folder in Settings first.");
        string from, to; bool exact, words;
        using (var f = new Form { Text = "Find and replace", ClientSize = new Size(420, 176), StartPosition = FormStartPosition.CenterParent,
                FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false, ShowInTaskbar = false }) {
            f.SuspendLayout();
            f.AutoScaleDimensions = new SizeF(96F, 96F); f.AutoScaleMode = AutoScaleMode.Dpi; f.Font = Font;
            var a = new TextBox { Left = 110, Top = 12, Width = 298 };
            var b = new TextBox { Left = 110, Top = 46, Width = 298 };
            var c = new CheckBox { Text = "Match case", Left = 110, Top = 80, AutoSize = true, Checked = true };
            var w = new CheckBox { Text = "Whole words", Left = 250, Top = 80, AutoSize = true, Checked = true };
            var ok = new RoundButton { Text = "Replace all", Left = 298, Top = 126, Width = 110, Height = 34, DialogResult = DialogResult.OK };
            f.Controls.AddRange(new Control[] { new Label { Text = "Find", Left = 12, Top = 16, AutoSize = true }, a,
                new Label { Text = "Replace with", Left = 12, Top = 50, AutoSize = true }, b, c, w, ok });
            f.AcceptButton = ok;
            Theme.Apply(f);
            f.ResumeLayout(false); f.PerformLayout();
            if (f.ShowDialog(this) != DialogResult.OK || a.Text == "") return;
            from = a.Text; to = b.Text; exact = c.Checked; words = w.Checked;
        }
        var pattern = Regex.Escape(from);
        if (words) pattern = @"(?<![\p{L}\p{N}])" + pattern + @"(?![\p{L}\p{N}])";
        // Tags and {placeholders} are matched first so they are left alone
        var find = new Regex(@"(?<keep><[^<>]*>|\{[^{}]*\})|" + pattern, exact ? RegexOptions.None : RegexOptions.IgnoreCase);
        var changes = new List<KeyValuePair<KeyValuePair<string, string>, string>>();
        foreach (var row in LoadSubtitles(TextCulture + "+all")) {
            var now = TextNow(row);
            var text = find.Replace(now, m => m.Groups["keep"].Success ? m.Value : to);
            if (text != now) changes.Add(new KeyValuePair<KeyValuePair<string, string>, string>(row, text));
        }
        if (changes.Count == 0) { MessageBox.Show("Nothing matched."); return; }
        if (MessageBox.Show("Change " + changes.Count + " pieces of text?", "Find and replace", MessageBoxButtons.OKCancel) != DialogResult.OK) return;
        Checkpoint();
        foreach (var change in changes) SetText(change.Key, change.Value);
        Autosave(); Show_();
    }

    void EditSubtitle() {
        var sel = Selected();
        if (sel.Count != 1 || sel[0].SubKey == null) throw new Exception("Select one voice line that has a subtitle.");
        var t = sel[0];
        string current;
        if (!subEdits.TryGetValue(t.SubKey, out current)) current = t.Sub;
        string text;
        using (var f = new Form { Text = "Edit subtitle", ClientSize = new Size(520, 220), StartPosition = FormStartPosition.CenterParent,
                FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false, ShowInTaskbar = false }) {
            f.SuspendLayout();
            f.AutoScaleDimensions = new SizeF(96F, 96F); f.AutoScaleMode = AutoScaleMode.Dpi; f.Font = Font;
            var original = new Label { Text = "Original: " + t.Sub, Left = 12, Top = 10, Width = 496, Height = 54, UseMnemonic = false };
            var box = new TextBox { Text = current, Left = 12, Top = 72, Width = 496, Height = 94, Multiline = true };
            var cancel = new RoundButton { Text = "Cancel", Left = 322, Top = 176, Width = 90, Height = 34, DialogResult = DialogResult.Cancel };
            var ok = new RoundButton { Text = "Save", Left = 418, Top = 176, Width = 90, Height = 34, DialogResult = DialogResult.OK };
            f.Controls.AddRange(new Control[] { original, box, cancel, ok });
            f.AcceptButton = ok; f.CancelButton = cancel;
            Theme.Apply(f);
            f.ResumeLayout(false); f.PerformLayout();
            // Fitted once the window is up, from the real sizes on screen, so nothing can cover the box or be covered by it
            f.Shown += (s, e) => {
                int gap = ok.Height / 4;
                box.SetBounds(box.Left, original.Bottom + gap, box.Width, ok.Top - original.Bottom - 2 * gap);
                Log("Subtitle window: " + f.ClientSize + ", text " + original.Bounds + ", box " + box.Bounds + ", buttons " + ok.Bounds);
            };
            f.ActiveControl = box;
            if (f.ShowDialog(this) != DialogResult.OK) return;
            text = box.Text.Replace("\r", " ").Replace("\n", " ").Replace("\t", " ").Trim();
        }
        Checkpoint();
        // Empty or unchanged text goes back to the game's own subtitle
        if (text == "" || text == t.Sub) subEdits.Remove(t.SubKey);
        else subEdits[t.SubKey] = text;
        Show_();
        Autosave();
    }

    // "vo_12345678" named by a voice line's DebugName or EventName
    static IEnumerable<string> LineNumbers(Dictionary<string, object> line) {
        return new[] { "DebugName", "EventName" }.Select(x => Regex.Match(Str(line, x).ToLowerInvariant(), @"vo_\d{8}").Value)
            .Where(n => n != "").Distinct();
    }

    // Renaming heroes makes hundreds of edits, so the voice lists are indexed once instead of searched for each edit
    ILookup<string, Dictionary<string, object>> LinesByNumber() {
        return VoiceDb().Values.SelectMany(v => ((System.Collections.IEnumerable)v).Cast<Dictionary<string, object>>())
            .SelectMany(l => LineNumbers(l).Select(n => new { n, l }))
            .ToLookup(x => x.n, x => x.l);
    }

    // { event name, wem path } of the first of these voice lines that has audio, or null
    static string[] SubtitleLine(IEnumerable<Dictionary<string, object>> lines, string wemKey) {
        var line = lines.FirstOrDefault(l => Str(l, wemKey) != "");
        return line == null ? null : new[] { Str(line, "EventName"), Str(line, wemKey) };
    }

    // Where a name can be changed, as bits
    class Rename { public string Name, To; public int Flags; public bool Hero; }

    // What was filled in under "Change names", saved with the project: original name -> "flags\ttype\tnew name".
    // Chinese and Japanese entries have "zh|" or "ja|" in front of the original name.
    Dictionary<string, string> heroNames = new Dictionary<string, string>();

    // Every spelling to look for -> how to change it
    static Dictionary<string, Rename> Spellings(Dictionary<string, string> names) {
        var chosen = new Dictionary<string, Rename>();
        foreach (var pair in names) {
            var parts = pair.Value.Split(new[] { '\t' }, 3);
            string from = pair.Key, to = parts[2];
            var flags = int.Parse(parts[0]);
            var hero = parts[1] == "Hero";
            if (from == to || flags == 0) continue;
            Action<string, string> look = (a, b) => chosen[a] = new Rename { Name = from, To = b, Flags = flags, Hero = hero };
            look(from, to);
            // "The Thing" is written "the Thing" inside a sentence
            if (from.StartsWith("The ")) look("the " + from.Substring(4), to.StartsWith("The ") ? "the " + to.Substring(4) : to);
            if (from != from.ToUpperInvariant()) look(from.ToUpperInvariant(), to.ToUpperInvariant());
        }
        return chosen;
    }

    // English needs whole words. Chinese and Japanese have no spaces, so a name only has to stand apart
    // from more Latin letters or more katakana next to it.
    static string Bounded(string name, bool english) {
        if (english) return @"(?<![\p{L}\p{N}])" + Regex.Escape(name) + @"(?![\p{L}\p{N}])";
        Func<char, string> run = c => c < 0x250 && char.IsLetterOrDigit(c) ? "[A-Za-z0-9]"
            : c >= 0x30A1 && c <= 0x30FC && c != 0x30FB ? @"[\u30A1-\u30FA\u30FC]" : null;
        string first = run(name[0]), last = run(name[name.Length - 1]);
        return (first == null ? "" : "(?<!" + first + ")") + Regex.Escape(name) + (last == null ? "" : "(?!" + last + ")");
    }

    // English name -> how the game writes it in another language, found through the text entries that are only that name
    static Dictionary<string, string> Localize(IEnumerable<string> names, Dictionary<string, string> english, Dictionary<string, string> other) {
        var keys = english.Where(p => p.Key.StartsWith("label:")).ToLookup(p => p.Value.Trim(), p => p.Key, StringComparer.OrdinalIgnoreCase);
        var result = new Dictionary<string, string>();
        foreach (var name in names) {
            var best = keys[name].Where(k => other.ContainsKey(k)).Select(k => other[k].Trim()).Where(v => v != "").GroupBy(v => v)
                // A translated name wins over an entry the game left in English
                .OrderByDescending(g => !g.Key.Equals(name, StringComparison.OrdinalIgnoreCase)).ThenByDescending(g => g.Count()).FirstOrDefault();
            if (best != null) result[name] = best.Key;
        }
        return result;
    }

    // A function that applies those changes to one text. whole is the game's own text for the entry.
    static Func<string, bool, bool, string, string> Renamer(Dictionary<string, Rename> chosen, bool english) {
        if (chosen.Count == 0) return (current, line, known, whole) => current;
        // Tags and {placeholders} are matched first so names inside them are left alone
        var find = new Regex(@"<[^<>]*>|\{[^{}]*\}|" + string.Join("|", chosen.Keys.OrderByDescending(k => k.Length).Select(k => Bounded(k, english)).ToArray()));
        // One pass, so two heroes can swap names
        return (current, line, known, whole) => find.Replace(current, m => {
            Rename r;
            if (!chosen.TryGetValue(m.Value, out r)) return m.Value;
            // A label is a known speaker entry, or for a hero any entry that is only the name
            var bit = line ? 1 : known || (r.Hero && string.Equals(whole, r.Name, StringComparison.OrdinalIgnoreCase)) ? 2 : 4;
            return (r.Flags & bit) != 0 ? r.To : m.Value;
        });
    }

    // Changes names in the game text of the chosen language. The results are ordinary subtitle edits.
    void RenameHeroes() {
        if (game == null) throw new Exception("Changing names needs the game files. Set the game Paks folder in Settings.");
        var heroes = GameNames().Where(p => p.Key.Length == 4 && p.Key.StartsWith("10"))
            .Select(p => TitleCase(p.Value).Replace(" The ", " the ").Replace(" And ", " and "))
            // A pair such as Cloak & Dagger is also listed one name at a time
            .SelectMany(n => new[] { n }.Concat(Regex.Split(n, " (?:&|and) ")))
            .Distinct().OrderBy(n => n).ToList();
        // Announcers and bosses (numbers starting with 4) that have subtitled lines
        var spoken = new HashSet<string>(LoadSubtitles("en").Keys.Where(k => k.Length == 11).Select(k => k.Substring(3, 4)));
        var announcers = SpeakerNames().Where(p => p.Key.StartsWith("4") && spoken.Contains(p.Key))
            .Select(p => p.Value.Replace(" The ", " the ").Replace(" Of ", " of "))
            .Distinct().Except(heroes).OrderBy(n => n).ToList();
        var culture = TextCulture;
        bool english = culture == "en";
        var all = LoadSubtitles(culture + "+all"); // voice lines and every other text
        var local = english ? null : Localize(heroes.Concat(announcers), LoadSubtitles("en+all"), all);
        if (!english && local.Count == 0) throw new Exception("No " + lang.SelectedItem + " names were found in the game's text.");
        var prefix = english ? "" : culture + "|";
        Func<string, bool> isMine = k => english ? k.IndexOf('|') < 0 : k.StartsWith(prefix);
        var mine = heroNames.Where(p => isMine(p.Key)).ToDictionary(p => p.Key.Substring(prefix.Length), p => p.Value);
        var names = new Dictionary<string, string>();
        using (var f = new Form { Text = "Names in subtitles (" + lang.SelectedItem + ")", ClientSize = new Size(760, 520), StartPosition = FormStartPosition.CenterParent,
                MaximizeBox = false, MinimizeBox = false, ShowInTaskbar = false }) {
            f.SuspendLayout();
            f.AutoScaleDimensions = new SizeF(96F, 96F); f.AutoScaleMode = AutoScaleMode.Dpi; f.Font = Font;
            var table = new DataGridView { Dock = DockStyle.Fill, RowHeadersVisible = false, AllowUserToResizeRows = false,
                AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill, EditMode = DataGridViewEditMode.EditOnEnter };
            // Tall enough for the text and the cell padding at any display scaling
            table.RowTemplate.Height = TextRenderer.MeasureText("Ag", Font).Height + 14;
            table.Columns.Add("from", "Original name");
            table.Columns.Add("to", "New name");
            // One checkbox per place a name can change; columns 2 to 4 are the bits 1, 2 and 4
            foreach (var title in new[] { "Lines", "Speaker", "Menus" })
                table.Columns.Add(new DataGridViewCheckBoxColumn { HeaderText = title, FillWeight = 60 });
            table.Columns.Add("type", "Type");
            table.Columns["type"].ReadOnly = true; table.Columns["type"].FillWeight = 70;
            table.Columns.Add("en", "English name");
            table.Columns["en"].ReadOnly = true; table.Columns["en"].Visible = !english;
            var listed = new HashSet<string>();
            Func<string, string> shown = n => english ? n : local.ContainsKey(n) ? local[n] : null;
            foreach (var name in announcers) if (shown(name) != null && listed.Add(shown(name))) table.Rows.Add(shown(name), "", true, true, false, "Announcer", name);
            foreach (var hero in heroes) if (shown(hero) != null && listed.Add(shown(hero))) table.Rows.Add(shown(hero), "", true, false, false, "Hero", hero);
            // Listed names are fixed. Only the bottom row and the nicknames added there can be typed in.
            foreach (DataGridViewRow row in table.Rows) if (!row.IsNewRow) row.Cells[0].ReadOnly = true;
            // Put back what was filled in last time
            foreach (var pair in mine) {
                var parts = pair.Value.Split(new[] { '\t' }, 3);
                var row = table.Rows.Cast<DataGridViewRow>().FirstOrDefault(x => !x.IsNewRow && Convert.ToString(x.Cells[0].Value) == pair.Key)
                    ?? table.Rows[table.Rows.Add(pair.Key, "", false, false, false, parts[1])];
                row.Cells[1].Value = parts[2];
                for (int i = 0; i < 3; i++) row.Cells[2 + i].Value = (int.Parse(parts[0]) & (1 << i)) != 0;
            }
            table.DefaultValuesNeeded += (s, e) => e.Row.Cells[2].Value = true; // a nickname typed in the bottom row
            var help = new Label { Dock = DockStyle.Top, Height = 96, Padding = new Padding(8), UseMnemonic = false,
                Text = "Changes the " + lang.SelectedItem + " text. Pick another language in the main window to change that one. Fill in \"New name\" and tick where it changes: subtitle lines, speaker name, or menus and other text. For a hero, \"Speaker\" changes the name wherever the game shows it on its own, menus included. Capital letters must match. Add nicknames in the bottom row." };
            var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 48, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(6) };
            var ok = new RoundButton { Text = "Apply", Width = 90, Height = 34, DialogResult = DialogResult.OK };
            var cancel = new RoundButton { Text = "Cancel", Width = 90, Height = 34, DialogResult = DialogResult.Cancel };
            buttons.Controls.AddRange(new Control[] { ok, cancel });
            f.Controls.AddRange(new Control[] { table, help, buttons });
            f.CancelButton = cancel;
            Theme.Apply(f);
            f.ResumeLayout(false); f.PerformLayout();
            if (f.ShowDialog(this) != DialogResult.OK) return;
            table.EndEdit();
            foreach (DataGridViewRow row in table.Rows) {
                var from = Convert.ToString(row.Cells[0].Value).Trim();
                var to = Convert.ToString(row.Cells[1].Value).Trim();
                var flags = new[] { 0, 1, 2 }.Sum(i => true.Equals(row.Cells[2 + i].Value) ? 1 << i : 0);
                if (from == "" || to == "") continue;
                names[from] = flags + "\t" + Convert.ToString(row.Cells[5].Value) + "\t" + to;
            }
        }
        if (names.Count == 0 && mine.Count == 0) { status.Text = "No names to change."; return; }

        var before = Renamer(Spellings(mine), english);
        var after = Renamer(Spellings(names), english);
        var kept = heroNames.Where(p => !isMine(p.Key)).ToDictionary(p => p.Key, p => p.Value); // the other languages
        foreach (var pair in names) kept[prefix + pair.Key] = pair.Value;
        var announcerLabel = new Regex(@"^label:(102_Subtitle_ST/(Kanata|TokyoDrone|PoliceComm|CorpAd|Drone|MoonGirl|Loki)|.*/[^/]*(?i:NPCName)|.*/2216_UIHeroInfoTable_4402_HeroName)$");
        var changes = new Dictionary<string, string>(); // "culture|vo_12345678" or "culture|label:..." -> new text
        var examples = new List<string>();
        foreach (var sub in all) {
            var key = culture + "|" + sub.Key;
            string current;
            if (!subEdits.TryGetValue(key, out current)) current = sub.Value;
            bool line = sub.Key.StartsWith("vo_"), known = !line && announcerLabel.IsMatch(sub.Key);
            var whole = sub.Value.Trim();
            // A line only the names have changed is redone from the game's text, so a new or cleared name replaces the old one
            var source = current == before(sub.Value, line, known, whole) ? sub.Value : current;
            var text = after(source, line, known, whole);
            if (text == current) continue;
            changes[key] = text;
            if (examples.Count < 3) examples.Add(text.Length > 120 ? text.Substring(0, 120) + "..." : text);
        }
        if (changes.Count == 0) {
            Checkpoint(); heroNames = kept; Autosave();
            MessageBox.Show("No text needs to change for those names."); return;
        }
        if (MessageBox.Show(changes.Count + " text(s) will change, for example:\n\n" + string.Join("\n", examples.ToArray()) + "\n\nApply? Ctrl+Z undoes it.",
                "Names", MessageBoxButtons.OKCancel) != DialogResult.OK) return;
        Checkpoint();
        heroNames = kept;
        foreach (var change in changes) {
            if (change.Value == all[change.Key.Substring(3)]) subEdits.Remove(change.Key);
            else subEdits[change.Key] = change.Value;
        }
        Log("Hero names (" + culture + "): " + changes.Count + " texts changed");
        Show_();
        Autosave();
        status.Text = changes.Count + " texts changed. Build the mod to use them in game.";
    }

    void AddSubtitles(string folder) {
        foreach (var group in subEdits.GroupBy(e => e.Key.Split('|')[0])) {
            status.Text = "Writing subtitles..."; status.Refresh();
            Directory.CreateDirectory(Temp);
            var file = Path.Combine(Temp, "subs_" + group.Key + ".txt");
            File.WriteAllLines(file, group.Select(e => e.Key.Split('|')[1] + "\t" + e.Value).ToArray());
            string culture = group.Key;
            int missing = Background(() => game.PatchSubtitles(culture, file, folder));
            Log("Subtitles written (" + culture + "): " + (group.Count() - missing) + " changed, " + missing + " not found");
            if (missing > 0) MessageBox.Show(missing + " edited subtitle(s) are no longer in the game and were left out.");
        }
    }

    void ShowSubtitles() {
        bool any = false;
        foreach (DataGridViewRow row in grid.Rows) {
            var sub = ((Track)row.Tag).Sub;
            var key = ((Track)row.Tag).SubKey;
            string mine;
            row.Cells["t"].Value = key != null && subEdits.TryGetValue(key, out mine) ? "\u270E " + mine : sub ?? "";
            any |= sub != null;
        }
        grid.Columns["t"].Visible = any;
        foreach (DataGridViewRow row in grid.Rows) row.Cells["w"].Value = ((Track)row.Tag).Where;
        grid.Columns["w"].Visible = tracks.Any(x => x.Where != null);
    }

    // announcer bank -> its named lines, read on the first search that needs them
    Dictionary<string, List<Track>> otherLines = new Dictionary<string, List<Track>>();

    // false if the search window was closed while reading
    bool ReadOtherLines(List<string> banks) {
        for (int n = 0; n < banks.Count; n++) {
            if (otherLines.ContainsKey(banks[n])) continue;
            Step("Reading announcer lines, bank " + (n + 1) + " of " + banks.Count, n, banks.Count);
            try { otherLines[banks[n]] = BankRows(banks[n]); }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) { Log("Searching " + banks[n] + ": " + ex.Message); otherLines[banks[n]] = new List<Track>(); }
        }
        return true;
    }

    // A soundbank's tracks, ready to sit in a list with tracks from other places
    List<Track> BankRows(string name) {
        var file = Path.GetFileName(name);
        var entry = map.Values.FirstOrDefault(v => BankOf(v) == name || BankOf(v) == file);
        var heroKey = HeroKey(name);
        if (entry == null && heroKey != null) entry = map[heroKey];
        var path = FindBank(name);
        var data = File.ReadAllBytes(path);
        var key = BankKey(name, path);
        var where = file.StartsWith("bnk_vo_", StringComparison.OrdinalIgnoreCase) ? file : WhereIs(new[] { "bank", key });
        var list = BankTracks(name, entry, data);
        foreach (var t in list) {
            t.Bank = key; t.Data = data; t.Where = where;
            if (t.Sub != null) t.SubKey = SubKeyOf(new Dictionary<string, object> { { "EventName", t.Name } });
        }
        return list;
    }

    // A voice list entry as a track, in the chosen language
    Track VoiceTrack(Dictionary<string, object> line, string voice) {
        var key = lang.SelectedIndex <= 0 ? "WemPath" : Langs[lang.SelectedIndex];
        var t = new Track { Name = Str(line, "EventName"), Wem = Str(line, key), Sub = Subtitle(line), Where = "Voice: " + Display(voice) };
        t.SubKey = SubKeyOf(line);
        uint.TryParse(Path.GetFileNameWithoutExtension(t.Wem), out t.Id);
        double.TryParse(Str(line, "Duration").TrimEnd('s'), NumberStyles.Float, CultureInfo.InvariantCulture, out t.Secs);
        return t;
    }

    // Puts tracks from many places in the main list
    void ShowResults(List<Track> list, string message) {
        Stop();
        tree.SelectedNode = null; // so clicking any node goes back to it
        SetLengthFilter(0, 0); filter.Text = "";
        bnk = null; bank = null;
        tracks = list;
        Show_();
        status.Text = message;
    }

    // What is inside each soundbank, saved so a search doesn't have to open them all again
    string IndexFile() { return Path.Combine(Root, "Cache", "search_index_" + Math.Max(0, lang.SelectedIndex) + ".txt"); }

    // Changes when the game, the app or the bank map does, which makes the index out of date
    string IndexStamp() {
        var dir = Cfg("GamePaksDir");
        var paks = Directory.Exists(dir) ? Directory.GetFiles(dir) : new string[0];
        var newest = paks.Length == 0 ? 0 : paks.Max(f => File.GetLastWriteTimeUtc(f).Ticks);
        var bankMap = new FileInfo(Path.Combine(Data, "bnk_map.json"));
        return "4|" + Application.ProductVersion + "|" + paks.Length + "|" + newest + "|" + (bankMap.Exists ? bankMap.Length : 0);
    }

    static string Flat(string text) { return (text ?? "").Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' '); }

    Dictionary<string, List<string[]>> LoadIndex() {
        var index = new Dictionary<string, List<string[]>>();
        try {
            if (!File.Exists(IndexFile())) return index;
            var lines = File.ReadAllLines(IndexFile());
            if (lines.Length == 0 || lines[0] != IndexStamp()) return index;
            List<string[]> current = null;
            foreach (var line in lines.Skip(1)) {
                var parts = line.Split('\t');
                if (parts.Length == 1) index[line] = current = new List<string[]>(); // a bank's path
                else if (parts.Length == 8 && current != null) current.Add(parts);
            }
        }
        catch (Exception ex) { Log("Search index: " + ex.Message); index.Clear(); }
        return index;
    }

    void SaveIndex(Dictionary<string, List<string[]>> index) {
        try {
            var lines = new List<string> { IndexStamp() };
            foreach (var bankTracks in index) {
                lines.Add(bankTracks.Key);
                lines.AddRange(bankTracks.Value.Select(t => string.Join("\t", t)));
            }
            Directory.CreateDirectory(Path.Combine(Root, "Cache"));
            File.WriteAllLines(IndexFile(), lines.ToArray());
        }
        catch (Exception ex) { Log("Search index: " + ex.Message); }
    }

    // What the index keeps about a track: id, name, subtitle, seconds, offset, length, channels, is only an opening
    static string[] IndexRow(string id, Track t, bool opening) {
        return new[] { id, Flat(t.Name), Flat(t.Sub), t.Secs.ToString(CultureInfo.InvariantCulture), t.Off.ToString(), t.Len.ToString(), t.Channels.ToString(), opening ? "1" : "" };
    }

    // Truncated() for a sound still inside its bank. Copying each one out is far too slow for big banks.
    static bool OpeningOnly(byte[] b, int off, int len) {
        for (long p = 12; p + 8 <= len && off + p + 8 <= b.Length; ) {
            long n = U(b, (int)(off + p + 4));
            if (Tag(b, (int)(off + p)) == "data") return n > len - p - 8;
            p += 8 + n + (n & 1);
        }
        return false;
    }

    // A search result made from the index alone
    Track IndexedTrack(string bankFile, string where, string[] k, Func<Track, byte[]> load) {
        var t = new Track { Name = k[1], Sub = k[2] == "" ? null : k[2], Bank = bankFile, Where = where, Load = load };
        uint.TryParse(k[0], out t.Id);
        double.TryParse(k[3], NumberStyles.Float, CultureInfo.InvariantCulture, out t.Secs);
        int.TryParse(k[4], out t.Off); int.TryParse(k[5], out t.Len); int.TryParse(k[6], out t.Channels);
        var line = Regex.Match(t.Name.ToLowerInvariant(), @"vo_\d{8}").Value;
        if (t.Sub != null && line != "") t.SubKey = Cultures[Math.Max(0, lang.SelectedIndex)] + "|" + line;
        return t;
    }

    // Voice lines, announcer lines, ability sounds, every soundbank and streamed files that match the Search box
    void SearchAll() {
        var q = filter.Text.Trim();
        if (q.Length < 3) { status.Text = "Type at least 3 characters in the Search box, then press Enter or click Search all."; filter.Focus(); return; }
        if (game != null && allFiles == null) allFiles = Background(() => game.All());
        Func<string, bool> has = x => HasWords(x, q);
        var list = new List<Track>();
        var seen = new HashSet<string>();
        Action<Track> add = x => { if (seen.Add(x.Wem ?? Path.GetFileName(x.Bank) + "|" + x.Id)) list.Add(x); };
        var tooMany = "";
        var openings = new HashSet<Track>(); // soundbank copies of only the start of a streamed sound
        var opened = new Dictionary<string, byte[]>();
        Func<Track, byte[]> load = x => {
            byte[] bytes;
            if (!opened.TryGetValue(x.Bank, out bytes)) opened[x.Bank] = bytes = File.ReadAllBytes(FindBank(x.Bank));
            return bytes;
        };
        BeginJob();
        try {
            Step("Searching voice lines...", 0, 1);
            foreach (var voice in VoiceDb())
                foreach (Dictionary<string, object> line in (System.Collections.IEnumerable)voice.Value) {
                    var t = VoiceTrack(line, voice.Key);
                    if (t.Wem != "" && has(t.Name + " " + t.Wem + " " + t.Sub)) add(t);
                }
            // The soundbank loop below covers these when the game's file list is available
            foreach (var pair in map.Where(p => allFiles == null)) {
                var entry = pair.Value as Dictionary<string, object>;
                if (entry == null || !entry.ContainsKey("Events")) continue;
                if (!((Dictionary<string, object>)entry["Events"]).Values.Any(v => has(v.ToString()))) continue;
                Step("Searching " + Display(pair.Key) + " ability sounds...", 0, 1);
                try {
                    foreach (var t in BankRows(BankOf(entry)))
                        if (has(t.Name)) { t.Where = "SFX: " + Display(pair.Key); add(t); }
                }
                catch (Exception ex) { Log("Searching " + pair.Key + ": " + ex.Message); }
            }
            var files = (allFiles ?? new List<string>()).Where(x => InLanguage(x) && has(Path.GetFileName(x))).ToList();
            var named = new HashSet<string>(files.Where(x => x.EndsWith(".bnk", StringComparison.OrdinalIgnoreCase)));
            // A bank whose own name matches is listed whole, unless the word is so broad that many do
            if (named.Count > 10) tooMany = " " + named.Count + " soundbank names also match; type more of the name to list everything in them.";
            var banks = (allFiles ?? new List<string>()).Where(x => x.EndsWith(".bnk", StringComparison.OrdinalIgnoreCase) && InLanguage(x)).ToList();
            var index = LoadIndex();
            int added = 0;
            try {
                for (int n = 0; n < banks.Count; n++) {
                    var file = banks[n];
                    bool whole = named.Count <= 10 && named.Contains(file);
                    List<string[]> known; // { id, name, subtitle } of each track
                    // Only a bank that isn't in the index yet is opened; results come from the index
                    if (!index.TryGetValue(file, out known)) {
                        Step("Indexing soundbank " + (n + 1) + " of " + banks.Count, n, banks.Count);
                        var rows = new List<Track>();
                        bool read = true;
                        streamed = new List<Track>();
                        wantStreamed = true;
                        try { rows = BankRows(file); }
                        catch (Exception ex) {
                            // Many banks only point to streamed files and hold no audio of their own
                            if (!ex.Message.Contains("has no audio stored inside it")) { read = false; Log("Searching " + file + ": " + ex.Message); }
                        }
                        known = rows.Select(t => IndexRow(t.Id.ToString(), t, OpeningOnly(t.Data, t.Off, t.Len))).ToList();
                        known.AddRange(streamed.Select(t => IndexRow("s" + t.Id, t, false)));
                        // Not saved if the event names couldn't be read, so a later search tries again
                        if (read && (game == null || eventNames != null)) {
                            index[file] = known;
                            // Saved as it goes, so closing the app partway doesn't lose the work
                            if (++added % 200 == 0) SaveIndex(index);
                        }
                    }
                    string where = null;
                    foreach (var k in known) {
                        if (k[0].StartsWith("s") || !(whole || has(k[0] + " " + k[1] + " " + k[2]))) continue;
                        if (where == null) {
                            var name = Path.GetFileName(file);
                            where = name.StartsWith("bnk_vo_", StringComparison.OrdinalIgnoreCase) ? name : WhereIs(new[] { "bank", file });
                        }
                        var found = IndexedTrack(file, where, k, load);
                        if (k[7] == "1") openings.Add(found);
                        add(found);
                    }
                }
            }
            // Also after Cancel, so the next search carries on from here
            finally { wantStreamed = false; if (added > 0) SaveIndex(index); }
            // Streamed files have only a number, so their names come from the soundbanks that play them
            var names = new Dictionary<string, string[]>();
            foreach (var file in banks) {
                List<string[]> known;
                if (!index.TryGetValue(file, out known)) continue;
                foreach (var k in known)
                    if (k[0].StartsWith("s")) names[k[0].Substring(1)] = k;
            }
            foreach (var file in (allFiles ?? new List<string>()).Where(x => x.EndsWith(".wem", StringComparison.OrdinalIgnoreCase) && InLanguage(x))) {
                var number = Path.GetFileNameWithoutExtension(file);
                string[] known;
                names.TryGetValue(number, out known);
                if (!has(Path.GetFileName(file) + (known == null ? "" : " " + known[1] + " " + known[2]))) continue;
                var t = new Track { Name = known == null ? number : known[1], Sub = known == null || known[2] == "" ? null : known[2],
                    Wem = "Marvel/Content/WwiseAudio/" + file, Where = "Streamed file" };
                uint.TryParse(number, out t.Id);
                add(t);
            }
        }
        catch (OperationCanceledException) { status.Text = "Search cancelled."; return; }
        finally { EndJob(); }
        // A streamed sound's opening is also stored in a soundbank. Building the mod replaces that copy too, so it isn't listed.
        var whole_ids = new HashSet<uint>(list.Where(x => x.Wem != null && x.Id != 0).Select(x => x.Id));
        list.RemoveAll(x => x.Wem == null && whole_ids.Contains(x.Id) && openings.Contains(x));
        ShowResults(list, list.Count + " results for \"" + q + "\"." + tooMany);
    }

    // Everything this project replaces, audio and subtitles, in the main list
    void ShowReplaced() {
        var list = new List<Track>();
        BeginJob();
        try {
            foreach (var bankPicks in picks.Where(p => p.Value.Count > 0).ToList()) {
                Step("Reading " + Path.GetFileName(bankPicks.Key) + "...", 0, 1);
                var rows = new List<Track>();
                try { rows = BankRows(bankPicks.Key).Where(x => bankPicks.Value.ContainsKey(x.Id)).ToList(); }
                catch (Exception ex) { Log("Replaced, " + bankPicks.Key + ": " + ex.Message); }
                foreach (var t in rows) t.Bank = bankPicks.Key;
                // Kept in the list even if the game no longer has them, so they can be cleared
                foreach (var id in bankPicks.Value.Keys.Where(k => !rows.Any(x => x.Id == k)))
                    rows.Add(new Track { Name = "track_" + id, Id = id, Bank = bankPicks.Key, Where = Path.GetFileName(bankPicks.Key) });
                list.AddRange(rows);
            }
            var lines = VoiceDb().SelectMany(v => ((System.Collections.IEnumerable)v.Value).Cast<Dictionary<string, object>>()
                .Select(l => new KeyValuePair<string, Dictionary<string, object>>(v.Key, l))).ToList();
            foreach (var wem in voicePicks.Keys.ToList()) {
                var hit = lines.FirstOrDefault(p => Str(p.Value, "WemPath") == wem || Str(p.Value, Langs[1]) == wem || Str(p.Value, Langs[2]) == wem);
                var t = hit.Value != null ? VoiceTrack(hit.Value, hit.Key)
                    : new Track { Name = Path.GetFileNameWithoutExtension(wem), Where = "Voice" };
                t.Wem = wem;
                uint.TryParse(Path.GetFileNameWithoutExtension(wem), out t.Id);
                list.Add(t);
            }
            // Edited subtitles that aren't already on a row, keyed "culture|vo_12345678"
            var unfound = new List<string>();
            var numbered = lines.SelectMany(p => LineNumbers(p.Value).Select(n => new { n, p })).ToLookup(x => x.n, x => x.p);
            foreach (var key in subEdits.Keys.ToList()) {
                if (list.Any(x => x.SubKey == key)) continue;
                var parts = key.Split('|');
                var hit = numbered[parts[1]].FirstOrDefault();
                if (hit.Value == null) { unfound.Add(key); continue; }
                var t = VoiceTrack(hit.Value, hit.Key);
                if (t.SubKey != key) { t.SubKey = key; t.Sub = ""; t.Where += " (" + parts[0] + " subtitle)"; }
                list.Add(t);
            }
            // Announcer lines aren't in the voice lists, so look for the rest in their banks
            if (unfound.Count > 0 && game != null) {
                if (allFiles == null) allFiles = Background(() => game.All());
                ReadOtherLines(OtherVoiceBanks());
            }
            var others = otherLines.Values.SelectMany(x => x).ToLookup(x => Regex.Match(x.Name.ToLowerInvariant(), @"vo_\d{8}").Value);
            foreach (var key in unfound) {
                var parts = key.Split('|');
                var t = others[parts[1]].FirstOrDefault();
                if (t != null) t.SubKey = key;
                else t = new Track { Name = parts[1], Bank = "", SubKey = key, Sub = "", Where = "Subtitle only (" + parts[0] + ")" };
                if (!list.Contains(t)) list.Add(t);
            }
        }
        catch (OperationCanceledException) { status.Text = "Cancelled."; return; }
        finally { EndJob(); }
        ShowResults(list, list.Count == 0 ? "This project doesn't replace anything yet." : list.Count + " replaced in this project.");
    }
    void ShowOne(string name, string wem) {
        var t = new Track { Name = name, Wem = wem };
        uint.TryParse(Path.GetFileNameWithoutExtension(wem), out t.Id);
        SetLengthFilter(0, 0); filter.Text = ""; tracks = new List<Track> { t }; Show_();
    }
}
