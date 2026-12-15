using System.Net;
using System.Net.Sockets;
using System.Text.Json.Nodes;
using KeylessHarness;
using KeylessHarness.Core;
using Xunit;

[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace KeylessHarness.Tests;

/// <summary>An App with an isolated home folder and recording Emit.</summary>
public sealed class TestApp : App, IDisposable
{
    public readonly string HomeDir = Directory.CreateTempSubdirectory("keyless-test-").FullName;
    public readonly List<(string type, JsonObject data)> Emitted = new();
    public Func<List<JsonObject>> Recent;
    public Func<string> Context;

    public TestApp(params string[] argv)
    {
        var a = Args.Parse(argv.Concat(new[] { "--no-tunnel", "--no-open", "--no-window", "--no-log" }).ToArray(), out _);
        a.Root = Path.Combine(HomeDir, "work");
        Directory.CreateDirectory(a.Root);
        Init(a, HomeDir);
    }

    public override JsonObject Emit(string type, JsonObject data = null) { Emitted.Add((type, data ?? new JsonObject())); return data; }
    public override void ScheduleState() { }
    public override void UpdatePrompt() { }
    public override List<JsonObject> RecentChatMessages() => Recent != null ? Recent() : base.RecentChatMessages();
    public override string AgentContext() => Context != null ? Context() : base.AgentContext();

    public void Dispose() { try { Directory.Delete(HomeDir, true); } catch { } }
}

public static class T
{
    static T() { App.Loop.Start(); }

    /// <summary>Runs a test body on the program's event loop, as the program itself does.</summary>
    public static void Run(Func<Task> body) => App.Loop.InvokeAsync(body).GetAwaiter().GetResult();
    public static TR Run<TR>(Func<Task<TR>> body) => App.Loop.InvokeAsync(body).GetAwaiter().GetResult();

    public static int FreePort()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        var p = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return p;
    }

    public static string RepoFile(params string[] parts)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "KeylessHarness.sln"))) dir = dir.Parent;
        return Path.Combine(new[] { dir?.FullName ?? "." }.Concat(parts).ToArray());
    }

    /// <summary>
    /// P-11: the source of a Desktop class as one text, whether it lives in one file or in partial files:
    /// <c>DesktopSrc("MainWindow")</c> reads <c>MainWindow.cs</c> and then every <c>MainWindow.*.cs</c> (sorted),
    /// so source checks keep working when a large class is split up.
    /// </summary>
    public static string DesktopSrc(string name)
    {
        if (name.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)) name = name[..^3];
        var dir = RepoFile("src", "KeylessHarness", "Desktop");
        var parts = new List<string> { Path.Combine(dir, name + ".cs") };
        parts.AddRange(Directory.GetFiles(dir, name + ".*.cs").OrderBy(p => p, StringComparer.Ordinal));
        return string.Join("\n", parts.Where(File.Exists).Select(File.ReadAllText));
    }

    public static JsonObject Msg(string content) => new() { ["choices"] = new JsonArray(new JsonObject { ["message"] = new JsonObject { ["role"] = "assistant", ["content"] = content } }) };
}
