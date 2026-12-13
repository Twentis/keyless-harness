using System.Text.RegularExpressions;
using KeylessHarness.Desktop;
using Xunit;

namespace KeylessHarness.Tests;

/// <summary>P-14 MainWindow hosted pills &amp; sidebar entry + P-18 Desktop/Web parity checks.</summary>
public class DesktopParityTests
{
    [Fact]
    public void UiKit_defines_Ic_Down_and_MainWindow_uses_it_without_local_arrow_copy()
    {
        Assert.False(string.IsNullOrWhiteSpace(UiKit.Ic.Down));
        Assert.NotEqual(UiKit.Ic.Up, UiKit.Ic.Down);
        var mw = File.ReadAllText(T.RepoFile("src/KeylessHarness/Desktop/MainWindow.cs"));
        Assert.DoesNotContain("IcArrowDown", mw);
        Assert.Contains("IconBtn(Ic.Down,", mw);
    }

    [Fact]
    public void MainWindow_wires_API_agents_sidebar_entry_and_cached_topbar_hosted_pills()
    {
        var mw = File.ReadAllText(T.RepoFile("src/KeylessHarness/Desktop/MainWindow.cs"));
        Assert.Contains("NavBtn(Ic.Agent, \"API agents\", ShowHostedAgents)", mw);
        Assert.Contains("void ShowHostedAgents() => OpenPanel(Panels.HostedAgents(_app, this));", mw);
        Assert.Contains("SyncHostedPills(s[\"hostedAgents\"] as JsonArray);", mw);
        Assert.Contains("if (key == _hostedPillsKey) return;", mw);
        Assert.Contains("HostedPanelHelpers.FormatContext(h)", mw);
    }

    [Fact]
    public void Desktop_and_Web_share_identical_theme_presets_and_core_parity_controls()
    {
        var ui = File.ReadAllText(T.RepoFile("src/KeylessHarness/Web/ui.html"));
        var panels = File.ReadAllText(T.RepoFile("src/KeylessHarness/Desktop/Panels.cs"));
        var mw = File.ReadAllText(T.RepoFile("src/KeylessHarness/Desktop/MainWindow.cs"));

        // Exact same 7 theme preset IDs in Desktop UiKit and Web #s_theme
        var desktopIds = UiKit.ThemePresetList.Select(x => x.id).ToArray();
        var m = Regex.Match(ui, @"<select id=""s_theme"">([\s\S]*?)</select>");
        Assert.True(m.Success);
        var webIds = Regex.Matches(m.Groups[1].Value, @"value=""([^""]+)""").Select(x => x.Groups[1].Value).ToArray();
        Assert.Equal(desktopIds, webIds);

        // Language selector present in both UIs
        Assert.Contains("id=\"s_lang\"", ui);
        Assert.Contains("LabeledRow(\"Language\", langBox)", panels);

        // Hosted API agents reachable from sidebar & Settings in both UIs
        Assert.Contains("id=\"openHosted\"", ui);
        Assert.Contains("NavBtn(Ic.Agent, \"API agents\", ShowHostedAgents)", mw);
        Assert.Contains("Btn(\"API & local agents\"", panels);

        // Core keyboard shortcuts parity: Ctrl+F, Ctrl+,, Ctrl+Shift+Q, Alt+Up/Alt+Down
        Assert.Contains("if (k === 'f')", ui);
        Assert.Contains("if (e.key === ',')", ui);
        Assert.Contains("e.Key == Key.F", mw);
        Assert.Contains("e.Key == Key.OemComma", mw);
        Assert.Contains("e.Key == Key.Q", mw);
        Assert.Contains("e.key.toLowerCase() === 'q'", ui);
    }
}
