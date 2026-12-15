// Builds keyless for release: one self-contained program file per platform with the server, the web UI and the
// built-in skills inside (no .NET needed on the user's PC), the Windows installer, and the macOS / Linux desktop apps.
// Replaces scripts/build-exe.mjs and scripts/build-unix.mjs of the Node version. Needs the .NET 8 SDK and internet
// (the first build downloads the runtime packs). NSIS (makensis) is optional, for the Windows installer.
//
//   dotnet run --project tools/KeylessHarness.Build -- exe                       Windows: dist/keyless.exe (+ installer)
//   dotnet run --project tools/KeylessHarness.Build -- unix                      linux-x64, linux-arm64, osx-arm64, osx-x64
//   dotnet run --project tools/KeylessHarness.Build -- unix --targets=linux-x64,osx-arm64
//   dotnet run --project tools/KeylessHarness.Build -- local                     a program for this computer (testing)
// Builds the standalone free MCP-only keyless release (no account backend or AI proxy required).

using System.Diagnostics;
using System.Formats.Tar;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace KeylessHarness.Build;

public static class Program
{
    static string APP = "", DIST = "";

    public static int Main(string[] argv)
    {
        try { return Run(argv); }
        catch (Exception e) { Console.Error.WriteLine(e.Message); return 1; }
    }

    static int Run(string[] argv)
    {
        APP = FindRoot();
        DIST = Path.Combine(APP, "dist");
        Directory.CreateDirectory(DIST);
        var mode = argv.FirstOrDefault(a => !a.StartsWith("--")) ?? "exe";
        var targetsArg = argv.FirstOrDefault(a => a.StartsWith("--targets="));
        var version = Version();

        // 1. Release marker embedded inside the program
        var embedded = new JsonObject { ["release"] = true };
        var embeddedFile = Path.Combine(DIST, "embedded.json");
        File.WriteAllText(embeddedFile, embedded.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));

        try
        {
            if (mode == "exe") BuildWindows(embeddedFile, version);
            else if (mode == "local") BuildLocal(embeddedFile);
            else if (mode == "unix") BuildUnix(embeddedFile, version, targetsArg?["--targets=".Length..].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
            else throw new Exception($"Unknown mode {mode}. Use: exe, unix or local");
        }
        finally { File.Delete(embeddedFile); }
        return 0;
    }

    static string Env(string k) => Environment.GetEnvironmentVariable(k) is { Length: > 0 } v ? v : null;

