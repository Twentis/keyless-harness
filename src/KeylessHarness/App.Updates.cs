using System.Diagnostics;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using KeylessHarness.Core;

namespace KeylessHarness;

public partial class App
{
    // ─────────────────────────── In-app updates (GitHub Releases + SHA-256) ───────────────────────────
    public const string UPDATE_REPO = "Twentis/keyless-harness";
    public const string RELEASES_URL = "https://github.com/" + UPDATE_REPO + "/releases";
    public string UpdateApiUrl = "https://api.github.com/repos/" + UPDATE_REPO + "/releases/latest";
    internal string UpdateCurrentVersionOverride;
    internal HttpClient UpdateHttpOverride;
    internal Func<string, string, bool> UpdateLauncherOverride;

    public sealed class UpdateStatus
    {
        public string State = "idle"; // idle | checking | available | up_to_date | downloading | installing | downloaded | error
        public string Latest = "";
        public bool HasUpdate;
        public string ReleaseUrl = RELEASES_URL;
        public string Notes = "";
        public string AssetName = "";
        public string AssetUrl = "";
        public long AssetSize;
        public string Sha256Url = "";
        public int Progress;
        public long CheckedAt;
        public string Error = "";
        public string DownloadedPath = "";
    }

    public readonly UpdateStatus updateStatus = new();
    bool updateBusy;

    string EffectiveCurrentVersion => string.IsNullOrWhiteSpace(UpdateCurrentVersionOverride) ? Version : UpdateCurrentVersionOverride.Trim();

    public static string CurrentRid()
    {
        var arch = RuntimeInformation.OSArchitecture == Architecture.Arm64 ? "arm64" : "x64";
        if (OperatingSystem.IsWindows()) return "win-" + arch;
        if (OperatingSystem.IsMacOS()) return "osx-" + arch;
        return "linux-" + arch;
    }

