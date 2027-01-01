using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;

// Talks to Tools\BnkGet\BnkGet.exe, which reads single files straight from the game's paks
class GameFiles : IDisposable {
    Process p;
    public List<string> Banks = new List<string>();

    readonly string exe, paks, key;
    string usmap; // loaded again after a restart
    bool closed;
    public int Failed; // voice files the last Voices call couldn't read
    public string FirstError;

    public GameFiles(string exe, string paks, string key) {
        this.exe = exe; this.paks = paks; this.key = key;
        Start();
        try {
            p.StandardInput.WriteLine("list");
            for (var line = Read(); line != "end"; line = Read()) Banks.Add(line);
        }
        catch { Dispose(); throw; }
    }

    void Start() {
        p = Process.Start(new ProcessStartInfo(exe, "\"" + paks.TrimEnd('\\') + "\" " + key) { UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, StandardOutputEncoding = Encoding.UTF8 });
        try {
            var first = Read();
            if (first != "ready") throw new Exception("Could not read the game files.\n" + first);
        }
        catch { Close(); throw; }
    }

    // If the reader has crashed, starts it again and repeats the request once
    T Retry<T>(Func<T> request) {
        try { return request(); }
        catch (Exception ex) {
            if (closed || !p.WaitForExit(500)) throw; // still running, so this is an ordinary error
            App.Log("Game file reader stopped, restarting it: " + ex.Message);
            p.Dispose();
            Start();
            if (usmap != null) LoadMappings();
            return request();
        }
    }

    // Replies start with @; anything else the reader prints is ignored
    string Read() {
        string line;
        while ((line = p.StandardOutput.ReadLine()) != null)
            if (line.StartsWith("@")) return line.Substring(1);
        throw new Exception("The game file reader stopped. Check that the .NET 10 Runtime is installed.");
    }

    // Every soundbank and sound file in the game
    public List<string> All() { return Retry(ReadAll); }
    List<string> ReadAll() {
        var all = new List<string>();
        p.StandardInput.WriteLine("all");
        for (var line = Read(); line != "end"; line = Read()) all.Add(line);
        return all;
    }

    // Every voice and sound event, as paths under WwiseEvents
    public List<string> Events() { return Retry(ReadEvents); }
    List<string> ReadEvents() {
        var events = new List<string>();
        p.StandardInput.WriteLine("events");
        for (var line = Read(); line != "end"; line = Read()) events.Add(line);
        return events;
    }

    // Hero number -> name in capitals, from the game's English text
    public Dictionary<string, string> Names() { return Retry(ReadNames); }
    Dictionary<string, string> ReadNames() {
        var names = new Dictionary<string, string>();
        p.StandardInput.WriteLine("names");
        for (var line = Read(); line != "end"; line = Read()) {
            if (line.StartsWith("err|")) throw new Exception(line.Substring(4));
            var parts = line.Split(new[] { '|' }, 2);
            names[parts[0]] = parts[1];
        }
        return names;
    }

    // "vo_..." key -> subtitle text in one language (en, zh, ja)
    public Dictionary<string, string> Subtitles(string culture, string dumpFile) { return Retry(() => ReadSubtitles(culture, dumpFile)); }
    Dictionary<string, string> ReadSubtitles(string culture, string dumpFile) {
        var subs = new Dictionary<string, string>();
        p.StandardInput.WriteLine("subs|" + culture + "|" + dumpFile);
        for (var line = Read(); line != "end"; line = Read()) {
            if (line.StartsWith("err|")) throw new Exception(line.Substring(4));
            var parts = line.Split(new[] { '\t' }, 2);
            if (parts.Length == 2) subs[parts[0]] = parts[1];
        }
        return subs;
    }

    // Writes patched copies of the game's text files into modDir. Returns how many edited lines weren't found.
    public int PatchSubtitles(string culture, string editsFile, string modDir) { return Retry(() => ReadPatch(culture, editsFile, modDir)); }
    int ReadPatch(string culture, string editsFile, string modDir) {
        p.StandardInput.WriteLine("subsmod|" + culture + "|" + editsFile + "|" + modDir);
        var reply = Read().Split('|');
        if (reply[0] != "ok") throw new Exception("Could not write the subtitles.\n" + string.Join("|", reply));
        if (reply[1] == "0") throw new Exception("None of the edited subtitles were found in the game's text files.");
        return int.Parse(reply[2]);
    }

    // The mappings file is needed to read voice events
    public void Mappings(string path) {
        usmap = null; // so a restart during this call doesn't load the old one
        Retry(() => { usmap = path; LoadMappings(); return true; });
    }
    void LoadMappings() {
        p.StandardInput.WriteLine("map|" + usmap);
        var reply = Read();
        if (reply != "ok") throw new Exception("Could not load the mappings file.\n" + reply);
    }

    // One JSON object per voice line of a hero
    public List<string> Voices(string heroId) { return Retry(() => ReadVoices(heroId)); }
    List<string> ReadVoices(string heroId) {
        Failed = 0; FirstError = null;
        var lines = new List<string>();
        p.StandardInput.WriteLine("voices|" + heroId);
        for (var line = Read(); line != "end"; line = Read()) {
            if (line.StartsWith("err|")) throw new Exception("Could not read the voice lines.\n" + line.Substring(4));
            if (line.StartsWith("warn|")) {
                var parts = line.Split(new[] { '|' }, 3);
                int.TryParse(parts[1], out Failed); FirstError = parts[2];
                continue;
            }
            lines.Add(line);
        }
        return lines;
    }

    // Saves the file under dir and returns its full path
    public string Get(string name, string language, string dir) { return Retry(() => ReadFile(name, language, dir)); }
    string ReadFile(string name, string language, string dir) {
        p.StandardInput.WriteLine("get|" + name + "|" + language + "|" + dir);
        var reply = Read();
        if (!reply.StartsWith("ok|")) throw new Exception(reply.Substring(reply.IndexOf('|') + 1));
        return Path.Combine(dir, reply.Substring(3).Replace('/', Path.DirectorySeparatorChar));
    }

    public void Dispose() { closed = true; Close(); }
    void Close() {
        try { p.StandardInput.Close(); if (!p.WaitForExit(2000)) p.Kill(); }
        catch (InvalidOperationException) { }
        catch (IOException) { }
    }
}
