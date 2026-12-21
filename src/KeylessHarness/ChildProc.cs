using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using KeylessHarness.Core;

namespace KeylessHarness;

/// <summary>
/// A child process with Node-like events, delivered on the event loop: Data (stdout and stderr chunks as they come),
/// Exit (the process ended) and Closed (it ended and its output pipes are closed).
/// </summary>
public sealed class ChildProc
{
    public Process P;
    public int Pid;
    public Action<string> OnData;
    /// <summary>P-26: optional stream-aware data callback (chunk, isStderr).</summary>
    public Action<string, bool> OnStream;
    public Task<int> Exited;     // the exit code
    public Task<int> Closed;     // exit + both output pipes at EOF
    public Exception StartError;

    /// <summary>Prepends the bundled local .NET SDK directory to PATH when present, without duplicating it.</summary>
    public static string AddLocalDotnetToPath(string path, string sdkDir)
    {
        if (string.IsNullOrWhiteSpace(sdkDir) || !Directory.Exists(sdkDir)) return path ?? "";
        var entries = (path ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        if (entries.Any(entry => comparer.Equals(Path.TrimEndingDirectorySeparator(entry), Path.TrimEndingDirectorySeparator(sdkDir)))) return path ?? "";
        return string.IsNullOrEmpty(path) ? sdkDir : sdkDir + Path.PathSeparator + path;
    }

    /// <summary>Enables the app's bundled SDK for this process and all subsequently started children.</summary>
    public static void ConfigureLocalDotnetPath()
    {
        if (!OperatingSystem.IsWindows()) return;
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrEmpty(localAppData)) return;
        var sdkDir = Path.Combine(localAppData, "Microsoft", "dotnet-keyless");
        if (!Directory.Exists(sdkDir)) return;
        var path = Environment.GetEnvironmentVariable("PATH") ?? "";
        var updated = AddLocalDotnetToPath(path, sdkDir);
        if (!string.Equals(path, updated, StringComparison.Ordinal)) Environment.SetEnvironmentVariable("PATH", updated);
    }

    public static Dictionary<string, string> BaseEnv(IDictionary<string, string> extra = null)
    {
        ConfigureLocalDotnetPath();
        var env = new Dictionary<string, string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        foreach (System.Collections.DictionaryEntry e in Environment.GetEnvironmentVariables()) env[(string)e.Key] = (string)e.Value;
        if (extra != null) foreach (var kv in extra) env[kv.Key] = kv.Value;
        return env;
    }

    /// <summary>Starts the process. Throws Win32Exception when the program does not exist (Node's ENOENT).</summary>
    public static ChildProc Start(ProcessStartInfo psi, Action<string> onData, bool stdinPipe = false, string input = null, bool capture = true, Action<string, bool> onStream = null)
    {
        psi.UseShellExecute = false;
        psi.CreateNoWindow = capture;
        psi.RedirectStandardOutput = capture;
        psi.RedirectStandardError = capture;
        if (capture)
        {
            psi.StandardOutputEncoding ??= Js.Utf8;
            psi.StandardErrorEncoding ??= Js.Utf8;
        }
        else
        {
            psi.StandardOutputEncoding = null;
            psi.StandardErrorEncoding = null;
        }
        var wantStdin = capture || stdinPipe || input != null;
        psi.RedirectStandardInput = wantStdin;
        var c = new ChildProc { OnData = onData, OnStream = onStream };
        var p = new Process { StartInfo = psi, EnableRaisingEvents = true };
        p.Start();
        c.P = p;
        c.Pid = p.Id;
        if (wantStdin)
        {
            try
            {
                if (input != null) { var w = p.StandardInput; w.Write(input); w.Close(); }
                else if (!stdinPipe) p.StandardInput.Close();
            }
            catch { }
        }
        var loop = App.Loop;
        Task Pump(StreamReader r, bool isErr) => Task.Run(async () =>
        {
            var buf = new char[8192];
            try
            {
                int n;
                while ((n = await r.ReadAsync(buf, 0, buf.Length).ConfigureAwait(false)) > 0)
                {
                    var s = new string(buf, 0, n);
                    loop.Post(() => { c.OnData?.Invoke(s); c.OnStream?.Invoke(s, isErr); });
                }
            }
            catch { }
        });
        var outT = capture ? Pump(p.StandardOutput, false) : Task.CompletedTask;
        var errT = capture ? Pump(p.StandardError, true) : Task.CompletedTask;
        c.Exited = Task.Run(async () => { await p.WaitForExitAsync().ConfigureAwait(false); return SafeCode(p); });
        var closedTcs = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        c.Closed = closedTcs.Task;
        _ = Task.Run(async () =>
        {
            await Task.WhenAll(outT, errT, c.Exited).ConfigureAwait(false);
            var code = SafeCode(p);
            loop.Post(() => closedTcs.TrySetResult(code));
        });
        return c;
    }

    static int SafeCode(Process p) { try { return p.ExitCode; } catch { return -1; } }

    public bool HasExited { get { try { return P.HasExited; } catch { return true; } } }

    public void KillTree()
    {
        try { P?.Kill(entireProcessTree: true); } catch { }
    }

    public void Kill() { try { P?.Kill(); } catch { } }

    public static bool IsNotFound(Exception e) => (e is Win32Exception w && (w.NativeErrorCode == 2 || w.NativeErrorCode == 3)) || e is FileNotFoundException;

    public static ProcessStartInfo Psi(string bin, IEnumerable<string> argv, string cwd = null, IDictionary<string, string> env = null)
    {
        var psi = new ProcessStartInfo(bin) { WorkingDirectory = cwd ?? "", UseShellExecute = false };
        foreach (var a in argv ?? Array.Empty<string>()) psi.ArgumentList.Add(a);
        if (env != null)
        {
            psi.Environment.Clear();
            foreach (var kv in env) psi.Environment[kv.Key] = kv.Value;
        }
        return psi;
    }
}
