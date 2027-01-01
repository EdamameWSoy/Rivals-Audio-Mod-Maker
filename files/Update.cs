// Updater for the GitHub build only. Nexus Mods does not allow self-updating apps, so that build leaves this file out.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows.Forms;

partial class App {
    const string LatestRelease = "https://api.github.com/repos/EdamameWithSoySauce/Rivals-Audio-Mod-Maker/releases/latest";

    static System.Net.WebClient Web() {
        // .NET 4 does not use TLS 1.2 by default, and GitHub requires it and a user agent
        System.Net.ServicePointManager.SecurityProtocol |= (System.Net.SecurityProtocolType)3072;
        var web = new System.Net.WebClient { Encoding = Encoding.UTF8 };
        web.Headers.Add("User-Agent", "AudioModMaker");
        return web;
    }

    // Runs in the background. Being offline or having no release only writes a log line.
    partial void CheckForUpdate() {
        Log("Checking for updates");
        var web = Web();
        web.DownloadStringCompleted += (s, e) => {
            try {
                if (e.Error != null) { Log("Update check failed: " + e.Error.Message); return; }
                var release = (Dictionary<string, object>)json.DeserializeObject(e.Result);
                Version latest;
                if (!Version.TryParse(release["tag_name"].ToString().TrimStart('v', 'V'), out latest) || latest <= new Version(Application.ProductVersion)) { Log("No newer version found"); return; }
                foreach (Dictionary<string, object> asset in (System.Collections.IEnumerable)release["assets"]) {
                    if (!string.Equals(asset["name"].ToString(), "AudioModMaker.exe", StringComparison.OrdinalIgnoreCase)) continue;
                    object digest; asset.TryGetValue("digest", out digest);
                    ShowUpdate(latest.ToString(), asset["browser_download_url"].ToString(), digest as string);
                    return;
                }
                Log("Update " + latest + " has no AudioModMaker.exe attached");
            } catch (Exception ex) { Log("Update check failed: " + ex.Message); }
            finally { web.Dispose(); }
        };
        web.DownloadStringAsync(new Uri(LatestRelease));
    }

    void ShowUpdate(string version, string url, string digest) {
        var bar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true };
        var text = new Label { Text = "Version " + version + " is available.", AutoSize = true, Margin = new Padding(6, 10, 6, 0) };
        Button download = null;
        download = Button("Download update", () => DownloadUpdate(version, url, digest, text, download));
        bar.Controls.AddRange(new Control[] { text, download });
        Controls.Add(bar); // added last, so it sits above everything else
        bar.BackColor = Theme.Back;
    }

    // Saved beside this app under a new name, so settings and extracted files are still found
    void DownloadUpdate(string version, string url, string digest, Label text, Button button) {
        var file = Path.Combine(Root, "AudioModMaker-" + version + ".exe");
        var part = file + ".part";
        // The window may be closed while the download is still running
        Action<Action> ui = a => { try { if (IsHandleCreated) BeginInvoke(a); } catch (InvalidOperationException) { } };
        button.Enabled = false;
        text.Text = "Downloading " + version + "...";
        System.Threading.ThreadPool.QueueUserWorkItem(state => {
            try {
                var request = (System.Net.HttpWebRequest)System.Net.WebRequest.Create(url);
                request.UserAgent = "AudioModMaker";
                using (var response = request.GetResponse())
                using (var input = response.GetResponseStream())
                using (var output = File.Create(part)) {
                    var buffer = new byte[1 << 17];
                    long done = 0, total = response.ContentLength; int read, shown = -1;
                    while ((read = input.Read(buffer, 0, buffer.Length)) > 0) {
                        output.Write(buffer, 0, read);
                        done += read;
                        int percent = total > 0 ? (int)(done * 100 / total) : 0;
                        if (percent == shown) continue;
                        shown = percent;
                        ui(() => text.Text = "Downloading " + version + ": " + percent + "%");
                    }
                    if (total > 0 && done != total) throw new Exception("The download stopped early.");
                }
                if (digest != null && digest.StartsWith("sha256:")) {
                    using (var sha = System.Security.Cryptography.SHA256.Create())
                    using (var stream = File.OpenRead(part))
                        if (!string.Equals(BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", ""), digest.Substring(7), StringComparison.OrdinalIgnoreCase))
                            throw new Exception("The downloaded file does not match its checksum.");
                }
                File.Copy(part, file, true);
                Log("Downloaded update " + version);
                ui(() => {
                    text.Text = "Saved " + Path.GetFileName(file) + ". Close this app and run the new one.";
                    Process.Start("explorer.exe", "/select," + Q(file));
                });
            } catch (Exception ex) {
                Log("Update download failed: " + ex);
                ui(() => { text.Text = "Download failed. Try again."; button.Enabled = true; });
            } finally {
                try { File.Delete(part); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
        });
    }
}
