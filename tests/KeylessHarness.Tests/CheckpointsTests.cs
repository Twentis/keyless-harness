using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using KeylessHarness.Desktop;
using Xunit;

namespace KeylessHarness.Tests;

/// <summary>
/// P-16 in the Desktop window: the user's own messages are checkpoints of the chat. A small pill in the top bar shows where the reader is ("2/5"),
/// Prev / Next and Alt+Up / Alt+Down walk through the messages, and a list jumps to any of them.
/// The window needs the Avalonia platform and cannot be built here, so the rules are checked on the plain-number model
/// (CheckpointMath, CheckpointList) and the wiring is read from the sources. They match the web UI, so both UIs behave the same.
/// </summary>
public class CheckpointsTests
{
    static string Src(string rel) => T.DesktopSrc(rel);
    static JsonObject Ru() => (JsonObject)JsonNode.Parse(File.ReadAllText(T.RepoFile("src/KeylessHarness/Resources/ru.json")))!;

    static CheckpointList<string> List(params string[] texts)
    {
        var l = new CheckpointList<string>();
        for (var i = 0; i < texts.Length; i++) l.Add(texts[i], 1000 + i, "c" + i);
        return l;
    }

    // -- the preview --

    [Theory]
    [InlineData("hello", "hello")]
    [InlineData("  hello   world  ", "hello world")]
    [InlineData("line one\nline two\r\n\r\n\tline three", "line one line two line three")]
    [InlineData("", "")]
    [InlineData("   \n\t ", "")]
    [InlineData(null, "")]
    public void A_preview_is_one_clean_line(string text, string want) => Assert.Equal(want, CheckpointMath.Preview(text));

    [Fact]
    public void A_text_of_64_characters_is_kept_whole_and_a_longer_one_is_cut_with_an_ellipsis()
    {
        var whole = new string('a', 64);
        Assert.Equal(whole, CheckpointMath.Preview(whole));
        var cut = CheckpointMath.Preview(new string('a', 65));
        Assert.Equal(64, cut.Length);
        Assert.Equal(new string('a', 63) + "\u2026", cut);
    }

    [Fact]
    public void The_size_of_the_preview_can_be_chosen()
    {
        Assert.Equal("abcd\u2026", CheckpointMath.Preview("abcdefghij", 5));
        Assert.Equal("abcde", CheckpointMath.Preview("abcde", 5));
        Assert.Equal(CheckpointMath.PreviewMax, 64);
    }

    [Fact]
    public void The_cut_leaves_no_space_before_the_ellipsis()
    {
        var text = new string('a', 62) + " " + new string('b', 10); // the 64th character would be that space
        Assert.Equal(new string('a', 62) + "\u2026", CheckpointMath.Preview(text));
    }

    [Fact]
    public void The_cut_never_splits_an_emoji_in_half()
    {
        var text = new string('a', 62) + "\U0001F600" + "tail";
        var preview = CheckpointMath.Preview(text);
        Assert.Equal(new string('a', 62) + "\u2026", preview);
        Assert.DoesNotContain(preview, c => char.IsSurrogate(c));
    }

    // -- the label and the arrows --

    [Theory]
    [InlineData(0, 5, "1/5")]
    [InlineData(2, 5, "3/5")]
    [InlineData(4, 5, "5/5")]
    [InlineData(-1, 5, "1/5")]
    [InlineData(9, 5, "5/5")]
    [InlineData(0, 1, "1/1")]
    [InlineData(0, 0, "")]
    [InlineData(3, 0, "")]
    public void The_label_is_the_one_based_position_and_the_count(int current, int count, string want) => Assert.Equal(want, CheckpointMath.Label(current, count));

    [Theory]
    [InlineData(0, 3, false, true)]
    [InlineData(1, 3, true, true)]
    [InlineData(2, 3, true, false)]
    [InlineData(0, 1, false, false)]
    [InlineData(-1, 0, false, false)]
    public void Prev_and_Next_are_off_at_the_ends(int current, int count, bool prev, bool next)
    {
        Assert.Equal(prev, CheckpointMath.CanPrev(current, count));
        Assert.Equal(next, CheckpointMath.CanNext(current, count));
    }

