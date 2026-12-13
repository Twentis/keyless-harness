using Avalonia.Controls;
using KeylessHarness.Desktop;
using Xunit;

namespace KeylessHarness.Tests;

/// <summary>
/// Desktop panels threw "already has a visual parent" when they drew again: Connect (RenderRows: move, remove, rename, a new agent joins)
/// and Skills (List: after Cancel or Save in the editor). Both keep controls built once (the draft text boxes, the "Try it" box)
/// and put them into a container built anew on every render; Avalonia lets a control have one parent only.
/// The test project has no headless Avalonia platform, so the checks use controls that need none (panels, borders, text blocks)
/// and read the two render paths for the helper.
/// </summary>
public class PanelsRenderTests
{
    [Fact]
    public void Avalonia_refuses_a_second_parent_which_is_why_Free_exists()
    {
        var kept = new Border();
        var oldRow = new DockPanel();
        oldRow.Children.Add(kept);
        Assert.Throws<InvalidOperationException>(() => new DockPanel().Children.Add(kept));
    }

    [Fact]
    public void Free_takes_a_control_out_of_a_panel()
    {
        var kept = new Border();
        var oldRow = new DockPanel();
        oldRow.Children.Add(kept);
        var newRow = new DockPanel();
        newRow.Children.Add(Reparent.Free(kept));
        Assert.Empty(oldRow.Children);
        Assert.Same(newRow, kept.Parent);
    }

    [Fact]
    public void Free_takes_a_control_out_of_a_border_and_a_content_control()
    {
        var inBorder = new Border();
        var holder = new Border { Child = inBorder };
        Assert.Same(inBorder, Reparent.Free(inBorder));
        Assert.Null(holder.Child);
        new StackPanel().Children.Add(inBorder);

        var inContent = new Border();
        var cc = new ContentControl { Content = inContent };
        Reparent.Free(inContent);
        Assert.Null(cc.Content);
        new StackPanel().Children.Add(inContent);
    }

    [Fact]
    public void Free_leaves_a_control_without_a_parent_alone()
    {
        var c = new Border();
        Assert.Same(c, Reparent.Free(c));
        Assert.Null(Reparent.Free<Border>(null));
        new StackPanel().Children.Add(c);
    }

    [Fact]
    public void The_team_rows_can_be_drawn_again_and_again_with_the_same_text_boxes()
    {
        // RenderRows: rows.Children.Clear(), then a new DockPanel per draft row around the kept name and role controls
        var rows = new StackPanel();
        var draft = new List<(Border name, TextBlock role)>();
        for (int i = 0; i < 3; i++) draft.Add((new Border(), new TextBlock { Text = "role " + i }));
        for (int pass = 0; pass < 5; pass++)
        {
            rows.Children.Clear();
            foreach (var (n, r) in draft)
            {
                var d = new DockPanel();
                d.Children.Add(Reparent.Free(n));
                d.Children.Add(Reparent.Free(r));
                rows.Children.Add(d);
            }
            Assert.Equal(3, rows.Children.Count);
            Assert.All(rows.Children.Cast<DockPanel>(), d => Assert.Equal(2, d.Children.Count));
        }
        Assert.Equal("role 2", draft[2].role.Text);
        Assert.Same(rows.Children[2], draft[2].name.Parent);
    }

    [Fact]
    public void The_skills_list_can_be_drawn_again_and_again_with_the_same_try_it_controls()
    {
        // List: a new StackPanel per draw goes into the content, around the kept "Try it" box and its result panel; Edit swaps the content away
        var content = new ContentControl();
        var tryBox = new TextBlock { Text = "fix the test" };
        var tryOut = new WrapPanel();
        for (int pass = 0; pass < 5; pass++)
        {
            var sp = new StackPanel();
            sp.Children.Add(Reparent.Free(tryBox));
            sp.Children.Add(Reparent.Free(tryOut));
            content.Content = sp;
            if (pass % 2 == 1) content.Content = new StackPanel(); // the editor replaces the list, the old list still owns the kept controls
        }
        Assert.Equal("fix the test", tryBox.Text);
    }

    [Fact]
    public void Connect_and_Skills_free_the_kept_controls_before_reusing_them()
    {
        var src = File.ReadAllText(T.RepoFile("src/KeylessHarness/Desktop/Panels.cs"));
        Assert.Contains("var (_, n, r) = draft[i]; Reparent.Free(n); Reparent.Free(r);", src);
        Assert.Contains("sp.Children.Add(Reparent.Free(tryBox));", src);
        Assert.Contains("sp.Children.Add(Reparent.Free(tryOut));", src);
        Assert.DoesNotContain("sp.Children.Add(tryBox);", src);
        Assert.DoesNotContain("sp.Children.Add(tryOut);", src);
    }
}
