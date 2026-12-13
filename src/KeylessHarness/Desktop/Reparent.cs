using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.VisualTree;

namespace KeylessHarness.Desktop;

/// <summary>
/// Avalonia gives a control one parent. Some panels rebuild their rows on every render but keep a few controls built once
/// (the draft text boxes of the team list, the "Try it" box of Skills). Clearing the old container from its own parent does not empty it,
/// so adding the kept control to the new container throws InvalidOperationException ("already has a visual parent").
/// Free takes the control out of whatever holds it, so a render can repeat any number of times.
/// </summary>
public static class Reparent
{
    /// <summary>Detaches <paramref name="c"/> from its current parent (if any) and returns it, ready to be added elsewhere.</summary>
    public static T Free<T>(T c) where T : Control
    {
        if (c == null) return null;
        switch (c.Parent)
        {
            case Panel p:
                p.Children.Remove(c);
                break;
            case Decorator d when ReferenceEquals(d.Child, c):
                d.Child = null;
                break;
            case ContentControl cc when ReferenceEquals(cc.Content, c):
                cc.Content = null;
                break;
        }
        // a content control shows its content through a presenter in its template: the presenter is the visual parent
        if (c.GetVisualParent() is ContentPresenter pr && ReferenceEquals(pr.Content, c))
        {
            if (pr.TemplatedParent is ContentControl owner && ReferenceEquals(owner.Content, c)) owner.Content = null;
            else pr.Content = null;
        }
        return c;
    }
}