    [Theory]
    [InlineData(2, 5, 2)]
    [InlineData(-4, 5, 0)]
    [InlineData(99, 5, 4)]
    [InlineData(0, 0, -1)]
    public void An_index_is_kept_inside_the_list(int index, int count, int want) => Assert.Equal(want, CheckpointMath.Clamp(index, count));

    // -- which message the view is at --

    static readonly double[] Tops = { 0, 300, 700, 1200 };

    [Theory]
    [InlineData(0, 0)]
    [InlineData(100, 0)]
    [InlineData(243.9, 0)]
    [InlineData(244, 1)]    // a message counts as reached once its top is 56 px below the top of the view
    [InlineData(250, 1)]
    [InlineData(700, 2)]
    [InlineData(5000, 3)]
    [InlineData(-100, 0)]   // above the first message: the first
    public void The_view_is_at_the_last_message_whose_top_is_within_56_px_of_its_top(double viewTop, int want) => Assert.Equal(want, CheckpointMath.Active(Tops, viewTop));

    [Fact]
    public void With_no_messages_the_view_is_at_none_and_the_slack_can_be_chosen()
    {
        Assert.Equal(-1, CheckpointMath.Active(Array.Empty<double>(), 100));
        Assert.Equal(-1, CheckpointMath.Active(null, 100));
        Assert.Equal(0, CheckpointMath.Active(new double[] { 0, 10 }, 0, 0));
        Assert.Equal(1, CheckpointMath.Active(new double[] { 0, 10 }, 0, 20));
        Assert.Equal(56, CheckpointMath.ActiveSlack);
    }

    [Fact]
    public void A_message_without_a_place_on_screen_is_skipped()
    {
        Assert.Equal(2, CheckpointMath.Active(new[] { 0, double.NaN, 700 }, 800));
        Assert.Equal(0, CheckpointMath.Active(new[] { double.NaN, double.NaN }, 800));
    }

    // -- stepping --

    [Theory]
    [InlineData(2, -1, 5, 1)]
    [InlineData(2, 1, 5, 3)]
    [InlineData(0, -1, 5, 0)]
    [InlineData(4, 1, 5, 4)]
    [InlineData(-1, -1, 5, 3)]   // no current message: a step starts from the last one (as in the web UI)
    [InlineData(-1, 1, 5, 4)]
    [InlineData(9, -1, 5, 3)]
    [InlineData(0, 1, 0, -1)]
    public void A_step_moves_one_message_and_stops_at_the_ends(int current, int delta, int count, int want) => Assert.Equal(want, CheckpointMath.Step(current, delta, count));

    [Fact]
    public void A_step_passes_over_messages_the_view_cannot_show()
    {
        Func<int, bool> shown = k => k != 1 && k != 2; // the search hides the 2nd and the 3rd
        Assert.Equal(0, CheckpointMath.Step(3, -1, 5, shown));
        Assert.Equal(3, CheckpointMath.Step(0, 1, 5, shown));
        Assert.Equal(4, CheckpointMath.Step(3, 1, 5, shown));
    }

    [Fact]
    public void When_every_message_that_way_is_hidden_the_current_one_stays()
    {
        Assert.Equal(3, CheckpointMath.Step(3, -1, 5, k => k > 2));
        Assert.Equal(1, CheckpointMath.Step(1, 1, 5, k => k < 2));
    }

    // -- the list --

    [Fact]
    public void Messages_are_kept_in_order_with_a_clean_preview_and_the_time_they_were_sent()
    {
        var l = new CheckpointList<string>();
        var e = l.Add("first\n  line", 1700000000000L, "x");
        l.Add("second", 1700000060000L, "y");
        Assert.Equal(2, l.Count);
        Assert.Equal("first line", l.Items[0].Preview);
        Assert.Equal(1700000000000L, l.Items[0].At);
        Assert.Equal("x", l.Items[0].Tag);
        Assert.Same(e, l.Items[0]);
        Assert.Equal("second", l.Items[1].Preview);
    }

