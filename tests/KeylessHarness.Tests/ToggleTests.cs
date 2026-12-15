using Avalonia;
using Avalonia.Animation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Layout;
using Avalonia.Media;
using KeylessHarness.Desktop;
using Xunit;

namespace KeylessHarness.Tests;

/// <summary>
/// P-20 / B25: native boolean semantics stay CheckBox/checkbox, the presentation is a 36x20 switch.
/// B25 pinned two things that used to be wrong: the thumb never slid (local values inside the template
/// outrank the :checked style setters) and the switch sat on the left of the label instead of the right edge.
/// </summary>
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
        // label takes the free space, the switch gets its own fixed cell on the right
        Assert.True(root.ColumnDefinitions[0].Width.IsStar);
        Assert.True(root.ColumnDefinitions[1].Width.IsAuto);

        var track = Assert.IsType<Border>(built.NameScope.Find<Control>("SwitchTrack"));
        Assert.Equal(36.0, track.Width);
        Assert.Equal(20.0, track.Height);
        Assert.Equal(new CornerRadius(10), track.CornerRadius);
        Assert.Equal(1, Grid.GetColumn(track));
        Assert.Equal(HorizontalAlignment.Right, track.HorizontalAlignment);

        var thumb = Assert.IsType<Border>(built.NameScope.Find<Control>("SwitchThumb"));
        Assert.Equal(14.0, thumb.Width);
        Assert.Equal(14.0, thumb.Height);
        Assert.Equal(new CornerRadius(7), thumb.CornerRadius);
        Assert.Same(thumb, track.Child);

        var presenter = Assert.IsType<ContentPresenter>(built.NameScope.Find<Control>("PART_ContentPresenter"));
        Assert.Equal(0, Grid.GetColumn(presenter));
        Assert.Equal(HorizontalAlignment.Left, presenter.HorizontalAlignment);
        Assert.Equal(TextWrapping.Wrap, presenter.GetValue(TextBlock.TextWrappingProperty));
    }

    [Fact]
    public void Desktop_template_leaves_the_animated_values_to_the_styles()
    {
        var cb = new CheckBox { Content = "Long-term memory for the agent" };
        var built = UiKit.SwitchTemplate().Build(cb)!;
        var track = Assert.IsType<Border>(built.NameScope.Find<Control>("SwitchTrack"));
        var thumb = Assert.IsType<Border>(built.NameScope.Find<Control>("SwitchThumb"));

        // A local value set here would outrank the :checked style setter and freeze the thumb (the B25 bug).
        Assert.Null(track.Background);
        Assert.Null(track.BorderBrush);
        Assert.Null(thumb.Background);
        Assert.Equal(new Thickness(0), thumb.Margin);
    }

    [Fact]
    public void Desktop_thumb_has_transitions_so_the_switch_animates()
    {
        var cb = new CheckBox();
        var built = UiKit.SwitchTemplate().Build(cb)!;
        var thumb = Assert.IsType<Border>(built.NameScope.Find<Control>("SwitchThumb"));

        var transitions = Assert.IsAssignableFrom<IEnumerable<ITransition>>(thumb.Transitions);
        var list = transitions.ToList();
        var slide = Assert.IsType<ThicknessTransition>(list.First(t => t is ThicknessTransition));
        Assert.Equal(Layoutable.MarginProperty, slide.Property);
        Assert.True(slide.Duration > TimeSpan.Zero, "the thumb slide needs a duration");
        Assert.NotNull(slide.Easing);
        var colour = Assert.IsType<BrushTransition>(list.First(t => t is BrushTransition));
        Assert.Equal(Border.BackgroundProperty, colour.Property);
    }

    [Fact]
    public void Desktop_checkboxes_wire_switch_template_and_palette_states()
    {
        var ui = File.ReadAllText(T.RepoFile("src/KeylessHarness/Desktop/UiKit.cs"));
        Assert.Contains("(TemplatedControl.TemplateProperty, SwitchTemplate())", ui);
        // base state lives in styles, not in the template
        Assert.Contains("Add(x => x.OfType<CheckBox>().Template().OfType<Border>().Name(\"SwitchTrack\"),\n            (Border.BackgroundProperty, Surface2), (Border.BorderBrushProperty, Edge2));", ui);
        Assert.Contains("Add(x => x.OfType<CheckBox>().Template().OfType<Border>().Name(\"SwitchThumb\"),\n            (Layoutable.MarginProperty, new Thickness(2, 0, 0, 0)), (Border.BackgroundProperty, Text));", ui);
        // the row stretches, so the switch lands on the right edge
        Assert.Contains("(Layoutable.HorizontalAlignmentProperty, HorizontalAlignment.Stretch)", ui);
        Assert.Contains("(TemplatedControl.PaddingProperty, new Thickness(0, 0, 12, 0))", ui);
        // checked state: the style moves the thumb by 16 px and repaints the track
        Assert.Contains("Class(\":checked\").Template().OfType<Border>().Name(\"SwitchTrack\")", ui);
        Assert.Contains("Class(\":checked\").Template().OfType<Border>().Name(\"SwitchThumb\"),\n            (Layoutable.MarginProperty, new Thickness(18, 0, 0, 0)), (Border.BackgroundProperty, AccentInk)", ui);
        Assert.Contains("Class(\":checked\").Class(\":pointerover\").Template().OfType<Border>().Name(\"SwitchTrack\")", ui);
        Assert.Contains("Class(\":indeterminate\").Template().OfType<Border>().Name(\"SwitchThumb\")", ui);
        Assert.Contains("Class(\":disabled\")", ui);
        // Native control stays CheckBox, no extra control library.
        Assert.DoesNotContain("new ToggleSwitch", ui);
    }

    [Fact]
    public void Web_settings_and_skill_checkboxes_render_as_switches_with_real_theme_vars()
    {
        var ui = File.ReadAllText(T.RepoFile("src/KeylessHarness/Web/ui.html"));
        Assert.Contains(".sh-body input[type=checkbox],.skill input[data-toggle]{appearance:none", ui);
        Assert.Contains("width:36px;height:20px", ui);
        Assert.Contains("background:var(--panel2)", ui);
        Assert.Contains(".sh-body input[type=checkbox]::after,.skill input[data-toggle]::after{content:\"\";position:absolute;left:2px;top:2px;width:14px;height:14px;border-radius:50%", ui);
        Assert.Contains(".sh-body input[type=checkbox]:checked,.skill input[data-toggle]:checked{background:var(--accent);border-color:var(--accent)}", ui);
        Assert.Contains(".sh-body input[type=checkbox]:checked::after,.skill input[data-toggle]:checked::after{transform:translateX(16px);background:var(--accent-ink)}", ui);
        Assert.Contains(":focus-visible{outline:2px solid var(--accent-line)", ui);
        Assert.Contains(":disabled{opacity:.55;cursor:default}", ui);
    }

    [Fact]
    public void Web_rows_keep_the_label_left_and_the_switch_right_like_the_desktop_template()
    {
        var ui = File.ReadAllText(T.RepoFile("src/KeylessHarness/Web/ui.html"));
        // the desktop template mirrors this rule: label takes the space, switch on the far right
        Assert.Contains(".row{display:flex;justify-content:space-between;align-items:center;", ui);
        var desktop = File.ReadAllText(T.RepoFile("src/KeylessHarness/Desktop/UiKit.cs"));
        Assert.Contains("new ColumnDefinitions(\"*,Auto\")", desktop);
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
