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

[assembly: System.Reflection.AssemblyTitle("Audio Mod Maker")]
[assembly: System.Reflection.AssemblyProduct("Audio Mod Maker")]

// Wem is set for voice lines (loose streamed files); Off/Len are used for soundbank tracks
class Track {
    public uint Id; public int Off, Len, Channels; public double Secs; public string Name, Wem, Sub, SubKey, Bank, Where;
    public Func<Track, byte[]> Load; // set on search results, so their soundbank is only opened when the audio is needed
    byte[] data;
    public byte[] Data { get { return data ?? (Load == null ? null : data = Load(this)); } set { data = value; } } // Bank and Data: the soundbank this track is in
}

partial class App : Form {
    partial void CheckForUpdate(); // in Update.cs; the Nexus build has no updater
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
    // Voice dubs; the game folder names are used as the keys in sound_ids.json
    ComboBox lang = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 100, Enabled = false };
    static readonly string[] Langs = { "English(US)", "Chinese(CN)", "Japanese(JP)" };
    // bnk_map.json entries that are really another hero's skin bank, and voice lists shown as a hero's skin (Cloak)
    static readonly Dictionary<string, string> SkinOf = new Dictionary<string, string> { { "Lady Loki", "Loki" }, { "Doctor Strange 800", "Doctor Strange" }, { "Cloak", "Dagger" } };
    ComboBox area = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 100 };
    TreeView tree = new TreeView { Dock = DockStyle.Left, Width = 270, HideSelection = false, BorderStyle = BorderStyle.None };
    Timer auto = new Timer();
    ComboBox format = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 70 };
    TextBox filter = new TextBox { Width = 120 }, modName = new TextBox { Width = 140, Text = "CustomAudioMod" };
    CheckBox install = new CheckBox { Text = "Install to ~mods", AutoSize = true };
    DataGridView grid = new DataGridView { Dock = DockStyle.Fill, ReadOnly = true, AllowUserToAddRows = false,
        AllowDrop = true, RowHeadersVisible = false, AllowUserToResizeColumns = false, AllowUserToResizeRows = false, SelectionMode = DataGridViewSelectionMode.FullRowSelect,
        AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill };
    Label status = new Label { Dock = DockStyle.Bottom, Height = 24 };

    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool SetProcessDPIAware();
    // Writes out the files built into the exe
    static void Unpack() {
        var exe = System.Reflection.Assembly.GetExecutingAssembly();
        var names = exe.GetManifestResourceNames();
        if (names.Length == 0) return;
        // "version|build id" of the exe that last wrote the files. A different build writes them again,
        // unless it is older than that one, which only fills in what is missing.
        var stamp = Path.Combine(Data, "unpacked.txt");
        var mine = exe.GetName().Version;
        var id = mine + "|" + exe.ManifestModule.ModuleVersionId;
        var last = File.Exists(stamp) ? File.ReadAllText(stamp) : "";
        Version lastVersion;
        bool refresh = last != id && !(Version.TryParse(last.Split('|')[0], out lastVersion) && lastVersion > mine);
        foreach (var name in names) {
            var path = Path.Combine(Root, name.Replace('/', Path.DirectorySeparatorChar));
            if (File.Exists(path) && !refresh) continue;
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            // Lists you can add to: remember the old one so added entries survive an update
            var old = (name == "files/sound_ids.json" || name == "files/skin_names.json") && File.Exists(path) ? File.ReadAllText(path) : null;
            // Written beside the file first, so a crash can't leave it half written
            using (var from = exe.GetManifestResourceStream(name))
            using (var to = File.Create(path + ".part")) from.CopyTo(to);
            File.Copy(path + ".part", path, true);
            File.Delete(path + ".part");
            if (old != null) KeepAdded(path, old);
        }
        if (!refresh) return;
        Directory.CreateDirectory(Data);
        File.WriteAllText(stamp, id);
    }

    static void KeepAdded(string path, string old) {
        try {
            var js = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
            var now = js.Deserialize<Dictionary<string, object>>(File.ReadAllText(path));
            var added = js.Deserialize<Dictionary<string, object>>(old).Where(p => !now.ContainsKey(p.Key)).ToList();
            if (added.Count == 0) return;
            foreach (var p in added) now[p.Key] = p.Value;
            File.WriteAllText(path, js.Serialize(now));
        }
        catch (Exception ex) {
            Log("Keeping added entries in " + path + ": " + ex);
            File.WriteAllText(path + ".old", old);
        }
    }

    [STAThread] static void Main() {
        SetProcessDPIAware(); Application.EnableVisualStyles(); Application.SetCompatibleTextRenderingDefault(false);
        Log("---- Started version " + Application.ProductVersion + ", " + Environment.OSVersion + ", app built " + File.GetLastWriteTime(Application.ExecutablePath).ToString("yyyy-MM-dd HH:mm") + " ----");
        PruneLogs();
        Application.ThreadException += (s, e) => { Log("Unhandled error: " + e.Exception); MessageBox.Show(e.Exception.Message, "Error"); };
        AppDomain.CurrentDomain.UnhandledException += (s, e) => Log("Crash: " + e.ExceptionObject);
        try { Unpack(); }
        catch (Exception ex) { Log("Unpack: " + ex); MessageBox.Show("Couldn't create the app's files. Move the exe to a folder you can write to.\n\n" + ex.Message, "Error"); return; }
        Application.Run(new App());
    }

    App() {
        SuspendLayout();
        AutoScaleDimensions = new SizeF(96F, 96F); AutoScaleMode = AutoScaleMode.Dpi;
        Font = new Font("Segoe UI", 9.5F);
        grid.RowTemplate.Height = TextRenderer.MeasureText("Ag", Font).Height + 14; grid.BackgroundColor = SystemColors.Window;
        Text = "Audio Mod Maker"; Size = new Size(1200, 680);
        Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        Directory.CreateDirectory(Temp);
        var top = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true };
        var bottom = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true };
        top.Controls.AddRange(new Control[] { mode, area, lang, hero, skin, new Label { Text = "Search (name, >10, 5-15)", AutoSize = true }, filter, lengthButton = Button("Filter", LengthFilter), Button("Settings", Settings), Button("Log", OpenLog) });
        bottom.Controls.AddRange(new Control[] { Button("Play original", () => Play(false)), Button("Play mine", () => Play(true)),
            Button("Autoplay", Autoplay), Button("Stop", Stop), Button("Assign file...", () => Assign(null)), Button("Clear", Clear),
            format, Button("Export selected...", Export),
            new Label { Text = "Mod name", AutoSize = true }, modName, install, Button("Build mod", Build) });
        grid.Columns.Add("n", "Event"); grid.Columns.Add("s", "Seconds"); grid.Columns.Add("i", "ID"); grid.Columns.Add("r", "Replacement");
        // ID is stored as text so it sorts digit by digit (999, 4444, 123 when descending)
        grid.Columns[1].ValueType = typeof(double); grid.Columns[2].ValueType = typeof(string);
        grid.Columns[1].FillWeight = 30; grid.Columns[2].FillWeight = 40;
        // The bar between the tree and the list. The tree keeps its share of the window's width.
        var splitter = new Panel { Dock = DockStyle.Left, Width = 8, Cursor = Cursors.VSplit };
        double treeShare = 0.23;
        Action sizeTree = () => {
            if (WindowState == FormWindowState.Minimized) return;
            int width = Math.Max(150, Math.Min((int)Math.Round(ClientSize.Width * treeShare), ClientSize.Width - 400));
            if (width != tree.Width) tree.Width = width;
        };
        int dragX = 0, dragWidth = 0;
        splitter.MouseDown += (s, e) => { dragX = Cursor.Position.X; dragWidth = tree.Width; };
        splitter.MouseMove += (s, e) => {
            if (e.Button != MouseButtons.Left) return;
            treeShare = (double)(dragWidth + Cursor.Position.X - dragX) / ClientSize.Width;
            sizeTree();
            treeShare = (double)tree.Width / ClientSize.Width; // what it was limited to
            Update();
        };
        Resize += (s, e) => sizeTree();
        Shown += (s, e) => {
            double saved;
            if (double.TryParse(Cfg("TreeShare"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out saved) && saved > 0 && saved < 1)
                treeShare = saved;
            sizeTree();
        };
        FormClosing += (s, e) => {
            cfg["TreeShare"] = treeShare.ToString(System.Globalization.CultureInfo.InvariantCulture);
            try { SaveConfig(); }
            catch (IOException) { } catch (UnauthorizedAccessException) { }
        };
        // Stops the list flickering while it is resized
        typeof(DataGridView).GetProperty("DoubleBuffered", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).SetValue(grid, true, null);
        Controls.Add(grid); Controls.Add(splitter); Controls.Add(tree); Controls.Add(top); Controls.Add(bottom); Controls.Add(status);

        // Added before the other handlers, so a choice is logged ahead of what it causes
        status.TextChanged += (s, e) => Log("Status: " + status.Text);
        LogChoice(mode, "Mode"); LogChoice(area, "Area"); LogChoice(lang, "Language"); LogChoice(hero, "Hero"); LogChoice(skin, "Skin"); LogChoice(format, "Export format");
        install.CheckedChanged += (s, e) => Log("Install to ~mods: " + install.Checked);

        cfg = Load("config.json"); map = Load("bnk_map.json");
        foreach (var k in PathSettings) if (cfg.ContainsKey(k)) cfg[k] = Full(Cfg(k), Root);
        AutoDetect();
        LogSettings();
        Directory.CreateDirectory(Path.Combine(Root, "Input_Audio"));
        hero.FormattingEnabled = true;
        hero.Format += (s, e) => e.Value = HeroName((string)e.ListItem);
        format.Items.AddRange(new object[] { "wav", "mp3", "ogg", "flac", "m4a" });
        format.SelectedIndex = 0;
        mode.Items.AddRange(new object[] { "Ability SFX", "Voice lines", "All game audio", "Strings" });
        mode.SelectedIndex = 0;
        area.Items.AddRange(new object[] { "In game", "Lobby" });
        area.SelectedIndex = 0;
        area.SelectedIndexChanged += (s, e) => Safe(FillHeroes);
        auto.Tick += (s, e) => Safe(PlayNext);
        tree.AfterSelect += (s, e) => { if (!syncing && e.Node.Tag != null) Safe(() => FromTree((string)e.Node.Name, (string)e.Node.Tag)); };
        lang.Items.AddRange(new object[] { "English", "Chinese", "Japanese" });
        lang.SelectedIndex = 0;
        lang.SelectedIndexChanged += (s, e) => Safe(() => {
            if (Strings) return;
            if (Everything || (tree.SelectedNode != null && (string)tree.SelectedNode.Tag == "*bank")) { ChangeLanguage(); return; }
            FillOtherVoiceBanks();
            if (Voice && !Lobby) LoadVoice(); else if (Voice) LoadBank();
        });
        Shown += (s, e) => { Safe(ConnectGame); RefreshKey(); };
        FormClosed += (s, e) => { if (game != null) game.Dispose(); };
        FillHeroes();
        mode.SelectedIndexChanged += (s, e) => { lang.Enabled = Voice || Everything; area.Enabled = !Everything; hero.Enabled = !Everything; if (!Strings) Safe(() => { if (Everything != treeShowsAll) FillTree(); FillHeroes(); }); };
        // {"1029xxx": "Skin name"}: skin_names.json is used offline, and names read from the game replace it
        try { skinNames = Load("skin_names.json"); }
        catch (Exception ex) { Log("skin_names.json: " + ex.Message); skinNames = new Dictionary<string, object>(); }
        foreach (var k in skinNames.Keys.Where(k => k.EndsWith("000") || k.EndsWith("001")).ToList()) skinNames.Remove(k);
        skin.Format += (s, e) => e.Value = SkinName((string)e.ListItem);
        skin.SelectedIndexChanged += (s, e) => Safe(() => { if (Voice && !Lobby) LoadVoice(); else LoadBank(); });
        hero.SelectedIndexChanged += (s, e) => Safe(() => { if (hero.SelectedIndex < 0) return; if (Lobby) FillLobby(); else if (Voice) FillVoiceSkins(); else FillSkins(); });
        filter.TextChanged += (s, e) => Show_();
        grid.CellDoubleClick += (s, e) => { if (e.RowIndex >= 0) Safe(() => Play(false)); };
        grid.KeyDown += (s, e) => { if (e.KeyCode == Keys.Space) { e.Handled = true; Safe(() => Play(false)); } };
        grid.DragEnter += (s, e) => { if (e.Data.GetDataPresent(DataFormats.FileDrop)) e.Effect = DragDropEffects.Copy; };
        grid.DragDrop += (s, e) => {
            var p = grid.PointToClient(new Point(e.X, e.Y)); int row = grid.HitTest(p.X, p.Y).RowIndex;
            var files = e.Data.GetData(DataFormats.FileDrop) as string[];
            if (files == null || files.Length == 0) return;
            // Several files or a folder open the bulk window, after the drop has finished
            if (files.Length > 1 || Directory.Exists(files[0])) { BeginInvoke(new Action(() => Safe(() => BulkAssign(files)))); return; }
            if (row < 0) return;
            if (!grid.Rows[row].Selected) { grid.ClearSelection(); grid.Rows[row].Selected = true; }
            Safe(() => Assign(files[0]));
        };
        FormClosed += (s, e) => { Log("Closed"); Stop(); try { Directory.Delete(Temp, true); } catch { } };
        InitExtras(top, bottom);
        Theme.Set(Cfg("ThemeName") != "" ? Cfg("ThemeName") : Cfg("LightTheme") == "1" ? "Light" : "Dark", Cfg("ThemeColors"));
        Theme.Apply(this);
        Text += " v" + new Version(Application.ProductVersion).ToString(3);
        Shown += (s, e) => CheckForUpdate();
        FillTree();
        ResumeLayout(false); PerformLayout();
    }

    bool Voice { get { return mode.SelectedIndex == 1; } }
    bool Everything { get { return mode.SelectedIndex == 2; } }
    List<string> allFiles; // read the first time "All game audio" is opened

    static string Folder(string path) { return path.Substring(0, Math.Max(0, path.LastIndexOf('/'))); }

    // A language folder in a path, such as "English(US)"
    const string LanguageFolder = @"(?<=^|/)[A-Za-z]+\([A-Z]+\)(?=/|$)";
    // Files outside the language folders are listed under every language
    bool InLanguage(string file) {
        var found = System.Text.RegularExpressions.Regex.Match(file, LanguageFolder);
        return !found.Success || found.Value.Equals(Langs[Math.Max(0, lang.SelectedIndex)], StringComparison.OrdinalIgnoreCase);
    }

    // Rebuilds the tree and opens the same bank or folder in the new language
    void ChangeLanguage() {
        Stop();
        var open = tree.SelectedNode == null ? "" : tree.SelectedNode.Name;
        tracks = new List<Track>(); bnk = null; bank = null; grid.Rows.Clear();
        FillTree();
        status.Text = "Pick a soundbank or folder on the left.";
        if (open == "") return;
        var same = System.Text.RegularExpressions.Regex.Replace(open, LanguageFolder, Langs[Math.Max(0, lang.SelectedIndex)]);
        var node = tree.Nodes.Find(same, true).FirstOrDefault();
        if (node != null) { tree.SelectedNode = node; node.EnsureVisible(); }
    }

    // Soundbanks grouped by kind, then streamed files grouped by folder
    void FillAllTree() {
        if (game == null) return;
        if (allFiles == null) allFiles = Background(() => game.All());
        tree.BeginUpdate();
        var banks = tree.Nodes.Add("Soundbanks");
        foreach (var kind in allFiles.Where(f => f.EndsWith(".bnk", StringComparison.OrdinalIgnoreCase) && InLanguage(f)).GroupBy(f => {
                var parts = f.Substring(f.LastIndexOf('/') + 1).Split('_');
                return parts.Length > 2 && parts[0] == "bnk" ? parts[1].ToLowerInvariant() : "other";
            }).OrderBy(g => g.Key)) {
            var node = banks.Nodes.Add(kind.Key);
            foreach (var f in kind.OrderBy(f => f))
                node.Nodes.Add(f, Folder(f) == "" ? f : f.Substring(f.LastIndexOf('/') + 1) + " [" + Folder(f) + "]").Tag = "*bank";
        }
        var streamed = tree.Nodes.Add("Streamed files (music and more)");
        foreach (var folder in allFiles.Where(f => f.EndsWith(".wem", StringComparison.OrdinalIgnoreCase) && InLanguage(f)).GroupBy(Folder).OrderBy(g => g.Key))
            streamed.Nodes.Add(folder.Key, folder.Key + " (" + folder.Count() + ")").Tag = "*wem";
        banks.Expand();
        tree.EndUpdate();
    }

    // Loose files have only a number for a name, and their length isn't known until played
    void LoadStreamed(string folder) {
        var list = new List<Track>();
        foreach (var f in allFiles.Where(f => f.EndsWith(".wem", StringComparison.OrdinalIgnoreCase) && Folder(f) == folder)) {
            var t = new Track { Name = Path.GetFileNameWithoutExtension(f), Wem = "Marvel/Content/WwiseAudio/" + f };
            uint.TryParse(t.Name, out t.Id);
            list.Add(t);
        }
        tracks = list.OrderBy(t => t.Id).ToList();
        Show_();
    }
    bool Lobby { get { return area.SelectedIndex == 1; } }

    GameFiles game;
    bool syncing; // stops the tree and the drop-downs from answering each other

    // Starts the reader that pulls sounds from the paks as they are needed
    void ConnectGame() {
        if (game != null) { game.Dispose(); game = null; }
        allFiles = null;
        eventNames = null;
        otherLines.Clear();
        fetched.Clear();
        voiceFailed.Clear();
        subtitles.Clear();
        var exe = Path.Combine(Root, @"Tools\BnkGet\BnkGet.exe");
        if (!File.Exists(exe)) { status.Text = "BnkGet.exe is missing. Run files\\BuildApp.bat."; return; }
        if (!Directory.Exists(Cfg("GamePaksDir")) || Cfg("AesKey") == "") { status.Text = Cfg("AesKey") != "" ? "Set the game Paks folder in Settings." : keyFailed ? NoKey : "Fetching the AES key..."; return; }
        status.Text = "Reading the game files..."; status.Refresh();
        string paks = Cfg("GamePaksDir"), aes = Cfg("AesKey");
        game = Background(() => new GameFiles(exe, paks, aes));
        Log("Game files ready, " + game.Banks.Count + " soundbanks listed");
        var names = GameNames();
        if (AddNewHeroes(names) > 0) FillHeroes();
        AddSkinNames(names);
        SaveSkinNames(names);
        FillTree();
        status.Text = "Pick a hero.";
    }

    // Hero (4 digits) and skin (7 digits) names from the game's text. Empty if they can't be read.
    Dictionary<string, string> GameNames() {
        try {
            var names = Background(() => game.Names());
            Log("Names read from game: " + names.Keys.Count(k => k.Length == 4) + " heroes, " + names.Keys.Count(k => k.Length == 7) + " skins");
            return names;
        }
        catch (Exception ex) { Log("Names: " + ex.Message); return new Dictionary<string, string>(); }
    }

    static string TitleCase(string name) {
        return System.Globalization.CultureInfo.InvariantCulture.TextInfo.ToTitleCase(name.ToLowerInvariant());
    }

    // Default skins (ending 001) keep the "Default" label
    void AddSkinNames(Dictionary<string, string> names) {
        foreach (var pair in names)
            if (pair.Key.Length == 7 && !pair.Key.EndsWith("000") && !pair.Key.EndsWith("001"))
                skinNames[pair.Key] = TitleCase(pair.Value);
    }

    // Keeps skin_names.json matching the game so the names are there offline. It is only written when a name
    // is new or different. Entries the game doesn't give are left as they are.
    void SaveSkinNames(Dictionary<string, string> names) {
        try {
            var saved = Load("skin_names.json");
            int changed = 0;
            foreach (var pair in names) {
                if (pair.Key.Length != 7 || pair.Key.EndsWith("000") || pair.Key.EndsWith("001")) continue;
                var name = TitleCase(pair.Value);
                if (Str(saved, pair.Key) == name) continue;
                saved[pair.Key] = name; changed++;
            }
            if (changed == 0) return;
            var lines = saved.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => "    " + json.Serialize(p.Key) + ": " + json.Serialize(p.Value)).ToArray();
            WriteSafe(Path.Combine(Data, "skin_names.json"), "{\r\n" + string.Join(",\r\n", lines) + "\r\n}\r\n");
            Log("skin_names.json: " + changed + " names updated from the game");
        }
        catch (Exception ex) { Log("Saving skin names: " + ex.Message); } // names still show from the game
    }

    // Heroes the game has but bnk_map.json doesn't list yet are named from the game's text, or "Hero 1234" if that fails.
    // Nothing is written to the file, so adding a named entry there replaces the numbered one.
    int AddNewHeroes(Dictionary<string, string> names) {
        var known = new HashSet<string>(map.Keys.Select(HeroId));
        int added = 0;
        foreach (var file in game.Banks.OrderBy(f => f)) {
            var m = System.Text.RegularExpressions.Regex.Match(file, @"^bnk_sfx_(10\d\d)001\.bnk$");
            if (!m.Success || !known.Add(m.Groups[1].Value)) continue;
            var id = m.Groups[1].Value;
            string name;
            if (names.TryGetValue(id, out name)) {
                name = TitleCase(name);
                if (map.ContainsKey(name)) name += " " + id;
            } else name = "Hero " + id;
            map[name] = file;
            Log("New hero soundbank: " + file + " (" + name + ")");
            added++;
        }
        return added;
    }

    // The optional key from Settings is only used when the download fails
    bool keyFailed;
    const string NoKey = "Couldn't fetch the AES key. Enter it under AES key in Settings.";
    bool UseManualKey() {
        var key = Cfg("ManualKey");
        if (key.Length == 64) key = "0x" + key;
        if (!System.Text.RegularExpressions.Regex.IsMatch(key, "^0x[0-9A-Fa-f]{64}$")) return false;
        cfg["AesKey"] = key;
        return true;
    }
    void KeyFetchFailed() {
        keyFailed = true;
        var before = Cfg("AesKey");
        if (UseManualKey()) { if (game == null || before != Cfg("AesKey")) Safe(ConnectGame); }
        else if (game == null) status.Text = NoKey;
    }

    // Gets the newest AES key in the background. The current key stays unless the new one opens the game files.
    void RefreshKey() {
        try {
            System.Net.ServicePointManager.SecurityProtocol |= (System.Net.SecurityProtocolType)3072; // TLS 1.2, which GitHub requires
            var web = new System.Net.WebClient();
            web.DownloadStringCompleted += (s, e) => {
                web.Dispose();
                if (IsDisposed) return;
                // A new key that arrives while the app is busy is applied as soon as it is free
                WhenFree(() => {
                try {
                    object value;
                    var reply = json.Deserialize<Dictionary<string, object>>(e.Result);
                    var key = reply.TryGetValue("mainKey", out value) ? value as string : null;
                    if (key == null || !System.Text.RegularExpressions.Regex.IsMatch(key, "^0x[0-9A-Fa-f]{64}$")) { Log("Key check: no usable key in the reply"); KeyFetchFailed(); return; }
                    if (key.Equals(Cfg("AesKey"), StringComparison.OrdinalIgnoreCase)) return;
                    var exe = Path.Combine(Root, @"Tools\BnkGet\BnkGet.exe");
                    if (File.Exists(exe) && Directory.Exists(Cfg("GamePaksDir"))) {
                        // Throws if the key opens nothing. A key that opens less than the current one is out of date.
                        var paks = Cfg("GamePaksDir");
                        using (var test = Background(() => new GameFiles(exe, paks, key)))
                            if (game != null && test.Banks.Count < game.Banks.Count) return;
                    } else if (Cfg("AesKey") != "") return; // can't test it, so keep what is there
                    cfg["AesKey"] = key;
                    SaveConfig();
                    Log("AES key updated");
                    Safe(ConnectGame);
                }
                catch (Exception ex) { Log("Key check: " + ex.Message); KeyFetchFailed(); } // offline or bad reply
                });
            };
            web.DownloadStringAsync(new Uri("https://github.com/SpaceDepot/rivals-depot/raw/refs/heads/main/AES.json"));
        }
        catch (Exception ex) { Log("Key check: " + ex.Message); KeyFetchFailed(); }
    }

    // Runs now, or once the current job has finished
    void WhenFree(Action a) {
        if (!busy) { a(); return; }
        var wait = new Timer { Interval = 500 };
        wait.Tick += (s, e) => {
            if (busy) return;
            wait.Stop(); wait.Dispose();
            if (!IsDisposed) a();
        };
        wait.Start();
    }

    // A fresh copy from the game, or null so the caller can fall back to files on disk
    string FromGame(string name, string kind) {
        if (game == null) return null;
        var language = lang.SelectedIndex < 0 ? Langs[0] : Langs[lang.SelectedIndex];
        try { var got = game.Get(name, language, Path.Combine(Root, "Cache", kind)); Log("Read from game: " + name + " (" + language + ")"); return got; }
        catch (Exception ex) {
            // A missing file is normal here: callers try other places and report it if all fail
            if (ex.Message.StartsWith("There is no game file")) Log("Not in game: " + name);
            else { Log("Reading " + name + ": " + ex); status.Text = ex.Message; }
            return null;
        }
    }

    // A bank picked in the tree sets the drop-downs to match, and they load it
    void FromTree(string file, string key) {
        Stop();
        if (key == "*bank") {
            // Clear the hero, so picking the same one again reloads it
            if (!Everything) {
                hero.SelectedIndex = -1;
                if (Path.GetFileName(file).StartsWith("bnk_vo_", StringComparison.OrdinalIgnoreCase)) { area.SelectedIndex = 0; mode.SelectedIndex = 1; }
                skin.Items.Clear(); skin.Enabled = false;
            }
            LoadFile(file, null); return;
        }
        if (key == "*wem") { LoadStreamed(file); return; }
        var wasSkin = skin.SelectedItem as string; // read before the drop-downs are refilled
        syncing = true;
        try {
            bool voice = file.StartsWith("bnk_vo_") || file.StartsWith("bnk_display_breath");
            area.SelectedIndex = file.StartsWith("bnk_display") ? 1 : 0;
            mode.SelectedIndex = voice ? 1 : 0;
            if (hero.Items.Contains(key)) hero.SelectedItem = key;
            // In-game voice lines are listed by hero name, not by bank file
            var item = voice && !Lobby ? key : file;
            // Cloak and Dagger share their voice banks, so stay on Cloak if Cloak was open
            if (voice && !Lobby && key == "Dagger" && wasSkin == "Cloak") item = wasSkin;
            if (skin.Items.Contains(item)) skin.SelectedItem = item;
        }
        finally { syncing = false; }
    }

    // Highlights the bank that the drop-downs have loaded
    void Mark(string file) {
        if (syncing) return;
        syncing = true;
        var node = tree.Nodes.Find(file, true).FirstOrDefault();
        tree.SelectedNode = node;
        if (node != null) node.EnsureVisible();
        syncing = false;
    }

    // Every soundbank on disk that belongs to a hero skin
    List<string> Banks() {
        return new[] { Path.Combine(Root, "Base_Bnk"), Cfg("BnkSourceDir") }.Where(Directory.Exists)
            .SelectMany(d => Directory.GetFiles(d, "bnk_*.bnk", SearchOption.AllDirectories)).Select(f => Path.GetFileName(f))
            .Concat(game == null ? new List<string>() : game.Banks)
            .Distinct(StringComparer.OrdinalIgnoreCase).Where(f => SkinNumber(f) != "").OrderBy(f => f).ToList();
    }
    static string SkinNumber(string file) {
        return System.Text.RegularExpressions.Regex.Match(file, @"^bnk_(?:sfx|display_breath|display|vo)_(\d{7})").Groups[1].Value;
    }
    string HeroId(string key) {
        if (!map.ContainsKey(key)) return "";
        var n = SkinNumber(BankOf(map[key]));
        return n == "" ? "" : n.Substring(0, 4);
    }

    bool treeShowsAll; // SFX and voice share one tree, so switching between them keeps your place

    // Hero > skin > soundbank, alongside the drop-downs
    void FillTree() {
        treeShowsAll = Everything;
        tree.Nodes.Clear();
        if (Everything) { FillAllTree(); return; }
        var banks = Banks();
        foreach (var key in map.Keys.Where(k => !SkinOf.ContainsKey(k) && HeroId(k) != "").OrderBy(k => Display(k))) {
            var id = HeroId(key);
            var skins = banks.Where(b => SkinNumber(b).StartsWith(id)).GroupBy(b => SkinNumber(b)).OrderBy(g => g.Key).ToList();
            if (skins.Count == 0) continue;
            var node = tree.Nodes.Add(Display(key));
            foreach (var g in skins) {
                object custom;
                var label = skinNames.TryGetValue(g.Key, out custom) ? (string)custom : g.Key.EndsWith("001") ? "Default" : "Skin";
                var child = node.Nodes.Add(label + " (" + g.Key + ")");
                foreach (var b in g) child.Nodes.Add(b, b).Tag = key;
            }
        }
        FillOtherVoiceBanks();
    }

    // Voice banks that belong to no hero in the tree, such as NPC, system and event lines
    void FillOtherVoiceBanks() {
        if (game == null || Everything) return;
        if (allFiles == null) allFiles = Background(() => game.All());
        tree.Nodes.RemoveByKey("*other");
        var other = OtherVoiceBanks();
        if (other.Count == 0) return;
        var node = tree.Nodes.Add("*other", "Announcers");
        foreach (var f in other)
            node.Nodes.Add(f, Folder(f) == "" ? f : Path.GetFileName(f) + " [" + Folder(f) + "]").Tag = "*bank";
    }

    List<string> OtherVoiceBanks() {
        var ids = map.Keys.Where(k => !SkinOf.ContainsKey(k)).Select(k => HeroId(k)).Where(id => id != "").ToList();
        var heroBanks = new HashSet<string>(Banks().Where(b => ids.Any(id => SkinNumber(b).StartsWith(id))), StringComparer.OrdinalIgnoreCase);
        return allFiles.Where(f => f.EndsWith(".bnk", StringComparison.OrdinalIgnoreCase) && InLanguage(f)
                && Path.GetFileName(f).StartsWith("bnk_vo_", StringComparison.OrdinalIgnoreCase)
                && !heroBanks.Contains(Path.GetFileName(f)))
            .OrderBy(f => Path.GetFileName(f)).ToList();
    }

    // Which tree hero a voice list belongs to
    static string VoiceHero(string voice) {
        string owner;
        if (SkinOf.TryGetValue(voice, out owner)) return owner;
        if (voice == "Hero Hulk" || voice == "Monster Hulk") return "Banner";
        return voice == "Magik Demon" ? "Magik" : voice;
    }

    void FillLobby() {
        var id = HeroId((string)hero.SelectedItem);
        // Lobby voice is the display_breath banks; lobby SFX is the other display banks
        var found = Banks().Where(b => id != "" && b.StartsWith("bnk_display") && b.StartsWith("bnk_display_breath") == Voice && SkinNumber(b).StartsWith(id)).ToArray();
        skin.Items.Clear(); skin.Enabled = found.Length > 0;
        tracks = new List<Track>(); grid.Rows.Clear();
        if (found.Length == 0) { status.Text = "No lobby soundbanks for this hero."; return; }
        skin.Items.AddRange(found);
        skin.SelectedIndex = 0;
    }

    void Autoplay() {
        if (grid.Rows.Count == 0) return;
        if (grid.SelectedRows.Count == 0) grid.CurrentCell = grid[0, 0];
        Play(false);
        Wait();
    }
    // Waits for the length of the current sound before moving on
    void Wait() {
        var t = Selected().FirstOrDefault(); if (t == null) return;
        // Use the real length of what is playing; bytes 28-31 of a wav are its bytes per second
        double secs = t.Secs > 0 ? t.Secs : 2;
        var wav = Path.Combine(Temp, "preview.wav");
        if (File.Exists(wav)) {
            var w = File.ReadAllBytes(wav);
            if (w.Length > 44 && U(w, 28) > 0) secs = (w.Length - 44) / (double)U(w, 28);
        }
        auto.Interval = (int)(secs * 1000) + 300;
        auto.Start();
    }
    void PlayNext() {
        auto.Stop();
        int i = grid.CurrentRow == null ? grid.Rows.Count : grid.CurrentRow.Index + 1;
        if (i >= grid.Rows.Count) return;
        grid.ClearSelection();
        grid.CurrentCell = grid[0, i]; grid.Rows[i].Selected = true;
        Play(false);
        Wait();
    }

    void FillHeroes() {
        Stop();
        var previous = hero.SelectedItem as string;
        // Voice mode also lists heroes from bnk_map.json that have no voice data yet
        var keys = (Voice ? VoiceDb().Keys.Union(map.Keys) : map.Keys).Where(k => !SkinOf.ContainsKey(k));
        skin.Items.Clear(); skin.Enabled = false;
        tracks = new List<Track>(); bnk = null; bank = null;
        grid.Rows.Clear();
        hero.Items.Clear();
        if (Everything) { status.Text = "Pick a soundbank or folder on the left."; return; }
        hero.Items.AddRange(keys.OrderBy(k => HeroName(k)).ToArray());
        status.Text = "Pick a hero.";
        if (previous == null) return;
        if (!Voice) {
            // Voice-only entries go to the hero's ability soundbank
            if (previous == "Hero Hulk" || previous == "Monster Hulk") previous = "Banner";
            else if (previous == "Magik Demon") previous = "Magik";
        }
        if (hero.Items.Contains(previous)) hero.SelectedItem = previous; // loads that hero
    }

    // Some keys cover different characters in voice mode than in ability mode
    string HeroName(string key) {
        if (!Voice) return Display(key);
        if (key == "Banner") return "Bruce Banner";
        if (key == "Hero Hulk") return "Hulk";
        return game != null || VoiceDb().ContainsKey(key) ? Display(key) : Display(key) + " (no voice data)";
    }

    Dictionary<string, object> VoiceDb() {
        if (voiceDb == null) {
            voiceDb = Load("sound_ids.json");
            // Lists read from the game earlier; sound_ids.json wins where both have a hero
            foreach (var pair in Load("voice_auto.json"))
                MergeVoices(pair.Key, ((System.Collections.IEnumerable)pair.Value).Cast<object>().ToList());
        }
        return voiceDb;
    }

    // Adds lines to a hero's list. A line with the same event and recording replaces the stored one,
    // and a sound already listed under another name (Cloak, Hulk) isn't listed twice.
    void MergeVoices(string voice, List<object> lines) {
        Func<object, string> id = l => Str((Dictionary<string, object>)l, "EventName") + "|" + Str((Dictionary<string, object>)l, "DebugName");
        Func<object, string> wem = l => Str((Dictionary<string, object>)l, "WemPath");
        var known = new HashSet<string>(voiceDb.Values.SelectMany(v => ((System.Collections.IEnumerable)v).Cast<object>()).Select(wem));
        object old;
        var list = voiceDb.TryGetValue(voice, out old) ? ((System.Collections.IEnumerable)old).Cast<object>().ToList() : new List<object>();
        var at = new Dictionary<string, int>();
        for (int i = 0; i < list.Count; i++) at[id(list[i])] = i;
        foreach (var line in lines) {
            int i;
            if (at.TryGetValue(id(line), out i)) list[i] = line;
            else if (!known.Contains(wem(line))) list.Add(line);
        }
        if (list.Count > 0) voiceDb[voice] = list;
    }

    // Heroes already read from the game since it was opened
    HashSet<string> fetched = new HashSet<string>();
    // hero -> how many of their voice files couldn't be read
    Dictionary<string, int> voiceFailed = new Dictionary<string, int>();

    // Reads a hero's voice lines from the game and keeps them in voice_auto.json
    void FetchVoices(string voice) {
        var id = HeroId(voice);
        if (game == null || id == "" || SkinOf.ContainsKey(voice)) return;
        tracks = new List<Track>(); grid.Rows.Clear();
        status.Text = "Reading voice lines from the game..."; status.Refresh();
        var read = Background(() => { game.Mappings(MappingsFile()); return game.Voices(id); });
        var lines = read.Select(l => (object)json.Deserialize<Dictionary<string, object>>(l)).ToList();
        Log("Voice lines read for hero " + id + ": " + lines.Count);
        int failed = game.Failed;
        voiceFailed[voice] = failed;
        if (failed > 0) Log(failed + " voice files couldn't be read for hero " + id + ". First error: " + game.FirstError);
        if (lines.Count == 0) return;
        VoiceDb(); // loaded before merging into it
        MergeVoices(voice, lines);
        var saved = Load("voice_auto.json");
        // A partial read doesn't replace a list saved earlier
        if (failed > 0 && saved.ContainsKey(voice)) return;
        saved[voice] = lines;
        WriteSafe(Path.Combine(Data, "voice_auto.json"), json.Serialize(saved));
    }

    // The newest mappings from the repo, or the newest one already in the usmap folder
    string MappingsFile() {
        var dir = Path.Combine(Root, "usmap"); Directory.CreateDirectory(dir);
        const string repo = "https://github.com/SpaceDepot/rivals-depot/";
        try {
            using (var web = new System.Net.WebClient()) {
                var reply = json.Deserialize<List<Dictionary<string, object>>>(web.DownloadString(repo + "raw/refs/heads/main/Mappings.json"));
                string url = Str(reply[0], "url"), name = Str(reply[0], "fileName");
                if (!url.StartsWith(repo) || name != Path.GetFileName(name) || !name.EndsWith(".usmap")) throw new Exception("Unexpected reply");
                var dest = Path.Combine(dir, name);
                if (!File.Exists(dest)) {
                    web.DownloadFile(url, dest + ".part");
                    File.Move(dest + ".part", dest);
                }
                return dest;
            }
        }
        catch (Exception ex) {
            Log("Mappings download: " + ex.Message);
            var old = new DirectoryInfo(dir).GetFiles("*.usmap").OrderByDescending(f => f.LastWriteTime).FirstOrDefault();
            if (old == null) throw new Exception("Couldn't download the mappings file. Check your internet connection.");
            return old.FullName;
        }
    }

    static string Str(Dictionary<string, object> d, string k) { object v; return d.TryGetValue(k, out v) && v != null ? v.ToString() : ""; }

    // "Marvel/Content/WwiseAudio/Media/..." -> "Media\..."
    static string WemRelative(string wemPath) {
        const string prefix = "Marvel/Content/WwiseAudio/";
        if (wemPath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) wemPath = wemPath.Substring(prefix.Length);
        return wemPath.Replace('/', Path.DirectorySeparatorChar);
    }

    string FindWem(string wemPath) {
        var fromGame = FromGame(wemPath, "Wem");
        if (fromGame != null) return fromGame;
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
        // Read once per run so lines added by a game update show up; the stored list is the fallback
        if (game != null && !fetched.Contains(voice)) {
            try { FetchVoices(voice); fetched.Add(voice); }
            catch (Exception ex) {
                if (!VoiceDb().ContainsKey(voice)) throw;
                Log("Voice refresh: " + ex.Message);
            }
        }
        if (!VoiceDb().ContainsKey(voice)) {
            tracks = new List<Track>(); grid.Rows.Clear();
            status.Text = "No voice lines found for this hero yet.";
            return;
        }
        var list = new List<Track>();
        var key = lang.SelectedIndex <= 0 ? "WemPath" : Langs[lang.SelectedIndex];
        foreach (Dictionary<string, object> line in (System.Collections.IEnumerable)VoiceDb()[voice]) {
            var t = new Track { Name = Str(line, "EventName"), Wem = Str(line, key), Sub = Subtitle(line) };
            t.SubKey = SubKeyOf(line);
            if (t.Wem == "") continue;
            uint.TryParse(Path.GetFileNameWithoutExtension(t.Wem), out t.Id);
            double.TryParse(Str(line, "Duration").TrimEnd('s'), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out t.Secs);
            list.Add(t);
        }
        tracks = list.OrderBy(t => t.Name).ToList();
        Show_();
        Mark("voice_" + voice);
        if (list.Count > 0 && game != null && list.All(t => t.Sub == null)) status.Text = "No subtitles matched. Send logs\\subtitles_*.txt to get the matching fixed.";
        else if (list.Count > 0) Log("Subtitles matched: " + list.Count(t => t.Sub != null) + " of " + list.Count);
        if (list.Count == 0) status.Text = "No " + lang.SelectedItem + " lines listed for this hero. Run UpdateVoicelines.bat.";
        int bad;
        if (voiceFailed.TryGetValue(voice, out bad) && bad > 0) status.Text = bad + " voice file(s) couldn't be read, so this list may be incomplete. See Log.";
    }

    // Replacement file for a track in the current mode, or null
    string Picked(Track t) {
        string file;
        if (t.Wem != null) return voicePicks.TryGetValue(t.Wem, out file) ? file : null;
        Dictionary<uint, string> d;
        return picks.TryGetValue(t.Bank, out d) && d.TryGetValue(t.Id, out file) ? file : null;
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
    Button Button(string text, Action act) { var b = new RoundButton { Text = text, AutoSize = true }; b.Click += (s, e) => { Log("Clicked: " + text); Safe(act); }; return b; }
    static void LogChoice(ComboBox box, string label) { box.SelectedIndexChanged += (s, e) => { if (box.SelectedItem != null) Log(label + ": " + box.SelectedItem); }; }
    // The AES key is left out
    void LogSettings() {
        foreach (var k in new[] { "GamePaksDir", "Ffmpeg", "Vgmstream", "XzoundWave", "RepakGui", "BnkSourceDir" }) Log("Setting " + k + ": " + Cfg(k));
        Log("Setting AesKey: " + (Cfg("AesKey") == "" ? "not set" : "set"));
    }
    // A new log for every run, in the logs folder next to the app, named after when it was opened.
    // Windows user name and AES key are blanked so it is safe to share.
    static readonly string LogFile = Path.Combine(Root, "logs", DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss") + ".txt");
    static readonly object LogLock = new object();
    internal static void Log(string text) {
        try { lock (LogLock) {
            var user = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (user != "") text = System.Text.RegularExpressions.Regex.Replace(text, System.Text.RegularExpressions.Regex.Escape(user), "%USERPROFILE%", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            text = System.Text.RegularExpressions.Regex.Replace(text, "(0x)?[0-9A-Fa-f]{64}", "(key hidden)");
            Directory.CreateDirectory(Path.GetDirectoryName(LogFile));
            File.AppendAllText(LogFile, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + text + Environment.NewLine);
        } }
        catch (Exception) { } // logging must never cause an error of its own
    }

    // Keeps the 20 newest run logs. The names are dates, so they sort by age.
    static void PruneLogs() {
        try {
            foreach (var old in Directory.GetFiles(Path.GetDirectoryName(LogFile), "????-??-??_??-??-??.txt").OrderByDescending(f => f).Skip(20)) File.Delete(old);
        }
        catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    // Sounds and banks copied out of the game. They are read again when needed.
    void ClearCache() {
        Stop();
        var cache = Path.Combine(Root, "Cache");
        if (!Directory.Exists(cache)) { status.Text = "The cache is already empty."; return; }
        long size = new DirectoryInfo(cache).GetFiles("*", SearchOption.AllDirectories).Sum(f => f.Length);
        Directory.Delete(cache, true);
        status.Text = "Cache cleared, " + (size / 1048576.0).ToString("0.#") + " MB freed.";
    }

    void OpenLog() {
        Log("Log opened");
        Process.Start("explorer.exe", "/select," + Q(LogFile));
    }

    void Safe(Action a) {
        try { UseWaitCursor = true; a(); }
        catch (Exception ex) { Log(ex.ToString()); MessageBox.Show(ex.Message + "\n\nIf you need help, click Log and share the file it shows.", "Error"); }
        finally { UseWaitCursor = false; }
    }
    Dictionary<string, object> Load(string name) {
        var p = Path.Combine(Data, name);
        if (!File.Exists(p)) return new Dictionary<string, object>();
        try { return json.Deserialize<Dictionary<string, object>>(File.ReadAllText(p)) ?? new Dictionary<string, object>(); }
        catch (Exception ex) {
            if (name != "config.json") throw;
            // Damaged settings shouldn't stop the app opening
            Log("Settings unreadable: " + ex.Message);
            File.Copy(p, p + ".bad", true);
            try { return json.Deserialize<Dictionary<string, object>>(File.ReadAllText(p + ".bak")) ?? new Dictionary<string, object>(); }
            catch (Exception) { return new Dictionary<string, object>(); }
        }
    }
    string Cfg(string k) { object v; return cfg.TryGetValue(k, out v) && v != null ? v.ToString() : ""; }
    static uint U(byte[] b, int p) { return BitConverter.ToUInt32(b, p); }
    static string Tag(byte[] b, int p) { return Encoding.ASCII.GetString(b, p, 4); }
    static Dictionary<string, int> Sections(byte[] b) {
        var d = new Dictionary<string, int>();
        for (int p = 0; p + 8 <= b.Length; p += 8 + (int)U(b, p + 4)) d[Tag(b, p)] = p;
        return d;
    }

    // name is a bank file name, or "Language/file" for a bank that lives in a language folder
    string FindBank(string name) {
        var fromGame = FromGame(name.Contains("/") ? "Marvel/Content/WwiseAudio/" + name : name, "Banks");
        if (fromGame != null) return fromGame;
        foreach (var dir in new[] { Path.Combine(Root, "Base_Bnk"), Cfg("BnkSourceDir") }) {
            if (!Directory.Exists(dir)) continue;
            var hit = Directory.GetFiles(dir, name, SearchOption.AllDirectories);
            if (hit.Length > 0) return hit[0];
        }
        throw new Exception(name + " not found. Put it in the Base_Bnk folder next to the app, or set the soundbank folder in Settings.");
    }

    // A voice line's opening is stored in one of the hero's voice banks, so that bank needs the new audio too.
    // All lines are done together, so the voice list is searched once and each bank is read once.
    void AddVoiceBanks(Dictionary<string, Dictionary<uint, string>> all, List<KeyValuePair<string, string>> lines) {
        if (lines.Count == 0) return;
        var numbers = new Dictionary<string, string>(); // WemPath -> hero number
        foreach (System.Collections.IEnumerable list in VoiceDb().Values)
            foreach (Dictionary<string, object> line in list) {
                var number = System.Text.RegularExpressions.Regex.Match(Str(line, "EventName"), @"vo_(\d{4})").Groups[1].Value;
                if (number == "") continue;
                foreach (var k in new[] { "WemPath", Langs[1], Langs[2] }) numbers[Str(line, k)] = number;
            }
        var banks = Banks().Where(b => b.StartsWith("bnk_vo_") || b.StartsWith("bnk_display")).ToList();
        var wanted = new Dictionary<string, Dictionary<uint, string>>(); // bank -> id -> audio file
        foreach (var pick in lines) {
            uint id; string number;
            if (!uint.TryParse(Path.GetFileNameWithoutExtension(pick.Key), out id) || !numbers.TryGetValue(pick.Key, out number)) continue;
            var folder = System.Text.RegularExpressions.Regex.Match(pick.Key, @"Media/([^/]+\([A-Z]+\))/").Groups[1].Value;
            foreach (var name in banks.Where(b => SkinNumber(b).StartsWith(number))) {
                var key = folder == "" ? name : folder + "/" + name;
                if (!wanted.ContainsKey(key)) wanted[key] = new Dictionary<uint, string>();
                wanted[key][id] = pick.Value;
            }
        }
        int n = 0, found = 0;
        foreach (var bankWanted in wanted) {
            var key = bankWanted.Key;
            Step("Checking voice banks, " + (n + 1) + " of " + wanted.Count, n++, wanted.Count);
            byte[] data;
            try { data = File.ReadAllBytes(FindBank(key)); }
            catch (Exception ex) { Log("Voice bank " + key + ": " + ex.Message); continue; }
            var s = Sections(data);
            if (!s.ContainsKey("DIDX") || !s.ContainsKey("DATA")) continue;
            for (int i = 0; i < (int)U(data, s["DIDX"] + 4); i += 12) {
                int at = s["DIDX"] + 8 + i;
                uint id = U(data, at); string file;
                if (!bankWanted.Value.TryGetValue(id, out file)) continue;
                if (!Truncated(data.Skip(s["DATA"] + 8 + (int)U(data, at + 4)).Take((int)U(data, at + 8)).ToArray())) continue;
                if (!all.ContainsKey(key)) all[key] = new Dictionary<uint, string>();
                all[key][id] = file; found++;
            }
        }
        Log("Voice bank snippets to replace: " + found + " for " + lines.Count + " voice lines");
    }

    // Replacements the game no longer has, usually after a game update. Keys are "bank|id" or a voice WemPath.
    Dictionary<string, string> Missing() {
        var gone = new Dictionary<string, string>(); // key -> audio file
        foreach (var pick in picks.Where(p => p.Value.Count > 0)) {
            var ids = new HashSet<uint>();
            try {
                var data = File.ReadAllBytes(FindBank(pick.Key));
                var s = Sections(data);
                if (s.ContainsKey("DIDX") && s.ContainsKey("DATA"))
                    for (int i = 0; i < (int)U(data, s["DIDX"] + 4); i += 12) ids.Add(U(data, s["DIDX"] + 8 + i));
            }
            catch (Exception ex) { Log("Checking " + pick.Key + ": " + ex.Message); }
            foreach (var t in pick.Value.Where(t => !ids.Contains(t.Key))) gone[pick.Key + "|" + t.Key] = t.Value;
        }
        // Voice lines can only be checked against the game's own file list
        if (game == null || voicePicks.Count == 0) return gone;
        if (allFiles == null) allFiles = Background(() => game.All());
        var files = new HashSet<string>(allFiles, StringComparer.OrdinalIgnoreCase);
        foreach (var pick in voicePicks.Where(p => !files.Contains(WemRelative(p.Key).Replace(Path.DirectorySeparatorChar, '/'))))
            gone[pick.Key] = pick.Value;
        return gone;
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
            found.AddRange(Banks().Where(f => f.StartsWith("bnk_sfx_" + id.Groups[1].Value, StringComparison.OrdinalIgnoreCase)));
        skin.Items.Clear();
        skin.Items.Add(main);
        skin.Items.AddRange(found.Distinct(StringComparer.OrdinalIgnoreCase).Where(f => !f.Equals(main, StringComparison.OrdinalIgnoreCase)).OrderBy(f => f).ToArray());
        skin.Enabled = true;
        skin.SelectedIndex = 0; // loads the default bank
    }

    string SkinName(string file) {
        if (Lobby && SkinNumber(file) != "") {
            object lobbyName; var n = SkinNumber(file);
            return (skinNames.TryGetValue(n, out lobbyName) ? (string)lobbyName : n.EndsWith("001") ? "Default" : n) + (file.Contains("breath") ? " (breath)" : "");
        }
        if (Voice) {
            // Voice entries are names, not bank files
            if (file == "Dagger") return file; // listed beside Cloak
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
        LoadFile((string)skin.SelectedItem, (string)hero.SelectedItem);
    }

    void LoadFile(string name, string heroKey) {
        // A bank with its own map entry has its own names; otherwise try the hero's
        var entry = map.Values.FirstOrDefault(v => BankOf(v) == name) ?? (heroKey == null ? null : map[heroKey]);
        var path = FindBank(name);
        var relative = BankKey(name, path);
        var data = File.ReadAllBytes(path);
        var list = BankTracks(name, entry, data);
        foreach (var t in list) { t.Bank = relative; t.Data = data; }
        bnk = data; bank = relative; tracks = list.OrderByDescending(t => t.Secs).ToList();
        Show_();
        Mark(name);
    }

    // Keeps the language folder, so the built mod puts the bank back where the game has it
    static string BankKey(string name, string path) {
        var cache = Path.Combine(Root, "Cache", "Banks") + Path.DirectorySeparatorChar;
        return path.StartsWith(cache, StringComparison.OrdinalIgnoreCase) ? path.Substring(cache.Length).Replace(Path.DirectorySeparatorChar, '/') : name;
    }

    bool wantStreamed; // set while indexing for Search all
    List<Track> streamed = new List<Track>(); // the last bank's sounds by ID that have an event name, wherever their audio is

    // The named lines stored inside a soundbank
    List<Track> BankTracks(string name, object entry, byte[] data) {
        var obj = entry as Dictionary<string, object>;
        var s = Sections(data);
        streamed = new List<Track>();
        if (wantStreamed && s.ContainsKey("HIRC")) {
            // Done before the check below, because a bank with no audio of its own still names streamed files
            var sounds = new List<Track>();
            int hirc = s["HIRC"] + 8;
            for (int k = 0, c = hirc + 4; k < U(data, hirc); k++, c += 5 + (int)U(data, c + 1))
                if (data[c] == 2) { uint source = U(data, c + 14); sounds.Add(new Track { Id = source, Name = "track_" + source }); }
            if (sounds.Count > 0) NameFromGame(data, hirc, sounds);
            streamed = sounds.Where(t => !t.Name.StartsWith("track_")).ToList();
        }
        if (!s.ContainsKey("DIDX") || !s.ContainsKey("DATA")) throw new Exception(name + " has no audio stored inside it, so there is nothing to list. Its sounds may be under Streamed files.");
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
        // A voice bank borrowing its hero's entry would get ability sound names, so only its own entry counts
        bool voiceBank = Path.GetFileName(name).StartsWith("bnk_vo_", StringComparison.OrdinalIgnoreCase);
        if (voiceBank && !map.Values.Any(v => BankOf(v) == name || BankOf(v) == Path.GetFileName(name))) obj = null;
        if (obj != null && obj.ContainsKey("Events") && s.ContainsKey("HIRC"))
            NameTracks(data, s["HIRC"] + 8, (Dictionary<string, object>)obj["Events"], list);
        // Anything still unnamed, such as skin voices, NPC lines and non-hero effects, is named from the game's event list
        if (s.ContainsKey("HIRC") && list.Any(t => t.Name.StartsWith("track_")))
            NameFromGame(data, s["HIRC"] + 8, list);
        return list;
    }

    Dictionary<string, object> eventNames; // event ID -> name, read once per run

    // First four digits of a voice line's number -> who says it, for speakers the game has no name entry for.
    // Names found in the game's text are used first.
    static readonly Dictionary<string, string> Speakers = new Dictionary<string, string> {
        { "4017", "Galacta" }, { "4071", "God of Stories" }, { "4024", "Queen of the Dead" }, { "4025", "Zombie Namor" },
        { "4032", "Khonshu" }, { "4037", "Ratatoskr" }, { "4060", "Moon Girl" }, { "4061", "The Thing" },
        { "4062", "Mayor Fisk" }, { "4063", "Mayor Fisk" }, { "4301", "Thanos" },
        // Map voices. Where one number covers several characters, it is named after the map.
        { "8011", "K'un-Lun announcer" }, { "8012", "Surveillance system" }, { "8021", "Loki" }, { "8031", "Tokyo 2099 NPC" },
        { "8032", "Train announcer" }, { "8041", "Wakanda NPC" }, { "8042", "Wakanda NPC" }, { "8043", "Wakanda NPC" },
        { "8052", "All-Black" }, { "8053", "Knull" }, { "8061", "H.E.R.B.I.E." }, { "8062", "New York NPC" },
        { "8063", "New York NPC" }, { "8072", "Hydra base NPC" }
    };

    // Speaker number -> name, with the game's own names first
    Dictionary<string, string> SpeakerNames() {
        var speakers = new Dictionary<string, string>(Speakers);
        // The mappings let the reader open the subtitle assets that name announcers
        try { Background(() => { game.Mappings(MappingsFile()); return true; }); }
        catch (Exception ex) { Log("Speaker names: " + ex.Message); }
        foreach (var pair in GameNames())
            if (pair.Key.Length == 4 && !pair.Key.StartsWith("10")) speakers[pair.Key] = pair.Value == pair.Value.ToUpperInvariant() ? TitleCase(pair.Value) : pair.Value;
        return speakers;
    }

    void NameFromGame(byte[] data, int hirc, List<Track> list) {
        if (game == null) return;
        try {
            if (eventNames == null) {
                var paths = Background(() => game.Events());
                File.WriteAllLines(Path.Combine(Root, "logs", "events.txt"), paths.ToArray());
                eventNames = new Dictionary<string, object>();
                var speakers = SpeakerNames();
                foreach (var path in paths) {
                    var parts = path.Split('/');
                    var id = EventId(parts[parts.Length - 1]).ToString();
                    // The folder often says who is speaking. Galacta is "Kanata" in the game files.
                    var label = parts.Length > 1 ? parts[parts.Length - 2] + " / " + parts[parts.Length - 1] : path;
                    string speaker;
                    var number = System.Text.RegularExpressions.Regex.Match(parts[parts.Length - 1], @"^vo_(\d{4})\d{4}", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                    if (number.Success && speakers.TryGetValue(number.Groups[1].Value, out speaker)) label = speaker + " / " + parts[parts.Length - 1];
                    eventNames[id] = label.Replace("Kanata", "Galacta");
                }
            }
            NameDownward(data, hirc, eventNames, list);
            foreach (var t in list) { var line = new Dictionary<string, object> { { "EventName", t.Name } }; t.Sub = Subtitle(line); t.SubKey = SubKeyOf(line); }
            Log("Lines named: " + list.Count(t => !t.Name.StartsWith("track_")) + " of " + list.Count);
        }
        catch (Exception ex) { Log("Event names: " + ex.Message); } // the list still opens with numbers
    }

    // Follows each event only downward: play action -> group's child list -> sound. NameTracks can climb
    // to a shared parent in these banks, which gives every line the first event's name.
    void NameDownward(byte[] b, int hirc, Dictionary<string, object> events, List<Track> list) {
        var byId = list.GroupBy(t => t.Id).ToDictionary(g => g.Key, g => g.First());
        var objs = new Dictionary<uint, int>(); // object ID -> where it starts
        for (int k = 0, c = hirc + 4; k < U(b, hirc); k++, c += 5 + (int)U(b, c + 1)) objs[U(b, c + 5)] = c;
        foreach (var pair in objs.Where(o => b[o.Value] == 4)) {
            object name;
            if (!events.TryGetValue(pair.Key.ToString(), out name)) continue;
            var q = new Queue<uint>(); var seen = new HashSet<uint>(); q.Enqueue(pair.Key);
            while (q.Count > 0) {
                uint id = q.Dequeue(); int c;
                if (!seen.Add(id) || !objs.TryGetValue(id, out c)) continue;
                int type = b[c], body = c + 9, len = (int)U(b, c + 1) - 4;
                if (type == 4) { for (int i = 0; i < b[body]; i++) q.Enqueue(U(b, body + 1 + i * 4)); }
                else if (type == 3) { if (b[body + 1] == 4) q.Enqueue(U(b, body + 2)); } // play actions only
                else if (type == 2) {
                    Track t;
                    if (byId.TryGetValue(U(b, body + 5), out t) && t.Name.StartsWith("track_")) t.Name = name.ToString();
                }
                else foreach (var child in Children(b, objs, id, body, len)) q.Enqueue(child);
            }
        }
    }

    // A group lists its children as a count and then their IDs, and each child holds its parent's ID
    static List<uint> Children(byte[] b, Dictionary<uint, int> objs, uint parent, int body, int len) {
        for (int o = 0; o + 8 <= len; o++) {
            uint n = U(b, body + o);
            if (n == 0 || n > (len - o - 4) / 4) continue;
            var found = new List<uint>();
            for (int i = 0; i < n; i++) {
                uint child = U(b, body + o + 4 + i * 4); int c;
                if (child == parent || !objs.TryGetValue(child, out c)) break;
                bool pointsBack = false;
                for (int p = c + 9, end = c + 5 + (int)U(b, c + 1) - 4; p <= end && !pointsBack; p++) pointsBack = U(b, p) == parent;
                if (!pointsBack) break;
                found.Add(child);
            }
            if (found.Count == n) return found;
        }
        return new List<uint>();
    }

    // Wwise identifies an event by the FNV-1 hash of its lower case name
    static uint EventId(string name) {
        uint hash = 2166136261;
        foreach (var c in name.ToLowerInvariant()) hash = unchecked(hash * 16777619) ^ c;
        return hash;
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

    // Every space-separated word has to be in the text, in any order
    static bool HasWords(string text, string query) {
        return text != null && query.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries).All(w => text.IndexOf(w, StringComparison.OrdinalIgnoreCase) >= 0);
    }
    bool Match(Track t) {
        if (!InLength(t)) return false;
        var f = filter.Text.Trim(); double a, z;
        if (f.StartsWith(">") && Num(f.Substring(1), out a)) return t.Secs > a;
        if (f.StartsWith("<") && Num(f.Substring(1), out a)) return t.Secs < a;
        var r = f.Split('-');
        if (r.Length == 2 && Num(r[0], out a) && Num(r[1], out z)) return t.Secs >= a && t.Secs <= z;
        return HasWords(t.Name + " " + t.Id + " " + t.Sub, f);
    }
    void Show_() {
        MeasureForFilter();
        // Refilling the grid doesn't re-sort it, so remember the sort and apply it again
        var sortedBy = grid.SortedColumn; var order = grid.SortOrder;
        // Refilling also jumps to the first row, so remember the selection and scroll position
        var selected = new HashSet<Track>(Selected());
        var current = grid.CurrentRow == null ? null : (Track)grid.CurrentRow.Tag;
        int top = grid.FirstDisplayedScrollingRowIndex;
        grid.Rows.Clear();
        foreach (var t in tracks.Where(Match)) {
            var file = Picked(t);
            if (file != null) Remember(t); // keeps the original name for the favorites list
            grid.Rows[grid.Rows.Add((IsFavorite(t) ? "\u2605 " : "") + t.Name, t.Secs, t.Id.ToString(), file == null ? "" : Path.GetFileName(file) + (gains.ContainsKey(Slot(t)) ? " (" + gains[Slot(t)] + " dB)" : ""))].Tag = t;
        }
        ShowSubtitles();
        ShowStrings();
        if (sortedBy != null) grid.Sort(sortedBy, order == SortOrder.Descending
            ? System.ComponentModel.ListSortDirection.Descending : System.ComponentModel.ListSortDirection.Ascending);
        var keep = grid.Rows.Cast<DataGridViewRow>().Where(r => selected.Contains((Track)r.Tag)).ToList();
        if (keep.Count > 0) {
            grid.CurrentCell = (keep.FirstOrDefault(r => r.Tag == current) ?? keep[0]).Cells[0];
            foreach (var r in keep) r.Selected = true;
            if (top >= 0 && grid.DisplayedRowCount(false) > 0) grid.FirstDisplayedScrollingRowIndex = Math.Min(top, grid.Rows.Count - 1);
        }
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
        Checkpoint();
        file = Import(file);
        foreach (var t in sel) AssignTrack(t, file);
        Show_();
        Autosave();
    }
    // The file must already be in the project (see Import)
    void AssignTrack(Track t, string file) {
        Log("Assigned " + file + " to " + t.Name + " (" + t.Id + ")");
        Remember(t);
        if (Picked(t) != file) { trims.Remove(Slot(t)); gains.Remove(Slot(t)); edits.Remove(Slot(t)); } // these belong to the clip they were made on
        if (t.Wem != null) { voicePicks[t.Wem] = file; return; }
        if (t.Bank == "") return; // a subtitle with no audio to replace
        if (!picks.ContainsKey(t.Bank)) picks[t.Bank] = new Dictionary<uint, string>();
        picks[t.Bank][t.Id] = file;
    }
    void Clear() {
        Checkpoint();
        foreach (var t in Selected()) {
            Log("Cleared audio of " + t.Name + " (" + t.Id + ")");
            trims.Remove(Slot(t)); gains.Remove(Slot(t)); edits.Remove(Slot(t));
            if (t.Wem != null) voicePicks.Remove(t.Wem);
            else if (picks.ContainsKey(t.Bank)) picks[t.Bank].Remove(t.Id);
        }
        Show_();
        Autosave();
    }
    // Puts the game's own subtitle back
    void ClearSubtitle() {
        Checkpoint();
        foreach (var t in Selected().Where(t => t.SubKey != null)) {
            Log("Cleared subtitle of " + t.Name + " (" + t.Id + ")");
            subEdits.Remove(t.SubKey);
        }
        Show_();
        Autosave();
    }

    static void Run(string exe, string args) {
        if (!File.Exists(exe)) throw new Exception("Tool not found, check Settings: " + exe);
        Log("Run: " + Path.GetFileName(exe) + " " + args);
        using (var p = Process.Start(new ProcessStartInfo(exe, args) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true })) {
            var reading = p.StandardError.ReadToEndAsync();
            AwaitTool(p);
            var err = reading.Result.Trim();
            if (p.ExitCode != 0) Log(Path.GetFileName(exe) + " failed with code " + p.ExitCode + Environment.NewLine + err);
            if (p.ExitCode != 0) throw new Exception(Path.GetFileName(exe) + " failed (code " + p.ExitCode + ")\n" + (err.Length > 600 ? err.Substring(err.Length - 600) : err));
        }
    }
    static string Q(string s) { return "\"" + s + "\""; }
    // Accepts 1.5 or 1,5 whatever the PC's region is
    static bool Num(string s, out double d) { return double.TryParse(s.Replace(',', '.'), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out d); }

    void Stop() { auto.Stop(); StopSound(); }
    void StopSound() { if (player != null) { player.Stop(); player.Dispose(); player = null; } }
    // Streamed sounds keep only their opening in the bank: the data chunk says it is longer than what's there
    static bool Truncated(byte[] wem) {
        for (int p = 12; p + 8 <= wem.Length; p += 8 + (int)U(wem, p + 4) + ((int)U(wem, p + 4) & 1))
            if (Tag(wem, p) == "data") return U(wem, p + 4) > wem.Length - p - 8;
        return false;
    }

    // The whole file for a streamed sound, looking in the bank's language folder first
    string FullWem(string bankPath, uint id, out string wemPath) {
        var number = id.ToString();
        var sub = number.Substring(0, Math.Min(2, number.Length)) + "/" + number + ".wem";
        int slash = bankPath.IndexOf('/');
        var language = slash < 0 ? "English(US)" : bankPath.Substring(0, slash);
        foreach (var media in new[] { "Media/" + language + "/", "Media/" }) {
            wemPath = "Marvel/Content/WwiseAudio/" + media + sub;
            var found = FindWem(wemPath);
            if (found != null) return found;
        }
        Log("Full audio not found for sound " + number + " in " + bankPath + ". Looked for Media/" + language + "/" + sub + " and Media/" + sub);
        wemPath = null;
        return null;
    }

    // Path to a track's complete original audio
    string BankAudio(Track t) {
        if (t.Data == null) throw new Exception("There is no audio to open for this line.");
        var audio = t.Data.Skip(t.Off).Take(t.Len).ToArray();
        if (Truncated(audio)) {
            string unused;
            var full = FullWem(t.Bank, t.Id, out unused);
            if (full == null) throw new Exception("Only the start of this sound is in the soundbank, and the full file (" + t.Id + ".wem) wasn't found in the game files.");
            return full;
        }
        var file = Path.Combine(Temp, "bank.wem");
        File.WriteAllBytes(file, audio);
        return file;
    }

    void Play(bool mine) {
        var t = Selected().FirstOrDefault();
        if (t != null) Play(t, mine);
    }
    void Play(Track t, bool mine) {
        StopSound();
        Log("Play " + (mine ? "mine: " : "original: ") + t.Name + " (" + t.Id + ")");
        var wav = Path.Combine(Temp, "preview.wav"); File.Delete(wav);
        if (mine) {
            var file = Picked(t);
            if (file == null) return;
            Run(Cfg("Ffmpeg"), "-y -i " + Q(file) + " -af " + Volume(Slot(t)) + " -c:a pcm_s16le " + Q(wav));
        } else if (t.Wem != null) {
            var source = FindWem(t.Wem);
            if (source == null) throw new Exception("Original voice line not found. Open Settings and check the game Paks folder.");
            Run(Cfg("Vgmstream"), "-o " + Q(wav) + " " + Q(source));
        } else {
            Run(Cfg("Vgmstream"), "-o " + Q(wav) + " " + Q(BankAudio(t)));
        }
        player = new SoundPlayer(wav); player.Play();
        StartClock(wav); // drives the progress bar
    }

    // Saves the original audio of the selected rows. The volume setting is not applied.
    void Export() {
        var sel = Selected();
        if (sel.Count == 0) throw new Exception("Select the lines to export first. Ctrl+A selects everything shown.");
        string outDir;
        var start = Path.Combine(Root, "Exports"); Directory.CreateDirectory(start);
        outDir = PickFolder(start, "Export to folder");
        if (outDir == null) return;
        BeginJob();
        try { ExportTo(sel, outDir); }
        catch (OperationCanceledException) { status.Text = "Export cancelled. Files already exported were kept."; }
        finally { EndJob(); }
    }

    void ExportTo(List<Track> sel, string outDir) {
        var ext = (string)format.SelectedItem;
        var codec = ext == "mp3" ? "-q:a 2" : ext == "ogg" ? "-c:a libvorbis -q:a 6" : ext == "m4a" ? "-c:a aac -b:a 192k" : "";
        var temp = Path.Combine(Temp, "export.wav");
        int done = 0, missing = 0, failed = 0; string firstError = "";
        foreach (var t in sel) {
            Step("Exporting " + (done + missing + failed + 1) + " of " + sel.Count, done + missing + failed, sel.Count);
            try {
                string source;
                if (t.Wem != null) {
                    source = FindWem(t.Wem);
                    if (source == null) { missing++; continue; }
                } else {
                    source = BankAudio(t);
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
            catch (Exception ex) { Log("Export: " + ex); failed++; if (firstError == "") firstError = ex.Message; }
        }
        status.Text = done + " of " + sel.Count + " exported";
        Log("Export to " + outDir + ": " + done + " done, " + missing + " not found, " + failed + " failed");
        EndJob();
        MessageBox.Show(status.Text + " to " + outDir
            + (missing > 0 ? "\n" + missing + " originals not found. Check the game Paks folder in Settings." : "")
            + (failed > 0 ? "\n" + failed + " failed. First error:\n\n" + firstError : ""));
    }

    // Fills in tool paths that are missing: looks next to the app, in its Tools folder, then on PATH
    void AutoDetect() {
        FindTool("Ffmpeg", "ffmpeg.exe"); FindTool("Vgmstream", "vgmstream-cli.exe");
        FindTool("RepakGui", "repak-gui.exe");
        FindTool("XzoundWave", "XzoundWave.exe");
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

    byte[] ToWem(string source, int channels, string filters) {
        var dir = Path.Combine(Temp, Guid.NewGuid().ToString("N")); Directory.CreateDirectory(dir);
        Run(Cfg("Ffmpeg"), "-y -i " + Q(source) + " -af " + filters + " -ar 48000 -ac " + channels + " -c:a pcm_s16le " + Q(Path.Combine(dir, "in.wav")));
        var made = Path.Combine(dir, "out.wem");
        Run(Cfg("XzoundWave"), "--import " + Q(Path.Combine(dir, "in.wav")) + " " + Q(made));
        if (!File.Exists(made)) throw new Exception("XzoundWave produced no .wem for " + source + ". Check that the .NET 10 Desktop Runtime is installed.");
        return File.ReadAllBytes(made);
    }

    // A soundbank records each sound's size, so replaced Vorbis sounds need the new one
    static void SetSizes(byte[] tail, Dictionary<uint, int> sizes) {
        var s = Sections(tail);
        if (!s.ContainsKey("HIRC")) return;
        int hirc = s["HIRC"] + 8;
        for (int k = 0, c = hirc + 4; k < U(tail, hirc); k++, c += 5 + (int)U(tail, c + 1)) {
            int size;
            if (tail[c] != 2 || U(tail, c + 9) != 0x00040001 || !sizes.TryGetValue(U(tail, c + 14), out size)) continue;
            BitConverter.GetBytes(size).CopyTo(tail, c + 18);
        }
    }

    // The bundled repak, or null
    static string Repak() {
        return new[] { "repak-direct", "repak_cli-x86_64-pc-windows-msvc" }.Select(d => Path.Combine(Root, "Tools", d, "repak.exe")).FirstOrDefault(File.Exists);
    }

    void Build() {
        if (PickCount() + subEdits.Count == 0) throw new Exception("Assign at least one file or edit a subtitle first.");
        if (subEdits.Count > 0 && game == null) throw new Exception("Subtitle changes need the game files. Set the game Paks folder in Settings.");
        CheckFiles();
        var gone = Missing();
        if (gone.Count > 0) {
            foreach (var g in gone) Log("Not in the game: " + g.Key + " (" + g.Value + ")");
            if (gone.Count >= PickCount() && subEdits.Count == 0) throw new Exception("None of the replaced sounds are in the game files, so there is nothing to build.");
            var list = string.Join("\n", gone.Take(15).Select(g => g.Key + "  <-  " + Path.GetFileName(g.Value)).ToArray()) + (gone.Count > 15 ? "\n..." : "");
            if (MessageBox.Show(gone.Count + " replaced sound(s) are no longer in the game and will be left out:\n\n" + list + "\n\nBuild without them?", "Missing sounds", MessageBoxButtons.OKCancel, MessageBoxIcon.Warning) != DialogResult.OK) return;
        }
        if (install.Checked && Process.GetProcessesByName("Marvel-Win64-Shipping").Length > 0
            && MessageBox.Show("Marvel Rivals is running. Installing may fail, and new audio won't load until you restart the game.\n\nBuild anyway?", "Game is open", MessageBoxButtons.OKCancel, MessageBoxIcon.Warning) != DialogResult.OK) return;
        lastPak = null;
        BeginJob();
        try { BuildMod(gone); }
        catch (OperationCanceledException) { status.Text = "Build cancelled. Nothing was installed."; }
        finally { EndJob(); }
    }

    void BuildMod(Dictionary<string, string> gone) {
        var safe = new string(modName.Text.Where(c => char.IsLetterOrDigit(c) || c == '_' || c == '-').ToArray());
        var name = (safe == "" ? "CustomAudioMod" : safe) + "_9999999_P";
        var folder = Path.Combine(Root, "Output_Mod", name);
        if (Directory.Exists(folder)) Directory.Delete(folder, true);
        var outDir = Path.Combine(folder, "Marvel", "Content", "WwiseAudio"); Directory.CreateDirectory(outDir);
        var done = new Dictionary<string, byte[]>();
        var all = picks.ToDictionary(p => p.Key, p => p.Value.Where(t => !gone.ContainsKey(p.Key + "|" + t.Key)).ToDictionary(t => t.Key, t => t.Value));
        var voices = voicePicks.Where(p => !gone.ContainsKey(p.Key)).ToList();
        Log("Building " + name + " with " + (PickCount() - gone.Count) + " replacements");
        AddVoiceBanks(all, voices);
        AddOpenings(all);
        int step = 0, steps = all.Sum(p => p.Value.Count) + voices.Count + 1;
        foreach (var pick in all.Where(p => p.Value.Count > 0)) {
            var src = File.ReadAllBytes(FindBank(pick.Key));
            var s = Sections(src);
            int didx = s["DIDX"] + 8, size = (int)U(src, s["DIDX"] + 4), data = s["DATA"];
            var head = src.Take(data).ToArray();
            var body = new MemoryStream();
            var replaced = new Dictionary<uint, int>();
            for (int i = 0; i < size; i += 12) {
                uint id = U(src, didx + i); int off = data + 8 + (int)U(src, didx + i + 4), len = (int)U(src, didx + i + 8);
                byte[] audio = src.Skip(off).Take(len).ToArray();
                string file;
                if (pick.Value.TryGetValue(id, out file)) {
                    int ch = WemChannels(audio, 2);
                    var slot = Slot(pick.Key, id);
                    Step("Converting " + Path.GetFileName(file), step++, steps);
                    var filters = Volume(slot);
                    var key = file + "|" + ch + "|" + filters;
                    if (!done.ContainsKey(key)) done[key] = ToWem(file, ch, filters);
                    if (Truncated(audio)) {
                        // The game streams the rest from a loose .wem, so the mod has to replace that too
                        string wemPath;
                        if (FullWem(pick.Key, id, out wemPath) == null) throw new Exception("Can't find the full file for sound " + id + ", so it can't be replaced properly.");
                        var loose = Path.Combine(outDir, WemRelative(wemPath));
                        Directory.CreateDirectory(Path.GetDirectoryName(loose));
                        File.WriteAllBytes(loose, done[key]);
                    }
                    audio = done[key];
                    replaced[id] = audio.Length;
                }
                while (body.Length % 16 != 0) body.WriteByte(0);
                BitConverter.GetBytes((uint)body.Length).CopyTo(head, didx + i + 4);
                BitConverter.GetBytes((uint)audio.Length).CopyTo(head, didx + i + 8);
                body.Write(audio, 0, audio.Length);
            }
            int after = data + 8 + (int)U(src, data + 4);
            Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(outDir, pick.Key)));
            using (var f = new BinaryWriter(File.Create(Path.Combine(outDir, pick.Key)))) {
                f.Write(head); f.Write(src, data, 4); f.Write((uint)body.Length); f.Write(body.ToArray());
                var tail = src.Skip(after).ToArray();
                SetSizes(tail, replaced);
                f.Write(tail);
            }
        }
        foreach (var pick in voices) {
            // Match the original's channel count; voice lines are mono if it isn't extracted
            var original = FindWem(pick.Key);
            int ch = original == null ? 1 : WemChannels(File.ReadAllBytes(original), 1);
            Step("Converting " + Path.GetFileName(pick.Value), step++, steps);
            var filters = Volume(Slot(pick.Key));
            var key = pick.Value + "|" + ch + "|" + filters;
            if (!done.ContainsKey(key)) done[key] = ToWem(pick.Value, ch, filters);
            var dest = Path.Combine(folder, pick.Key.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(dest));
            File.WriteAllBytes(dest, done[key]);
        }
        AddSubtitles(folder);
        AddMarker(folder, name);
        Show_();
        var direct = Repak();
        if (direct != null && Cfg("AesKey") != "") {
            var pak = folder + ".pak";
            File.Delete(pak);
            Step("Packing...", step, steps);
            Run(direct, "--aes-key " + Cfg("AesKey") + " --variant marvel-rivals pack --version V11 " + Q(folder) + " " + Q(pak));
            // Cancel may have been clicked while packing; this stops before anything is installed
            Step("Finishing...", steps, steps);
            // The byte before the footer's magic number says whether the index is encrypted; plain paks don't load
            var bytes = File.ReadAllBytes(pak);
            int at = bytes.Length - 5;
            while (at > 0 && U(bytes, at) != 0x5A6F12E1) at--;
            if (at <= 0 || bytes[at - 1] != 1) { File.Delete(pak); throw new Exception("The pak came out unencrypted, so the game wouldn't load it. Use repak-gui on this folder:\n" + folder); }
            var result = pak;
            if (install.Checked) {
                if (!Directory.Exists(Cfg("GamePaksDir"))) throw new Exception("Mod built but not installed. Set the game Paks folder in Settings.\n\n" + pak);
                var mods = Path.Combine(Cfg("GamePaksDir"), "~mods"); Directory.CreateDirectory(mods);
                result = Path.Combine(mods, name + ".pak");
                File.Copy(pak, result, true);
            }
            lastPak = pak;
            Log("Built " + result);
            EndJob();
            MessageBox.Show((install.Checked ? "Mod installed:\n\n" : "Mod built:\n\n") + result);
            return;
        }
        var gui = Cfg("RepakGui");
        Log("Mod folder ready: " + folder);
        EndJob();
        MessageBox.Show("Mod folder ready. Drag it into repak-gui to install it:\n\n" + folder);
        Process.Start("explorer.exe", "/select," + Q(folder));
        if (File.Exists(gui)) Process.Start(gui);
    }

    // A small text file the game never asks for, so a downloaded mod can be traced to this tool
    static void AddMarker(string folder, string name) {
        var dir = Path.Combine(folder, "Marvel", "Content", "AudioModMaker"); Directory.CreateDirectory(dir);
        // Named after the mod, so two mods don't hold the same file
        File.WriteAllText(Path.Combine(dir, name + ".txt"), "Made with Audio Mod Maker " + typeof(App).Assembly.GetName().Version.ToString(3) + "\r\n");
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
        // What the game reader and the tree depend on, to tell whether they need reloading
        string gameBefore = Cfg("GamePaksDir") + "|" + Cfg("AesKey"), banksBefore = Cfg("BnkSourceDir");
        // Required settings first, then the optional ones
        string[] keys = { "GamePaksDir", "Ffmpeg", "Vgmstream", "XzoundWave", "BnkSourceDir", "RepakGui", "ManualKey" };
        string[] names = { "Game Paks folder", "ffmpeg.exe", "vgmstream-cli.exe", "XzoundWave.exe", "Soundbank folder (optional)", "repak-gui.exe (optional)", "AES key (optional)" };
        using (var f = new Form { Text = "Settings", ClientSize = new Size(640, 280), StartPosition = FormStartPosition.CenterParent }) {
            f.SuspendLayout();
            f.AutoScaleDimensions = new SizeF(96F, 96F); f.AutoScaleMode = AutoScaleMode.Dpi; f.Font = Font;
            f.Icon = Icon;
            var boxes = new TextBox[keys.Length];
            for (int i = 0; i < keys.Length; i++) {
                f.Controls.Add(new Label { Text = names[i], Left = 10, Top = 14 + i * 32, AutoSize = true });
                boxes[i] = new TextBox { Left = 205, Top = 10 + i * 32, Width = 335, Text = Cfg(keys[i]), Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right };
                f.Controls.Add(boxes[i]);
                if (keys[i] == "ManualKey") continue;
                var box = boxes[i]; bool folder = keys[i].EndsWith("Dir");
                var browse = new RoundButton { Text = "Browse", Left = 548, Top = 8 + i * 32, Width = 77, Height = 28, Anchor = AnchorStyles.Top | AnchorStyles.Right };
                browse.Click += (s, e) => Safe(() => Browse(box, folder));
                f.Controls.Add(browse);
            }
            f.Controls.Add(new RoundButton { Text = "Save", Left = 535, Top = 236, Width = 90, Height = 34, DialogResult = DialogResult.OK, Anchor = AnchorStyles.Top | AnchorStyles.Right });
            var auto = new RoundButton { Text = "Auto-detect", Left = 10, Top = 236, Width = 120, Height = 34 };
            auto.Click += (s, e) => Safe(() => {
                // Start from what is in the boxes, so anything you typed or picked is kept
                for (int i = 0; i < keys.Length; i++) cfg[keys[i]] = boxes[i].Text.Trim().Trim('"');
                AutoDetect(); FindFolders();
                var missing = new List<string>();
                for (int i = 0; i < keys.Length; i++) {
                    boxes[i].Text = Cfg(keys[i]);
                    if (!names[i].EndsWith("(optional)") && !File.Exists(boxes[i].Text) && !Directory.Exists(boxes[i].Text)) missing.Add(names[i]);
                }
                MessageBox.Show(missing.Count == 0 ? "All paths found. Click Save to keep them." : "Couldn't find:\n" + string.Join("\n", missing.ToArray()) + "\n\nUse Browse for these, then click Save.");
            });
            f.Controls.Add(auto);
            string themeBefore = Theme.Name, customBefore = Theme.Custom;
            var themes = new RoundButton { Text = "Theme: " + Theme.Name, Left = 140, Top = 236, Width = 200, Height = 34 };
            themes.Click += (s, e) => Safe(() => {
                var menu = Popup();
                foreach (var n in Theme.Names) {
                    var choice = n;
                    Item(menu, choice, () => { Theme.Set(choice, Theme.Custom); Theme.RecolorAll(); themes.Text = "Theme: " + Theme.Name; });
                }
                if (Theme.Custom != "")
                    Item(menu, "My theme", () => { Theme.Set("Custom", Theme.Custom); Theme.RecolorAll(); themes.Text = "Theme: Custom"; });
                Item(menu, "Make your own...", () => { Theme.Edit(f); themes.Text = "Theme: " + Theme.Name; });
                menu.Show(themes, 0, themes.Height);
            });
            f.Controls.Add(themes);
            Theme.Apply(f);
            f.ResumeLayout(false); f.PerformLayout();
            f.MinimumSize = f.Size; // narrower than this would squash the boxes
            if (f.ShowDialog(this) != DialogResult.OK) {
                Theme.Set(themeBefore, customBefore); // closed without saving
                Theme.RecolorAll();
                return;
            }
            for (int i = 0; i < keys.Length; i++) cfg[keys[i]] = boxes[i].Text.Trim().Trim('"');
            if (keyFailed) UseManualKey();
            cfg["ThemeName"] = Theme.Name;
            cfg["ThemeColors"] = Theme.Custom;
            cfg["LightTheme"] = Theme.Light ? "1" : "0";
            SaveConfig();
            Theme.RecolorAll();
            Refresh(); // paint the new colors now, before any slow work
            Log("Settings saved");
            LogSettings();
            if (game == null || gameBefore != Cfg("GamePaksDir") + "|" + Cfg("AesKey")) ConnectGame();
            else if (banksBefore != Cfg("BnkSourceDir")) FillTree();
        }
    }
}
