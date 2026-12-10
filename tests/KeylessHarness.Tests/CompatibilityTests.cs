using System.Text.Json.Nodes;
using KeylessHarness;
using KeylessHarness.Core;
using Xunit;

namespace KeylessHarness.Tests;

/// <summary>The guard and the helpers that decide what the agent may do.</summary>
public class GuardTests
{
    [Theory]
    [InlineData("ls -la", true)]
    [InlineData("git status", true)]
    [InlineData("git push", false)]
    [InlineData("node --version", true)]
    [InlineData("node app.js", false)]
    [InlineData("cat a; rm -rf b", false)]
    [InlineData("echo $(whoami)", false)]
    public void Safe_commands(string cmd, bool safe) => Assert.Equal(safe, App.IsSafeCommand(cmd));

    [Fact]
    public void The_guard_blocks_commands_that_would_cut_the_connection()
    {
        using var app = new TestApp();
        Assert.NotNull(app.SelfKillReason("taskkill /im keyless.exe /f"));
        Assert.NotNull(app.SelfKillReason("pkill ngrok"));
        Assert.NotNull(app.SelfKillReason("shutdown /s"));
        Assert.NotNull(app.SelfKillReason($"kill -9 {Environment.ProcessId}"));
        Assert.NotNull(app.SelfKillReason($"fuser -k {app.args.Port}/tcp"));
        Assert.Null(app.SelfKillReason("kill 123456789"));
        Assert.Null(app.SelfKillReason("npm test"));
    }

    [Fact]
    public void Paths_stay_inside_the_working_folder()
    {
        using var app = new TestApp();
        Assert.Equal(Path.Combine(app.ROOT, "a", "b.txt"), app.ResolveSafe("a/b.txt"));
        Assert.ThrowsAny<Exception>(() => app.ResolveSafe("../outside.txt"));
        Assert.ThrowsAny<Exception>(() => app.ResolveSafe(Path.GetTempPath()));
        app.S.FullAccess = true;
        Assert.Equal(App.TrimSep(Path.GetFullPath(Path.GetTempPath())), app.ResolveSafe(Path.GetTempPath()));
        Assert.True(app.IsProtectedPath(Path.Combine(app.CONFIG_DIR, "config.json")));
    }

    [Fact]
    public void Lan_addresses_prefer_real_adapters_and_the_primary_one()
    {
        var ifaces = new[] { ("vEthernet (WSL)", "172.20.0.1", true, false), ("Wi-Fi", "192.168.1.20", true, false), ("Ethernet", "10.0.0.5", true, false), ("lo", "127.0.0.1", true, true), ("Wi-Fi", "fe80::1", false, false) };
        var (all, shown) = App.PickLanIps(ifaces, "10.0.0.5");
        Assert.Equal(new[] { "172.20.0.1", "192.168.1.20", "10.0.0.5" }, all);
        Assert.Equal(new[] { "10.0.0.5", "192.168.1.20" }, shown);
        Assert.Equal(new[] { "172.20.0.1" }, App.PickLanIps(new[] { ("docker0", "172.20.0.1", true, false) }, null).shown);
    }

    [Fact]
    public void Glob_and_text_helpers()
    {
        Assert.Matches(App.GlobToRe("*.js"), "app.JS");
        Assert.DoesNotMatch(App.GlobToRe("test_?.py"), "test_10.py");
        Assert.Equal("1.0 KB", App.FmtSize(1024));
        Assert.Contains("[truncated", App.Truncate(new string('a', 100), 50));
        Assert.Equal("Bearer [REDACTED]", App.RedactContext("Bearer abc.def"));
        Assert.Equal("password=[REDACTED]", App.RedactContext("password=hunter2"));
    }

    [Fact]
    public void Tools_have_schemas_and_thought_fields_like_the_node_version()
    {
        using var app = new TestApp();
        Assert.True(app.TOOLS.Count >= 29);
        // tool descriptions are short and factual: the guide travels in `initialize` and get_instructions, not in descriptions
        Assert.DoesNotContain(app.TOOLS, t => t.Description.Contains("{{AGENT_PROMPT}}") || t.Description.Contains("# keyless"));
        Assert.Null(app.TOOL_MAP["wait_for_user_message"].InputSchema["properties"]!["step_note"]);
        Assert.NotNull(app.TOOL_MAP["run_command"].InputSchema["properties"]!["step_note"]);
        Assert.Null(app.TOOL_MAP["run_command"].InputSchema["properties"]!["thought"]);
        Assert.NotNull(app.TOOL_MAP["team_board"].InputSchema["properties"]!["note"]); // its own field, not the step note
        Assert.DoesNotContain(app.TOOLS, t => t.Description.Contains("Not implemented"));
        Assert.DoesNotContain(app.TOOLS, t => t.Name == "start_agents" || t.Name == "agents_status");
        var prefix = OperatingSystem.IsWindows() ? "win_" : OperatingSystem.IsMacOS() ? "mac_" : "linux_";
        Assert.Contains(app.TOOLS, t => t.Name.StartsWith(prefix));
        Assert.StartsWith("# keyless: how this connection works", App.AGENT_PROMPT);
        Assert.Contains("No new messages", App.AGENT_PROMPT);
        Assert.DoesNotContain("runTool", App.AGENT_PROMPT); // no polling snippet in the guide
    }
}
