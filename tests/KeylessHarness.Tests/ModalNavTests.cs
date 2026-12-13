using System.Text.RegularExpressions;
using Avalonia.Controls;
using Avalonia.Input;
using KeylessHarness.Desktop;
using Xunit;

namespace KeylessHarness.Tests;

/// <summary>
/// B21 in the Desktop window: (1) the keyboard must not leak under an open sheet into the message box, and goes back cleanly when the sheet closes;
/// (2) Esc in a sub-screen steps back to its list, only a top view closes the sheet; (3) a file dragged over the window is accepted (DragOver).
/// The window needs the Avalonia platform and cannot be built here, so the decisions are checked on the helpers (ModalNav)
/// and the wiring is read from the sources.
/// </summary>
public class ModalNavTests
{
    static string Src(string rel) => File.ReadAllText(T.RepoFile("src/KeylessHarness/Desktop/" + rel));

    // ── Esc ──

    [Fact]
    public void Esc_with_no_panel_open_is_left_alone()
        => Assert.Equal(EscAction.None, ModalNav.Escape(null));

    [Fact]
    public void A_top_view_has_no_back_step_so_Esc_closes_the_sheet()
        => Assert.Equal(EscAction.Close, ModalNav.Escape(new PanelSpec { Title = "Settings" }));

    [Fact]
    public void A_sub_screen_steps_back_and_the_sheet_stays_open()
    {
        var calls = 0;
        var p = new PanelSpec { OnBack = () => { calls++; return true; } };
        Assert.Equal(EscAction.Back, ModalNav.Escape(p));
        Assert.Equal(1, calls);
    }

    [Fact]
    public void A_back_handler_that_has_nothing_to_go_back_to_lets_the_sheet_close()
        => Assert.Equal(EscAction.Close, ModalNav.Escape(new PanelSpec { OnBack = () => false }));

    [Fact]
    public void Esc_walks_back_one_step_at_a_time_and_closes_on_the_top_view()
    {
        var viewingFile = true; // Files: a file is open on top of its folder list
        var p = new PanelSpec { OnBack = () => { if (!viewingFile) return false; viewingFile = false; return true; } };
        Assert.Equal(EscAction.Back, ModalNav.Escape(p));  // file -> folder list
        Assert.Equal(EscAction.Close, ModalNav.Escape(p)); // the list is the top view
    }

    [Fact]
    public void A_failing_back_handler_does_not_trap_the_user()
    {
        Exception seen = null;
        var p = new PanelSpec { OnBack = () => throw new InvalidOperationException("boom") };
        Assert.Equal(EscAction.Close, ModalNav.Escape(p, e => seen = e));
        Assert.Equal("boom", seen?.Message);
        Assert.Equal(EscAction.Close, ModalNav.Escape(p)); // no error callback needed
    }

    // ── focus ──

    [Fact]
    public void Focus_goes_back_to_what_had_it_before_the_sheet_opened()
        => Assert.Equal("sidebar", ModalNav.RestoreTarget("sidebar", _ => true, "input"));

    [Fact]
    public void Focus_falls_back_to_the_message_box_when_that_control_is_gone_or_there_was_none()
    {
        Assert.Equal("input", ModalNav.RestoreTarget("sidebar", _ => false, "input"));
        Assert.Equal("input", ModalNav.RestoreTarget<string>(null, _ => throw new Exception("not asked about null"), "input"));
    }

    [Fact]
    public void A_control_outside_any_window_cannot_take_the_keyboard()
    {
        Assert.False(ModalNav.CanTakeFocus(null));
        Assert.False(ModalNav.CanTakeFocus(new Border { Focusable = true }));
    }

    [Fact]
    public void Within_tells_the_sheet_content_from_the_window_underneath()
    {
        var sheet = new Border();
        var inner = new StackPanel();
        var deep = new Border();
        inner.Children.Add(deep);
        sheet.Child = inner;
        var outside = new Border();

        Assert.True(ModalNav.Within(deep, sheet));
        Assert.True(ModalNav.Within(sheet, sheet));
        Assert.False(ModalNav.Within(outside, sheet));
        Assert.False(ModalNav.Within(null, sheet));
    }

