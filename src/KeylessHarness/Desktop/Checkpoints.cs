using System.Text;

namespace KeylessHarness.Desktop;

/// <summary>
/// P-16: the arithmetic of the user-message navigator in the chat header (the "2/5" pill, Alt+Up / Alt+Down).
/// There is no Avalonia in here, so every rule is checked on plain numbers; the window only turns control positions into numbers.
/// The rules are the ones of the web UI (ui.html, "user-message checkpoints"), so both UIs behave the same.
/// </summary>
public static class CheckpointMath
{
    /// <summary>A preview is one line of at most this many characters (the last one is the ellipsis when the text was cut).</summary>
    public const int PreviewMax = 64;

    /// <summary>A message counts as reached once its top is within this many pixels below the top of the view.</summary>
    public const double ActiveSlack = 56;

    /// <summary>
    /// The message on one clean line: every run of white space (new lines, tabs) becomes one space, the ends are trimmed
    /// and a long text is cut with an ellipsis. Empty when there is no text (the window then shows "(attachment)").
    /// </summary>
    public static string Preview(string text, int max = PreviewMax)
    {
        var sb = new StringBuilder();
        var gap = false;
        foreach (var ch in text ?? "")
        {
            if (char.IsWhiteSpace(ch)) { gap = sb.Length > 0; continue; }
            if (gap) { sb.Append(' '); gap = false; }
            sb.Append(ch);
        }
        if (max < 2) max = 2;
        if (sb.Length <= max) return sb.ToString();
        var cut = max - 1;
        if (char.IsHighSurrogate(sb[cut - 1])) cut--; // never half of an emoji
        return sb.ToString(0, cut).TrimEnd() + "\u2026";
    }

    /// <summary>"2/5": the 1-based position of the current message among all of them; empty when there are none.</summary>
    public static string Label(int current, int count) => count <= 0 ? "" : $"{Math.Clamp(current, 0, count - 1) + 1}/{count}";

    /// <summary>The index kept inside the list; -1 when the list is empty.</summary>
    public static int Clamp(int index, int count) => count <= 0 ? -1 : Math.Clamp(index, 0, count - 1);

    public static bool CanPrev(int current, int count) => count > 0 && current > 0;

    public static bool CanNext(int current, int count) => count > 0 && current < count - 1;

    /// <summary>
    /// The message <paramref name="delta"/> steps from <paramref name="current"/> (-1 = the one before), never outside the list.
    /// With no current message (-1) a step starts from the last one. Messages the view cannot show (hidden by the search)
    /// are passed over in the direction of the step; when there is none that way, the current message stays.
    /// </summary>
    public static int Step(int current, int delta, int count, Func<int, bool> usable = null)
    {
        if (count <= 0) return -1;
        var from = current < 0 ? count - 1 : Math.Min(current, count - 1);
        var target = Math.Clamp(from + delta, 0, count - 1);
        if (usable == null || usable(target)) return target;
        var dir = Math.Sign(delta);
        if (dir == 0) return from;
        for (var i = target + dir; i >= 0 && i < count; i += dir)
            if (usable(i)) return i;
        return from;
    }

    /// <summary>
    /// The message the view is at: the last one whose top is at most <paramref name="slack"/> below the top of the view
    /// (tops are in the same units as <paramref name="viewTop"/>, oldest first; NaN marks a message that has no position and is skipped).
    /// The first one when none is that high; -1 when there are no messages.
    /// </summary>
    public static int Active(IReadOnlyList<double> tops, double viewTop, double slack = ActiveSlack)
    {
        if (tops == null || tops.Count == 0) return -1;
        var found = 0;
        for (var i = 0; i < tops.Count; i++)
            if (tops[i] <= viewTop + slack) found = i;
        return found;
    }
}

/// <summary>
/// The user messages of the open chat, oldest first, and which of them the view is at. <typeparamref name="T"/> is whatever
/// the window needs to find a message again (its control), so the list itself knows nothing about the screen.
/// </summary>
public sealed class CheckpointList<T>
{
    /// <summary>One user message: its one-line preview (empty when it is only an attachment), when it was sent (ms since 1970) and the window's handle for it.</summary>
    public sealed record Entry(string Preview, long At, T Tag);

    /// <summary>The view after a jump may differ from the target by a pixel or two (rounding); farther than this it was scrolled by hand.</summary>
    public const double PinTolerance = 2;

    readonly List<Entry> _items = new();
    int _pin = -1;
    double _pinOffset;

    public IReadOnlyList<Entry> Items => _items;

    public int Count => _items.Count;

    /// <summary>The message the view is at (0-based); -1 when there are none.</summary>
    public int Current { get; private set; } = -1;

    /// <summary>A message was sent (or replayed): it goes last. Its number is its place in the list, so numbers follow the list when old ones are dropped.</summary>
    public Entry Add(string text, long at, T tag)
    {
        var e = new Entry(CheckpointMath.Preview(text), at, tag);
        _items.Add(e);
        if (Current < 0) Current = 0;
        return e;
    }

    public void Clear()
    {
        _items.Clear();
        Current = -1;
        _pin = -1;
    }

    /// <summary>The oldest messages leave the chat: drop the one that belongs to <paramref name="tag"/> and keep "current" on the same message.</summary>
    public bool Remove(T tag)
    {
        var i = _items.FindIndex(e => EqualityComparer<T>.Default.Equals(e.Tag, tag));
        if (i < 0) return false;
        _items.RemoveAt(i);
        if (i < Current) Current--;
        else if (i == Current) Current = Math.Min(Current, _items.Count - 1);
        if (i < _pin) _pin--;
        else if (i == _pin) _pin = -1;
        return true;
    }

    /// <summary>The view is at this message (the index is clamped).</summary>
    public void Select(int index)
    {
        Current = CheckpointMath.Clamp(index, _items.Count);
        _pin = -1;
    }

    /// <summary>
    /// The window jumped to this message and the view now starts at <paramref name="landedAt"/>. The scroll that follows must not make a neighbour
    /// that sits within the slack "current" (two short messages in a row would trap the navigator): the message stays current until the view moves.
    /// </summary>
    public void Jump(int index, double landedAt)
    {
        Select(index);
        if (Current < 0) return;
        _pin = Current;
        _pinOffset = landedAt;
    }

    /// <summary>The view scrolled (or the content changed): work out again which message it is at. True when that is another message than before.</summary>
    public bool Sync(IReadOnlyList<double> tops, double viewTop, double slack = CheckpointMath.ActiveSlack)
    {
        int next;
        if (_pin >= 0 && _pin < _items.Count && Math.Abs(viewTop - _pinOffset) < PinTolerance) next = _pin;
        else { _pin = -1; next = CheckpointMath.Active(tops, viewTop, slack); }
        next = CheckpointMath.Clamp(next, _items.Count);
        var changed = next != Current;
        Current = next;
        return changed;
    }
}
