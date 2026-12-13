using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;

namespace KeylessHarness.Desktop;

/// <summary>What Esc does in an open panel.</summary>
public enum EscAction
{
    /// <summary>No panel is open.</summary>
    None,
    /// <summary>The panel stepped back to its list or parent view (it stays open).</summary>
    Back,
    /// <summary>The panel is on its top view: close the sheet.</summary>
    Close,
}

/// <summary>
/// Keyboard rules of the modal sheet (B21). The window itself needs the Avalonia platform and cannot be built in a test,
/// so the decisions live here as small helpers.
/// </summary>
public static class ModalNav
{
    /// <summary>
    /// Esc in an open panel: a sub-screen (a file, a skill being edited, a project form) steps back first via <see cref="PanelSpec.OnBack"/>;
    /// only a top view closes the sheet. A failing back handler must not trap the user: the sheet closes then.
    /// </summary>
    public static EscAction Escape(PanelSpec panel, Action<Exception> onError = null)
    {
        if (panel == null) return EscAction.None;
        try { if (panel.OnBack != null && panel.OnBack()) return EscAction.Back; }
        catch (Exception e) { onError?.Invoke(e); }
        return EscAction.Close;
    }

    /// <summary>Where the keyboard goes when the sheet closes: back to what had focus before it opened if that can still take it, else the fallback (the message box).</summary>
    public static T RestoreTarget<T>(T saved, Func<T, bool> usable, T fallback) where T : class
        => saved != null && usable(saved) ? saved : fallback;

    /// <summary>A control that can take the keyboard now: still in the window, shown, enabled and focusable.</summary>
    public static bool CanTakeFocus(Control c)
        => c != null && c.Focusable && c.IsEffectivelyEnabled && c.IsEffectivelyVisible && c.GetVisualRoot() != null;

    /// <summary>True when <paramref name="v"/> is <paramref name="ancestor"/> or lies inside it.</summary>
    public static bool Within(Avalonia.Visual v, Avalonia.Visual ancestor)
        => v != null && ancestor != null && v.GetSelfAndVisualAncestors().Contains(ancestor);

    /// <summary>What a drag over the window offers: files are copied in (the cursor shows it can be dropped), anything else is refused.</summary>
    public static DragDropEffects DropEffects(bool hasFiles) => hasFiles ? DragDropEffects.Copy : DragDropEffects.None;
}