    // ── drag over ──

    [Fact]
    public void A_dragged_file_is_a_copy_and_anything_else_is_refused()
    {
        Assert.Equal(DragDropEffects.Copy, ModalNav.DropEffects(true));
        Assert.Equal(DragDropEffects.None, ModalNav.DropEffects(false));
    }

    // ── wiring (read from the sources) ──

    [Fact]
    public void The_window_accepts_a_file_drag_over_it()
    {
        var src = Src("MainWindow.cs");
        Assert.Contains("AddHandler(DragDrop.DragOverEvent", src);
        Assert.Contains("e.DragEffects = ModalNav.DropEffects(e.Data.Contains(DataFormats.Files)); e.Handled = true;", src);
        Assert.Contains("AddHandler(DragDrop.DropEvent", src);
    }

    [Fact]
    public void Tab_stays_in_the_sheet_and_the_message_box_is_inert_while_it_is_open()
    {
        var src = Src("MainWindow.cs");
        Assert.Contains("KeyboardNavigation.SetTabNavigation(_overlay, KeyboardNavigationMode.Cycle)", src);
        Assert.Matches(@"void OnInputKey\(object sender, KeyEventArgs e\)\s*\{\s*if \(_panel != null\) return;", src);
    }

    [Fact]
    public void Only_zoom_keys_work_under_an_open_sheet()
    {
        var src = Src("MainWindow.cs");
        foreach (var key in new[] { "Key.Q)", "Key.F)", "Key.N)", "Key.OemComma)", "Key.J)" })
            Assert.Contains("!modal && ctrl && ", Regex.Match(src, @"else if \(!modal && ctrl[^\n]*" + Regex.Escape(key)).Value);
        Assert.DoesNotContain("else if (ctrl && e.Key == Key.F)", src);
        Assert.Contains("else if (ctrl && (e.Key == Key.OemPlus", src); // zoom is still allowed
    }

    [Fact]
    public void The_sheet_takes_the_keyboard_when_it_opens_and_gives_it_back_when_it_closes()
    {
        var src = Src("MainWindow.cs");
        Assert.Contains("_focusBeforePanel = FocusManager?.GetFocusedElement() as Control;", src);
        Assert.Contains("_sheet.Focus()", src);
        Assert.Contains("ModalNav.RestoreTarget<Control>(back, ModalNav.CanTakeFocus, _input).Focus();", src);
    }

    [Fact]
    public void Nothing_but_the_helper_and_the_close_path_focuses_the_message_box_directly()
    {
        var src = Src("MainWindow.cs");
        var direct = Regex.Matches(src, @"_input\.Focus\(\)").Count;
        Assert.Equal(1, direct); // FocusInput itself
        Assert.Contains("void FocusInput() { if (_panel == null) _input.Focus(); }", src);
        Assert.True(Regex.Matches(src, @"FocusInput\(\);").Count >= 8, "the composer's own focus calls go through FocusInput");
    }

    [Fact]
    public void Esc_asks_the_panel_to_step_back_before_closing_it()
    {
        var win = Src("MainWindow.cs");
        Assert.Contains("if (ModalNav.Escape(_panel, ex => CrashLog.Write(\"panel-back\", ex)) == EscAction.Close) ClosePanel();", win);

        var panels = Src("Panels.cs");
        Assert.Contains("public Func<bool> OnBack;", panels);
        Assert.Contains("OnBack = () => { if (backDir == null) return false;", panels);      // Files: file -> folder list
        Assert.Contains("OnBack = () => { if (!editing) return false;", panels);              // Skills: editor -> list
        Assert.Contains("OnBack = () => { if (!formHost.IsVisible) return false;", panels);   // Projects: form -> list
    }
}