    static string FindRoot()
    {
        var dir = new DirectoryInfo(Directory.GetCurrentDirectory());
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "KeylessHarness.sln"))) dir = dir.Parent;
        return dir?.FullName ?? throw new Exception("Run this from inside the keyless folder (KeylessHarness.sln not found).");
    }

    static string Version()
    {
        var props = File.ReadAllText(Path.Combine(APP, "Directory.Build.props"));
        var m = System.Text.RegularExpressions.Regex.Match(props, "<Version>([^<]+)</Version>");
        return m.Success ? m.Groups[1].Value : "0.0.0";
    }

    static void Exec(string file, params string[] args)
    {
        var psi = new ProcessStartInfo(file) { WorkingDirectory = APP, UseShellExecute = false };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        p.WaitForExit();
        if (p.ExitCode != 0) throw new Exception($"{file} {string.Join(" ", args)} failed with exit code {p.ExitCode}");
    }

    static bool Has(string tool, params string[] args)
    {
        try
        {
            var psi = new ProcessStartInfo(tool) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var a in args) psi.ArgumentList.Add(a);
            using var p = Process.Start(psi)!;
            p.WaitForExit();
            return true;
        }
        catch { return false; }
    }

    /// <summary>dotnet publish: one self-contained file, compressed, with ReadyToRun code (faster start, harder to patch).</summary>
    static string Publish(string rid, string embeddedFile, bool gui)
    {
        var outDir = Path.Combine(DIST, "publish", rid);
        if (Directory.Exists(outDir)) Directory.Delete(outDir, true);
        Console.WriteLine($"\n=== {rid} ===");
        var args = new List<string>
        {
            "publish", Path.Combine("src", "KeylessHarness", "KeylessHarness.csproj"), "-c", "Release", "-r", rid, "--self-contained", "true", "-o", outDir,
            "-p:PublishSingleFile=true", "-p:IncludeNativeLibrariesForSelfExtract=true", "-p:EnableCompressionInSingleFile=true",
            "-p:PublishReadyToRun=true", "-p:DebugType=none", "-p:GenerateDocumentationFile=false", $"-p:EmbeddedConfig={embeddedFile}",
        };
        // A program with a window of its own must not open a console on Windows
        if (gui) args.Add("-p:KeylessHarnessGui=true");
        Exec("dotnet", args.ToArray());
        var exe = Path.Combine(outDir, rid.StartsWith("win") ? "keyless.exe" : "keyless");
        if (!File.Exists(exe)) throw new Exception($"dotnet publish did not produce {exe}");
        return exe;
    }

    static string Mb(string f) => $"{new FileInfo(f).Length / 1e6:0} MB";

    static void BuildLocal(string embeddedFile)
    {
        var rid = (OperatingSystem.IsWindows() ? "win" : OperatingSystem.IsMacOS() ? "osx" : "linux") + "-" + (RuntimeInformation.OSArchitecture == Architecture.Arm64 ? "arm64" : "x64");
        var exe = Publish(rid, embeddedFile, false);
        var out_ = Path.Combine(DIST, OperatingSystem.IsWindows() ? "keyless-local.exe" : "keyless-local");
        File.Copy(exe, out_, true);
        Console.WriteLine($"\nDone: {out_} ({Mb(out_)})");
    }

    static void BuildWindows(string embeddedFile, string version)
    {
        var exe = Publish("win-x64", embeddedFile, true);
        var out_ = Path.Combine(DIST, "keyless.exe");
        File.Copy(exe, out_, true);
        var notices = Path.Combine(APP, "THIRD-PARTY-NOTICES.txt");
        if (File.Exists(notices)) File.Copy(notices, Path.Combine(DIST, "THIRD-PARTY-NOTICES.txt"), true);
        Console.WriteLine($"\nDone: {out_} ({Mb(out_)})");
        // The installer, when NSIS is installed (https://nsis.sourceforge.io, "makensis")
        var makensis = new[] { "makensis", @"C:\Program Files (x86)\NSIS\makensis.exe", @"C:\Program Files\NSIS\makensis.exe" }
            .FirstOrDefault(m => Has(m, "-VERSION"));
        if (makensis == null) { Console.WriteLine("NSIS (makensis) is not installed, so the installer was not built. The .exe above works on its own."); return; }
        try { Exec(makensis, "-V2", $"-DVERSION={version}", "-DX64", Path.Combine("installer", "keyless.nsi")); }
        catch
        {
            Console.WriteLine("This NSIS has no 64-bit stub (the errors above): building the 32-bit installer instead, which also runs on 64-bit Windows.");
            Exec(makensis, "-V2", $"-DVERSION={version}", Path.Combine("installer", "keyless.nsi"));
        }
        var setup = Path.Combine(DIST, "keyless-setup.exe");
        Console.WriteLine($"Done: {setup} ({Mb(setup)})");
    }

    static readonly string[] UNIX = { "linux-x64", "linux-arm64", "osx-arm64", "osx-x64" };

    static void BuildUnix(string embeddedFile, string version, string[] targets)
    {
        targets ??= UNIX;
        foreach (var t in targets) if (!UNIX.Contains(t)) throw new Exception($"Unknown target {t}. Use: {string.Join(", ", UNIX)}");
        var png = File.ReadAllBytes(Path.Combine(APP, "assets", "keyless.png"));
        var signers = new List<string>();
        foreach (var rid in targets)
        {
            var isMac = rid.StartsWith("osx");
            var exe = Publish(rid, embeddedFile, false);
            var bin = File.ReadAllBytes(exe);
            var name = $"keyless-{rid}";
            // macOS refuses unsigned arm64 programs: sign ad hoc when we can
            if (isMac)
            {
                if (OperatingSystem.IsMacOS()) { Exec("codesign", "--sign", "-", "--force", exe); bin = File.ReadAllBytes(exe); signers.Add($"{rid}: signed with codesign"); }
                else if (Has("rcodesign", "--version")) { Exec("rcodesign", "sign", exe); bin = File.ReadAllBytes(exe); signers.Add($"{rid}: signed with rcodesign"); }
                else signers.Add($"{rid}: NOT signed (no codesign/rcodesign here). On the Mac run once: codesign --sign - --force keyless  (the app: codesign --sign - --force --deep keyless.app)");
            }
            var dest = Path.Combine(DIST, $"{name}.tar.gz");
            TarGz(dest, new[] { new Entry($"{name}/keyless", bin, 0b111_101_101) });
            Console.WriteLine($"Done: {dest} ({Mb(dest)})");

            // The desktop app: starts without a terminal and opens its own window
            if (isMac)
            {
                var icns = Icns(png);
                var entries = new List<Entry>
                {
                    new("keyless.app/", null), new("keyless.app/Contents/", null), new("keyless.app/Contents/MacOS/", null),
                    new("keyless.app/Contents/MacOS/keyless", bin, 0b111_101_101),
                    new("keyless.app/Contents/Info.plist", Encoding.UTF8.GetBytes(InfoPlist(version, icns != null))),
                };
                if (icns != null) { entries.Add(new("keyless.app/Contents/Resources/", null)); entries.Add(new("keyless.app/Contents/Resources/keyless.icns", icns)); }
                var appDest = Path.Combine(DIST, $"{name}-app.tar.gz");
                TarGz(appDest, entries);
                Console.WriteLine($"Done: {appDest} ({Mb(appDest)})");
            }
            else
            {
                var d = $"{name}-desktop";
                var appDest = Path.Combine(DIST, $"{d}.tar.gz");
                TarGz(appDest, new[]
                {
                    new Entry($"{d}/", null),
                    new Entry($"{d}/keyless", bin, 0b111_101_101),
                    new Entry($"{d}/keyless.png", png),
                    new Entry($"{d}/keyless.desktop", Encoding.UTF8.GetBytes(DesktopEntry)),
                    new Entry($"{d}/install.sh", Encoding.UTF8.GetBytes(InstallSh), 0b111_101_101),
                });
                Console.WriteLine($"Done: {appDest} ({Mb(appDest)})");
            }
        }
        if (signers.Count > 0) Console.WriteLine("\nmacOS: " + string.Join("\n       ", signers));
    }

    sealed record Entry(string Name, byte[] Data, int Mode = 0b110_100_100);

    /// <summary>A .tar.gz written here, so the executable bit survives building on Windows.</summary>
    static void TarGz(string dest, IEnumerable<Entry> entries)
    {
        using var f = File.Create(dest);
        using var gz = new GZipStream(f, CompressionLevel.SmallestSize);
        using var tar = new TarWriter(gz, TarEntryFormat.Ustar);
        foreach (var e in entries)
        {
            var dir = e.Name.EndsWith("/");
            var entry = new UstarTarEntry(dir ? TarEntryType.Directory : TarEntryType.RegularFile, e.Name)
            {
                Mode = (UnixFileMode)(dir ? 0b111_101_101 : e.Mode), ModificationTime = DateTimeOffset.UtcNow,
            };
            if (!dir) entry.DataStream = new MemoryStream(e.Data);
            tar.WriteEntry(entry);
        }
    }

    /// <summary>.icns for macOS: the PNG goes inside as is, under the type that matches its size.</summary>
    static byte[] Icns(byte[] png)
    {
        int w = (png[16] << 24) | (png[17] << 16) | (png[18] << 8) | png[19], h = (png[20] << 24) | (png[21] << 16) | (png[22] << 8) | png[23];
        var type = w switch { 16 => "icp4", 32 => "icp5", 64 => "icp6", 128 => "ic07", 256 => "ic08", 512 => "ic09", 1024 => "ic10", _ => null };
        if (type == null || w != h) { Console.WriteLine($"assets/keyless.png is {w}x{h}: the macOS app goes without an icon (needs a square 16…1024 px PNG)"); return null; }
        var ms = new MemoryStream();
        void U32(int v) { ms.WriteByte((byte)(v >> 24)); ms.WriteByte((byte)(v >> 16)); ms.WriteByte((byte)(v >> 8)); ms.WriteByte((byte)v); }
        ms.Write(Encoding.ASCII.GetBytes("icns")); U32(16 + png.Length);
        ms.Write(Encoding.ASCII.GetBytes(type)); U32(8 + png.Length);
        ms.Write(png);
        return ms.ToArray();
    }

    // LSUIElement: no Dock icon of its own, the app lives in its window (closing it quits keyless)
    static string InfoPlist(string version, bool icon) => $@"<?xml version=""1.0"" encoding=""UTF-8""?>