    [Fact]
    public void A_message_that_is_only_an_attachment_has_an_empty_preview_for_the_window_to_name()
    {
        var l = List("", "  \n ");
        Assert.All(l.Items, e => Assert.Equal("", e.Preview));
    }

    [Fact]
    public void An_empty_list_is_at_no_message_and_the_first_message_makes_it_the_current_one()
    {
        var l = new CheckpointList<string>();
        Assert.Equal(0, l.Count);
        Assert.Equal(-1, l.Current);
        l.Add("a", 1, "a");
        Assert.Equal(0, l.Current);
        l.Add("b", 2, "b");
        Assert.Equal(0, l.Current); // a new message does not move the view by itself
    }

    [Fact]
    public void Clearing_the_list_forgets_the_current_message_too()
    {
        var l = List("a", "b", "c");
        l.Select(2);
        l.Clear();
        Assert.Equal(0, l.Count);
        Assert.Equal(-1, l.Current);
    }

    [Fact]
    public void Select_keeps_the_index_inside_the_list()
    {
        var l = List("a", "b", "c");
        l.Select(99); Assert.Equal(2, l.Current);
        l.Select(-3); Assert.Equal(0, l.Current);
        l.Select(1); Assert.Equal(1, l.Current);
        new CheckpointList<string>().Select(4); // nothing to select: no error
    }

    [Fact]
    public void When_the_oldest_message_leaves_the_chat_the_current_one_stays_the_same_message()
    {
        var l = List("a", "b", "c", "d");
        l.Select(2); // c
        Assert.True(l.Remove("c0"));
        Assert.Equal(3, l.Count);
        Assert.Equal("b", l.Items[0].Preview);
        Assert.Equal(1, l.Current);
        Assert.Equal("c", l.Items[l.Current].Preview);
        Assert.False(l.Remove("nothing like it"));
        Assert.Equal(3, l.Count);
    }

    [Fact]
    public void Removing_the_current_message_leaves_the_view_at_its_neighbour_and_the_last_one_never_points_past_the_end()
    {
        var l = List("a", "b", "c");
        l.Select(2);
        l.Remove("c2");
        Assert.Equal(1, l.Current);
        l.Remove("c0");
        l.Remove("c1");
        Assert.Equal(0, l.Count);
        Assert.Equal(-1, l.Current);
    }

    [Fact]
    public void The_scroll_moves_the_current_message_and_says_so_only_when_it_changed()
    {
        var l = List("a", "b", "c", "d");
        Assert.False(l.Sync(Tops, 0));
        Assert.Equal(0, l.Current);
        Assert.True(l.Sync(Tops, 250));
        Assert.Equal(1, l.Current);
        Assert.False(l.Sync(Tops, 260));
        Assert.True(l.Sync(Tops, 5000));
        Assert.Equal(3, l.Current);
        Assert.True(l.Sync(Tops, 0));
        Assert.Equal(0, l.Current);
    }

    [Fact]
    public void An_empty_list_stays_at_no_message_when_the_view_scrolls()
    {
        var l = new CheckpointList<string>();
        Assert.False(l.Sync(Array.Empty<double>(), 300));
        Assert.Equal(-1, l.Current);
    }

    [Fact]
    public void After_a_jump_a_neighbour_within_the_slack_does_not_take_over_so_Prev_cannot_get_stuck()
    {
        var close = new double[] { 0, 30, 400 }; // two short messages in a row: the 2nd is 30 px below the 1st
        var plain = List("a", "b", "c");
        Assert.True(plain.Sync(close, 0)); // by position alone the view at the 1st message is "at" the 2nd
        Assert.Equal(1, plain.Current);

        var l = List("a", "b", "c");
        l.Select(2);
        l.Jump(0, 0);
        Assert.Equal(0, l.Current);
        Assert.False(l.Sync(close, 0)); // the scroll the jump itself caused
        Assert.Equal(0, l.Current);
        Assert.False(l.Sync(close, 1.5)); // a pixel or two of rounding
        Assert.Equal(0, l.Current);
    }

