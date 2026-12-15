using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Controls;
using Avalonia.LogicalTree;
using KeylessHarness.Desktop;
using Xunit;

namespace KeylessHarness.Tests;

/// <summary>B26-b: Web-aligned visual scale tokens in UiKit and Feed copy/typography parity.</summary>
public class DesktopFeedTokensTests
{
    static IEnumerable<T> Descendants<T>(ILogical root) where T : class
    {
        if (root is T match) yield return match;
        foreach (var child in root.LogicalChildren)
            foreach (var d in Descendants<T>(child))
                yield return d;
    }

    static string RepoFile(params string[] parts)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "KeylessHarness.sln")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        return File.ReadAllText(Path.Combine(new[] { dir!.FullName }.Concat(parts).ToArray()));
    }

    [Fact]
    public void UiKit_tokens_match_Web_scale()
    {
        Assert.Equal(16, UiKit.RadiusSheet);
        Assert.Equal(12, UiKit.RadiusCard);
        Assert.Equal(8, UiKit.RadiusButton);
        Assert.Equal(6, UiKit.RadiusPill);
        Assert.Equal(14.0, UiKit.BaseFontSize);
        Assert.Equal(14.5, UiKit.AgentFontSize);
        Assert.Equal(1.65, UiKit.AgentLineHeightRatio);
        Assert.Equal(28.0, UiKit.IconBtnSize);
    }

    [Fact]
    public void UiKit_controls_use_Web_defaults_for_text_card_and_pill()
    {
        var tb = UiKit.T("Hello");
        Assert.Equal(14.0, tb.FontSize);

        var sel = UiKit.Sel("Selectable");
        Assert.Equal(14.0, sel.FontSize);

        var card = UiKit.Card(new TextBlock());
        Assert.Equal(new CornerRadius(12), card.CornerRadius);

        var pill = UiKit.Pill("tag");
        Assert.Equal(new CornerRadius(6), pill.CornerRadius);
    }

    [Fact]
    public void UiKit_IconBtn_and_Collapsible_and_styles_match_Web_tokens()
    {
        var ui = RepoFile("src", "KeylessHarness", "Desktop", "UiKit.cs");
        Assert.Contains("Width = IconBtnSize, Height = IconBtnSize, Padding = new Thickness(0), CornerRadius = new CornerRadius(RadiusButton)", ui);
        Assert.Contains("CornerRadius = new CornerRadius(RadiusCard),\n            Child = stack,", ui.Replace("\r\n", "\n"));
        Assert.Contains("Add(x => x.OfType<Button>().Class(\"flat\"), (TemplatedControl.CornerRadiusProperty, new CornerRadius(RadiusButton)));", ui);
        Assert.Contains("Add(x => x.OfType<Button>().Class(\"icon\"), (TemplatedControl.CornerRadiusProperty, new CornerRadius(RadiusButton)));", ui);
    }

    [Fact]
    public void Feed_Markdown_uses_14_5px_body_and_1_65_line_height_for_14px_base()
    {
        var cb = new FeedCallbacks { FontSize = () => 14.0 };
        var md = Feed.Markdown("Hello **world** and `code`", cb);

        var prose = Descendants<SelectableTextBlock>(md).FirstOrDefault(t => t.Inlines is { Count: > 0 });
        Assert.NotNull(prose);
        Assert.Equal(14.5, prose!.FontSize);
        Assert.Equal(Math.Round(14.5 * 1.65, 2), prose.LineHeight);
    }

    [Fact]
    public void Feed_User_bubble_uses_12px_card_radius()
    {
        var cb = new FeedCallbacks { FontSize = () => 14.0 };
        var ev = new JsonObject { ["type"] = "user", ["text"] = "Hi there", ["at"] = 0 };
        var (ctrl, _) = Feed.Build(ev, cb);
        // B26: a right-aligned bubble with a full 12px radius (Web .user .bubble), the time under it
        var wrap = Assert.IsType<StackPanel>(ctrl);
        var border = Assert.IsType<Border>(wrap.Children[0]);
        Assert.Equal("UserBubble", border.Name);
        Assert.Equal(new CornerRadius(12), border.CornerRadius);
    }

    [Fact]
    public void Feed_Agent_footer_and_CodeBlock_copy_buttons_use_Copy_icon_and_12px_radius()
    {
        var feed = RepoFile("src", "KeylessHarness", "Desktop", "Feed.cs");
        // Agent reply has bottom footer with icon+label Copy button (not in top Who header)
        Assert.Contains("var copyBtn = Btn(\"Copy\", () => cb.Copy?.Invoke(text), \"link\", Ic.Copy);", feed);
        Assert.Contains("copyBtn.Name = \"AgentCopyBtn\";", feed);
        Assert.Contains("Name = \"AgentFoot\"", feed);
        Assert.Contains("col.Children.Add(Who(\"◆\", name.Length > 0 ? name : \"agent\", color, time, literalName: name.Length > 0));", feed);
        // CodeBlock has icon+label Copy button and 12px outer radius
        Assert.Contains("var copy = Btn(\"Copy\", () => cb.Copy?.Invoke(code), \"link\", Ic.Copy);", feed);
        Assert.Contains("copy.Name = \"CodeCopyBtn\";", feed);
        Assert.Contains("CornerRadius = new CornerRadius(RadiusCard), Child = sp", feed);
    }
}
