// Stays running so the game's paks are only mounted once.
// Usage: BnkGet <paksDir> <aesKey>
// stdin:  list                      -> "@name.bnk" per bank, then "@end"
//         get|name or path|lang|dir -> "@ok|relative/path" or "@err|reason"
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using CUE4Parse.Encryption.Aes;
using CUE4Parse.FileProvider;
using CUE4Parse.MappingsProvider;
using CUE4Parse.MappingsProvider.Usmap;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using CUE4Parse.UE4.Objects.Core.Misc;
using CUE4Parse.UE4.Versions;

const string Audio = "Marvel/Content/WwiseAudio/";
DefaultFileProvider provider;
ILookup<string, string> byName;
try
{
    provider = new DefaultFileProvider(args[0], SearchOption.TopDirectoryOnly,
        versions: new VersionContainer(EGame.GAME_MarvelRivals), pathComparer: StringComparer.OrdinalIgnoreCase);
    provider.Initialize();
    provider.SubmitKey(new FGuid(), new FAesKey(args[1]));
    byName = provider.Files.Keys.Where(k => k.StartsWith(Audio, StringComparison.OrdinalIgnoreCase) && k.EndsWith(".bnk", StringComparison.OrdinalIgnoreCase))
        .ToLookup(k => k.Substring(k.LastIndexOf('/') + 1), StringComparer.OrdinalIgnoreCase);
    if (byName.Count == 0) throw new Exception("No soundbanks visible. Check the Paks folder and AES key.");
    Console.WriteLine("@ready");
}
catch (Exception ex) { Console.WriteLine("@err|" + ex.Message.Replace('\n', ' ')); return; }

// Several paks can hold the same text file. Take the one from the highest numbered patch.
byte[] Newest(string key)
{
    long Patch(string name)
    {
        var m = System.Text.RegularExpressions.Regex.Match(name, @"(\d+)_P\.\w+$");
        return m.Success ? long.Parse(m.Groups[1].Value) : 0;
    }
    var pak = provider.MountedVfs.Where(v => v.Files.ContainsKey(key)).OrderByDescending(v => Patch(v.Name)).FirstOrDefault();
    return pak == null ? provider.SaveAsset(key) : pak.Files[key].Read();
}