    [Fact]
    public void Scrolling_by_hand_after_a_jump_lets_the_position_decide_again()
    {
        var close = new double[] { 0, 30, 400 };
        var l = List("a", "b", "c");
        l.Jump(0, 0);
        Assert.True(l.Sync(close, 10)); // moved by 10 px: not the jump any more
        Assert.Equal(1, l.Current);
        Assert.False(l.Sync(close, 0)); // and the jump is forgotten: position decides (still the 2nd)
        Assert.Equal(1, l.Current);
    }

    [Fact]
    public void A_jump_that_the_view_cannot_fully_make_is_remembered_at_where_it_landed()
    {
        // the last message is near the end of the chat: the view cannot scroll it to the top, it lands at 380
        var tops = new double[] { 0, 300, 450 };
        var l = List("a", "b", "c");
        l.Jump(2, 380);
        Assert.Equal(2, l.Current);
        Assert.False(l.Sync(tops, 380));
        Assert.Equal(2, l.Current);
    }

    [Fact]
    public void The_jump_follows_its_message_when_older_ones_leave_the_chat()
    {
        var tops = new double[] { 100, 110 }; // b and c, after a has been dropped
        var l = List("a", "b", "c");
        l.Jump(1, 100); // b
        l.Remove("c0");
        Assert.Equal(0, l.Current);
        Assert.False(l.Sync(tops, 100)); // still b, although c is within the slack
        Assert.Equal(0, l.Current);
    }

    [Fact]
    public void Jumping_in_an_empty_list_does_nothing()
    {
        var l = new CheckpointList<string>();
        l.Jump(3, 10);
        Assert.Equal(-1, l.Current);
    }

    // -- what the feed hands to the list --

    [Fact]
    public void Only_a_message_of_the_user_is_a_checkpoint()
    {
        var u = Feed.UserCheckpoint(new JsonObject { ["type"] = "user", ["text"] = "hello\nworld", ["at"] = 1700000000000L });
        Assert.NotNull(u);
        Assert.Equal("hello\nworld", u.Value.text); // as written: the list makes the one-line preview
        Assert.Equal(1700000000000L, u.Value.at);
        foreach (var type in new[] { "agent", "team", "thought", "system", "command", "question", "board", "" })
            Assert.Null(Feed.UserCheckpoint(new JsonObject { ["type"] = type, ["text"] = "x" }));
        Assert.Null(Feed.UserCheckpoint(new JsonObject { ["text"] = "no type" }));
        Assert.Null(Feed.UserCheckpoint(null));
    }

    [Fact]
    public void A_message_without_text_or_time_still_counts_and_is_dated_now()
    {
        var u = Feed.UserCheckpoint(new JsonObject { ["type"] = "user" });
        Assert.NotNull(u);
        Assert.Equal("", u.Value.text);
        Assert.InRange(u.Value.at, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - 60_000, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + 60_000);
    }

    // -- the wiring, read from the sources --

    [Fact]
    public void The_model_knows_nothing_about_the_screen()
    {
        var src = Src("Checkpoints.cs");
        Assert.DoesNotContain("using Avalonia", src);
        Assert.DoesNotContain("Dispatcher", src);
        Assert.DoesNotContain("Loc.", src);
    }

