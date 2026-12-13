using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;
using KeylessHarness;
using KeylessHarness.Core;
using Xunit;

namespace KeylessHarness.Tests;

/// <summary>B25: the Code Mode worker must not crash with UnicodeEncodeError when its stdout is a legacy code page (cp1251)
/// and the result holds characters outside it (private-use glyphs from console output, emoji): the pipe carries ASCII JSON.</summary>
public class CodeWorkerEncodingTests
{
    static string RunWorker(string requestJson, out int exit)
    {
        var py = App.FindPython();
        Assert.True(py != null, "Python 3 is required for Code Mode tests");
        var dir = Directory.CreateTempSubdirectory("keyless-worker-").FullName;
        try
        {
            var worker = Path.Combine(dir, "code_worker.py");
            File.WriteAllText(worker, Embedded.Text("code_worker.py"), new UTF8Encoding(false));
            var psi = new ProcessStartInfo
            {
                FileName = py.Value.bin,
                WorkingDirectory = dir,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardInputEncoding = new UTF8Encoding(false),
                StandardOutputEncoding = Encoding.Latin1, // raw bytes: any non-ASCII byte shows up as is
            };
            foreach (var a in py.Value.preArgs) psi.ArgumentList.Add(a);
            psi.ArgumentList.Add("-I"); // no -X utf8: the old way the worker was started
            psi.ArgumentList.Add(worker);
            psi.Environment.Remove("PYTHONUTF8");
            psi.Environment["PYTHONIOENCODING"] = "cp1251";
            using var p = Process.Start(psi)!;
            p.StandardInput.WriteLine(requestJson);
            p.StandardInput.Close();
            var outTask = p.StandardOutput.ReadToEndAsync();
            var errTask = p.StandardError.ReadToEndAsync();
            Assert.True(p.WaitForExit(20_000), "worker hung");
            exit = p.ExitCode;
            var err = errTask.Result;
            Assert.DoesNotContain("UnicodeEncodeError", err);
            return outTask.Result;
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }

    [Fact]
    public void The_worker_answers_in_ascii_json_even_on_a_cp1251_stdout()
    {
        const string sample = "\uf8ab \u0418\u0442\u043e\u0433 \U0001F600 \u25c6";
        var req = new JsonObject { ["code"] = "print('\\uf8ab')\nreturn '\\uf8ab \\u0418\\u0442\\u043e\\u0433 \\U0001F600 \\u25c6'", ["tools"] = new JsonArray() };
        var raw = RunWorker(Js.Stringify(req), out var exit);
        Assert.Equal(0, exit);
        var line = raw.Split('\n', StringSplitOptions.RemoveEmptyEntries).Last().Trim();
        Assert.All(line, ch => Assert.True(ch < 128, $"non-ASCII byte 0x{(int)ch:X2} on the pipe"));
        var msg = JsonNode.Parse(line)!;
        Assert.True(Js.Truthy(msg["ok"]), line);
        Assert.Equal(sample, Js.Str(msg["result"]));
        Assert.Equal("\uf8ab\n", Js.Str(msg["stdout"]));
    }

    [Fact]
    public void An_error_with_unicode_text_also_comes_back_as_ascii_json()
    {
        var req = new JsonObject { ["code"] = "raise RuntimeError('\\uf8ab \\u043e\\u0448\\u0438\\u0431\\u043a\\u0430')", ["tools"] = new JsonArray() };
        var raw = RunWorker(Js.Stringify(req), out var exit);
        Assert.Equal(0, exit);
        var line = raw.Split('\n', StringSplitOptions.RemoveEmptyEntries).Last().Trim();
        Assert.All(line, ch => Assert.True(ch < 128, $"non-ASCII byte 0x{(int)ch:X2} on the pipe"));
        var msg = JsonNode.Parse(line)!;
        Assert.False(Js.Truthy(msg["ok"]));
        Assert.Contains("\uf8ab \u043e\u0448\u0438\u0431\u043a\u0430", Js.Str(msg["error"]));
    }
}
