namespace KeylessHarness.Desktop;

/// <summary>
/// Small strings of the desktop UI that are put together from a value and a word ("→ all", " · 12 s", "MCP · Strict").
/// Each goes through <see cref="Loc"/> in one place, so no call site builds an English string by hand and forgets the translation.
/// Free of Avalonia, so it can be tested without a window.
/// </summary>
public static class UiText
{
    /// <summary>The elapsed-time suffix of the live line and the terminal header: " · 12 s".</summary>
    public static string Elapsed(long seconds) => Loc.F(" · {0} s", seconds);

    /// <summary>The Code Mode badge next to the composer: "MCP · Strict", "MCP · Hybrid" or plain "MCP".</summary>
    public static string CodeModeBadge(string mode) => Loc.T(mode == "strict" ? "MCP · Strict" : mode == "hybrid" ? "MCP · Hybrid" : "MCP");

    /// <summary>The value in the "Code Mode:" chip: off, hybrid or strict.</summary>
    public static string CodeModeValue(string mode) => Loc.T(mode);

    /// <summary>
    /// The target button of the composer. No target is the lead (named when the team has told us its name);
    /// "all" is everyone; anything else is an agent's name and stays as it is.
    /// </summary>
    public static string Target(string target, string lead) =>
        "→ " + (target == null ? (string.IsNullOrEmpty(lead) ? Loc.T("lead") : lead) : target == "all" ? Loc.T("all") : target);

    /// <summary>A file verb as the server writes it ("created", "edited", "restored"), in the user's language.</summary>
    public static string Verb(string verb) => Loc.T(verb);

    /// <summary>The same verb as a card title: "Created". The dictionary holds the capitalised form as a key of its own.</summary>
    public static string VerbTitle(string verb) => string.IsNullOrEmpty(verb) ? "" : Loc.T(char.ToUpperInvariant(verb[0]) + verb[1..]);

    /// <summary>
    /// What happened to a board item: "added", "took" (or <paramref name="claimed"/>), "removed", else "→ status".
    /// The status is translated on its own, so "→ done" does not have to be a dictionary key.
    /// </summary>
    public static string BoardAction(string action, string status, string claimed = "took") => action switch
    {
        "add" => Loc.T("added"),
        "claim" => Loc.T(claimed),
        "remove" => Loc.T("removed"),
        _ => "→ " + Loc.T(status),
    };
}