    [Fact]
    public void The_window_registers_the_control_of_every_user_message_and_forgets_it_with_the_feed()
    {
        Assert.Contains("public static (string text, long at)? UserCheckpoint(JsonObject ev)", Src("Feed.cs"));
        var mw = Src("MainWindow.cs");
        Assert.Contains("readonly CheckpointList<Control> _checkpoints = new();", mw);
        Assert.Contains("var cp = Feed.UserCheckpoint(ev);", mw);
        Assert.Contains("_checkpoints.Add(cp.Value.text, cp.Value.at, ctrl);", mw);
        // the oldest messages are dropped from the feed: their checkpoints go with them
        Assert.Contains("var oldest = _items[0].Item1; _feed.Children.RemoveAt(0); _items.RemoveAt(0); _checkpoints.Remove(oldest);", mw);
        // a new chat is replayed: the old checkpoints are cleared before the new ones come in, and the pill is brought up to date after
        Assert.Matches(@"void Replay\(List<JsonObject> list\)\s*\{[^}]*_feed\.Children\.Clear\(\);[^}]*_checkpoints\.Clear\(\);", mw);
        Assert.Matches(@"_checkpoints\.Select\(_checkpoints\.Count - 1\);[^}]*UpdateCheckpointNav\(\);[^}]*ScrollToEnd\(true\);", mw);
    }

    [Fact]
    public void P52_the_navigator_is_a_column_left_of_the_chat_not_in_the_top_bar_and_stays_hidden_while_there_are_no_messages()
    {
        var mw = Src("MainWindow.cs");
        Assert.Contains("var topRight = FlexRow(_searchBox, searchBtn, liveBtn, more, _hostedPills", mw);
        Assert.Contains("Math.Min(TopBarLeftReservation, e.NewSize.Width * 0.35)", mw);
        Assert.DoesNotContain("Row(_cpNav", mw);
        Assert.Contains("feedArea.Children.Add(_cpNav);", mw);
        Assert.Contains("var alignedBottom = new Grid { ColumnDefinitions = new ColumnDefinitions(\"Auto,*\") }", mw);
        Assert.Contains("var alignedBanner = new Grid { ColumnDefinitions = new ColumnDefinitions(\"Auto,*\") }", mw);
        Assert.Contains("IsVisible = false, Background = Brushes.Transparent, Width = CheckpointColumnWidth,", mw);
        Assert.Contains("_cpNav.IsVisible = n > 0;", mw);
        Assert.Contains("_composerRail.IsVisible = n > 0;", mw);
        Assert.Contains("_bannerRail.IsVisible = n > 0;", mw);
        Assert.Contains("_cpLabel.Text = CheckpointMath.Label(cur, n);", mw);
        Assert.Contains("_cpPrev.IsEnabled = CheckpointMath.CanPrev(cur, n);", mw);
        Assert.Contains("_cpNext.IsEnabled = CheckpointMath.CanNext(cur, n);", mw);
    }

    [Fact]
    public void The_texts_of_the_navigator_are_the_ones_ru_json_already_translates()
    {
        var mw = Src("MainWindow.cs");
        var ru = Ru();
        foreach (var key in new[] { "Previous checkpoint (Alt+Up)", "Next checkpoint (Alt+Down)", "User message checkpoints", "(attachment)" })
        {
            Assert.Contains("\"" + key + "\"", mw);
            Assert.True(ru.ContainsKey(key), $"Missing ru.json key: {key}");
        }
    }

    [Fact]
    public void What_the_user_wrote_never_goes_through_the_translation()
    {
        var mw = Src("MainWindow.cs");
        Assert.Contains("Raw(cp.Preview, 12.5, Text)", mw);
        Assert.DoesNotMatch(@"(?<![A-Za-z0-9_.])T\(cp\.", mw);
        Assert.Contains("T(\"(attachment)\", 12.5, Text3)", mw); // the name of an empty message is program text
        Assert.Contains("_cpLabel = Raw(\"\",", mw);
    }

    [Fact]
    public void Scrolling_is_followed_once_per_idle_moment_not_once_per_event()
    {
        var mw = Src("MainWindow.cs");
        // P-51 runs the cheap jump-button check on the same event; the checkpoint sync itself stays queued once per idle moment
        Assert.Contains("_feedScroll.ScrollChanged += (_, _) => { QueueCheckpointSync(); SyncJumpBottom(); };", mw);
        Assert.Matches(@"void QueueCheckpointSync\(\)\s*\{\s*if \(_cpPosted \|\| _checkpoints\.Count == 0\) return;\s*_cpPosted = true;\s*Dispatcher\.UIThread\.Post\(\(\) => \{ _cpPosted = false; Safe\(SyncCheckpoints\); \}, DispatcherPriority\.Background\);", mw);
        Assert.Contains("_checkpoints.Sync(tops, _feedScroll.Offset.Y)", mw);
    }