<!DOCTYPE plist PUBLIC ""-//Apple//DTD PLIST 1.0//EN"" ""http://www.apple.com/DTDs/PropertyList-1.0.dtd"">
<plist version=""1.0"">
<dict>
  <key>CFBundleName</key><string>keyless</string>
  <key>CFBundleDisplayName</key><string>keyless</string>
  <key>CFBundleIdentifier</key><string>app.keyless</string>
  <key>CFBundleVersion</key><string>{version}</string>
  <key>CFBundleShortVersionString</key><string>{version}</string>
  <key>CFBundlePackageType</key><string>APPL</string>
  <key>CFBundleExecutable</key><string>keyless</string>
{(icon ? "  <key>CFBundleIconFile</key><string>keyless</string>\n" : "")}  <key>LSMinimumSystemVersion</key><string>11.0</string>
  <key>LSUIElement</key><true/>
</dict>
</plist>
";

    // @DIR@ is replaced by install.sh with the folder the app is installed to
    const string DesktopEntry = @"[Desktop Entry]
Type=Application
Name=keyless
Comment=An AI agent with access to your PC
Exec=""@DIR@/keyless"" --window
Icon=@DIR@/keyless.png
Terminal=false
Categories=Development;
";

    const string InstallSh = @"#!/bin/sh
# Installs keyless as a desktop app for the current user: an entry in the app menu that starts it
# without a terminal, in a window of its own.
#   ./install.sh               install or update
#   ./install.sh --uninstall   remove (settings and chats in ~/.keyless stay)
set -e
DATA=""${XDG_DATA_HOME:-$HOME/.local/share}""
DIR=""$DATA/keyless-app""
ENTRY=""$DATA/applications/keyless.desktop""
refresh() { command -v update-desktop-database >/dev/null 2>&1 && update-desktop-database ""$DATA/applications"" >/dev/null 2>&1 || true; }
if [ ""$1"" = ""--uninstall"" ]; then
  rm -rf ""$DIR"" ""$ENTRY""
  refresh
  echo ""keyless removed.""
  exit 0
fi
cd ""$(dirname ""$0"")""
mkdir -p ""$DIR"" ""$DATA/applications""
rm -f ""$DIR/keyless""
cp keyless keyless.png ""$DIR/""
chmod 755 ""$DIR/keyless""
sed ""s|@DIR@|$DIR|g"" keyless.desktop > ""$ENTRY""
chmod 644 ""$ENTRY""
refresh
echo ""Installed: keyless is in the app menu now.""
";
}