    public static bool IsInstalledWindowsCopy(string processPath = null)
    {
        if (!OperatingSystem.IsWindows()) return false;
        var p = processPath ?? Environment.ProcessPath ?? "";
        if (string.IsNullOrEmpty(p)) return false;
        var name = Path.GetFileName(p);
        // When running under dotnet.exe (start.bat / dev), updating the installed copy uses keyless-setup.exe
        if (name.Equals("dotnet.exe", StringComparison.OrdinalIgnoreCase)) return true;
        var localPrograms = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "keyless");
        return IsInside(localPrograms, p);
    }

    /// <summary>Compares two SemVer strings (ignoring leading 'v'). Returns &gt;0 if a &gt; b, &lt;0 if a &lt; b, 0 if equal.</summary>
    public static int CompareSemVer(string a, string b)
    {
        static (int maj, int min, int pat, string pre) Parse(string s)
        {
            var raw = (s ?? "").Trim();
            if (raw.StartsWith("v", StringComparison.OrdinalIgnoreCase)) raw = raw[1..];
            var plus = raw.IndexOf('+');
            if (plus >= 0) raw = raw[..plus];
            var dash = raw.IndexOf('-');
            var pre = dash >= 0 ? raw[(dash + 1)..] : "";
            var core = dash >= 0 ? raw[..dash] : raw;
            var parts = core.Split('.');
            int P(int i) => i < parts.Length && int.TryParse(parts[i], out var n) ? n : 0;
            return (P(0), P(1), P(2), pre);
        }
        var pa = Parse(a);
        var pb = Parse(b);
        if (pa.maj != pb.maj) return pa.maj.CompareTo(pb.maj);
        if (pa.min != pb.min) return pa.min.CompareTo(pb.min);
        if (pa.pat != pb.pat) return pa.pat.CompareTo(pb.pat);
        if (pa.pre.Length == 0 && pb.pre.Length == 0) return 0;
        if (pa.pre.Length == 0) return 1; // release > prerelease
        if (pb.pre.Length == 0) return -1;
        return string.Compare(pa.pre, pb.pre, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Parses a sha256sum file ('<hex>  <filename>' or '<hex> *<filename>').</summary>
    public static Dictionary<string, string> ParseSha256Sums(string text)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in (text ?? "").Split('\n'))
        {
            var m = Regex.Match(raw.Trim(), @"^([0-9a-fA-F]{64})\s+\*?(.+)$");
            if (m.Success) map[Path.GetFileName(m.Groups[2].Value.Trim())] = m.Groups[1].Value.ToLowerInvariant();
        }
        return map;
    }

    public static (string name, string url, long size, string sha256Url) SelectReleaseAsset(JsonArray assets, bool isWindows, bool preferSetup, string rid)
    {
        if (assets == null || assets.Count == 0) return ("", "", 0, "");
        string shaUrl = "";
        var list = new List<(string name, string url, long size)>();
        foreach (var item in assets.OfType<JsonObject>())
        {
            var name = Js.Str(item["name"]);
            var url = Js.Str(item["browser_download_url"]);
            var size = (long)Js.NumOr(item["size"], 0);
            if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(url)) continue;
            if (name.Equals("SHA256SUMS.txt", StringComparison.OrdinalIgnoreCase)) { shaUrl = url; continue; }
            list.Add((name, url, size));
        }

        (string name, string url, long size)? pick = null;
        if (isWindows)
        {
            var order = preferSetup ? new[] { "keyless-setup.exe", "keyless.exe" } : new[] { "keyless.exe", "keyless-setup.exe" };
            foreach (var wanted in order)
            {
                var found = list.FirstOrDefault(x => x.name.Equals(wanted, StringComparison.OrdinalIgnoreCase));
                if (!string.IsNullOrEmpty(found.name)) { pick = found; break; }
            }
        }
        else
        {
            var exact = $"keyless-{rid}.tar.gz";
            var found = list.FirstOrDefault(x => x.name.Equals(exact, StringComparison.OrdinalIgnoreCase));
            if (string.IsNullOrEmpty(found.name))
                found = list.FirstOrDefault(x => x.name.Contains(rid, StringComparison.OrdinalIgnoreCase) && x.name.EndsWith(".tar.gz", StringComparison.OrdinalIgnoreCase));
            if (!string.IsNullOrEmpty(found.name)) pick = found;
        }
        return pick is { } p ? (p.name, p.url, p.size, shaUrl) : ("", "", 0, shaUrl);
    }

    public JsonObject UpdateSnapshot() => new()
    {
        ["state"] = updateStatus.State,
        ["current"] = EffectiveCurrentVersion,
        ["latest"] = updateStatus.Latest,
        ["hasUpdate"] = updateStatus.HasUpdate,
        ["releaseUrl"] = updateStatus.ReleaseUrl,
        ["notes"] = updateStatus.Notes,
        ["assetName"] = updateStatus.AssetName,
        ["assetUrl"] = updateStatus.AssetUrl,
        ["assetSize"] = updateStatus.AssetSize,
        ["progress"] = updateStatus.Progress,
        ["checkedAt"] = updateStatus.CheckedAt,
        ["error"] = updateStatus.Error,
        ["downloadedPath"] = updateStatus.DownloadedPath,
        ["canInstall"] = updateStatus.HasUpdate && !string.IsNullOrEmpty(updateStatus.AssetUrl) && OperatingSystem.IsWindows(),
        ["autoCheck"] = autoCheckUpdates,
    };

    HttpClient MakeUpdateHttp(int timeoutSeconds)
    {
        if (UpdateHttpOverride != null) return UpdateHttpOverride;
        var client = new HttpClient(SimpleHandler(proxy)) { Timeout = TimeSpan.FromSeconds(timeoutSeconds) };
        client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("KeylessHarness", EffectiveCurrentVersion));
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        return client;
    }

    public async Task<JsonObject> CheckForUpdatesAsync(bool manual = false, CancellationToken ct = default)
    {
        if (updateBusy) return UpdateSnapshot();
        updateBusy = true;
        if (manual)
        {
            updateStatus.State = "checking";
            updateStatus.Error = "";
            ScheduleState();
        }
        try
        {
            var owned = UpdateHttpOverride == null;
            var http = MakeUpdateHttp(15);
            try
            {
                using var resp = await http.GetAsync(UpdateApiUrl, ct);
                if (!resp.IsSuccessStatusCode)
                    throw new Exception($"GitHub returned HTTP {(int)resp.StatusCode}");
                var body = await resp.Content.ReadAsStringAsync(ct);
                var json = JsonNode.Parse(body) as JsonObject ?? throw new Exception("Invalid release JSON");
                var tag = Js.Str(json["tag_name"]).Trim();
                if (string.IsNullOrEmpty(tag)) throw new Exception("Latest release has no tag_name");
                var latest = tag.StartsWith("v", StringComparison.OrdinalIgnoreCase) ? tag[1..] : tag;
                var hasUpdate = CompareSemVer(latest, EffectiveCurrentVersion) > 0;
                var pick = SelectReleaseAsset(json["assets"] as JsonArray, OperatingSystem.IsWindows(), IsInstalledWindowsCopy(), CurrentRid());

                updateStatus.Latest = latest;
                updateStatus.HasUpdate = hasUpdate;
                updateStatus.ReleaseUrl = hasUpdate ? Js.Str(json["html_url"], RELEASES_URL) : RELEASES_URL;
                updateStatus.Notes = Js.Slice(Js.Str(json["body"]).Trim(), 0, 4000);
                updateStatus.AssetName = pick.name;
                updateStatus.AssetUrl = pick.url;
                updateStatus.AssetSize = pick.size;
                updateStatus.Sha256Url = pick.sha256Url;
                updateStatus.Progress = 0;
                updateStatus.CheckedAt = Js.Now();
                updateStatus.Error = "";
                updateStatus.State = hasUpdate ? "available" : "up_to_date";
                ScheduleState();
            }
            finally { if (owned) http.Dispose(); }
        }
        catch (Exception ex)
        {
            if (manual)
            {
                updateStatus.State = "error";
                updateStatus.Error = ex.Message;
                updateStatus.CheckedAt = Js.Now();
                ScheduleState();
            }
        }
        finally { updateBusy = false; }
        return UpdateSnapshot();
    }

    /// <summary>Downloads the selected update asset and verifies SHA-256 against SHA256SUMS.txt when present.</summary>
    public async Task<string> DownloadAndVerifyUpdateAsync(string destDir = null, CancellationToken ct = default)
    {
        if (!updateStatus.HasUpdate || string.IsNullOrEmpty(updateStatus.AssetUrl) || string.IsNullOrEmpty(updateStatus.AssetName))
            throw new Exception("No downloadable update is available");

        var dir = destDir ?? Path.Combine(Path.GetTempPath(), "keyless-update-" + Regex.Replace(updateStatus.Latest, @"[^A-Za-z0-9._-]", "_"));
        Directory.CreateDirectory(dir);
        var target = Path.Combine(dir, Path.GetFileName(updateStatus.AssetName));
        var part = target + ".part";

        updateStatus.State = "downloading";
        updateStatus.Progress = 0;
        updateStatus.Error = "";
        ScheduleState();

        var owned = UpdateHttpOverride == null;
        var http = MakeUpdateHttp(300);
        try
        {
            using (var resp = await http.GetAsync(updateStatus.AssetUrl, HttpCompletionOption.ResponseHeadersRead, ct))
            {
                resp.EnsureSuccessStatusCode();
                var total = resp.Content.Headers.ContentLength ?? updateStatus.AssetSize;
                await using var src = await resp.Content.ReadAsStreamAsync(ct);
                await using var dst = File.Create(part);
                var buf = new byte[65536];
                long got = 0;
                int lastPct = -1;
                int n;
                while ((n = await src.ReadAsync(buf, ct)) > 0)
                {
                    await dst.WriteAsync(buf.AsMemory(0, n), ct);
                    got += n;
                    if (total > 0)
                    {
                        var pct = (int)Math.Clamp(got * 100 / total, 0, 100);
                        if (pct >= lastPct + 5 || pct == 100)
                        {
                            lastPct = pct;
                            updateStatus.Progress = pct;
                            ScheduleState();
                        }
                    }
                }
            }

            if (!string.IsNullOrEmpty(updateStatus.Sha256Url))
            {
                var sumsText = await http.GetStringAsync(updateStatus.Sha256Url, ct);
                var sums = ParseSha256Sums(sumsText);
                if (sums.TryGetValue(Path.GetFileName(updateStatus.AssetName), out var expected))
                {
                    await using var fs = File.OpenRead(part);
                    var hash = Convert.ToHexString(await SHA256.HashDataAsync(fs, ct)).ToLowerInvariant();
                    if (!hash.Equals(expected, StringComparison.OrdinalIgnoreCase))
                    {
                        try { File.Delete(part); } catch { }
                        throw new Exception($"SHA-256 checksum mismatch for {updateStatus.AssetName} (expected {expected[..12]}..., got {hash[..12]}...)");
                    }
                }
            }

            File.Move(part, target, overwrite: true);
            updateStatus.Progress = 100;
            updateStatus.DownloadedPath = target;
            ScheduleState();
            return target;
        }
        catch
        {
            try { if (File.Exists(part)) File.Delete(part); } catch { }
            throw;
        }
        finally { if (owned) http.Dispose(); }
    }

    public async Task<(bool ok, string error)> InstallUpdateAsync(CancellationToken ct = default)
    {
        if (updateBusy) return (false, "Update check or download is already in progress");
        if (!updateStatus.HasUpdate || string.IsNullOrEmpty(updateStatus.AssetUrl))
        {
            await CheckForUpdatesAsync(manual: true, ct);
            if (!updateStatus.HasUpdate || string.IsNullOrEmpty(updateStatus.AssetUrl))
                return (false, updateStatus.Error.Length > 0 ? updateStatus.Error : "No update available");
        }

        updateBusy = true;
        try
        {
            var destDir = OperatingSystem.IsWindows()
                ? null
                : Path.Combine(CONFIG_DIR, "updates", "v" + updateStatus.Latest);
            var file = await DownloadAndVerifyUpdateAsync(destDir, ct);

            if (!OperatingSystem.IsWindows())
            {
                updateStatus.State = "downloaded";
                ScheduleState();
                Sys("success", $"Downloaded verified update v{updateStatus.Latest} to {file}");
                return (true, null);
            }

            updateStatus.State = "installing";
            ScheduleState();
            Sys("info", $"Installing Keyless Harness v{updateStatus.Latest} and restarting...");

            var launched = UpdateLauncherOverride != null
                ? UpdateLauncherOverride(file, updateStatus.AssetName)
                : LaunchWindowsUpdater(file, updateStatus.AssetName);
            if (!launched) throw new Exception("Failed to launch Windows updater");

            if (UpdateLauncherOverride == null)
                Loop.SetTimeout(400, Shutdown);
            return (true, null);
        }
        catch (Exception ex)
        {
            updateStatus.State = "error";
            updateStatus.Error = ex.Message;
            ScheduleState();
            Sys("error", $"Update failed: {ex.Message}");
            return (false, ex.Message);
        }
        finally { updateBusy = false; }
    }

    bool LaunchWindowsUpdater(string downloadedFile, string assetName)
    {
        var dir = Path.GetDirectoryName(downloadedFile) ?? Path.GetTempPath();
        var script = Path.Combine(dir, "apply-update.cmd");
        var pid = Pid;
        string body;
        if (assetName.Equals("keyless-setup.exe", StringComparison.OrdinalIgnoreCase))
        {
            var installedExe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "keyless", "keyless.exe");
            body =
                "@echo off\r\n" +
                "chcp 65001 >nul\r\n" +
                $"set \"TARGET_PID={pid}\"\r\n" +
                ":wait_exit\r\n" +
                "tasklist /FI \"PID eq %TARGET_PID%\" 2>nul | find \"%TARGET_PID%\" >nul\r\n" +
                "if %ERRORLEVEL%==0 (timeout /t 1 /nobreak >nul & goto wait_exit)\r\n" +
                $"\"{downloadedFile}\" /S\r\n" +
                $"if exist \"{installedExe}\" start \"\" \"{installedExe}\"\r\n" +
                "timeout /t 2 /nobreak >nul\r\n" +
                $"del /f /q \"{downloadedFile}\" >nul 2>&1\r\n" +
                "del /f /q \"%~f0\" >nul 2>&1\r\n";
        }
        else
        {
            var currentExe = Environment.ProcessPath ?? "";
            if (string.IsNullOrEmpty(currentExe) || !currentExe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                return false;
            var backup = currentExe + ".old";
            body =
                "@echo off\r\n" +
                "chcp 65001 >nul\r\n" +
                $"set \"TARGET_PID={pid}\"\r\n" +
                ":wait_exit\r\n" +
                "tasklist /FI \"PID eq %TARGET_PID%\" 2>nul | find \"%TARGET_PID%\" >nul\r\n" +
                "if %ERRORLEVEL%==0 (timeout /t 1 /nobreak >nul & goto wait_exit)\r\n" +
                $"move /y \"{currentExe}\" \"{backup}\" >nul 2>&1\r\n" +
                $"move /y \"{downloadedFile}\" \"{currentExe}\" >nul 2>&1\r\n" +
                $"start \"\" \"{currentExe}\"\r\n" +
                "timeout /t 2 /nobreak >nul\r\n" +
                $"del /f /q \"{backup}\" >nul 2>&1\r\n" +
                "del /f /q \"%~f0\" >nul 2>&1\r\n";
        }
        File.WriteAllText(script, body, new UTF8Encoding(false));
        var psi = new ProcessStartInfo("cmd.exe")
        {
            WorkingDirectory = dir,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        psi.ArgumentList.Add("/c");
        psi.ArgumentList.Add(script);
        return Process.Start(psi) != null;
    }
}
