using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Media;
using KeylessHarness.Desktop;
using Xunit;

namespace KeylessHarness.Tests;

/// <summary>P-20: native boolean semantics stay CheckBox/checkbox, while presentation is a 36x20 switch.</summary>
public class ToggleTests
{
    [Fact]
    public void Desktop_switch_template_builds_track_thumb_and_unconstrained_label_column()
    {
        var cb = new CheckBox { Content = "Confirm terminal commands" };
        var built = UiKit.SwitchTemplate().Build(cb);
        Assert.NotNull(built);

        var root = Assert.IsType<Grid>(built!.Result);
        Assert.True(double.IsNaN(root.Width), "Root Grid must not have a fixed width that crushes the label");
        Assert.Equal(2, root.ColumnDefinitions.Count);
        Assert.True(root.ColumnDefinitions[0].Width.IsAuto);
        Assert.True(root.ColumnDefinitions[1].Width.IsStar);

        var track = Assert.IsType<Border>(built.NameScope.Find<Control>("SwitchTrack"));
        Assert.Equal(36.0, track.Width);
        Assert.Equal(20.0, track.Height);
        Assert.Equal(new CornerRadius(10), track.CornerRadius);
        Assert.Equal(0, Grid.GetColumn(track));
        Assert.Same(UiKit.Surface2, track.Background);
        Assert.Same(UiKit.Edge2, track.BorderBrush);

        var thumb = Assert.IsType<Border>(built.NameScope.Find<Control>("SwitchThumb"));
        Assert.Equal(14.0, thumb.Width);
        Assert.Equal(14.0, thumb.Height);
        Assert.Equal(new CornerRadius(7), thumb.CornerRadius);
        Assert.Equal(2.0, thumb.Margin.Left);
        Assert.Same(UiKit.Text, thumb.Background);
        Assert.Same(thumb, track.Child);

        var presenter = Assert.IsType<ContentPresenter>(built.NameScope.Find<Control>("PART_ContentPresenter"));
        Assert.Equal(1, Grid.GetColumn(presenter));
        Assert.Equal(TextWrapping.Wrap, presenter.GetValue(TextBlock.TextWrappingProperty));
    }

    [Fact]
    public void Desktop_checkboxes_wire_switch_template_and_palette_states()
    {
        var ui = File.ReadAllText(T.RepoFile("src/KeylessHarness/Desktop/UiKit.cs"));
        Assert.Contains("(TemplatedControl.TemplateProperty, SwitchTemplate())", ui);
        Assert.Contains("Class(\":checked\").Template().OfType<Border>().Name(\"SwitchTrack\")", ui);
        Assert.Contains("Class(\":checked\").Template().OfType<Border>().Name(\"SwitchThumb\")", ui);
        Assert.Contains("(Layoutable.MarginProperty, new Thickness(18, 0, 0, 0)), (Border.BackgroundProperty, AccentInk)", ui);
        Assert.Contains("Class(\":checked\").Class(\":pointerover\").Template().OfType<Border>().Name(\"SwitchTrack\")", ui);
        Assert.Contains("Class(\":indeterminate\").Template().OfType<Border>().Name(\"SwitchThumb\")", ui);
        Assert.Contains("Class(\":disabled\")", ui);
        // Native control stays CheckBox, and no template Grid width override crushes labels.
        Assert.DoesNotContain("new ToggleSwitch", ui);
        Assert.DoesNotContain("OfType<CheckBox>().Template().OfType<Grid>()", ui);
    }

    [Fact]
    public void Web_settings_and_skill_checkboxes_render_as_switches_with_real_theme_vars()
    {
        var ui = File.ReadAllText(T.RepoFile("src/KeylessHarness/Web/ui.html"));
        Assert.Contains(".sh-body input[type=checkbox],.skill input[data-toggle]{appearance:none", ui);
        Assert.Contains("width:36px;height:20px", ui);
        Assert.Contains("background:var(--panel2)", ui);
        Assert.DoesNotContain("--edge2", ui);
        Assert.Contains(".sh-body input[type=checkbox]::after,.skill input[data-toggle]::after{content:\"\";position:absolute;left:2px;top:2px;width:14px;height:14px;border-radius:50%", ui);
        Assert.Contains(".sh-body input[type=checkbox]:checked,.skill input[data-toggle]:checked{background:var(--accent);border-color:var(--accent)}", ui);
        Assert.Contains(".sh-body input[type=checkbox]:checked::after,.skill input[data-toggle]:checked::after{transform:translateX(16px);background:var(--accent-ink)}", ui);
        Assert.Contains(":focus-visible{outline:2px solid var(--accent-line)", ui);
        Assert.Contains(":disabled{opacity:.55;cursor:default}", ui);
    }

    [Fact]
    public void Every_settings_checkbox_id_is_preserved()
    {
        var ui = File.ReadAllText(T.RepoFile("src/KeylessHarness/Web/ui.html"));
        foreach (var id in new[] { "s_full", "s_cc", "s_cw", "s_safe", "s_mem", "s_any", "s_lan", "s_remote", "s_th", "s_sys", "s_sys_accent", "s_autoupd", "insClaude" })
            Assert.Contains($"id=\"{id}\"", ui);
    }

    [Fact]
    public void Skill_toggles_keep_data_toggle_and_checked_binding()
    {
        var ui = File.ReadAllText(T.RepoFile("src/KeylessHarness/Web/ui.html"));
        Assert.Contains("input type=\"checkbox\" data-toggle=", ui);
        Assert.Contains("s.enabled ? ' checked' : ''", ui);
        Assert.Contains("const t = e.target.closest('[data-toggle]')", ui);
        Assert.Contains("app.SetSkillMode", File.ReadAllText(T.RepoFile("src/KeylessHarness/Desktop/Panels.cs")));
    }
}