    [Fact]
    public void A_jump_leaves_the_end_of_the_chat_and_records_where_the_view_really_landed()
    {
        var mw = Src("MainWindow.cs");
        Assert.Contains("_scrollTimer.Stop(); _scrollPending = false; // the reader left the end of the chat", mw);
        Assert.Contains("_feedScroll.Offset = new Vector(_feedScroll.Offset.X, Math.Clamp(y - CheckpointGap, 0, max));", mw);
        Assert.Contains("_checkpoints.Jump(i, _feedScroll.Offset.Y);", mw);
        Assert.Contains("ctrl.TranslatePoint(new Point(0, 0), _feedScroll)", mw);
    }

    [Fact]
    public void Alt_Up_and_Alt_Down_work_over_the_message_box_but_not_under_a_sheet_or_with_other_modifiers()
    {
        var mw = Src("MainWindow.cs");
        Assert.Contains("AddHandler(KeyDownEvent, (_, e) => Safe(() => OnCheckpointKey(e)), RoutingStrategies.Tunnel);", mw);
        var body = Regex.Match(mw, @"void OnCheckpointKey\(KeyEventArgs e\)\s*\{(?<b>.*?)\n    \}", RegexOptions.Singleline).Groups["b"].Value;
        Assert.False(string.IsNullOrEmpty(body));
        Assert.Contains("Key.Up", body);
        Assert.Contains("Key.Down", body);
        Assert.Contains("(KeyModifiers.Alt | KeyModifiers.Control | KeyModifiers.Shift | KeyModifiers.Meta)) != KeyModifiers.Alt", body);
        Assert.Contains("if (_panel != null || _checkpoints.Count == 0) return;", body);
        Assert.Contains("StepCheckpoint(e.Key == Key.Up ? -1 : 1);", body);
        Assert.True(body.IndexOf("_panel != null", StringComparison.Ordinal) < body.IndexOf("e.Handled = true", StringComparison.Ordinal), "a key under a sheet is left alone");
    }

    [Fact]
    public void Stepping_skips_what_the_search_hides_and_the_flash_timer_stops_with_the_window()
    {
        var mw = Src("MainWindow.cs");
        Assert.Contains("CheckpointMath.Step(cur, delta, n, k => !double.IsNaN(CheckpointTop(_checkpoints.Items[k].Tag)))", mw);
        Assert.Contains("if (!ctrl.IsVisible || ctrl.Parent == null) return double.NaN;", mw);
        Assert.Matches(@"\n\s+Closed \+= \(_, _\) =>\s*\{[^}]*_cpFlashTimer\.Stop\(\);", mw);
        Assert.Contains("_cpFlashTimer.Tick += (_, _) => Safe(EndCheckpointFlash);", mw);
    }

    [Fact]
    public void The_list_jumps_to_the_message_that_was_clicked()
    {
        var mw = Src("MainWindow.cs");
        Assert.Contains("cpMid.PointerPressed +=", mw);
        Assert.Contains("Safe(ShowCheckpointList)", mw);
        Assert.Contains("() => { fly?.Hide(); JumpToCheckpoint(at); }", mw);
        Assert.Contains("fly.ShowAt(_cpNav);", mw);
        Assert.Contains("Raw(\"#\" + (index + 1), 11, Text3)", mw);
    }

    [Fact]
    public void Nothing_here_touches_what_other_work_owns()
    {
        // P-16 is the window only: the shared UI kit, the web UI and the translations are other people's files
        var kit = Src("UiKit.cs");
        Assert.DoesNotContain("Checkpoint", kit);
        Assert.DoesNotContain("Checkpoint", Src("Panels.cs"));
    }
}
