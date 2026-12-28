using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Media;
using System.Text;
using System.Web.Script.Serialization;
using System.Windows.Forms;

// Wem is set for voice lines (loose streamed files); Off/Len are used for soundbank tracks
class Track { public uint Id; public int Off, Len, Channels; public double Secs; public string Name, Wem; }

class App : Form {
    static readonly string Root = AppDomain.CurrentDomain.BaseDirectory;
    // settings and data files live here; folders the app creates stay next to the exe
    static readonly string Data = Path.Combine(Root, "files");
    static readonly string Temp = Path.Combine(Path.GetTempPath(), "AudioModMaker_" + Process.GetCurrentProcess().Id);
    JavaScriptSerializer json = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
    Dictionary<string, object> cfg, map;
    // bank file name -> (track id -> replacement audio). Kept across heroes so one mod holds them all.
    Dictionary<string, Dictionary<uint, string>> picks = new Dictionary<string, Dictionary<uint, string>>();
    // voice line WemPath -> replacement audio
    Dictionary<string, string> voicePicks = new Dictionary<string, string>();
    Dictionary<string, object> voiceDb;
    List<Track> tracks = new List<Track>();
    byte[] bnk; string bank;
    SoundPlayer player;
    ComboBox mode = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 130 };
    ComboBox hero = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 200 };
    ComboBox skin = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 190, FormattingEnabled = true, Enabled = false };
    Dictionary<string, object> skinNames;
    // bnk_map.json entries that are really another hero's skin bank
    static readonly Dictionary<string, string> SkinOf = new Dictionary<string, string> { { "Lady Loki", "Loki" }, { "Doctor Strange 800", "Doctor Strange" } };
    ComboBox format = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 70 };
    TextBox filter = new TextBox { Width = 120 }, modName = new TextBox { Width = 140, Text = "CustomAudioMod" };
    CheckBox install = new CheckBox { Text = "Install to ~mods", AutoSize = true };
    DataGridView grid = new DataGridView { Dock = DockStyle.Fill, ReadOnly = true, AllowUserToAddRows = false,
        AllowDrop = true, RowHeadersVisible = false, SelectionMode = DataGridViewSelectionMode.FullRowSelect,
        AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill };
    Label status = new Label { Dock = DockStyle.Bottom, Height = 24 };

    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool SetProcessDPIAware();
    // Writes out the files built into the exe. A file that is newer than the exe (edited or saved since) is left alone.
    static void Unpack() {
        var exe = System.Reflection.Assembly.GetExecutingAssembly();
        var built = File.GetLastWriteTimeUtc(exe.Location);
        foreach (var name in exe.GetManifestResourceNames()) {
            var path = Path.Combine(Root, name.Replace('/', Path.DirectorySeparatorChar));
            if (File.Exists(path) && File.GetLastWriteTimeUtc(path) >= built) continue;
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            using (var from = exe.GetManifestResourceStream(name))
            using (var to = File.Create(path)) from.CopyTo(to);
        }
    }

    [STAThread] static void Main() {
        SetProcessDPIAware(); Application.EnableVisualStyles(); Application.SetCompatibleTextRenderingDefault(false);
        try { Unpack(); }
        catch (Exception ex) { MessageBox.Show("Couldn't create the app's files. Move the exe to a folder you can write to.\n\n" + ex.Message, "Error"); return; }
        Application.Run(new App());
    }

    App() {
        SuspendLayout();
        AutoScaleDimensions = new SizeF(96F, 96F); AutoScaleMode = AutoScaleMode.Dpi;
        Font = new Font("Segoe UI", 9.5F);
        grid.AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.AllCells; grid.BackgroundColor = SystemColors.Window;
        Text = "Audio Mod Maker"; Size = new Size(950, 620);
        Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        Directory.CreateDirectory(Temp);
        var top = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true };
        var bottom = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true };
        top.Controls.AddRange(new Control[] { mode, hero, skin, new Label { Text = "Filter (name, >10, 5-15)", AutoSize = true }, filter, Button("Settings", Settings), Button("Extract game audio", Extract) });
        bottom.Controls.AddRange(new Control[] { Button("Play original", () => Play(false)), Button("Play mine", () => Play(true)),
            Button("Stop", Stop), Button("Assign file...", () => Assign(null)), Button("Clear", Clear),
            format, Button("Export selected...", Export),
            new Label { Text = "Mod name", AutoSize = true }, modName, Button("Build mod", Build) });
        grid.Columns.Add("n", "Event"); grid.Columns.Add("s", "Seconds"); grid.Columns.Add("i", "ID"); grid.Columns.Add("r", "Replacement");
        // ID is stored as text so it sorts digit by digit (999, 4444, 123 when descending)
        grid.Columns[1].ValueType = typeof(double); grid.Columns[2].ValueType = typeof(string);
        grid.Columns[1].FillWeight = 30; grid.Columns[2].FillWeight = 40;
        Controls.Add(grid); Controls.Add(top); Controls.Add(bottom); Controls.Add(status);

        cfg = Load("config.json"); map = Load("bnk_map.json");
        AutoDetect();
        Directory.CreateDirectory(Path.Combine(Root, "Input_Audio"));
        hero.FormattingEnabled = true;
        hero.Format += (s, e) => e.Value = HeroName((string)e.ListItem);
        format.Items.AddRange(new object[] { "wav", "mp3", "ogg", "flac", "m4a" });
        format.SelectedIndex = 0;
        mode.Items.AddRange(new object[] { "Ability SFX", "Voice lines" });
        mode.SelectedIndex = 0;
        FillHeroes();
        mode.SelectedIndexChanged += (s, e) => Safe(FillHeroes);
        skinNames = Load("skin_names.json"); // optional: {"1029xxx": "Skin name"}
        skin.Format += (s, e) => e.Value = SkinName((string)e.ListItem);
        skin.SelectedIndexChanged += (s, e) => Safe(() => { if (Voice) LoadVoice(); else LoadBank(); });
        hero.SelectedIndexChanged += (s, e) => Safe(() => { if (Voice) FillVoiceSkins(); else FillSkins(); });
        filter.TextChanged += (s, e) => Show_();
        grid.CellDoubleClick += (s, e) => { if (e.RowIndex >= 0) Safe(() => Play(false)); };
        grid.KeyDown += (s, e) => { if (e.KeyCode == Keys.Space) { e.Handled = true; Safe(() => Play(false)); } };
        grid.DragEnter += (s, e) => { if (e.Data.GetDataPresent(DataFormats.FileDrop)) e.Effect = DragDropEffects.Copy; };
        grid.DragDrop += (s, e) => {
            var p = grid.PointToClient(new Point(e.X, e.Y)); int row = grid.HitTest(p.X, p.Y).RowIndex;
            var files = e.Data.GetData(DataFormats.FileDrop) as string[];
            if (row < 0 || files == null) return;
            if (!grid.Rows[row].Selected) { grid.ClearSelection(); grid.Rows[row].Selected = true; }
            Safe(() => Assign(files[0]));
        };
        FormClosed += (s, e) => { Stop(); try { Directory.Delete(Temp, true); } catch { } };
        Theme.Apply(this);
        ResumeLayout(false); PerformLayout();
    }

    bool Voice { get { return mode.SelectedIndex == 1; } }

    void FillHeroes() {
        Stop();
        var previous = hero.SelectedItem as string;
        // Voice mode also lists heroes from bnk_map.json that have no voice data yet
        var keys = (Voice ? VoiceDb().Keys.Union(map.Keys) : map.Keys).Where(k => !SkinOf.ContainsKey(k));
        skin.Items.Clear(); skin.Enabled = false;
        tracks = new List<Track>(); bnk = null; bank = null;
        grid.Rows.Clear();
        hero.Items.Clear();
        hero.Items.AddRange(keys.OrderBy(k => HeroName(k)).ToArray());
        status.Text = "Pick a hero.";
        if (previous == null) return;
        if (!Voice) {
            // Voice-only entries go to the hero's ability soundbank
            if (previous == "Cloak") previous = "Dagger";
            else if (previous == "Hero Hulk" || previous == "Monster Hulk") previous = "Banner";
            else if (previous == "Magik Demon") previous = "Magik";
        }
        if (hero.Items.Contains(previous)) hero.SelectedItem = previous; // loads that hero
    }

    // Some keys cover different characters in voice mode than in ability mode
    string HeroName(string key) {
        if (!Voice) return Display(key);
        if (key == "Dagger") return key; // Cloak has separate voice lines
        if (key == "Banner") return "Bruce Banner";
        if (key == "Hero Hulk") return "Hulk";
        return VoiceDb().ContainsKey(key) ? Display(key) : Display(key) + " (no voice data)";
    }

    Dictionary<string, object> VoiceDb() {
        if (voiceDb == null) voiceDb = Load("sound_ids.json");
        return voiceDb;
    }

    static string Str(Dictionary<string, object> d, string k) { object v; return d.TryGetValue(k, out v) && v != null ? v.ToString() : ""; }

    // "Marvel/Content/WwiseAudio/Media/..." -> "Media\..."
    static string WemRelative(string wemPath) {
        const string prefix = "Marvel/Content/WwiseAudio/";
        if (wemPath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) wemPath = wemPath.Substring(prefix.Length);
        return wemPath.Replace('/', Path.DirectorySeparatorChar);
    }

    string FindWem(string wemPath) {
        foreach (var dir in new[] { Path.Combine(Root, "Base_Wem"), Cfg("BnkSourceDir") }) {
            if (dir == "") continue;
            var file = Path.Combine(dir, WemRelative(wemPath));
            if (File.Exists(file)) return file;
        }
        return null;
    }

    // The hero's own lines first, then any skin with its own voice list
    void FillVoiceSkins() {
        var key = (string)hero.SelectedItem;
        skin.Items.Clear();
        skin.Items.Add(key);
        foreach (var pair in SkinOf) if (pair.Value == key && VoiceDb().ContainsKey(pair.Key)) skin.Items.Add(pair.Key);
        skin.Enabled = true;
        skin.SelectedIndex = 0; // loads the default lines
    }

    void LoadVoice() {
        var voice = skin.SelectedItem as string;
        if (voice == null) return;
        if (!VoiceDb().ContainsKey(voice)) {
            tracks = new List<Track>(); grid.Rows.Clear();
            status.Text = "sound_ids.json has no voice lines for this hero yet.";
            return;
        }
        var list = new List<Track>();
        foreach (Dictionary<string, object> line in (System.Collections.IEnumerable)VoiceDb()[voice]) {
            var t = new Track { Name = Str(line, "EventName"), Wem = Str(line, "WemPath") };
            uint.TryParse(Path.GetFileNameWithoutExtension(t.Wem), out t.Id);
            double.TryParse(Str(line, "Duration").TrimEnd('s'), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out t.Secs);
            list.Add(t);
        }
        tracks = list.OrderBy(t => t.Name).ToList();
        Show_();
    }

    // Replacement file for a track in the current mode, or null
    string Picked(Track t) {
        string file;
        if (t.Wem != null) return voicePicks.TryGetValue(t.Wem, out file) ? file : null;
        Dictionary<uint, string> d;
        return picks.TryGetValue(bank, out d) && d.TryGetValue(t.Id, out file) ? file : null;
    }
    int PickCount() { return picks.Values.Sum(p => p.Count) + voicePicks.Count; }

    static int WemChannels(byte[] audio, int fallback) {
        for (int p = 12; p + 12 <= audio.Length; p += 8 + (int)U(audio, p + 4) + ((int)U(audio, p + 4) & 1))
            if (Tag(audio, p) == "fmt ") return BitConverter.ToUInt16(audio, p + 10);
        return fallback;
    }

    static string Display(string key) {
        switch (key) {
            case "Banner": return "Hulk";
            case "Benjamin Grim": return "The Thing";
            case "Linlie": return "Iron Fist";
            case "White Queen": return "Emma Frost";
            case "Dagger": return "Cloak & Dagger";
            case "Devildinosaur": return "Devil Dinosaur";
            case "Ironman": return "Iron Man";
            case "Spiderman": return "Spider-Man";
            case "Star Lord": return "Star-Lord";
            case "Jeff": return "Jeff the Landshark";
            case "Magik Demon": return "Magik (Darkchild)";
            case "Marve Sfx": return "Misc (not a hero)";
            case "Doctor Strange 800": return "Doctor Strange (extra bank)";
            case "Lady Loki": return "Loki (Lady Loki)";
            default: return key;
        }
    }
    Button Button(string text, Action act) { var b = new RoundButton { Text = text, AutoSize = true }; b.Click += (s, e) => Safe(act); return b; }
    void Safe(Action a) {
        try { UseWaitCursor = true; a(); }
        catch (Exception ex) { MessageBox.Show(ex.Message, "Error"); }
        finally { UseWaitCursor = false; }
    }
    Dictionary<string, object> Load(string name) {
        var p = Path.Combine(Data, name);
        return File.Exists(p) ? json.Deserialize<Dictionary<string, object>>(File.ReadAllText(p)) : new Dictionary<string, object>();
    }
    string Cfg(string k) { object v; return cfg.TryGetValue(k, out v) && v != null ? v.ToString() : ""; }
    static uint U(byte[] b, int p) { return BitConverter.ToUInt32(b, p); }
    static string Tag(byte[] b, int p) { return Encoding.ASCII.GetString(b, p, 4); }
    static Dictionary<string, int> Sections(byte[] b) {
        var d = new Dictionary<string, int>();
        for (int p = 0; p + 8 <= b.Length; p += 8 + (int)U(b, p + 4)) d[Tag(b, p)] = p;
        return d;
    }

    string FindBank(string name) {
        foreach (var dir in new[] { Path.Combine(Root, "Base_Bnk"), Cfg("BnkSourceDir") }) {
            if (!Directory.Exists(dir)) continue;
            var hit = Directory.GetFiles(dir, name, SearchOption.AllDirectories);
            if (hit.Length > 0) return hit[0];
        }
        throw new Exception(name + " not found. Put it in the Base_Bnk folder next to the app, or set the soundbank folder in Settings.");
    }

    static string BankOf(object entry) {
        var obj = entry as Dictionary<string, object>;
        return obj == null ? (string)entry : (string)obj["BnkFile"];
    }

    // Default bank first, then any other bank sharing the hero's four digit number
    void FillSkins() {
        var key = (string)hero.SelectedItem;
        var main = BankOf(map[key]);
        var found = new List<string>();
        foreach (var pair in SkinOf) if (pair.Value == key && map.ContainsKey(pair.Key)) found.Add(BankOf(map[pair.Key]));
        var id = System.Text.RegularExpressions.Regex.Match(main, @"^bnk_sfx_(\d{4})");
        if (id.Success)
            foreach (var dir in new[] { Path.Combine(Root, "Base_Bnk"), Cfg("BnkSourceDir") })
                if (Directory.Exists(dir))
                    found.AddRange(Directory.GetFiles(dir, "bnk_sfx_" + id.Groups[1].Value + "*.bnk", SearchOption.AllDirectories).Select(f => Path.GetFileName(f)));
        skin.Items.Clear();
        skin.Items.Add(main);
        skin.Items.AddRange(found.Distinct(StringComparer.OrdinalIgnoreCase).Where(f => !f.Equals(main, StringComparison.OrdinalIgnoreCase)).OrderBy(f => f).ToArray());
        skin.Enabled = true;
        skin.SelectedIndex = 0; // loads the default bank
    }

    string SkinName(string file) {
        if (Voice) {
            // Voice entries are names, not bank files
            if (file == (string)hero.SelectedItem) return "Default";
            if (!map.ContainsKey(file)) return file;
            file = BankOf(map[file]);
        }
        var number = Path.GetFileNameWithoutExtension(file).Replace("bnk_sfx_", "");
        object custom;
        if (skinNames.TryGetValue(number, out custom)) return (string)custom;
        if (hero.SelectedItem != null && file == BankOf(map[(string)hero.SelectedItem])) return "Default";
        if (number == "1016502") return "Lady Loki";
        return "Skin bank " + number;
    }

    void LoadBank() {
        if (skin.SelectedItem == null) return;
        var name = (string)skin.SelectedItem;
        // A bank with its own map entry has its own names; otherwise try the hero's
        var entry = map.Values.FirstOrDefault(v => BankOf(v) == name) ?? map[(string)hero.SelectedItem];
        var obj = entry as Dictionary<string, object>;
        var data = File.ReadAllBytes(FindBank(name));
        var s = Sections(data);
        if (!s.ContainsKey("DIDX") || !s.ContainsKey("DATA")) throw new Exception("No embedded audio in " + name);
        int didx = s["DIDX"] + 8, size = (int)U(data, s["DIDX"] + 4), start = s["DATA"] + 8;
        var list = new List<Track>();
        for (int i = 0; i < size; i += 12) {
            var t = new Track { Id = U(data, didx + i), Off = start + (int)U(data, didx + i + 4), Len = (int)U(data, didx + i + 8), Channels = 2 };
            t.Name = "track_" + t.Id;
            double rate = 0, bytesPerSec = 0; int end = t.Off + t.Len;
            for (int p = t.Off + 12; p + 8 <= end; ) {
                string tag = Tag(data, p); int n = (int)U(data, p + 4);
                if (tag == "fmt ") {
                    t.Channels = BitConverter.ToUInt16(data, p + 10); rate = U(data, p + 12); bytesPerSec = U(data, p + 16);
                    if (BitConverter.ToUInt16(data, p + 8) == 0xFFFF && n >= 28) { t.Secs = Math.Round(U(data, p + 32) / rate, 2); break; }
                }
                if (tag == "data" && bytesPerSec > 0) t.Secs = Math.Round(n / bytesPerSec, 2);
                p += 8 + n + (n & 1);
            }
            list.Add(t);
        }
        if (obj != null && obj.ContainsKey("Events") && s.ContainsKey("HIRC"))
            NameTracks(data, s["HIRC"] + 8, (Dictionary<string, object>)obj["Events"], list);
        bnk = data; bank = name; tracks = list.OrderByDescending(t => t.Secs).ToList();
        Show_();
    }

    // Same event -> container -> sound walk as AudioModBuilder.ps1
    void NameTracks(byte[] b, int hirc, Dictionary<string, object> events, List<Track> list) {
        var byId = list.GroupBy(t => t.Id).ToDictionary(g => g.Key, g => g.First());
        var objs = new List<int>(); var nodes = new HashSet<uint>();
        for (int k = 0, c = hirc + 4; k < U(b, hirc); k++, c += 5 + (int)U(b, c + 1)) {
            objs.Add(c);
            if (b[c] == 2 || (b[c] >= 5 && b[c] <= 7) || (b[c] >= 10 && b[c] <= 13)) nodes.Add(U(b, c + 5));
        }
        var kids = new Dictionary<uint, List<uint>>();
        foreach (int c in objs) {
            int type = b[c], len = (int)U(b, c + 1); uint id = U(b, c + 5);
            var refs = new List<uint>();
            if (type == 4 && len >= 6) { for (int i = 0; i < b[c + 9] && 14 + i * 4 <= len + 5; i++) refs.Add(U(b, c + 10 + i * 4)); }
            else if (type == 3 && len >= 10) refs.Add(U(b, c + 11));
            else if (nodes.Contains(id)) {
                for (int o = 9; o <= len + 1; o++) {
                    if (o == 9 || o == 13) continue;
                    uint v = U(b, c + o);
                    if (byId.ContainsKey(v) || (nodes.Contains(v) && v != id)) refs.Add(v);
                }
            }
            if (refs.Count > 0) kids[id] = refs;
        }
        foreach (var ev in events) {
            var q = new Queue<uint>(); var seen = new HashSet<uint>(); q.Enqueue(uint.Parse(ev.Key));
            while (q.Count > 0) {
                uint id = q.Dequeue();
                if (!seen.Add(id) || !kids.ContainsKey(id)) continue;
                foreach (var child in kids[id]) {
                    Track t;
                    if (!byId.TryGetValue(child, out t)) q.Enqueue(child);
                    else if (t.Name.StartsWith("track_")) t.Name = ev.Value.ToString();
                }
            }
        }
    }

    bool Match(Track t) {
        var f = filter.Text.Trim(); double a, z;
        if (f.StartsWith(">") && double.TryParse(f.Substring(1), out a)) return t.Secs > a;
        if (f.StartsWith("<") && double.TryParse(f.Substring(1), out a)) return t.Secs < a;
        var r = f.Split('-');
        if (r.Length == 2 && double.TryParse(r[0], out a) && double.TryParse(r[1], out z)) return t.Secs >= a && t.Secs <= z;
        return (t.Name + " " + t.Id).IndexOf(f, StringComparison.OrdinalIgnoreCase) >= 0;
    }
    void Show_() {
        // Refilling the grid doesn't re-sort it, so remember the sort and apply it again
        var sortedBy = grid.SortedColumn; var order = grid.SortOrder;
        grid.Rows.Clear();
        foreach (var t in tracks.Where(Match)) {
            var file = Picked(t);
            grid.Rows[grid.Rows.Add(t.Name, t.Secs, t.Id.ToString(), file == null ? "" : Path.GetFileName(file))].Tag = t;
        }
        if (sortedBy != null) grid.Sort(sortedBy, order == SortOrder.Descending
            ? System.ComponentModel.ListSortDirection.Descending : System.ComponentModel.ListSortDirection.Ascending);
        status.Text = grid.Rows.Count + " tracks, " + PickCount() + " replacements in this mod. Double-click or Space to play.";
    }
    List<Track> Selected() { return grid.SelectedRows.Cast<DataGridViewRow>().Select(r => (Track)r.Tag).ToList(); }

    void Assign(string file) {
        var sel = Selected(); if (sel.Count == 0) return;
        if (file == null) {
            using (var d = new OpenFileDialog { Filter = "Audio|*.wav;*.mp3;*.ogg;*.m4a;*.flac", InitialDirectory = Path.Combine(Root, "Input_Audio") }) {
                if (d.ShowDialog() != DialogResult.OK) return;
                file = d.FileName;
            }
        }
        foreach (var t in sel) {
            if (t.Wem != null) { voicePicks[t.Wem] = file; continue; }
            if (!picks.ContainsKey(bank)) picks[bank] = new Dictionary<uint, string>();
            picks[bank][t.Id] = file;
        }
        Show_();
    }
    void Clear() {
        foreach (var t in Selected()) {
            if (t.Wem != null) voicePicks.Remove(t.Wem);
            else if (picks.ContainsKey(bank)) picks[bank].Remove(t.Id);
        }
        Show_();
    }

    static void Run(string exe, string args) {
        if (!File.Exists(exe)) throw new Exception("Tool not found, check Settings: " + exe);
        using (var p = Process.Start(new ProcessStartInfo(exe, args) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true })) {
            var err = p.StandardError.ReadToEnd().Trim();
            p.WaitForExit();
            if (p.ExitCode != 0) throw new Exception(Path.GetFileName(exe) + " failed (code " + p.ExitCode + ")\n" + (err.Length > 600 ? err.Substring(err.Length - 600) : err));
        }
    }
    static string Q(string s) { return "\"" + s + "\""; }
    string Volume() { double db; double.TryParse(Cfg("VolumeDb"), out db); return "volume=" + db.ToString(System.Globalization.CultureInfo.InvariantCulture) + "dB"; }

    void Stop() { if (player != null) { player.Stop(); player.Dispose(); player = null; } }
    void Play(bool mine) {
        var t = Selected().FirstOrDefault(); if (t == null) return;
        Stop();
        var wav = Path.Combine(Temp, "preview.wav"); File.Delete(wav);
        if (mine) {
            var file = Picked(t);
            if (file == null) return;
            Run(Cfg("Ffmpeg"), "-y -i " + Q(file) + " -af " + Volume() + " -c:a pcm_s16le " + Q(wav));
        } else if (t.Wem != null) {
            var source = FindWem(t.Wem);
            if (source == null) throw new Exception("Original voice line not found. Click \"Extract game audio\", or set the soundbank folder in Settings to your exported WwiseAudio folder.");
            Run(Cfg("Vgmstream"), "-o " + Q(wav) + " " + Q(source));
        } else {
            var wem = Path.Combine(Temp, "preview.wem");
            File.WriteAllBytes(wem, bnk.Skip(t.Off).Take(t.Len).ToArray());
            Run(Cfg("Vgmstream"), "-o " + Q(wav) + " " + Q(wem));
        }
        player = new SoundPlayer(wav); player.Play();
    }

    // Saves the original audio of the selected rows. The volume setting is not applied.
    void Export() {
        var sel = Selected();
        if (sel.Count == 0) throw new Exception("Select the lines to export first. Ctrl+A selects everything shown.");
        string outDir;
        var start = Path.Combine(Root, "Exports"); Directory.CreateDirectory(start);
        outDir = PickFolder(start, "Export to folder");
        if (outDir == null) return;
        var ext = (string)format.SelectedItem;
        var codec = ext == "mp3" ? "-q:a 2" : ext == "ogg" ? "-c:a libvorbis -q:a 6" : ext == "m4a" ? "-c:a aac -b:a 192k" : "";
        var temp = Path.Combine(Temp, "export.wav");
        int done = 0, missing = 0, failed = 0; string firstError = "";
        foreach (var t in sel) {
            status.Text = "Exporting " + (done + missing + failed + 1) + " of " + sel.Count; status.Refresh();
            try {
                string source;
                if (t.Wem != null) {
                    source = FindWem(t.Wem);
                    if (source == null) { missing++; continue; }
                } else {
                    source = Path.Combine(Temp, "export.wem");
                    File.WriteAllBytes(source, bnk.Skip(t.Off).Take(t.Len).ToArray());
                }
                // The ID keeps variations of one event from overwriting each other
                var name = string.Join("_", (t.Name + "_" + t.Id).Split(Path.GetInvalidFileNameChars()));
                var dest = Path.Combine(outDir, name + "." + ext);
                File.Delete(temp);
                Run(Cfg("Vgmstream"), "-o " + Q(temp) + " " + Q(source));
                if (ext == "wav") File.Copy(temp, dest, true);
                else Run(Cfg("Ffmpeg"), "-y -i " + Q(temp) + " " + codec + " " + Q(dest));
                done++;
            }
            catch (Exception ex) { failed++; if (firstError == "") firstError = ex.Message; }
        }
        status.Text = done + " of " + sel.Count + " exported";
        MessageBox.Show(status.Text + " to " + outDir
            + (missing > 0 ? "\n" + missing + " originals not found. Click \"Extract game audio\" first." : "")
            + (failed > 0 ? "\n" + failed + " failed. First error:\n\n" + firstError : ""));
    }

    // Fills in tool paths that are missing: looks next to the app, in its Tools folder, then on PATH
    void AutoDetect() {
        FindTool("Ffmpeg", "ffmpeg.exe"); FindTool("Vgmstream", "vgmstream-cli.exe");
        FindTool("RivalsCli", "retoc-rivals-cli.exe"); FindTool("RepakGui", "repak-gui.exe");
        if (File.Exists(Cfg("WwiseConsole"))) return;
        foreach (var dir in new[] { @"C:\Audiokinetic", Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Audiokinetic") }) {
            if (!Directory.Exists(dir)) continue;
            foreach (var wwise in Directory.GetDirectories(dir, "Wwise*").OrderByDescending(d => d)) {
                var exe = Path.Combine(wwise, @"Authoring\x64\Release\bin\WwiseConsole.exe");
                if (File.Exists(exe)) { cfg["WwiseConsole"] = exe; return; }
            }
        }
    }

    void FindTool(string key, string exe) {
        if (File.Exists(Cfg(key))) return;
        var tools = Path.Combine(Root, "Tools");
        if (Directory.Exists(tools)) {
            var hit = Directory.GetFiles(tools, exe, SearchOption.AllDirectories).FirstOrDefault();
            if (hit != null) { cfg[key] = hit; return; }
        }
        foreach (var dir in new[] { Root }.Concat((Environment.GetEnvironmentVariable("PATH") ?? "").Split(';'))) {
            try {
                var path = Path.Combine(dir.Trim('"'), exe);
                if (dir != "" && File.Exists(path)) { cfg[key] = path; return; }
            }
            catch (ArgumentException) { } // malformed PATH entry
        }
        foreach (var place in UsualPlaces()) {
            int budget = 2000;
            var hit = Search(place, exe, 3, ref budget);
            if (hit != null) { cfg[key] = hit; return; }
        }
    }

    // Blank Wwise project used for conversion, set to Vorbis like the game's audio
    void CreateWwiseProject(string proj) {
        status.Text = "Setting up Wwise (first build only)"; status.Refresh();
        try { Run(Cfg("WwiseConsole"), "create-new-project " + Q(proj) + " --platform Windows"); }
        catch (Exception) { if (!File.Exists(proj)) throw; } // Wwise can report warnings as a failure
        var unit = Path.Combine(Path.GetDirectoryName(proj), "Conversion Settings", "Default Work Unit.wwu");
        if (File.Exists(unit))
            File.WriteAllText(unit, File.ReadAllText(unit).Replace("PluginName=\"PCM\" CompanyID=\"0\" PluginID=\"1\"", "PluginName=\"Vorbis\" CompanyID=\"0\" PluginID=\"4\""));
    }

    byte[] ToWem(string source, int channels) {
        var dir = Path.Combine(Temp, Guid.NewGuid().ToString("N")); Directory.CreateDirectory(dir);
        Run(Cfg("Ffmpeg"), "-y -i " + Q(source) + " -af " + Volume() + " -ar 48000 -ac " + channels + " -c:a pcm_s16le " + Q(Path.Combine(dir, "in.wav")));
        var list = Path.Combine(dir, "s.wsources");
        File.WriteAllText(list, "<?xml version=\"1.0\" encoding=\"UTF-8\"?><ExternalSourcesList SchemaVersion=\"1\" Root=\"" + System.Security.SecurityElement.Escape(dir)
            + "\"><Source Path=\"in.wav\" Conversion=\"Default Conversion Settings\" Destination=\"out.wem\"/></ExternalSourcesList>");
        var proj = Path.Combine(Root, "WwiseTempProj", "WwiseTempProj.wproj");
        if (!File.Exists(proj)) CreateWwiseProject(proj);
        Run(Cfg("WwiseConsole"), "convert-external-source " + Q(proj) + " --platform Windows --source-by-platform Windows " + Q(list) + " --output Windows " + Q(dir));
        var wem = Directory.GetFiles(dir, "*.wem", SearchOption.AllDirectories).FirstOrDefault();
        if (wem == null) throw new Exception("Wwise produced no .wem for " + source);
        return File.ReadAllBytes(wem);
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)] static extern bool CreateHardLink(string link, string target, IntPtr security);

    static void Wipe(string dir) { try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { } }

    void Extract() {
        var paks = Cfg("GamePaksDir");
        var cli = Cfg("RivalsCli");
        if (!Directory.Exists(paks)) throw new Exception("Set the game Paks folder in Settings first.");
        var outDir = Path.Combine(Root, "Base_Bnk"); Directory.CreateDirectory(outDir);
        var wanted = new HashSet<string>(map.Values.Select(v => {
            var obj = v as Dictionary<string, object>;
            return obj == null ? (string)v : (string)obj["BnkFile"];
        }), StringComparer.OrdinalIgnoreCase);
        var all = new DirectoryInfo(paks).GetFiles("*.pak");
        // If some paks are named for audio, only those and the patches need unpacking
        Func<FileInfo, bool> audio = f => f.Name.IndexOf("audio", StringComparison.OrdinalIgnoreCase) >= 0 || f.Name.IndexOf("wwise", StringComparison.OrdinalIgnoreCase) >= 0;
        if (all.Any(audio)) all = all.Where(f => audio(f) || f.Name.IndexOf("patch", StringComparison.OrdinalIgnoreCase) >= 0).ToArray();
        var key = Cfg("AesKey") == "" ? "" : "--aes-key " + Cfg("AesKey") + " ";
        var got = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        // Voice lines, keyed as "Media\...\123.wem"
        var wantedWems = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (System.Collections.IEnumerable lines in VoiceDb().Values)
            foreach (Dictionary<string, object> line in lines) wantedWems.Add(WemRelative(Str(line, "WemPath")));
        var gotWems = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var wemDir = Path.Combine(Root, "Base_Wem");
        var mediaMark = Path.DirectorySeparatorChar + "Media" + Path.DirectorySeparatorChar;
        var tmp = "";
        int failed = 0; string firstError = "";
        // Oldest first, so banks from newer patches overwrite older ones
        foreach (var pak in all.OrderBy(f => f.LastWriteTime)) {
            status.Text = "Unpacking " + pak.Name + " (large files take a while)"; status.Refresh();
            tmp = Path.Combine(Root, "ExtractTemp", DateTime.Now.Ticks.ToString("x")); // fresh folder, so leftovers can't block it
            var alone = Path.Combine(Root, "ExtractPak");
            try {
                // A link to the .pak by itself, so the tool can't pick up the .utoc/.ucas beside it
                Directory.CreateDirectory(alone);
                var link = Path.Combine(alone, pak.Name); File.Delete(link);
                if (!CreateHardLink(link, pak.FullName, IntPtr.Zero)) File.Copy(pak.FullName, link);
                Run(cli, key + "unpack " + Q(link) + " -o " + Q(tmp));
                foreach (var f in Directory.GetFiles(tmp, "*.bnk", SearchOption.AllDirectories))
                    if (wanted.Contains(Path.GetFileName(f)) || wanted.Any(w => w.StartsWith("bnk_sfx_") && w.Length > 12 && Path.GetFileName(f).StartsWith(w.Substring(0, 12), StringComparison.OrdinalIgnoreCase))) { File.Copy(f, Path.Combine(outDir, Path.GetFileName(f)), true); got.Add(Path.GetFileName(f)); }
                foreach (var f in Directory.GetFiles(tmp, "*.wem", SearchOption.AllDirectories)) {
                    int at = f.LastIndexOf(mediaMark, StringComparison.OrdinalIgnoreCase);
                    if (at < 0) continue;
                    var rel = f.Substring(at + 1);
                    if (!wantedWems.Contains(rel)) continue;
                    var dest = Path.Combine(wemDir, rel);
                    Directory.CreateDirectory(Path.GetDirectoryName(dest));
                    File.Delete(dest); File.Move(f, dest); gotWems.Add(rel);
                }
            }
            catch (Exception ex) { failed++; if (firstError == "") firstError = ex.Message; }
            finally { Wipe(tmp); Wipe(alone); }
        }
        Wipe(Path.Combine(Root, "ExtractTemp"));
        status.Text = got.Count + " soundbanks (including skins) and " + gotWems.Count + " of " + wantedWems.Count + " voice lines extracted";
        MessageBox.Show(status.Text + (failed > 0 ? "\n" + failed + " pak files could not be read. First error:\n\n" + firstError : ""));
    }

    void Build() {
        if (PickCount() == 0) throw new Exception("Assign at least one file first.");
        var safe = new string(modName.Text.Where(c => char.IsLetterOrDigit(c) || c == '_' || c == '-').ToArray());
        var name = (safe == "" ? "CustomAudioMod" : safe) + "_9999999_P";
        var folder = Path.Combine(Root, "Output_Mod", name);
        if (Directory.Exists(folder)) Directory.Delete(folder, true);
        var outDir = Path.Combine(folder, "Marvel", "Content", "WwiseAudio"); Directory.CreateDirectory(outDir);
        var done = new Dictionary<string, byte[]>();
        foreach (var pick in picks.Where(p => p.Value.Count > 0)) {
            var src = File.ReadAllBytes(FindBank(pick.Key));
            var s = Sections(src);
            int didx = s["DIDX"] + 8, size = (int)U(src, s["DIDX"] + 4), data = s["DATA"];
            var head = src.Take(data).ToArray();
            var body = new MemoryStream();
            for (int i = 0; i < size; i += 12) {
                uint id = U(src, didx + i); int off = data + 8 + (int)U(src, didx + i + 4), len = (int)U(src, didx + i + 8);
                byte[] audio = src.Skip(off).Take(len).ToArray();
                string file;
                if (pick.Value.TryGetValue(id, out file)) {
                    int ch = WemChannels(audio, 2);
                    var key = file + "|" + ch;
                    if (!done.ContainsKey(key)) { status.Text = "Converting " + Path.GetFileName(file); status.Refresh(); done[key] = ToWem(file, ch); }
                    audio = done[key];
                }
                while (body.Length % 16 != 0) body.WriteByte(0);
                BitConverter.GetBytes((uint)body.Length).CopyTo(head, didx + i + 4);
                BitConverter.GetBytes((uint)audio.Length).CopyTo(head, didx + i + 8);
                body.Write(audio, 0, audio.Length);
            }
            int after = data + 8 + (int)U(src, data + 4);
            using (var f = new BinaryWriter(File.Create(Path.Combine(outDir, pick.Key)))) {
                f.Write(head); f.Write(src, data, 4); f.Write((uint)body.Length); f.Write(body.ToArray());
                f.Write(src, after, src.Length - after);
            }
        }
        foreach (var pick in voicePicks) {
            // Match the original's channel count; voice lines are mono if it isn't extracted
            var original = FindWem(pick.Key);
            int ch = original == null ? 1 : WemChannels(File.ReadAllBytes(original), 1);
            var key = pick.Value + "|" + ch;
            if (!done.ContainsKey(key)) { status.Text = "Converting " + Path.GetFileName(pick.Value); status.Refresh(); done[key] = ToWem(pick.Value, ch); }
            var dest = Path.Combine(folder, pick.Key.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(dest));
            File.WriteAllBytes(dest, done[key]);
        }
        Show_();
        var gui = Cfg("RepakGui");
        MessageBox.Show("Mod folder ready. Drag it into repak-gui to install it:\n\n" + folder);
        Process.Start("explorer.exe", "/select," + Q(folder));
        if (File.Exists(gui)) Process.Start(gui);
    }

    // A file dialog gives the normal Explorer window; open the folder wanted, then click Open
    static string PickFolder(string start, string title) {
        using (var d = new OpenFileDialog { Title = title + ": open the folder, then click Open", CheckFileExists = false, ValidateNames = false, FileName = "Select this folder", Filter = "Folders|*.none" }) {
            if (Directory.Exists(start)) d.InitialDirectory = start;
            return d.ShowDialog() == DialogResult.OK ? Path.GetDirectoryName(d.FileName) : null;
        }
    }

    // Depth and folder-count limits keep the search short
    static string Search(string dir, string file, int depth, ref int budget) {
        if (budget-- <= 0 || !Directory.Exists(dir)) return null;
        try {
            var here = Path.Combine(dir, file);
            if (File.Exists(here)) return here;
            if (depth > 0)
                foreach (var sub in Directory.GetDirectories(dir)) {
                    var hit = Search(sub, file, depth - 1, ref budget);
                    if (hit != null) return hit;
                }
        }
        catch (UnauthorizedAccessException) { }
        catch (IOException) { }
        return null;
    }

    static IEnumerable<string> UsualPlaces() {
        var user = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return new[] { Root, Path.GetFullPath(Path.Combine(Root, "..")), Path.Combine(user, "Downloads"), Path.Combine(user, "Desktop"), Path.Combine(user, "Documents") };
    }

    void FindFolders() {
        if (!Directory.Exists(Cfg("GamePaksDir")))
            foreach (var drive in DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed))
                foreach (var lib in new[] { @"Program Files (x86)\Steam\steamapps\common", @"SteamLibrary\steamapps\common", @"Program Files\Epic Games", @"Games\Loading Bay", "Games" })
                    foreach (var game in new[] { "MarvelRivals", "Marvel Rivals" }) {
                        var p = Path.Combine(drive.Name, lib, game, @"MarvelGame\Marvel\Content\Paks");
                        if (Directory.Exists(p)) cfg["GamePaksDir"] = p;
                    }
        if (Directory.Exists(Cfg("BnkSourceDir"))) return;
        foreach (var root in UsualPlaces()) {
            int budget = 4000;
            var hit = Search(root, "bnk_sfx_1031001.bnk", 7, ref budget);
            if (hit != null) { cfg["BnkSourceDir"] = Path.GetDirectoryName(hit); return; }
        }
    }

    static void Browse(TextBox box, bool folder) {
        if (folder) {
            var picked = PickFolder(box.Text, "Pick a folder");
            if (picked != null) box.Text = picked;
        } else {
            using (var d = new OpenFileDialog { Filter = "Programs (*.exe)|*.exe" }) {
                if (File.Exists(box.Text)) { d.InitialDirectory = Path.GetDirectoryName(box.Text); d.FileName = Path.GetFileName(box.Text); }
                if (d.ShowDialog() == DialogResult.OK) box.Text = d.FileName;
            }
        }
    }

    void Settings() {
        string[] keys = { "BnkSourceDir", "GamePaksDir", "WwiseConsole", "Ffmpeg", "Vgmstream", "VolumeDb", "AesKey", "RivalsCli", "RepakGui" };
        string[] names = { "Soundbank folder", "Game Paks folder", "WwiseConsole.exe", "ffmpeg.exe", "vgmstream-cli.exe", "Volume (dB)", "AES key", "Rivals CLI", "repak-gui.exe" };
        using (var f = new Form { Text = "Settings", ClientSize = new Size(640, 344), StartPosition = FormStartPosition.CenterParent }) {
            f.SuspendLayout();
            f.AutoScaleDimensions = new SizeF(96F, 96F); f.AutoScaleMode = AutoScaleMode.Dpi; f.Font = Font;
            var boxes = new TextBox[keys.Length];
            for (int i = 0; i < keys.Length; i++) {
                f.Controls.Add(new Label { Text = names[i], Left = 10, Top = 14 + i * 32, AutoSize = true });
                boxes[i] = new TextBox { Left = 135, Top = 10 + i * 32, Width = 405, Text = Cfg(keys[i]) };
                f.Controls.Add(boxes[i]);
                if (keys[i] == "VolumeDb" || keys[i] == "AesKey") continue;
                var box = boxes[i]; bool folder = keys[i].EndsWith("Dir");
                var browse = new RoundButton { Text = "Browse", Left = 548, Top = 8 + i * 32, Width = 77, Height = 28 };
                browse.Click += (s, e) => Safe(() => Browse(box, folder));
                f.Controls.Add(browse);
            }
            f.Controls.Add(new RoundButton { Text = "Save", Left = 535, Top = 300, Width = 90, Height = 34, DialogResult = DialogResult.OK });
            var auto = new RoundButton { Text = "Auto-detect", Left = 10, Top = 300, Width = 120, Height = 34 };
            auto.Click += (s, e) => Safe(() => {
                // Start from what is in the boxes, so anything you typed or picked is kept
                for (int i = 0; i < keys.Length; i++) cfg[keys[i]] = boxes[i].Text.Trim().Trim('"');
                AutoDetect(); FindFolders();
                var missing = new List<string>();
                for (int i = 0; i < keys.Length; i++) {
                    boxes[i].Text = Cfg(keys[i]);
                    if (keys[i] != "VolumeDb" && keys[i] != "AesKey" && !File.Exists(boxes[i].Text) && !Directory.Exists(boxes[i].Text)) missing.Add(names[i]);
                }
                MessageBox.Show(missing.Count == 0 ? "All paths found. Click Save to keep them." : "Couldn't find:\n" + string.Join("\n", missing.ToArray()) + "\n\nUse Browse for these, then click Save.");
            });
            f.Controls.Add(auto);
            Theme.Apply(f);
            f.ResumeLayout(false);
            if (f.ShowDialog(this) != DialogResult.OK) return;
            for (int i = 0; i < keys.Length; i++) cfg[keys[i]] = boxes[i].Text.Trim().Trim('"');
            File.WriteAllText(Path.Combine(Data, "config.json"), json.Serialize(cfg));
        }
    }
}