string line;
while ((line = Console.ReadLine()) != null)
{
    if (line == "list")
    {
        foreach (var group in byName) Console.WriteLine("@" + group.Key);
        Console.WriteLine("@end");
        continue;
    }
    // Every soundbank and sound file, as paths under WwiseAudio
    if (line == "all")
    {
        foreach (var key in provider.Files.Keys)
            if (key.StartsWith(Audio, StringComparison.OrdinalIgnoreCase) && (key.EndsWith(".bnk", StringComparison.OrdinalIgnoreCase) || key.EndsWith(".wem", StringComparison.OrdinalIgnoreCase)))
                Console.WriteLine("@" + key.Substring(Audio.Length));
        Console.WriteLine("@end");
        continue;
    }
    // events -> one "@folder/name" per Wwise event, then "@end"
    if (line == "events")
    {
        var root = "Marvel/Content/Marvel/Wwise/Assets/WwiseEvents/";
        foreach (var key in provider.Files.Keys)
            if (key.StartsWith(root, StringComparison.OrdinalIgnoreCase) && key.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase))
                Console.WriteLine("@" + key.Substring(root.Length, key.Length - root.Length - ".uasset".Length));
        Console.WriteLine("@end");
        continue;
    }
    // names -> "@1011|BRUCE BANNER" per hero and "@1011500|PUNK RAGE" per skin, from the game's English text, then "@end"
    // dumptext|file -> writes the English hero and skin text to a file (namespace, key, text), for finding key formats
    if (line == "names" || line.StartsWith("dumptext|"))
    {
        try
        {
            var names = new Dictionary<string, string>();
            var fromItems = new HashSet<string>();
            var texts = new Dictionary<string, string>(); // "namespace|key" -> English text
            var dump = line == "names" ? null : new List<string>();
            foreach (var key in provider.Files.Keys.Where(k => k.EndsWith(".locres", StringComparison.OrdinalIgnoreCase)
                    && k.Contains("/Localization/", StringComparison.OrdinalIgnoreCase)
                    && (k.Contains("/en/", StringComparison.OrdinalIgnoreCase) || k.Contains("/en-US/", StringComparison.OrdinalIgnoreCase))).OrderBy(k => k))
            {
                var text = new CUE4Parse.UE4.Localization.FTextLocalizationResource(
                    new CUE4Parse.UE4.Readers.FByteArchive(key, provider.SaveAsset(key), provider.Versions));
                foreach (var space in text.Entries)
                {
                    if (dump != null)
                        foreach (var entry in space.Value)
                            if ((space.Key.Str + entry.Key.Str).Contains("Hero", StringComparison.OrdinalIgnoreCase) || (space.Key.Str + entry.Key.Str).Contains("Skin", StringComparison.OrdinalIgnoreCase))
                                dump.Add(space.Key.Str + "\t" + entry.Key.Str + "\t" + entry.Value.LocalizedString?.Replace("\r", " ").Replace("\n", " "));
                    var m = System.Text.RegularExpressions.Regex.Match(space.Key.Str, @"^\d+_HeroUIAsset_(10\d\d)_ST$");
                    var id = m.Success ? m.Groups[1].Value : null;
                    foreach (var entry in space.Value)
                    {
                        var value = entry.Value.LocalizedString?.Replace("\r", " ").Replace("\n", " ").Trim();
                        if (string.IsNullOrEmpty(value)) continue;
                        texts[space.Key.Str + "|" + entry.Key.Str] = value;
                        // Heroes use one of two keys; the newer heroes only have the second
                        if (id != null && entry.Key.Str == "HeroUIAssetBPTable_" + id + "0010_HeroInfo_TName") names[id] = value;
                        else if (id != null && System.Text.RegularExpressions.Regex.IsMatch(entry.Key.Str, "^UIHeroTable_" + id + @"\d_HeroBasic_TName$")) names.TryAdd(id, value);
                        // NPCs and announcers, e.g. 4017 "Lobby NPC - Galacta" or 4402 "DOCTOR DOOM"
                        var npc = System.Text.RegularExpressions.Regex.Match(entry.Key.Str, @"^(?:UIHeroTable_([2-9]\d{3})0_HeroBasic_TName|HeroUIAssetBPTable_([2-9]\d{3})\d{4}_HeroInfo_TName|\d+_UIHeroInfoTable_([2-9]\d{3})_HeroName)$");
                        if (npc.Success) names.TryAdd(npc.Groups[1].Value + npc.Groups[2].Value + npc.Groups[3].Value, value.Replace("Lobby NPC - ", ""));
                        // Skin number is 7 digits. The item list has the most names, so it wins, then the shop, then the hero screen.
                        var item = System.Text.RegularExpressions.Regex.Match(entry.Key.Str, @"^MarvelItemTable_(10\d{5})_ItemName$");
                        if (item.Success && !value.StartsWith("Costume_")) { names[item.Groups[1].Value] = value; fromItems.Add(item.Groups[1].Value); continue; }
                        var skin = System.Text.RegularExpressions.Regex.Match(entry.Key.Str, @"^(?:(UISkinTable)_(10\d{5})0_SkinBasic_SkinName|HeroUIAssetBPTable_(10\d{5})0_SkinInfo_SkinName)$");
                        if (!skin.Success) continue;
                        if (skin.Groups[1].Success) { if (!fromItems.Contains(skin.Groups[2].Value)) names[skin.Groups[2].Value] = value; }
                        else names.TryAdd(skin.Groups[3].Value, value);
                    }
                }
            }
            // The subtitle box's own speaker list, which names announcers and bosses. Needs map| first.
            if (dump == null && provider.MappingsContainer != null)
                foreach (var key in provider.Files.Keys.Where(k => k.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase) && k.Contains("GameSubtitles", StringComparison.OrdinalIgnoreCase)))
                {
                    try
                    {
                        var props = JArray.Parse(JsonConvert.SerializeObject(provider.LoadPackage(key).GetExports())).First?["Properties"];
                        if (props == null) continue;
                        void Add(string who, JToken style)
                        {
                            var table = (string)style?["NpcName"]?["TableId"];
                            var textKey = (string)style?["NpcName"]?["Key"];
                            if (table == null || textKey == null || who == null || who.Length != 4 || who.StartsWith("10")) return;
                            if (texts.TryGetValue(table.Substring(table.LastIndexOf('.') + 1) + "|" + textKey, out var name)) names[who] = name;
                        }
                        foreach (var e in props["NpcInfos"] ?? new JArray()) Add((string)e["Key"], e["Value"]);
                        foreach (var e in props["HeroSubtitleStyles"] ?? new JArray())
                        {
                            var who = (string)e["Key"];
                            // "0" is the mode's announcer, whose numbers are listed separately
                            if (who != "0") Add(who, e["Value"]);
                            else foreach (var prefix in props["SystemVoicePrefixIDs"] ?? new JArray()) Add((string)prefix, e["Value"]);
                        }
                    }
                    catch (Exception) { } // one unreadable asset only means fewer speaker names
                }
            if (dump != null)
            {
                // Where else names could be: every text file, and the string tables behind the hero and skin screens
                foreach (var key in provider.Files.Keys.Where(k => k.EndsWith(".locres", StringComparison.OrdinalIgnoreCase)))
                    dump.Add("FILE\t" + key);
                foreach (var key in provider.Files.Keys.Where(k => k.EndsWith("_ST.uasset", StringComparison.OrdinalIgnoreCase)
                        && (k.Contains("Customize", StringComparison.OrdinalIgnoreCase) || k.Contains("HeroUIAsset", StringComparison.OrdinalIgnoreCase))))
                {
                    try { dump.Add("TABLE\t" + key + "\t" + JsonConvert.SerializeObject(provider.LoadPackage(key).GetExports())); }
                    catch (Exception ex) { dump.Add("TABLEERROR\t" + key + "\t" + ex.Message.Replace('\n', ' ')); }
                }
                File.WriteAllLines(line.Substring(9), dump);
                Console.WriteLine("@ok|" + dump.Count + " lines");
                continue;
            }
            foreach (var pair in names) Console.WriteLine("@" + pair.Key + "|" + pair.Value);
            Console.WriteLine("@end");
        }
        catch (Exception ex) { Console.WriteLine("@err|" + ex.Message.Replace('\n', ' ')); }
        continue;
    }
    // subs|en, zh or ja|file -> "@vo_key<tab>text" per subtitle, then "@end". Likely text entries are also written to the file, for checking key formats.
    if (line.StartsWith("subs|"))
    {
        try
        {
            var p = line.Split('|');
            var everything = p[1].EndsWith("+all"); // "en+all": every other text too, so names can be changed anywhere
            Console.OutputEncoding = new System.Text.UTF8Encoding(false); // Chinese and Japanese text
            var language = p[1].Split('+')[0]; // without the "+all"
            var cultures = language == "ja" ? new[] { "/ja/", "/ja-JP/" } : language == "zh" ? new[] { "/zh-Hans/", "/zh-CN/", "/zh/" } : new[] { "/en/", "/en-US/" };
            var dump = new List<string>();
            var subText = new Dictionary<string, string>();
            var modeText = new Dictionary<string, string>(); // game mode copies, used only if there is no normal line
            var tableText = new Dictionary<string, string>(); // announcer and NPC lines
            foreach (var key in provider.Files.Keys.Where(k => k.EndsWith(".locres", StringComparison.OrdinalIgnoreCase)
                    && k.Contains("/Localization/", StringComparison.OrdinalIgnoreCase)
                    && cultures.Any(c => k.Contains(c, StringComparison.OrdinalIgnoreCase))).OrderBy(k => k))
            {
                var text = new CUE4Parse.UE4.Localization.FTextLocalizationResource(
                    new CUE4Parse.UE4.Readers.FByteArchive(key, Newest(key), provider.Versions));
                foreach (var space in text.Entries)
                    foreach (var entry in space.Value)
                    {
                        var value = entry.Value.LocalizedString?.Replace("\r", " ").Replace("\n", " ").Replace("\t", " ").Trim();
                        if (string.IsNullOrEmpty(value)) continue;
                        var full = space.Key.Str + "\t" + entry.Key.Str;
                        // The speaker names the subtitle box shows for announcers and bosses, sent as label:namespace/key
                        var isLabel = space.Key.Str == "102_Subtitle_ST"
                            ? new[] { "Kanata", "TokyoDrone", "PoliceComm", "CorpAd", "Drone", "MoonGirl", "Loki" }.Contains(entry.Key.Str)
                            : entry.Key.Str.EndsWith("NPCName", StringComparison.OrdinalIgnoreCase) || entry.Key.Str == "2216_UIHeroInfoTable_4402_HeroName";
                        if (isLabel) subText["label:" + space.Key.Str + "/" + entry.Key.Str] = value;
                        // e.g. 1011001_HeroVoice_10110016_Lines is the text of vo_10110016; game modes add a prefix like 2215_
                        var m = System.Text.RegularExpressions.Regex.Match(entry.Key.Str, @"^(\d+_)?\d{7}_HeroVoice_(\d{8})_Lines$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                        if (m.Success) (m.Groups[1].Success ? modeText : subText)["vo_" + m.Groups[2].Value] = value;
                        var table = System.Text.RegularExpressions.Regex.Match(entry.Key.Str, @"^MarvelHeroVoiceTable_(\d{8})_Lines$");
                        if (table.Success) tableText["vo_" + table.Groups[1].Value] = value;
                        // Line breaks and tabs travel as \u0001 and \u0002, so patched menu text keeps its layout
                        if (everything && !m.Success && !table.Success)
                            subText["label:" + space.Key.Str + "/" + entry.Key.Str] = entry.Value.LocalizedString.Replace("\r", "").Replace('\n', '\u0001').Replace('\t', '\u0002');
                        if (dump.Count < 5000 && (m.Success || new[] { "Subtitle", "Voice", "Dialog" }.Any(w => full.Contains(w, StringComparison.OrdinalIgnoreCase))))
                            dump.Add(full + "\t" + value);
                    }
            }
            foreach (var pair in modeText) subText.TryAdd(pair.Key, pair.Value);
            foreach (var pair in tableText) subText.TryAdd(pair.Key, pair.Value);
            // Sent in one write: writing line by line flushes each time, which is slow for this many
            var subsReply = new System.Text.StringBuilder();
            foreach (var pair in subText) subsReply.Append('@').Append(pair.Key).Append('\t').Append(pair.Value).Append('\n');
            Console.Write(subsReply.ToString());
            dump.AddRange(provider.Files.Keys.Where(k => k.Contains("Subtitle", StringComparison.OrdinalIgnoreCase)).Take(500).Select(k => "FILE\t" + k));
            File.WriteAllLines(p[2], dump);
            Console.WriteLine("@end");
        }
        catch (Exception ex) { Console.WriteLine("@err|" + ex.Message.Replace('\n', ' ')); }
        continue;
    }
    // subsmod|en, zh or ja|edits file (vo_key<tab>text)|mod folder -> "@ok|files written|keys not found"
    // Copies each .locres holding an edited line into the mod, with only those lines changed
    if (line.StartsWith("subsmod|"))
    {
        try
        {
            var p = line.Split('|');
            var cultures = p[1] == "ja" ? new[] { "/ja/", "/ja-JP/" } : p[1] == "zh" ? new[] { "/zh-Hans/", "/zh-CN/", "/zh/" } : new[] { "/en/", "/en-US/" };
            var edits = File.ReadAllLines(p[2]).Select(l => l.Split('\t', 2)).ToDictionary(a => a[0], a => a[1]);
            var foundKeys = new HashSet<string>();
            var written = 0;
            foreach (var key in provider.Files.Keys.Where(k => k.EndsWith(".locres", StringComparison.OrdinalIgnoreCase)
                    && k.Contains("/Localization/", StringComparison.OrdinalIgnoreCase)
                    && cultures.Any(c => k.Contains(c, StringComparison.OrdinalIgnoreCase))).ToList())
            {
                var data = Newest(key);
                var ms = new MemoryStream(data);
                var r = new BinaryReader(ms);
                string Str()
                {
                    var n = r.ReadInt32();
                    var s = n < 0 ? System.Text.Encoding.Unicode.GetString(r.ReadBytes(-n * 2)) : System.Text.Encoding.UTF8.GetString(r.ReadBytes(n));
                    return s.TrimEnd('\0');
                }
                var magic = r.ReadBytes(16);
                if (magic.Length < 16 || BitConverter.ToUInt32(magic, 0) != 0x7574140E) throw new Exception("Unknown text file format: " + key);
                var version = r.ReadByte();
                if (version < 1 || version > 3) throw new Exception("Unknown text file version " + version + ": " + key);
                var array = r.ReadInt64();
                if (version >= 2) r.ReadInt32();
                var changes = new List<(long At, string Text)>();
                for (var spaces = r.ReadInt32(); spaces > 0; spaces--)
                {
                    if (version >= 2) r.ReadUInt32();
                    var space = Str();
                    for (var count = r.ReadInt32(); count > 0; count--)
                    {
                        if (version >= 2) r.ReadUInt32();
                        var entryKey = Str();
                        var m = System.Text.RegularExpressions.Regex.Match(entryKey, @"^(?:(?:\d+_)?\d{7}_HeroVoice_|MarvelHeroVoiceTable_)(\d{8})_Lines$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                        var editKey = m.Success ? "vo_" + m.Groups[1].Value : "label:" + space + "/" + entryKey;
                        r.ReadUInt32(); // hash of the source text, left as it is
                        if (edits.TryGetValue(editKey, out var text)) { changes.Add((ms.Position, text)); foundKeys.Add(editKey); }
                        r.ReadInt32();
                    }
                }
                if (changes.Count == 0) continue;
                if (ms.Position != array) throw new Exception("Unexpected layout in " + key);
                var total = r.ReadInt32();
                for (var i = 0; i < total; i++) { Str(); if (version >= 2) r.ReadInt32(); }
                var end = (int)ms.Position;
                for (var i = 0; i < changes.Count; i++) BitConverter.GetBytes(total + i).CopyTo(data, changes[i].At);
                var output = new MemoryStream();
                var w = new BinaryWriter(output);
                w.Write(data, 0, (int)array);
                w.Write(total + changes.Count);
                w.Write(data, (int)array + 4, end - (int)array - 4);
                foreach (var change in changes)
                {
                    var bytes = System.Text.Encoding.Unicode.GetBytes(change.Text.Replace('\u0001', '\n').Replace('\u0002', '\t') + "\0");
                    w.Write(-(bytes.Length / 2));
                    w.Write(bytes);
                    if (version >= 2) w.Write(1);
                }
                w.Write(data, end, data.Length - end);
                // Read it back the same way the game text is read, so a bad file never gets packed
                new CUE4Parse.UE4.Localization.FTextLocalizationResource(new CUE4Parse.UE4.Readers.FByteArchive(key, output.ToArray(), provider.Versions));
                var dest = Path.Combine(p[3], key);
                Directory.CreateDirectory(Path.GetDirectoryName(dest));
                File.WriteAllBytes(dest, output.ToArray());
                written++;
            }
            Console.WriteLine("@ok|" + written + "|" + (edits.Count - foundKeys.Count));
        }
        catch (Exception ex) { Console.WriteLine("@err|" + ex.Message.Replace('\n', ' ')); }
        continue;
    }
    // subassets|file -> writes the data assets behind the subtitle box to a file as JSON. Needs map| first.
    if (line.StartsWith("subassets|"))
    {
        var dump = new List<string>();
        foreach (var key in provider.Files.Keys.Where(k => k.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase)
                && (k.Contains("GameSubtitles", StringComparison.OrdinalIgnoreCase) || k.Contains("SubtitleSettings", StringComparison.OrdinalIgnoreCase) || k.Contains("102_Subtitle_ST", StringComparison.OrdinalIgnoreCase))))
        {
            try { dump.Add(key + "\t" + JsonConvert.SerializeObject(provider.LoadPackage(key).GetExports())); }
            catch (Exception ex) { dump.Add(key + "\tERROR " + ex.Message.Replace('\n', ' ')); }
        }
        File.WriteAllLines(line.Substring(10), dump);
        Console.WriteLine("@ok|" + dump.Count + " assets");
        continue;
    }
    // map|path to a .usmap -> "@ok". Needed before voice events can be read.
    if (line.StartsWith("map|"))
    {
        try { provider.MappingsContainer = new FileUsmapTypeMappingsProvider(line.Substring(4)); Console.WriteLine("@ok"); }
        catch (Exception ex) { Console.WriteLine("@err|" + ex.Message.Replace('\n', ' ')); }
        continue;
    }
    // voices|hero number -> one "@{json}" per voice line, then "@end"
    if (line.StartsWith("voices|"))
    {
        try
        {
            var id = line.Substring(7);
            var folder = "Marvel/Content/Marvel/Wwise/Assets/WwiseEvents/Characters/" + id + "/" + id + "001/";
            var seen = new HashSet<string>();
            var found = new List<string>();
            string firstError = null;
            var failed = 0;
            foreach (var file in provider.Files.Keys.Where(k => k.StartsWith(folder, StringComparison.OrdinalIgnoreCase) && k.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase)
                    && Path.GetFileName(k).StartsWith("vo_", StringComparison.OrdinalIgnoreCase)).OrderBy(k => k))
            {
                try
                {
                    var asset = JArray.Parse(JsonConvert.SerializeObject(provider.LoadPackage(file).GetExports()));
                    var languages = asset.SelectTokens("$..EventLanguageMap").FirstOrDefault();
                    if (languages == null) continue;
                    var media = languages.ToDictionary(e => (string)e["Key"]["LanguageName"], e => e["Value"]["Media"].ToList());
                    if (!media.ContainsKey("English(US)")) continue;
                    var length = asset.SelectTokens("$..MaximumDuration").FirstOrDefault();
                    var seconds = Math.Round(length == null ? 0 : (double)length, 2).ToString(System.Globalization.CultureInfo.InvariantCulture);
                    foreach (var english in media["English(US)"])
                    {
                        var path = (string)english["MediaPathName"];
                        if (path == null || !path.StartsWith("Media/English(US)/") || !seen.Add(path)) continue;
                        var debug = (string)english["DebugName"];
                        var entry = new Dictionary<string, string> {
                            ["EventName"] = Path.GetFileNameWithoutExtension(file), ["DebugName"] = debug,
                            ["WemPath"] = Audio + path, ["Duration"] = seconds + "s" };
                        // The same recording has the same DebugName in every language
                        foreach (var other in new[] { "Chinese(CN)", "Japanese(JP)" })
                        {
                            if (!media.ContainsKey(other)) continue;
                            var same = media[other].Where(m => (string)m["DebugName"] == debug).ToList();
                            if (same.Count == 1) entry[other] = Audio + (string)same[0]["MediaPathName"];
                        }
                        found.Add(JsonConvert.SerializeObject(entry));
                    }
                }
                catch (Exception ex) { failed++; firstError ??= ex.Message; }
            }
            if (found.Count == 0 && firstError != null) throw new Exception(firstError);
            foreach (var entry in found) Console.WriteLine("@" + entry);
            // warn|how many files couldn't be read|why the first one failed
            if (failed > 0) Console.WriteLine("@warn|" + failed + "|" + firstError.Replace('\r', ' ').Replace('\n', ' '));
            Console.WriteLine("@end");
        }
        catch (Exception ex) { Console.WriteLine("@err|" + ex.Message.Replace('\n', ' ')); }
        continue;
    }
    try
    {
        var p = line.Split('|'); // get|what|lang|dir
        var path = p[1];
        if (!path.Contains('/'))
            path = byName[p[1]].OrderBy(k => k.Equals(Audio + p[1], StringComparison.OrdinalIgnoreCase) ? 0
                    : k.Contains("/" + p[2] + "/") ? 1 : k.Contains("/English(US)/") ? 2 : 3).FirstOrDefault()
                ?? throw new Exception(p[1] + " is not in the game.");
        var data = path.EndsWith(".locres", StringComparison.OrdinalIgnoreCase) ? Newest(path) : provider.SaveAsset(path);
        var rel = path.StartsWith(Audio, StringComparison.OrdinalIgnoreCase) ? path.Substring(Audio.Length) : Path.GetFileName(path);
        var dest = Path.Combine(p[3], rel);
        Directory.CreateDirectory(Path.GetDirectoryName(dest));
        File.WriteAllBytes(dest, data);
        Console.WriteLine("@ok|" + rel);
    }
    catch (Exception ex) { Console.WriteLine("@err|" + ex.Message.Replace('\n', ' ')); }
}
