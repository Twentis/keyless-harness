using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using KeylessHarness.Core;
using static KeylessHarness.Desktop.UiKit;
using static KeylessHarness.Desktop.RawText;

namespace KeylessHarness.Desktop;

/// <summary>What a panel shows inside the main window's overlay.</summary>
public sealed class PanelSpec
{
    public string Title;
    public double Width = 600;
    public Control Body;
    public Control Footer;
    public Action OnClosed;
    /// <summary>Esc while the panel is open: a sub-screen steps back to its list or parent view and returns true; false (or no handler) means the top view, and Esc closes the sheet.</summary>
    public Func<bool> OnBack;
}

public interface IPanelHost
{
    void Toast(string text);
    void ClosePanel();
    void OpenPanel(PanelSpec spec);
    TopLevel Top { get; }
}

/// <summary>All calls into the program core go through its event loop, never block the UI thread.</summary>
public static class Core
{
    public static Task<T> Get<T>(Func<T> f) => KeylessHarness.App.Loop.InvokeAsync(() => Task.FromResult(f()));
    public static Task Do(Action f) => KeylessHarness.App.Loop.InvokeAsync(() => { f(); return Task.CompletedTask; });
    public static Task<T> GetAsync<T>(Func<Task<T>> f) => KeylessHarness.App.Loop.InvokeAsync(f);
    public static Task DoAsync(Func<Task> f) => KeylessHarness.App.Loop.InvokeAsync(f);
}

public static class Panels
{
    static string Mask(string v) => string.IsNullOrEmpty(v) ? "—" : v.Length <= 8 ? "••••••••" : v[..4] + new string('•', 14) + v[^4..];

    static Control Section(string t)
    {
        var tb = T(t, 12, Text2, FontWeight.SemiBold);
        tb.Margin = new Thickness(0, 14, 0, 4);
        return tb;
    }

    static Control Field(string label, Control input, string hint = null)
    {
        var sp = new StackPanel { Spacing = 5 };
        sp.Children.Add(T(label, 12.5, Text2));
        sp.Children.Add(input);
        if (hint != null) sp.Children.Add(T(hint, 11.5, Text3, wrap: true));
        return sp;
    }

    static Control LabeledRow(string label, Control right)
    {
        var lbl = T(label, 13, Text, wrap: true);
        lbl.Margin = new Thickness(0, 0, 12, 0);
        return FlexRow(lbl, lbl, right);
    }

    static Control Footer(params Control[] right)
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
        foreach (var r in right) sp.Children.Add(r);
        return sp;
    }

    const string EyeOffIcon = "M10.7 5.1A10.7 10.7 0 0 1 22 12a10.7 10.7 0 0 1-1.5 2.5 M14.1 14.1a3 3 0 0 1-4.2-4.2 M17.5 17.5A10.7 10.7 0 0 1 2 12a10.7 10.7 0 0 1 4.5-5.1 M2 2l20 20";

    // ───────────── Connect an agent ─────────────
    internal static void RenderOAuthClients(KeylessHarness.App app, IPanelHost host, Control header, StackPanel list, JsonArray clients, Action reopenConnect)
    {
        list.Children.Clear();
        var items = clients?.OfType<JsonObject>().ToList() ?? new List<JsonObject>();
        header.IsVisible = items.Count > 0;
        list.IsVisible = items.Count > 0;
        foreach (var c in items)
        {
            var cid = Js.Str(c["clientId"]);
            var cname = Js.Str(c["name"], cid);
            var auth = Js.Truthy(c["authorized"]);
            var agent = Js.Str(c["agent"], "agent");
            var info = new StackPanel { Spacing = 2 };
            info.Children.Add(Raw(cname, 13, Text, FontWeight.SemiBold));
            info.Children.Add(auth
                ? Raw($"{Loc.T("Agent:")} {agent}", 12, Text2)
                : T("Not authorized yet", 12, Text3));
            var revoke = Btn("Revoke", () => host.OpenPanel(Confirm(host, "OAuth clients", "Revoke this MCP client? Its OAuth tokens will stop working.", "Revoke", () => SafeAsync(async () =>
            {
                var ok = await Core.Get(() => app.RevokeOAuthClient(cid, "desktop"));
                if (!ok) host.Toast("Error");
                reopenConnect?.Invoke();
            }))), "danger");
            var row = new DockPanel();
            revoke.Margin = new Thickness(10, 0, 0, 0);
            DockPanel.SetDock(revoke, Dock.Right);
            row.Children.Add(revoke);
            row.Children.Add(info);
            list.Children.Add(Card(row, Code, Edge, 10, 8));
        }
    }

    public static PanelSpec Connect(KeylessHarness.App app, IPanelHost host, Action openSettings)
    {
        bool show = false;
        JsonObject snap = null;
        var banner = new Border { CornerRadius = new CornerRadius(10), Padding = new Thickness(12, 10), BorderThickness = new Thickness(1) };
        var bannerText = T("", 12.5, Text, wrap: true);
        banner.Child = bannerText;
        var baseV = Sel("—", 12.5, Text, mono: true);
        var tokV = Sel("—", 12.5, Text, mono: true);
        var urlV = Sel("—", 12.5, Text, mono: true);
        var eye = IconBtn(Ic.Eye, "Show", null, 15);
        var oauthHead = Section("OAuth clients");
        var oauthList = new StackPanel { Name = "OAuthClientsList", Spacing = 6 };
        oauthHead.IsVisible = false;
        oauthList.IsVisible = false;

        void Render()
        {
            if (snap == null) return;
            var tunnel = Js.Truthy(snap["tunnel"]);
            var hasTok = Js.Truthy(snap["hasNgrokToken"]);
            var prov = Js.Str(snap["tunnelProvider"], "ngrok");
            var bearer = Js.Str(snap["bearer"]);
            var url = Js.Str(snap["mcpUrl"]);
            baseV.Text = Js.Str(snap["mcpBase"], "—");
            tokV.Text = show ? (string.IsNullOrEmpty(bearer) ? "—" : bearer) : Mask(bearer);
            urlV.Text = show ? url : Regex.Replace(url, @"/mcp/.+$", "/mcp/••••••••");
            eye.Content = Icon(show ? EyeOffIcon : Ic.Eye, 15, Text2);
            ToolTip.SetTip(eye, Loc.T(show ? "Hide" : "Show"));
            (banner.Background, banner.BorderBrush, bannerText.Foreground, bannerText.Text) = tunnel
                ? (GreenBg, GreenLine, Green, Loc.T("The tunnel is up. Your agent can reach this PC with the details below."))
                : (prov == "ngrok" && !hasTok)
                    ? (AmberBg, AmberLine, Amber, Loc.T("Your agent can't reach this PC yet. Add a free ngrok authtoken in Settings (dashboard.ngrok.com → Your Authtoken)."))
                    : (AmberBg, AmberLine, Amber, Loc.T(prov == "ngrok" ? "Starting the ngrok tunnel… the address below changes to a public one in a few seconds." : "Starting the tunnel… the address below changes to a public one in a few seconds."));
            RenderOAuthClients(app, host, oauthHead, oauthList, snap["oauthClients"] as JsonArray, () => host.OpenPanel(Connect(app, host, openSettings)));
        }
        eye.Click += (_, _) => Safe(() => { show = !show; Render(); });

        Control CopyRow(string label, SelectableTextBlock v, Func<string> get, Control extra = null)
        {
            var d = new DockPanel();
            var r = Row(extra, Btn("Copy", () => SafeAsync(async () =>
            {
                var val = get();
                if (string.IsNullOrEmpty(val)) { host.Toast("Nothing to copy yet"); return; }
                await Copy(host.Top, val);
            })));
            r.Margin = new Thickness(8, 0, 0, 0);
            DockPanel.SetDock(r, Dock.Right);
            d.Children.Add(r);
            d.Children.Add(Card(v, Code, Edge, 9, 8));
            return Field(label, d);
        }

        var body = new StackPanel { Spacing = 14 };
        body.Children.Add(T("For OAuth-capable MCP clients, use the server URL without a token and confirm in Keyless Harness. Other clients use the server URL with the Bearer token, or just the single link.", 12.5, Text2, wrap: true));
        body.Children.Add(banner);
        body.Children.Add(CopyRow("Server URL", baseV, () => Js.Str(snap?["mcpBase"])));
        body.Children.Add(CopyRow("Bearer token", tokV, () => Js.Str(snap?["bearer"]), eye));
        body.Children.Add(CopyRow("Single link (token inside)", urlV, () => Js.Str(snap?["mcpUrl"])));
        body.Children.Add(T("Then paste the agent prompt into the agent's instructions and tell it: “Connect to keyless and listen to me”, or pick the /listen prompt in its client. Anyone with the token controls this PC — keep it private.", 11.5, Text3, wrap: true));
        body.Children.Add(oauthHead);
        body.Children.Add(oauthList);

        Action<JsonObject> onState = s => UiKit.Ui(() => { snap = s; Render(); });
        app.OnUiState += onState;
        SafeAsync(async () => { snap = await Core.Get(() => app.Snapshot()); Render(); });

        return new PanelSpec
        {
            Title = "Connect an agent",
            Width = 640,
            Body = body,
            Footer = Footer(
                Btn("Settings", () => { host.ClosePanel(); openSettings(); }),
                Btn("Copy agent prompt", () => SafeAsync(() => Copy(host.Top, KeylessHarness.App.AGENT_PROMPT)), null, Ic.Copy),
                Btn("Done", host.ClosePanel, "primary")),
            OnClosed = () => app.OnUiState -= onState,
        };
    }

    // ───────────── Team: agents, board, claimed files ─────────────
    internal static void RenderTeamBoardAndClaims(StackPanel boardBox, StackPanel claimsBox, JsonObject team)
    {
        boardBox.Children.Clear();
        var board = (team?["board"] as JsonArray ?? new JsonArray()).OfType<JsonObject>().ToList();
        string[] order = { "doing", "review", "blocked", "todo", "done" };
        foreach (var t in board.OrderBy(t => Array.IndexOf(order, Js.Str(t["status"])) is int idx && idx >= 0 ? idx : 99).ThenBy(t => Js.NumOr(t["id"], 0)))
        {
            var id = (int)Js.NumOr(t["id"], 0);
            var st = Js.Str(t["status"], "todo");
            var title = Js.Str(t["title"]);
            var who = Js.Str(t["assignee"]);
            var note = Js.Str(t["note"]);
            var (stFg, stBg) = st switch
            {
                "doing" => (Accent, AccentBg),
                "review" => (Amber, AmberBg),
                "blocked" => (Red, RedBg),
                "done" => (Green, GreenBg),
                _ => (Text2, Surface2),
            };
            var titleTb = Raw(title, 12.5, Text, FontWeight.Medium, wrap: true);
            var idTb = Raw($"#{id}", 11.5, Text3); idTb.FontFamily = Mono;
            var row = FlexRow(titleTb,
                idTb,
                RawPill(st, stFg, stBg),
                titleTb,
                who.Length > 0 ? RawPill(who, Text2) : null);
            var cardInner = new StackPanel { Spacing = 4 };
            cardInner.Children.Add(row);
            if (note.Length > 0) cardInner.Children.Add(Raw(note, 11.5, Text3, wrap: true));
            boardBox.Children.Add(Card(cardInner, Code, Edge, 8, 8));
        }
        if (board.Count == 0) boardBox.Children.Add(T("No tasks yet. The lead puts them here (team_board).", 12, Text3, wrap: true));

        claimsBox.Children.Clear();
        var claims = (team?["claims"] as JsonArray ?? new JsonArray()).OfType<JsonObject>().ToList();
        foreach (var c in claims)
        {
            var path = Js.Str(c["path"]);
            var who = Js.Str(c["agent"]);
            var auto = Js.Truthy(c["auto"]);
            var p = Raw(path, 12, Text2); p.FontFamily = Mono;
            var owner = Raw(who + (auto ? " (" + Loc.T("recent write") + ")" : ""), 11.5, Accent); owner.FontFamily = Mono;
            claimsBox.Children.Add(Card(FlexRow(p, Icon(Ic.Shield, 12, Amber), p, owner), Code, Edge, 8, 8));
        }
        if (claims.Count == 0) claimsBox.Children.Add(T("None.", 12, Text3));
    }

    public static PanelSpec Team(KeylessHarness.App app, IPanelHost host)
    {
        bool show = false;
        JsonObject snap = null;
        var body = new StackPanel { Spacing = 14 };
        body.Children.Add(T("Set up several AI agents and give each its own link below. They work in this chat at the same time and agree among themselves: " +
            "a shared task board, messages between agents, and claimed files so two agents never edit the same file. Your messages go to the lead (the first one); " +
            "@name writes to one agent, @all to everyone. An agent that connects with a new name joins by itself.", 11.5, Text2, wrap: true));
        var rows = new StackPanel { Spacing = 6 };
        var links = new StackPanel { Spacing = 8 };
        var boardBox = new StackPanel { Name = "TeamBoardList", Spacing = 6 };
        var claimsBox = new StackPanel { Name = "TeamClaimsList", Spacing = 6 };
        var draft = new List<(string orig, TextBox name, TextBox role)>();
        bool draftInit = false;
        string teamKey = null;
        var eye = IconBtn(Ic.Eye, "Show", null, 15);

        void RenderRows()
        {
            rows.Children.Clear();
            for (int i = 0; i < draft.Count; i++)
            {
                var idx = i;
                var (_, n, r) = draft[i]; Reparent.Free(n); Reparent.Free(r); // a kept control has one parent: take it out of the old row before the new row takes it
                var d = new DockPanel();
                var up = IconBtn(Ic.Up, "Move up (the first one is the lead)", () => { if (idx > 0) { (draft[idx - 1], draft[idx]) = (draft[idx], draft[idx - 1]); RenderRows(); } }, 13);
                var del = IconBtn(Ic.Trash, "Remove", () => { draft.RemoveAt(idx); RenderRows(); }, 13);
                var acts = Row(idx > 0 ? up : null, del);
                ((StackPanel)acts).Spacing = 0;
                DockPanel.SetDock(acts, Dock.Right);
                d.Children.Add(acts);
                var tag = idx == 0 ? Pill("lead", Text2) : Pill(" " + (idx + 1) + " ", Text3);
                tag.Width = 40; tag.Margin = new Thickness(0, 0, 8, 0);
                DockPanel.SetDock(tag, Dock.Left); d.Children.Add(tag);
                n.Width = 116; n.Margin = new Thickness(0, 0, 8, 0);
                DockPanel.SetDock(n, Dock.Left); d.Children.Add(n);
                d.Children.Add(r);
                rows.Children.Add(d);
            }
        }
        void AddRow(string orig, string n, string r) => draft.Add((orig, Input(n, "name", false, true), Input(r, "role: what this agent does (optional)")));

        void SyncDraft(JsonArray agents, bool reset)
        {
            if (reset || !draftInit)
            {
                draftInit = true;
                draft.Clear();
                foreach (var ag in agents)
                {
                    var nm = Js.Str(Js.Get(ag, "name"));
                    if (nm.Length == 0) continue;
                    AddRow(nm, nm, Js.Str(Js.Get(ag, "role")));
                }
                if (draft.Count == 0) AddRow(null, "agent", "");
                RenderRows();
                return;
            }
            // Keep unsaved edits intact, but append any newly joined agents so Save team never kicks them silently
            var added = false;
            foreach (var ag in agents)
            {
                var nm = Js.Str(Js.Get(ag, "name"));
                if (nm.Length == 0) continue;
                if (!draft.Any(x => string.Equals(x.orig, nm, StringComparison.OrdinalIgnoreCase)
                    || string.Equals((x.name.Text ?? "").Trim(), nm, StringComparison.OrdinalIgnoreCase)))
                {
                    AddRow(nm, nm, Js.Str(Js.Get(ag, "role")));
                    added = true;
                }
            }
            if (added) RenderRows();
        }

        void RenderLinks(bool resetDraft = false)
        {
            if (snap?["team"] is not JsonObject team) return;
            var key = Js.Stringify(team["agents"]?.DeepClone()) + Js.Stringify(snap["agentLinks"]?.DeepClone()) + Js.Stringify(snap["modelGroups"]?.DeepClone()) + show;
            if (!resetDraft && key == teamKey) return;
            teamKey = key;
            var rawAgents = team["agents"] as JsonArray ?? new JsonArray();
            var topAgents = HostedPanelHelpers.TopLevelAgents(rawAgents);
            var agents = new JsonArray(topAgents.Select(x => x.DeepClone()).ToArray());
            var mgByAgent = ((snap["modelGroups"] as JsonArray) ?? new JsonArray()).OfType<JsonObject>().ToDictionary(g => Js.Str(g["agent"]), g => g);
            var own = ((snap["agentLinks"] as JsonArray) ?? new JsonArray()).Where(x => x != null).ToDictionary(x => Js.Str(Js.Get(x, "name")), x => x);
            SyncDraft(agents, resetDraft);
            links.Children.Clear();
            var url = Js.Str(snap["mcpUrl"]); var bas = Js.Str(snap["mcpBase"]);
            foreach (var ag in topAgents)
            {
                var n = Js.Str(Js.Get(ag, "name")); var lead = Js.Truthy(Js.Get(ag, "lead"));
                var joined = Js.Truthy(Js.Get(ag, "joined"));
                var roleStr = Js.Str(Js.Get(ag, "role"));
                var akey = own.TryGetValue(n, out var o) ? Js.Str(Js.Get(o, "key")) : "";
                // each agent's own link and key; the shared-key link only for an agent without a key
                var link = akey.Length > 0 ? Js.Str(Js.Get(o, "url")) : lead ? url : url + "/" + n;
                var blink = akey.Length > 0 ? bas : lead ? bas : bas + "/" + n;
                var st = Js.Str(Js.Get(ag, "state"), "offline");
                var taskStr = Js.Str(Js.Get(ag, "task"));
                var shown = show ? link : Regex.Replace(link, @"/mcp/[^/]+", "/mcp/\u2022\u2022\u2022\u2022\u2022\u2022\u2022\u2022");

                var cardBody = new StackPanel { Spacing = 8 };

                // Header row: dot + literal agent name (never passed through Loc.T) + status; badges & role wrap cleanly underneath
                var head = new DockPanel();
                var nameTb = new TextBlock { Text = n, FontSize = 12.5, FontFamily = Mono, Foreground = Text, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
                var isHosted = Js.Truthy(ag["hosted"]);
                var hModel = Js.Str(ag["model"]);
                var hCtx = isHosted ? HostedPanelHelpers.FormatContext(ag) : null;
                var hCtxFg = hCtx?.Level == "hot" ? Red : hCtx?.Level == "warn" ? Amber : Text2;
                var stT = T(st, 11, Text3);
                head.Children.Add(FlexRow(nameTb,
                    new Avalonia.Controls.Shapes.Ellipse { Width = 7, Height = 7, Fill = st == "offline" ? Text3 : Green },
                    nameTb,
                    stT));
                cardBody.Children.Add(head);
                var badgesWrap = new WrapPanel { Orientation = Orientation.Horizontal };
                void AddBadge(Control b) { if (b == null) return; b.Margin = new Thickness(0, 0, 6, 4); badgesWrap.Children.Add(b); }
                if (lead) AddBadge(Pill("lead", Text2));
                if (joined) AddBadge(Pill("joined", Text3));
                if (isHosted) AddBadge(RawPill("API", Accent, AccentBg));
                if (isHosted && hModel.Length > 0) AddBadge(RawPill(hModel, Text2));
                if (hCtx != null) AddBadge(RawPill(hCtx.Value.Text, hCtxFg));
                if (badgesWrap.Children.Count > 0) cardBody.Children.Add(badgesWrap);
                if (roleStr.Length > 0) cardBody.Children.Add(Raw(roleStr, 11.5, Text3, wrap: true));
                if (taskStr.Length > 0) cardBody.Children.Add(Raw("\u25b8 " + taskStr, 11.5, Text2, wrap: true));

                // Full-width URL box (avoids horizontal squeezing by action buttons)
                cardBody.Children.Add(new Border
                {
                    Background = Bg,
                    BorderBrush = Edge,
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(6),
                    Padding = new Thickness(8, 5),
                    Child = Sel(shown, 11.5, Text2, mono: true),
                });

                // Inline rename bar (toggled by Rename button)
                var renameIn = Input(n, "a-z, 0-9, -, _ (1-24)", false, true);
                var renameBar = new DockPanel { IsVisible = false };
                async Task CommitRename()
                {
                    var target = (renameIn.Text ?? "").Trim().ToLowerInvariant();
                    if (target.Length == 0 || target == n) { renameBar.IsVisible = false; return; }
                    var (ok, err) = await Core.Get(() => app.RenameAgent(n, target));
                    if (!ok) { host.Toast(err); return; }
                    for (int di = 0; di < draft.Count; di++)
                    {
                        if (string.Equals(draft[di].orig, n, StringComparison.OrdinalIgnoreCase))
                        {
                            draft[di].name.Text = target;
                            draft[di] = (target, draft[di].name, draft[di].role);
                        }
                    }
                    RenderRows();
                    host.Toast(Loc.F("Agent \"{0}\" renamed to \"{1}\" (link and key kept)", n, target));
                    teamKey = null;
                    snap = await Core.Get(() => app.Snapshot());
                    RenderLinks(false);
                }
                renameIn.KeyDown += (_, e) =>
                {
                    if (e.Key == Avalonia.Input.Key.Enter) { e.Handled = true; SafeAsync(CommitRename); }
                    else if (e.Key == Avalonia.Input.Key.Escape) { e.Handled = true; renameBar.IsVisible = false; }
                };
                var renBtns = Row(Btn("Save", () => SafeAsync(CommitRename), "primary"), Btn("Cancel", () => { renameBar.IsVisible = false; }));
                ((StackPanel)renBtns).Margin = new Thickness(6, 0, 0, 0);
                DockPanel.SetDock(renBtns, Dock.Right);
                renameBar.Children.Add(renBtns);
                renameBar.Children.Add(renameIn);
                cardBody.Children.Add(renameBar);

                // Action buttons wrapped neatly underneath
                var btnsWrap = new WrapPanel { Orientation = Orientation.Horizontal };
                void AddAct(Button b) { if (b == null) return; b.Margin = new Thickness(0, 0, 6, 4); btnsWrap.Children.Add(b); }
                AddAct(Btn("Copy link", () => SafeAsync(() => Copy(host.Top, link))));
                var bearerBtn = Btn("Bearer URL", () => SafeAsync(() => Copy(host.Top, blink)));
                ToolTip.SetTip(bearerBtn, Loc.T(akey.Length > 0 ? "For the Bearer-token way: this URL plus this agent's key (Copy key) as the Bearer token" : "For the Bearer-token way: this URL plus the Bearer token above"));
                AddAct(bearerBtn);
                if (akey.Length > 0) AddAct(Btn("Copy key", () => SafeAsync(() => Copy(host.Top, akey))));
                AddAct(Btn("Rename", () => { renameIn.Text = n; renameBar.IsVisible = !renameBar.IsVisible; if (renameBar.IsVisible) { renameIn.Focus(); renameIn.SelectAll(); } }));
                if (akey.Length > 0)
                {
                    AddAct(Btn("New key", () => SafeAsync(async () =>
                    {
                        var (ok, err) = await Core.Get(() => app.RegenerateAgentKey(n));
                        host.Toast(ok ? Loc.F("New key for {0}: paste its new link into that agent's settings", n) : err);
                        if (ok) { teamKey = null; snap = await Core.Get(() => app.Snapshot()); RenderLinks(false); }
                    })));
                    AddAct(Btn("Remove", () => SafeAsync(async () =>
                    {
                        var (ok, err) = await Core.Get(() => app.RemoveAgent(n));
                        host.Toast(ok ? Loc.F("{0} removed: its link no longer works", n) : err);
                        if (ok)
                        {
                            draft.RemoveAll(x => string.Equals(x.orig, n, StringComparison.OrdinalIgnoreCase));
                            RenderRows();
                            teamKey = null; snap = await Core.Get(() => app.Snapshot()); RenderLinks(false);
                        }
                    })));
                }
                cardBody.Children.Add(btnsWrap);

                // P-21: per-agent multi-model MCP routing under the same MCP key
                if (!isHosted && akey.Length > 0)
                {
                    mgByAgent.TryGetValue(n, out var mg);
                    var multiOn = mg != null ? Js.Truthy(mg["multiModel"]) : Js.Truthy(ag["multiModel"]);
                    var actModel = mg != null ? Js.Str(mg["activeModel"]) : Js.Str(ag["activeModel"]);
                    var mgModels = (mg?["models"] as JsonArray ?? new JsonArray()).OfType<JsonObject>().ToList();
                    var mgPanel = new StackPanel { Spacing = 6, Margin = new Thickness(0, 4, 0, 0) };
                    var mgToggle = new CheckBox { Content = Loc.T("Multi-model MCP key (distribute models on one key)"), IsChecked = multiOn };
                    mgToggle.IsCheckedChanged += (_, _) => SafeAsync(async () =>
                    {
                        var want = mgToggle.IsChecked == true;
                        var (ok, err) = await Core.Get(() => app.ConfigureModelGroup(new JsonObject { ["agent"] = n, ["multiModel"] = want }));
                        if (!ok) host.Toast(err);
                        teamKey = null; snap = await Core.Get(() => app.Snapshot()); RenderLinks(false);
                    });
                    mgPanel.Children.Add(mgToggle);
                    foreach (var mObj in mgModels)
                    {
                        var mTag = Js.Str(mObj["model"]);
                        var mSt = Js.Str(mObj["state"], "offline");
                        var mUrl = Js.Str(mObj["url"]);
                        var isAct = actModel == mTag;
                        var mBtns = new WrapPanel { Orientation = Orientation.Horizontal };
                        void AddMBtn(Button b) { if (b == null) return; b.Margin = new Thickness(0, 0, 6, 4); mBtns.Children.Add(b); }
                        if (mUrl.Length > 0) AddMBtn(Btn("Copy link", () => SafeAsync(() => Copy(host.Top, mUrl))));
                        if (!isAct) AddMBtn(Btn("Set active", () => SafeAsync(async () =>
                        {
                            var (ok, err) = await Core.Get(() => app.SelectActiveModel(n, mTag));
                            if (!ok) host.Toast(err);
                            teamKey = null; snap = await Core.Get(() => app.Snapshot()); RenderLinks(false);
                        })));
                        AddMBtn(Btn("Remove", () => SafeAsync(async () =>
                        {
                            var (ok, err) = await Core.Get(() => app.RemoveModelSlot(n, mTag));
                            if (!ok) host.Toast(err);
                            teamKey = null; snap = await Core.Get(() => app.Snapshot()); RenderLinks(false);
                        }), "danger"));
                        var mLbl = Raw(mTag, 12, Text, FontWeight.SemiBold); mLbl.FontFamily = Mono;
                        var mStack = new StackPanel { Spacing = 6 };
                        mStack.Children.Add(FlexRow(mLbl, mLbl, T(mSt, 11, mSt == "offline" ? Text3 : Green), isAct ? Pill("active", Accent, AccentBg) : null));
                        mStack.Children.Add(mBtns);
                        mgPanel.Children.Add(Card(mStack, Surface, Edge, 8, RadiusPill));
                    }
                    if (multiOn)
                    {
                        var mIn = Input("", Loc.T("Add model route (e.g. gpt-5, claude-opus)"), false, true);
                        var mAddBtn = Btn("Add model", () => SafeAsync(async () =>
                        {
                            var mv = (mIn.Text ?? "").Trim().ToLowerInvariant();
                            if (mv.Length == 0) return;
                            var nextM = mgModels.Select(x => Js.Str(x["model"])).Where(x => x.Length > 0).ToList();
                            if (!nextM.Contains(mv)) nextM.Add(mv);
                            var (ok, err) = await Core.Get(() => app.ConfigureModelGroup(new JsonObject { ["agent"] = n, ["multiModel"] = true, ["models"] = Js.StrArr(nextM) }));
                            if (!ok) { host.Toast(err); return; }
                            mIn.Text = "";
                            teamKey = null; snap = await Core.Get(() => app.Snapshot()); RenderLinks(false);
                        }));
                        ((Control)mAddBtn).Margin = new Thickness(6, 0, 0, 0);
                        var addDock = new DockPanel();
                        DockPanel.SetDock(mAddBtn, Dock.Right); addDock.Children.Add(mAddBtn);
                        addDock.Children.Add(mIn);
                        mgPanel.Children.Add(addDock);
                    }
                    cardBody.Children.Add(new Border { BorderBrush = Edge, BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(0, 6, 0, 0), Child = mgPanel });
                }

                links.Children.Add(Card(cardBody, Code, Edge, 10, 8));
            }
        }

        eye.Click += (_, _) => Safe(() =>
        {
            show = !show;
            eye.Content = Icon(show ? EyeOffIcon : Ic.Eye, 15, Text2);
            ToolTip.SetTip(eye, Loc.T(show ? "Hide" : "Show"));
            RenderLinks(false);
        });
        var addBtn = Btn("Add agent", () => { AddRow(null, $"agent{draft.Count + 1}", ""); RenderRows(); }, null, Ic.Plus);
        var saveTeam = Btn("Save team", () => SafeAsync(async () =>
        {
            var list = new JsonArray();
            foreach (var (orig, n, r) in draft)
            {
                var item = new JsonObject { ["name"] = (n.Text ?? "").Trim(), ["role"] = (r.Text ?? "").Trim() };
                if (!string.IsNullOrEmpty(orig)) item["was"] = orig;
                list.Add(item);
            }
            var (ok, err) = await Core.Get(() => app.SaveTeam(list));
            host.Toast(ok ? "Team saved \u2014 copy each agent its link" : err);
            if (ok) { teamKey = null; snap = await Core.Get(() => app.Snapshot()); RenderLinks(true); RenderTeamBoardAndClaims(boardBox, claimsBox, snap["team"] as JsonObject); }
        }), "primary");
        body.Children.Add(rows);
        var hostedBtn = Btn("API & local agents", () => host.OpenPanel(HostedAgents(app, host)), null, Ic.Code);
        body.Children.Add(Row(addBtn, saveTeam, hostedBtn, eye));
        body.Children.Add(T("Each agent has its own link and its own Bearer key. Paste the link (or the Bearer URL plus that agent's key) into that agent's custom MCP server settings, and the same agent prompt into its instructions. Never give one link to two agents: they would take each other's messages. New key makes the old link stop working.", 11.5, Text3, wrap: true));
        body.Children.Add(links);
        body.Children.Add(Section("Board"));
        body.Children.Add(boardBox);
        body.Children.Add(Section("Claimed files"));
        body.Children.Add(claimsBox);

        void RenderAll()
        {
            RenderLinks(false);
            RenderTeamBoardAndClaims(boardBox, claimsBox, snap?["team"] as JsonObject);
        }

        Action<JsonObject> onState = s => UiKit.Ui(() => { snap = s; RenderAll(); });
        app.OnUiState += onState;
        SafeAsync(async () => { snap = await Core.Get(() => app.Snapshot()); RenderAll(); });

        return new PanelSpec
        {
            Title = "Team management",
            Width = 720,
            Body = body,
            Footer = Footer(Btn("Done", host.ClosePanel, "primary")),
            OnClosed = () => app.OnUiState -= onState,
        };
    }

    // ───────────── Hosted API & local agents (P-14) ─────────────
    public static PanelSpec HostedAgents(KeylessHarness.App app, IPanelHost host)
    {
        var root = new StackPanel { Spacing = 10 };
        var listBox = new StackPanel { Spacing = 8 };
        var formBox = new StackPanel { Spacing = 10, IsVisible = false };

        var headerRow = new DockPanel();
        Action<JsonObject> openForm = null;
        var addNewBtn = Btn("Add API agent", () => openForm?.Invoke(null), "primary", Ic.Plus);
        DockPanel.SetDock(addNewBtn, Dock.Right);
        headerRow.Children.Add(addNewBtn);
        headerRow.Children.Add(T("Connect persistent LLM agents via OpenAI-compatible or Anthropic APIs (cloud or local Ollama / LM Studio).", 12, Text3, wrap: true));
        root.Children.Add(headerRow);
        root.Children.Add(listBox);
        root.Children.Add(formBox);

        // Form fields
        var presetCmb = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
        foreach (var pr in HostedPanelHelpers.Presets) presetCmb.Items.Add(new ComboBoxItem { Content = pr.Label, Tag = pr.Id });
        var nameIn = Input("", "local-qwen", false, true);
        var roleIn = Input("", Loc.T("Role (optional)"));
        var provCmb = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
        provCmb.Items.Add(new ComboBoxItem { Content = "OpenAI-compatible", Tag = "openai" });
        provCmb.Items.Add(new ComboBoxItem { Content = "Anthropic", Tag = "anthropic" });
        var baseUrlIn = Input("", "http://localhost:11434/v1", false, true);
        var keyIn = Input("", Loc.T("Optional for local models"), false, true);
        keyIn.PasswordChar = '•';
        bool clearKeyFlag = false;
        string editingName = null;
        Button clearKeyBtn = null;
        clearKeyBtn = Btn("Clear key", () =>
        {
            clearKeyFlag = true;
            keyIn.Text = "";
            keyIn.Watermark = Loc.T("Key will be removed on Save");
            clearKeyBtn.IsVisible = false;
        });
        clearKeyBtn.IsVisible = false;
        var keyRow = new DockPanel();
        ((Control)clearKeyBtn).Margin = new Thickness(6, 0, 0, 0);
        DockPanel.SetDock(clearKeyBtn, Dock.Right); keyRow.Children.Add(clearKeyBtn);
        keyRow.Children.Add(keyIn);

        var modelIn = Input("", "qwen2.5-coder:14b", false, true);
        var testOut = T("", 11.5, Text3, wrap: true);
        var discoveredWrap = new WrapPanel { Orientation = Orientation.Horizontal };
        // P-50: the models kept on this provider and key; one of them is active, switching needs no new agent
        var savedModels = new List<string>();
        var savedWrap = new WrapPanel { Name = "HostedSavedModels", Orientation = Orientation.Horizontal };
        void RebuildSaved()
        {
            savedWrap.Children.Clear();
            var active = (modelIn.Text ?? "").Trim();
            foreach (var m in savedModels.ToList())
            {
                var modelId = m;
                var on = modelId == active;
                var pick = new Button { Name = "HostedSavedModel", Content = Raw((on ? "● " : "") + modelId, 11, on ? AccentInk : Text2), Padding = new Thickness(8, 2), Tag = modelId };
                pick.Classes.Add(on ? "primary" : "flat");
                ToolTip.SetTip(pick, Loc.T("Make this the active model"));
                pick.Click += (_, _) => { modelIn.Text = modelId; RebuildSaved(); };
                var rm = new Button { Name = "HostedSavedModelRemove", Content = Raw("×", 11, Text3), Padding = new Thickness(5, 2), IsVisible = !on, Tag = modelId };
                rm.Classes.Add("flat");
                ToolTip.SetTip(rm, Loc.T("Remove from the list"));
                rm.Click += (_, _) => { savedModels.Remove(modelId); RebuildSaved(); };
                var row = Row(pick, rm);
                ((StackPanel)row).Spacing = 2;
                ((Control)row).Margin = new Thickness(0, 4, 6, 0);
                savedWrap.Children.Add(row);
            }
            var keep = Btn("+ Keep this model", () => { var m = (modelIn.Text ?? "").Trim(); if (m.Length > 0 && !savedModels.Contains(m)) savedModels.Add(m); RebuildSaved(); }, "link");
            keep.Name = "HostedKeepModelBtn";
            keep.Margin = new Thickness(0, 4, 0, 0);
            savedWrap.Children.Add(keep);
        }
        var fetchedModels = new List<string>();
        var modelDropList = new StackPanel { Name = "ModelDropdownList", Spacing = 2 };
        var modelFilter = Input("", Loc.T("Filter models…"), false, true);
        Flyout modelFlyout = null;
        void RebuildModelDropdown()
        {
            modelDropList.Children.Clear();
            var q = (modelFilter.Text ?? "").Trim();
            var cur = (modelIn.Text ?? "").Trim();
            foreach (var m in fetchedModels)
            {
                if (q.Length > 0 && !m.Contains(q, StringComparison.OrdinalIgnoreCase)) continue;
                var modelId = m;
                var isSel = string.Equals(cur, modelId, StringComparison.OrdinalIgnoreCase);
                var row = new DockPanel();
                if (isSel)
                {
                    var ck = Icon(Ic.Check, 13, Accent);
                    ck.Margin = new Thickness(6, 0, 0, 0);
                    DockPanel.SetDock(ck, Dock.Right);
                    row.Children.Add(ck);
                }
                var lbl = Raw(modelId, 12, isSel ? Accent : Text);
                lbl.FontFamily = Mono;
                row.Children.Add(lbl);
                var itemBtn = new Button
                {
                    Content = row,
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Stretch,
                    Padding = new Thickness(8, 5),
                };
                itemBtn.Classes.Add("nav");
                itemBtn.Click += (_, _) =>
                {
                    modelIn.Text = modelId;
                    modelFlyout?.Hide();
                };
                modelDropList.Children.Add(itemBtn);
            }
            if (modelDropList.Children.Count == 0)
                modelDropList.Children.Add(T("No matching models.", 11.5, Text3));
        }
        modelFilter.TextChanged += (_, _) => RebuildModelDropdown();
        var modelDropBox = new StackPanel { Spacing = 6, Width = 320, Margin = new Thickness(4) };
        modelDropBox.Children.Add(modelFilter);
        modelDropBox.Children.Add(new ScrollViewer { MaxHeight = 240, Content = modelDropList });
        modelFlyout = new Flyout { Content = modelDropBox, Placement = PlacementMode.BottomEdgeAlignedRight };
        modelFlyout.Opening += (_, _) => { modelFilter.Text = ""; RebuildModelDropdown(); };
        var modelPickBtn = IconBtn(Ic.ChevronDown, "Select model", null, 14);
        modelPickBtn.Name = "ModelPickerBtn";
        modelPickBtn.IsVisible = false;
        modelPickBtn.Flyout = modelFlyout;

        Button testBtn = null;
        string SelTag(ComboBox c, string fallback) => (c.SelectedItem as ComboBoxItem)?.Tag as string ?? fallback;
        void SelectTag(ComboBox c, string tag)
        {
            for (int i = 0; i < c.Items.Count; i++)
                if ((c.Items[i] as ComboBoxItem)?.Tag as string == tag) { c.SelectedIndex = i; return; }
            if (c.Items.Count > 0) c.SelectedIndex = 0;
        }

        testBtn = Btn("Test & fetch models", () => SafeAsync(async () =>
        {
            testBtn.IsEnabled = false;
            testOut.Text = Loc.T("Testing connection…");
            discoveredWrap.Children.Clear();
            fetchedModels.Clear();
            modelPickBtn.IsVisible = false;
            var req = new JsonObject
            {
                ["provider"] = SelTag(provCmb, "openai"),
                ["baseUrl"] = (baseUrlIn.Text ?? "").Trim(),
            };
            if (!string.IsNullOrEmpty(editingName)) req["name"] = editingName;
            var rk = (keyIn.Text ?? "").Trim();
            if (rk.Length > 0) req["key"] = rk;
            else if (clearKeyFlag) req["key"] = "";

            var (ok, models, err, _) = await Core.GetAsync(() => app.TestHostedModelsAsync(req));
            testBtn.IsEnabled = true;
            if (!ok) { testOut.Text = Loc.F("Connection failed: {0}", err ?? ""); testOut.Foreground = Red; return; }
            testOut.Foreground = Green;
            testOut.Text = Loc.F("Connected: {0} models found", models.Count);
            fetchedModels.AddRange(models);
            modelPickBtn.IsVisible = fetchedModels.Count > 0;
            RebuildModelDropdown();
            if (string.IsNullOrWhiteSpace(modelIn.Text) && models.Count > 0) modelIn.Text = models[0];
            foreach (var m in models.Take(16))
            {
                var modelId = m;
                var chip = new Button { Content = Raw(modelId, 11, Text2), Padding = new Thickness(7, 2), Margin = new Thickness(0, 4, 4, 0) };
                chip.Classes.Add("flat");
                chip.Click += (_, _) => modelIn.Text = modelId;
                discoveredWrap.Children.Add(chip);
            }
        }));
        var modelRow = new DockPanel();
        var modelActs = Row(modelPickBtn, testBtn);
        ((StackPanel)modelActs).Spacing = 6;
        ((Control)modelActs).Margin = new Thickness(6, 0, 0, 0);
        DockPanel.SetDock(modelActs, Dock.Right); modelRow.Children.Add(modelActs);
        modelRow.Children.Add(modelIn);

        var effCmb = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
        effCmb.Items.Add(new ComboBoxItem { Content = Loc.T("Default (none)"), Tag = "" });
        effCmb.Items.Add(new ComboBoxItem { Content = "Low", Tag = "low" });
        effCmb.Items.Add(new ComboBoxItem { Content = "Medium", Tag = "medium" });
        effCmb.Items.Add(new ComboBoxItem { Content = "High", Tag = "high" });
        var ctxIn = Input("32768", "32768", false, true);
        var maxOutIn = Input("4096", "4096", false, true);
        var maxStepsIn = Input("40", "40", false, true);
        var enabledChk = new CheckBox { Content = Loc.T("Enabled (start automatically)"), IsChecked = true };

        bool applyingPreset = false;
        presetCmb.SelectionChanged += (_, _) =>
        {
            if (applyingPreset) return;
            var pr = HostedPanelHelpers.FindPreset(SelTag(presetCmb, "custom"));
            if (pr == null || pr.Value.Id == "custom") return;
            SelectTag(provCmb, pr.Value.Provider);
            baseUrlIn.Text = pr.Value.BaseUrl;
            if (string.IsNullOrEmpty(editingName))
            {
                ctxIn.Text = pr.Value.ContextWindow.ToString();
                maxOutIn.Text = pr.Value.MaxOutputTokens.ToString();
            }
        };

        void ShowList()
        {
            formBox.IsVisible = false;
            listBox.IsVisible = true;
            addNewBtn.IsVisible = true;
        }

        void RenderList(JsonArray agents)
        {
            listBox.Children.Clear();
            var items = (agents ?? new JsonArray()).OfType<JsonObject>().ToList();
            if (items.Count == 0)
            {
                listBox.Children.Add(T("No API or local agents yet. Click Add API agent to connect OpenAI, Anthropic, OpenRouter, Ollama or LM Studio.", 12.5, Text3, wrap: true));
                return;
            }
            foreach (var h in items)
            {
                var hName = Js.Str(h["name"]);
                var hProv = Js.Str(h["provider"]);
                var hMod = Js.Str(h["model"]);
                var hSt = Js.Str(h["state"], "stopped");
                var hUrl = Js.Str(h["baseUrl"]);
                var hEff = Js.Str(h["effort"]);
                var hErr = Js.Str(h["lastError"]);
                var hasKey = Js.Truthy(h["hasKey"]);
                var running = hSt != "stopped";
                var ctx = HostedPanelHelpers.FormatContext(h);
                var ctxFg = ctx?.Level == "hot" ? Red : ctx?.Level == "warn" ? Amber : Text2;
                var usageLine = HostedPanelHelpers.FormatUsage(h["usage"] as JsonObject);
                var telLine = HostedPanelHelpers.FormatTelemetry(h["telemetry"] as JsonObject);
                var phaseLbl = HostedPanelHelpers.FormatPhase(Js.Str(h["phase"]), Js.Str(h["currentTool"]), hSt);

                var card = new StackPanel { Spacing = 6 };
                var titleTb = Raw(hName, 13.5, Text, FontWeight.SemiBold); titleTb.FontFamily = Mono;
                card.Children.Add(FlexRow(titleTb,
                    new Avalonia.Controls.Shapes.Ellipse { Width = 7, Height = 7, Fill = hSt == "error" ? Red : running ? Green : Text3 },
                    titleTb,
                    RawPill(hProv, Text2),
                    hMod.Length > 0 ? RawPill(hMod, Accent, AccentBg) : null,
                    ctx != null ? RawPill(ctx.Value.Text, ctxFg) : null,
                    telLine.Length > 0 ? RawPill(telLine, Text2) : null,
                    hasKey ? Pill("key saved", Text3) : null,
                    Raw(phaseLbl, 11, hSt == "error" ? Red : Text3)));

                var metaParts = new List<string>();
                if (hUrl.Length > 0) metaParts.Add(hUrl);
                if (hEff.Length > 0) metaParts.Add("effort: " + hEff);
                if (usageLine.Length > 0) metaParts.Add(usageLine);
                if (metaParts.Count > 0)
                {
                    var mt = Raw(string.Join(" · ", metaParts), 11.5, Text3, wrap: true);
                    mt.FontFamily = Mono;
                    card.Children.Add(mt);
                }
                if (hErr.Length > 0)
                {
                    var er = Raw(hErr, 11.5, Red, wrap: true);
                    er.FontFamily = Mono;
                    card.Children.Add(Card(er, RedBg, RedLine, 8, 6));
                }

                // P-50: switch the active model right from the list (same provider and key, no restart)
                var hModels = (h["models"] as JsonArray ?? new JsonArray()).Select(x => Js.Str(x)).Where(x => x.Length > 0).ToList();
                if (hModels.Count > 1)
                {
                    var sw = new WrapPanel { Name = "HostedModelSwitch", Orientation = Orientation.Horizontal };
                    foreach (var m in hModels)
                    {
                        var modelId = m;
                        var on = modelId == hMod;
                        var b = new Button { Content = Raw((on ? "● " : "") + modelId, 11, on ? AccentInk : Text2), Padding = new Thickness(8, 2), Margin = new Thickness(0, 0, 6, 4), Tag = modelId, IsEnabled = !on };
                        b.Classes.Add(on ? "primary" : "flat");
                        b.Click += (_, _) => SafeAsync(async () =>
                        {
                            var (ok, err, _) = await Core.Get(() => app.SwitchHostedModel(hName, modelId));
                            if (!ok) host.Toast(err);
                            RenderList(await Core.Get(() => app.HostedSnapshot()));
                        });
                        sw.Children.Add(b);
                    }
                    card.Children.Add(sw);
                }

                var snapItem = (JsonObject)h.DeepClone();
                var acts = Row(
                    Btn(running ? "Stop" : "Start", () => SafeAsync(async () =>
                    {
                        var (ok, err, _) = await Core.Get(() => running ? app.StopHostedAgentByName(hName) : app.StartHostedAgentByName(hName));
                        if (!ok) host.Toast(err);
                        RenderList(await Core.Get(() => app.HostedSnapshot()));
                    }), running ? null : "primary"),
                    Btn("Edit", () => OpenForm(snapItem)),
                    Btn("Delete", () => SafeAsync(async () =>
                    {
                        var (ok, err) = await Core.Get(() => app.DeleteHostedAgent(hName));
                        if (!ok) { host.Toast(err); return; }
                        RenderList(await Core.Get(() => app.HostedSnapshot()));
                    }), "danger"));
                card.Children.Add(acts);
                listBox.Children.Add(Card(card, Surface, Edge, 10, 10));
            }
        }

        Button deleteFormBtn = null;
        void OpenForm(JsonObject h)
        {
            editingName = h != null ? Js.Str(h["name"]) : null;
            clearKeyFlag = false;
            applyingPreset = true;
            SelectTag(presetCmb, h != null ? HostedPanelHelpers.DetectPresetId(Js.Str(h["provider"]), Js.Str(h["baseUrl"])) : "openai");
            SelectTag(provCmb, h != null ? Js.Str(h["provider"], "openai") : "openai");
            applyingPreset = false;
            nameIn.Text = editingName ?? "";
            nameIn.IsEnabled = editingName == null;
            roleIn.Text = h != null ? Js.Str(h["role"]) : "";
            baseUrlIn.Text = h != null ? Js.Str(h["baseUrl"]) : "https://api.openai.com/v1";
            keyIn.Text = "";
            var hasKey = h != null && Js.Truthy(h["hasKey"]);
            keyIn.Watermark = Loc.T(hasKey ? "Saved key (leave blank to keep)" : "Optional for local models");
            clearKeyBtn.IsVisible = hasKey;
            modelIn.Text = h != null ? Js.Str(h["model"]) : "";
            savedModels.Clear();
            if (h?["models"] is JsonArray ms) savedModels.AddRange(ms.Select(x => Js.Str(x).Trim()).Where(x => x.Length > 0).Distinct());
            RebuildSaved();
            testOut.Text = "";
            discoveredWrap.Children.Clear();
            fetchedModels.Clear();
            modelPickBtn.IsVisible = false;
            SelectTag(effCmb, h != null ? Js.Str(h["effort"]) : "");
            ctxIn.Text = (h != null ? (int)Js.NumOr(h["contextWindow"], 32768) : 32768).ToString();
            maxOutIn.Text = (h != null ? (int)Js.NumOr(h["maxOutputTokens"], 4096) : 4096).ToString();
            maxStepsIn.Text = (h != null ? (int)Js.NumOr(h["maxSteps"], 40) : 40).ToString();
            enabledChk.IsChecked = h == null || Js.Truthy(h["enabled"]);
            deleteFormBtn.IsVisible = editingName != null;

            listBox.IsVisible = false;
            addNewBtn.IsVisible = false;
            formBox.IsVisible = true;
            (editingName == null ? nameIn : modelIn).Focus();
        }
        openForm = OpenForm;

        deleteFormBtn = Btn("Delete", () => SafeAsync(async () =>
        {
            if (string.IsNullOrEmpty(editingName)) return;
            var (ok, err) = await Core.Get(() => app.DeleteHostedAgent(editingName));
            if (!ok) { host.Toast(err); return; }
            ShowList();
            RenderList(await Core.Get(() => app.HostedSnapshot()));
        }), "danger");
        deleteFormBtn.IsVisible = false;

        var saveFormBtn = Btn("Save", () => SafeAsync(async () =>
        {
            var (payload, vErr) = HostedPanelHelpers.BuildSavePayload(
                nameIn.Text, roleIn.Text, SelTag(provCmb, "openai"), baseUrlIn.Text, modelIn.Text,
                SelTag(effCmb, ""), ctxIn.Text, maxOutIn.Text, maxStepsIn.Text,
                enabledChk.IsChecked == true, keyIn.Text, clearKeyFlag);
            if (vErr != null) { host.Toast(vErr); return; }
            var activeModel = (modelIn.Text ?? "").Trim();
            if (activeModel.Length > 0 && !savedModels.Contains(activeModel)) savedModels.Insert(0, activeModel);
            payload["models"] = Js.Arr(savedModels.Select(m => (JsonNode)m));
            var (ok, err, _) = await Core.Get(() => app.SaveHostedAgent(payload));
            if (!ok) { host.Toast(err); return; }
            host.Toast(Loc.T("API agent saved"));
            ShowList();
            RenderList(await Core.Get(() => app.HostedSnapshot()));
        }), "primary");

        var hgrids = new List<(Grid grid, Control left, Control right)>();
        Control HGrid(Control left, Control right)
        {
            var g = new Grid { Name = "HostedPairGrid" };
            hgrids.Add((g, left, right));
            g.Children.Add(left);
            g.Children.Add(right);
            return g;
        }
        bool? wasTwoCol = null;
        void UpdateHGridCols(double w)
        {
            if (w <= 0) return;
            var twoCol = w >= 560;
            if (wasTwoCol == twoCol) return;
            wasTwoCol = twoCol;
            foreach (var (g, left, right) in hgrids)
            {
                g.ColumnDefinitions.Clear();
                g.RowDefinitions.Clear();
                if (twoCol)
                {
                    g.ColumnDefinitions.Add(new ColumnDefinition(1, GridUnitType.Star) { MinWidth = 0 });
                    g.ColumnDefinitions.Add(new ColumnDefinition(10, GridUnitType.Pixel));
                    g.ColumnDefinitions.Add(new ColumnDefinition(1, GridUnitType.Star) { MinWidth = 0 });
                    g.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
                    Grid.SetColumn(left, 0); Grid.SetRow(left, 0);
                    Grid.SetColumn(right, 2); Grid.SetRow(right, 0);
                }
                else
                {
                    g.ColumnDefinitions.Add(new ColumnDefinition(1, GridUnitType.Star) { MinWidth = 0 });
                    g.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
                    g.RowDefinitions.Add(new RowDefinition(10, GridUnitType.Pixel));
                    g.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
                    Grid.SetColumn(left, 0); Grid.SetRow(left, 0);
                    Grid.SetColumn(right, 0); Grid.SetRow(right, 2);
                }
            }
        }
        TopLevel watchedTop = null;
        void SyncHostedGridWidth()
        {
            var w = watchedTop != null && watchedTop.Bounds.Width > 0 ? watchedTop.Bounds.Width : root.Bounds.Width;
            if (w > 0) UpdateHGridCols(w);
        }
        EventHandler<SizeChangedEventArgs> onTopSizeChanged = (_, _) => SyncHostedGridWidth();
        root.AttachedToVisualTree += (_, _) =>
        {
            var top = TopLevel.GetTopLevel(root);
            if (!ReferenceEquals(watchedTop, top))
            {
                if (watchedTop != null) watchedTop.SizeChanged -= onTopSizeChanged;
                watchedTop = top;
                if (watchedTop != null) watchedTop.SizeChanged += onTopSizeChanged;
            }
            SyncHostedGridWidth();
        };
        root.DetachedFromVisualTree += (_, _) =>
        {
            if (watchedTop != null) { watchedTop.SizeChanged -= onTopSizeChanged; watchedTop = null; }
        };
        root.SizeChanged += (_, _) => SyncHostedGridWidth();

        formBox.Children.Add(Field("Preset", presetCmb));
        formBox.Children.Add(HGrid(Field("Name", nameIn), Field("Role (optional)", roleIn)));
        formBox.Children.Add(HGrid(Field("Provider", provCmb), Field("Base URL", baseUrlIn)));
        formBox.Children.Add(Field("API key", keyRow, "Protected with Windows DPAPI on this PC; never sent to LAN/remote views."));
        formBox.Children.Add(Field("Model", modelRow));
        formBox.Children.Add(Field("Models on this key", savedWrap, "Keep several models of this provider here and switch the active one without creating another agent."));
        formBox.Children.Add(testOut);
        formBox.Children.Add(discoveredWrap);
        formBox.Children.Add(HGrid(Field("Reasoning effort", effCmb), Field("Context window (tokens)", ctxIn)));
        formBox.Children.Add(HGrid(Field("Max output tokens", maxOutIn), Field("Max tool steps per turn", maxStepsIn)));
        UpdateHGridCols(620);
        formBox.Children.Add(enabledChk);
        var formActs = new DockPanel { LastChildFill = false, Margin = new Thickness(0, 4, 0, 0) };
        DockPanel.SetDock(deleteFormBtn, Dock.Left);
        var rightFormBtns = Row(Btn("Cancel", ShowList), saveFormBtn);
        ((Control)rightFormBtns).HorizontalAlignment = HorizontalAlignment.Right;
        DockPanel.SetDock(rightFormBtns, Dock.Right);
        formActs.Children.Add(deleteFormBtn);
        formActs.Children.Add(rightFormBtns);
        formBox.Children.Add(formActs);

        Action<JsonObject> onState = s => UiKit.Ui(() =>
        {
            if (listBox.IsVisible && s?["hostedAgents"] is JsonArray ha) RenderList(ha);
        });
        app.OnUiState += onState;
        SafeAsync(async () => RenderList(await Core.Get(() => app.HostedSnapshot())));

        return new PanelSpec
        {
            Title = "API & local agents",
            Width = 660,
            Body = root,
            Footer = Footer(Btn("Done", host.ClosePanel, "primary")),
            OnBack = () => { if (!formBox.IsVisible) return false; ShowList(); return true; },
            OnClosed = () =>
            {
                app.OnUiState -= onState;
                if (watchedTop != null) { watchedTop.SizeChanged -= onTopSizeChanged; watchedTop = null; }
            },
        };
    }

    // ───────────── Settings ─────────────
    public static PanelSpec Settings(KeylessHarness.App app, IPanelHost host, JsonObject snap, double fontSize, Action<double> setFont)
    {
        var s = snap["settings"] as JsonObject ?? new JsonObject();
        int N(string k, int d) => (int)Js.NumOr(s[k], d);
        bool On(string k, bool d) => s[k] is null ? d : Js.Truthy(s[k]);

        var ngrok = Input("", Js.Truthy(snap["hasNgrokToken"]) ? "Saved. Paste a new token to replace it" : "Paste your ngrok authtoken", true, true);
        var root = Input(Js.Str(snap["root"]), "Working folder", false, true);
        var defWs = Input(Js.Str(snap["defaultWorkspaceDir"], Js.Str(s["defaultWorkspaceDir"])), "~/.keyless/workspace", false, true);
        var codeModes = new[] { "off", "hybrid", "strict" };
        var codeMode = new ComboBox
        {
            ItemsSource = new[] { "Off (all tools visible)", "Hybrid (chat + Code Mode)", "Strict (search_tools + execute_code)" }.Select(Loc.T).ToArray(),
            SelectedIndex = Math.Max(0, Array.IndexOf(codeModes, Js.Str(s["codeMode"], "off"))),
            MinWidth = 170,
            MaxWidth = 360,
        };
        var full = new CheckBox { Content = "Full access to the PC (any folder, no confirmations)", IsChecked = On("fullAccess", false) };
        var auto = new CheckBox { Content = "Do not ask for confirmations (auto mode)", IsChecked = Js.Str(s["mode"]) == "auto" };
        var cc = new CheckBox { Content = "Confirm terminal commands", IsChecked = On("confirmCommands", true) };
        var cw = new CheckBox { Content = "Confirm file writes and edits", IsChecked = On("confirmWrites", true) };
        var safe = new CheckBox { Content = "Run safe read-only commands without asking (ls, git status…)", IsChecked = On("autoSafe", false) };
        var mem = new CheckBox { Content = "Long-term memory for the agent", IsChecked = On("memory", true) };
        var any = new CheckBox { Content = "Allow access outside the working folder", IsChecked = On("allowAnywhere", false) };
        var thoughts = new CheckBox { Content = "Show the agent's thoughts in the chat", IsChecked = On("showThoughts", true) };
        var sysInChat = new CheckBox { Content = "Show program notices in the chat (errors, warnings, connections; otherwise only in the activity log)", IsChecked = On("systemInChat", false) };
        var soundNotif = new CheckBox { Content = "Notification sounds (approvals, polls, replies)", IsChecked = On("soundNotifications", true) };
        TextBox Num(int v) => new() { Text = v.ToString(), Width = 80, HorizontalContentAlignment = HorizontalAlignment.Right };
        var at = Num(N("approveTimeout", 75));
        var wait = Num(N("waitSeconds", 30));
        var ct = Num(N("commandTimeout", 60));
        var deny = new TextBox
        {
            AcceptsReturn = true, Height = 80, TextWrapping = TextWrapping.Wrap, FontFamily = Mono, Watermark = "One per line, text or regex. Example: git push",
            Text = string.Join("\n", ((s["denyPatterns"] as JsonArray) ?? new JsonArray()).Select(x => Js.Str(x))),
        };
        static bool HexParse(string raw, out Color c) { c = default; return !string.IsNullOrWhiteSpace(raw) && raw.Trim().StartsWith('#') && Color.TryParse(raw.Trim(), out c); }
        var font = new ComboBox { ItemsSource = new[] { "Small", "Normal", "Large" }.Select(Loc.T).ToArray(), SelectedIndex = fontSize <= 13 ? 0 : fontSize >= 16 ? 2 : 1, MinWidth = 140, MaxWidth = 240 };
        var themeIds = ThemePresetList.Select(t => t.id).ToArray();
        var theme = new ComboBox { ItemsSource = ThemePresetList.Select(t => Loc.T(t.label)).ToArray(), SelectedIndex = Math.Max(0, Array.IndexOf(themeIds, Js.Str(s["themePreset"], "keyless"))), MinWidth = 170, MaxWidth = 300 };
        var sysAccHex = Js.Str(snap["systemAccent"], "");
        var hasSysAcc = HexParse(sysAccHex, out var sysAccColor);
        var sysAccDot = new Border
        {
            Name = "SysAccentDot",
            Width = 10,
            Height = 10,
            CornerRadius = new CornerRadius(5),
            BorderBrush = Edge2,
            BorderThickness = new Thickness(1),
            Background = hasSysAcc ? new SolidColorBrush(sysAccColor) : Surface2,
            VerticalAlignment = VerticalAlignment.Center,
            IsVisible = hasSysAcc,
        };
        if (hasSysAcc) ToolTip.SetTip(sysAccDot, sysAccHex);
        var sysAccRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 7, VerticalAlignment = VerticalAlignment.Center };
        sysAccRow.Children.Add(T("Use Windows system accent", 13, Text));
        sysAccRow.Children.Add(sysAccDot);
        var useSysAccent = new CheckBox
        {
            Content = sysAccRow,
            IsChecked = On("useSystemAccent", false),
        };
        var curScale = Math.Round(Math.Clamp(Js.NumOr(s["uiScale"], 1.0), 0.75, 1.50), 2);
        var scaleValText = new TextBlock
        {
            Name = "ScaleValueText",
            Text = $"{(int)Math.Round(curScale * 100)}%",
            FontSize = 12.5,
            FontFamily = Mono,
            Foreground = Text,
            MinWidth = 44,
            TextAlignment = TextAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        void SetScaleVal(double next)
        {
            curScale = Math.Round(Math.Clamp(next, 0.75, 1.50), 2);
            scaleValText.Text = $"{(int)Math.Round(curScale * 100)}%";
        }
        Button ScaleBtn(string label, Action onClick)
        {
            var b = Btn(label, onClick);
            b.Padding = new Thickness(9, 4);
            b.MinWidth = 30;
            return b;
        }
        var scaleDn = ScaleBtn("−", () => SetScaleVal(curScale - 0.1));
        var scaleUp = ScaleBtn("+", () => SetScaleVal(curScale + 0.1));
        var scaleRst = ScaleBtn("100%", () => SetScaleVal(1.0));
        var uiScale = Row(scaleDn, scaleValText, scaleUp, scaleRst);
        var customCss = new TextBox
        {
            AcceptsReturn = true, Height = 100, TextWrapping = TextWrapping.Wrap, FontFamily = Mono,
            Watermark = ":root { --accent: #c3c6d7; --bg: #060608; }",
            Text = Js.Str(snap["customCss"], ""),
        };
        static string StripPalBlock(string css) => ThemeCss.StripPalette(css);
        static Color MixC(Color a, Color b, double t) => Color.FromRgb((byte)Math.Clamp((int)Math.Round(a.R + (b.R - a.R) * t), 0, 255), (byte)Math.Clamp((int)Math.Round(a.G + (b.G - a.G) * t), 0, 255), (byte)Math.Clamp((int)Math.Round(a.B + (b.B - a.B) * t), 0, 255));
        static string HexStr(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";
        static double LumC(Color c) => (0.2126 * c.R + 0.7152 * c.G + 0.0722 * c.B) / 255.0;
        static (double h, double s, double v) RgbToHsv(Color c)
        {
            double r = c.R / 255.0, g = c.G / 255.0, b = c.B / 255.0;
            double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b));
            double d = max - min;
            double h = 0;
            if (d > 1e-6)
            {
                if (max == r) h = 60 * (((g - b) / d) % 6);
                else if (max == g) h = 60 * ((b - r) / d + 2);
                else h = 60 * ((r - g) / d + 4);
                if (h < 0) h += 360;
            }
            double s = max <= 1e-6 ? 0 : d / max;
            return (h, s, max);
        }
        static Color HsvToRgb(double h, double s, double v)
        {
            h = ((h % 360) + 360) % 360;
            s = Math.Clamp(s, 0, 1);
            v = Math.Clamp(v, 0, 1);
            double c = v * s, x = c * (1 - Math.Abs((h / 60.0) % 2 - 1)), m = v - c;
            var (r1, g1, b1) = h < 60 ? (c, x, 0.0)
                : h < 120 ? (x, c, 0.0)
                : h < 180 ? (0.0, c, x)
                : h < 240 ? (0.0, x, c)
                : h < 300 ? (x, 0.0, c)
                : (c, 0.0, x);
            return Color.FromRgb(
                (byte)Math.Clamp((int)Math.Round((r1 + m) * 255), 0, 255),
                (byte)Math.Clamp((int)Math.Round((g1 + m) * 255), 0, 255),
                (byte)Math.Clamp((int)Math.Round((b1 + m) * 255), 0, 255));
        }

        var origPreset = Js.Str(s["themePreset"], "keyless");
        var origUseSysAcc = On("useSystemAccent", false);
        var origCss = Js.Str(snap["customCss"], "");
        var saved = false;
        var suppressPalSync = false;
        var suppressCssSync = false;
        var palDirty = false;
        void PreviewTheme()
        {
            var tp = themeIds[Math.Clamp(theme.SelectedIndex, 0, themeIds.Length - 1)];
            UiKit.ApplyTheme(tp, customCss.Text ?? "", useSysAccent.IsChecked == true, sysAccHex);
        }
        Dictionary<string, string> CurVars(bool includeCss = true) => ResolveThemeVars(
            themeIds[Math.Clamp(theme.SelectedIndex, 0, themeIds.Length - 1)],
            includeCss ? customCss.Text : "",
            useSysAccent.IsChecked == true,
            sysAccHex);
        (Button sw, TextBox box) PalItem(string key) => (
            new Button
            {
                Name = $"PalSwatch_{key}",
                Width = 26,
                Height = 26,
                CornerRadius = new CornerRadius(6),
                BorderBrush = Edge2,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(0),
                VerticalAlignment = VerticalAlignment.Center,
            },
            new TextBox
            {
                Name = $"PalHex_{key}",
                FontFamily = Mono,
                FontSize = 11.5,
                Padding = new Thickness(6, 3),
                MinHeight = 24,
            }
        );
        var (swBg, palBg) = PalItem("bg"); var (swSide, palSide) = PalItem("side"); var (swPanel, palPanel) = PalItem("panel");
        var (swText, palText) = PalItem("text"); var (swAcc, palAcc) = PalItem("accent"); var (swEdge, palEdge) = PalItem("edge");
        var palLast = new Dictionary<TextBox, string>();
        void RefreshPalBoxes(Dictionary<string, string> dv)
        {
            suppressPalSync = true;
            void SetOne(Button sw, TextBox bx, string val)
            {
                palLast[bx] = val;
                bx.Text = val;
                sw.Background = HexParse(val, out var c) ? new SolidColorBrush(c) : Surface2;
            }
            SetOne(swBg, palBg, dv.GetValueOrDefault("bg", "#060608"));
            SetOne(swSide, palSide, dv.GetValueOrDefault("side", "#09090C"));
            SetOne(swPanel, palPanel, dv.GetValueOrDefault("panel", "#111115"));
            SetOne(swText, palText, dv.GetValueOrDefault("text", "#F5F5F7"));
            SetOne(swAcc, palAcc, dv.GetValueOrDefault("accent", "#C3C6D7"));
            SetOne(swEdge, palEdge, dv.GetValueOrDefault("line2", dv.GetValueOrDefault("edge2", "#2E2E38")));
            suppressPalSync = false;
        }
        RefreshPalBoxes(CurVars());
        void SyncPaletteToCss()
        {
            var raw = StripPalBlock(customCss.Text);
            var bg = (palBg.Text ?? "").Trim(); var side = (palSide.Text ?? "").Trim(); var panel = (palPanel.Text ?? "").Trim();
            var tx = (palText.Text ?? "").Trim(); var acc = (palAcc.Text ?? "").Trim(); var ed = (palEdge.Text ?? "").Trim();
            var lines = new List<string>();
            void AddVar(string k, string v) { if (!string.IsNullOrWhiteSpace(v)) lines.Add($"  --{k}: {v};"); }
            if (HexParse(bg, out var bgC) && HexParse(panel, out var pnC) && HexParse(tx, out var txC) && HexParse(acc, out var acC) && HexParse(ed, out var edC))
            {
                var light = LumC(bgC) > 0.55;
                AddVar("bg", bg); AddVar("side", side); AddVar("panel", panel);
                AddVar("panel2", HexStr(MixC(pnC, txC, light ? 0.08 : 0.06)));
                AddVar("term", HexStr(MixC(bgC, pnC, 0.35)));
                AddVar("text", tx); AddVar("muted", HexStr(MixC(txC, bgC, 0.34))); AddVar("faint", HexStr(MixC(txC, bgC, 0.56)));
                AddVar("line", HexStr(MixC(edC, bgC, 0.52))); AddVar("line2", ed); AddVar("edge2", ed);
                AddVar("accent", acc); AddVar("accent-hi", HexStr(MixC(acC, light ? Colors.Black : Colors.White, 0.2)));
                AddVar("accent-bg", HexStr(MixC(bgC, acC, light ? 0.12 : 0.16))); AddVar("accent-line", HexStr(MixC(bgC, acC, 0.36)));
                AddVar("accent-ink", LumC(acC) > 0.45 ? "#07080D" : "#FFFFFF");
            }
            else
            {
                AddVar("bg", bg); AddVar("side", side); AddVar("panel", panel); AddVar("text", tx); AddVar("accent", acc);
                AddVar("edge2", ed); AddVar("line2", ed);
            }
            suppressCssSync = true;
            try
            {
                if (lines.Count > 0)
                    customCss.Text = ThemeCss.WithPalette(raw, lines);
                else
                    customCss.Text = raw.Trim();
            }
            finally { suppressCssSync = false; }
        }

        Flyout BuildColorPickerFlyout(string lbl, TextBox hexBox)
        {
            const double svW = 196, svH = 124, hueH = 14;
            double hue = 225, sat = 0.2, val = 0.8;
            bool pickerInternal = false;

            var hueRect = new Border { CornerRadius = new CornerRadius(6) };
            var valRect = new Border
            {
                CornerRadius = new CornerRadius(6),
                Background = new LinearGradientBrush
                {
                    StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                    EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
                    GradientStops = { new GradientStop(Color.FromArgb(0, 0, 0, 0), 0), new GradientStop(Color.FromArgb(255, 0, 0, 0), 1) },
                },
            };
            var svThumb = new Border
            {
                Width = 12, Height = 12, CornerRadius = new CornerRadius(6),
                BorderBrush = Brushes.White, BorderThickness = new Thickness(2),
                Background = Brushes.Transparent, IsHitTestVisible = false,
            };
            var svCanvas = new Canvas { Name = "ColorSvCanvas", Width = svW, Height = svH, Background = Brushes.Transparent };
            svCanvas.Children.Add(svThumb);
            var svBox = new Border
            {
                Width = svW, Height = svH, CornerRadius = new CornerRadius(6),
                BorderBrush = Edge2, BorderThickness = new Thickness(1), ClipToBounds = true,
                Child = new Grid { Children = { hueRect, valRect, svCanvas } },
            };

            var hueThumb = new Border
            {
                Width = 5, Height = hueH, CornerRadius = new CornerRadius(2),
                Background = Brushes.White, BorderBrush = Brushes.Black, BorderThickness = new Thickness(1),
                IsHitTestVisible = false,
            };
            var hueCanvas = new Canvas { Name = "ColorHueCanvas", Width = svW, Height = hueH, Background = Brushes.Transparent };
            hueCanvas.Children.Add(hueThumb);
            var hueBar = new Border
            {
                Width = svW, Height = hueH, CornerRadius = new CornerRadius(7),
                BorderBrush = Edge2, BorderThickness = new Thickness(1), ClipToBounds = true,
                Background = new LinearGradientBrush
                {
                    StartPoint = new RelativePoint(0, 0.5, RelativeUnit.Relative),
                    EndPoint = new RelativePoint(1, 0.5, RelativeUnit.Relative),
                    GradientStops =
                    {
                        new GradientStop(Color.Parse("#FF0000"), 0.000),
                        new GradientStop(Color.Parse("#FFFF00"), 0.167),
                        new GradientStop(Color.Parse("#00FF00"), 0.333),
                        new GradientStop(Color.Parse("#00FFFF"), 0.500),
                        new GradientStop(Color.Parse("#0000FF"), 0.667),
                        new GradientStop(Color.Parse("#FF00FF"), 0.833),
                        new GradientStop(Color.Parse("#FF0000"), 1.000),
                    },
                },
                Child = hueCanvas,
            };

            var previewSw = new Border { Width = 24, Height = 24, CornerRadius = new CornerRadius(6), BorderBrush = Edge2, BorderThickness = new Thickness(1) };
            var pickerHex = new TextBox { Name = "ColorPickerHex", Width = 92, FontFamily = Mono, FontSize = 12, Padding = new Thickness(6, 4), MinHeight = 26 };
            Flyout fly = null;
            var doneBtn = Btn("Done", () => fly?.Hide(), "primary");
            doneBtn.Padding = new Thickness(10, 4);

            void UpdateVisuals(Color c, bool writeHex)
            {
                hueRect.Background = new LinearGradientBrush
                {
                    StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                    EndPoint = new RelativePoint(1, 0, RelativeUnit.Relative),
                    GradientStops = { new GradientStop(Colors.White, 0), new GradientStop(HsvToRgb(hue, 1, 1), 1) },
                };
                Canvas.SetLeft(svThumb, Math.Clamp(sat, 0, 1) * svW - 6);
                Canvas.SetTop(svThumb, Math.Clamp(1 - val, 0, 1) * svH - 6);
                Canvas.SetLeft(hueThumb, Math.Clamp(hue / 360.0, 0, 1) * (svW - 5));
                previewSw.Background = new SolidColorBrush(c);
                if (writeHex)
                {
                    pickerInternal = true;
                    var hex = HexStr(c);
                    pickerHex.Text = hex;
                    hexBox.Text = hex;
                    pickerInternal = false;
                }
            }

            void PickSv(Point p)
            {
                sat = Math.Clamp(p.X / svW, 0, 1);
                val = Math.Clamp(1 - p.Y / svH, 0, 1);
                UpdateVisuals(HsvToRgb(hue, sat, val), writeHex: true);
            }
            void PickHue(Point p)
            {
                hue = Math.Clamp(p.X / svW, 0, 1) * 359.9;
                UpdateVisuals(HsvToRgb(hue, sat, val), writeHex: true);
            }

            svCanvas.PointerPressed += (_, e) => { if (e.GetCurrentPoint(svCanvas).Properties.IsLeftButtonPressed) { e.Pointer.Capture(svCanvas); PickSv(e.GetPosition(svCanvas)); e.Handled = true; } };
            svCanvas.PointerMoved += (_, e) => { if (e.GetCurrentPoint(svCanvas).Properties.IsLeftButtonPressed) { PickSv(e.GetPosition(svCanvas)); e.Handled = true; } };
            svCanvas.PointerReleased += (_, e) => { e.Pointer.Capture(null); };

            hueCanvas.PointerPressed += (_, e) => { if (e.GetCurrentPoint(hueCanvas).Properties.IsLeftButtonPressed) { e.Pointer.Capture(hueCanvas); PickHue(e.GetPosition(hueCanvas)); e.Handled = true; } };
            hueCanvas.PointerMoved += (_, e) => { if (e.GetCurrentPoint(hueCanvas).Properties.IsLeftButtonPressed) { PickHue(e.GetPosition(hueCanvas)); e.Handled = true; } };
            hueCanvas.PointerReleased += (_, e) => { e.Pointer.Capture(null); };

            pickerHex.TextChanged += (_, _) =>
            {
                if (pickerInternal) return;
                if (HexParse(pickerHex.Text ?? "", out var c))
                {
                    var (nh, ns, nv) = RgbToHsv(c);
                    if (ns > 1e-4) hue = nh;
                    sat = ns; val = nv;
                    pickerInternal = true;
                    hexBox.Text = HexStr(c);
                    UpdateVisuals(c, writeHex: false);
                    pickerInternal = false;
                }
            };

            var quickRow = new WrapPanel { Orientation = Orientation.Horizontal };
            foreach (var presetHex in new[] { "#060608", "#111115", "#1E1E2E", "#F6F6F8", "#F5F5F7", "#C3C6D7", "#7DD3FC", "#3FD68A" })
            {
                var pc = Color.Parse(presetHex);
                var qb = new Button
                {
                    Width = 20, Height = 20, Margin = new Thickness(0, 0, 4, 0), Padding = new Thickness(0),
                    CornerRadius = new CornerRadius(5), Background = new SolidColorBrush(pc),
                    BorderBrush = Edge2, BorderThickness = new Thickness(1),
                };
                ToolTip.SetTip(qb, presetHex);
                qb.Click += (_, _) =>
                {
                    var (nh, ns, nv) = RgbToHsv(pc);
                    if (ns > 1e-4) hue = nh;
                    sat = ns; val = nv;
                    UpdateVisuals(pc, writeHex: true);
                };
                quickRow.Children.Add(qb);
            }

            var foot = new DockPanel();
            DockPanel.SetDock(doneBtn, Dock.Right);
            foot.Children.Add(doneBtn);
            foot.Children.Add(Row(previewSw, pickerHex));

            var panel = new StackPanel { Spacing = 8, Width = svW, Margin = new Thickness(4) };
            panel.Children.Add(T(lbl, 11.5, Text2, FontWeight.SemiBold));
            panel.Children.Add(svBox);
            panel.Children.Add(hueBar);
            panel.Children.Add(quickRow);
            panel.Children.Add(foot);

            fly = new Flyout { Content = panel, Placement = PlacementMode.BottomEdgeAlignedLeft };
            fly.Opening += (_, _) =>
            {
                var c = HexParse(hexBox.Text ?? "", out var parsed) ? parsed : Colors.Black;
                var (nh, ns, nv) = RgbToHsv(c);
                if (ns > 1e-4) hue = nh;
                sat = ns; val = nv;
                pickerInternal = true;
                pickerHex.Text = HexStr(c);
                UpdateVisuals(c, writeHex: false);
                pickerInternal = false;
            };
            return fly;
        }

        var palGrid = new Grid
        {
            Name = "PaletteGrid",
            ColumnDefinitions = new ColumnDefinitions("*,8,*,8,*"),
            RowDefinitions = new RowDefinitions("Auto,8,Auto"),
        };
        var palCards = new List<Border>();
        bool? palThreeCol = true;
        void LayoutPalGrid(double w)
        {
            if (w <= 0) return;
            var three = w >= 480;
            if (palThreeCol == three) return;
            palThreeCol = three;
            palGrid.ColumnDefinitions = three ? new ColumnDefinitions("*,8,*,8,*") : new ColumnDefinitions("*,8,*");
            palGrid.RowDefinitions = three ? new RowDefinitions("Auto,8,Auto") : new RowDefinitions("Auto,8,Auto,8,Auto");
            var cols = three ? 3 : 2;
            for (int i = 0; i < palCards.Count; i++)
            {
                Grid.SetColumn(palCards[i], (i % cols) * 2);
                Grid.SetRow(palCards[i], (i / cols) * 2);
            }
        }
        palGrid.SizeChanged += (_, e) => LayoutPalGrid(e.NewSize.Width);
        var palDefs = new[]
        {
            ("Background", swBg, palBg),
            ("Sidebar", swSide, palSide),
            ("Surface", swPanel, palPanel),
            ("Text", swText, palText),
            ("Accent", swAcc, palAcc),
            ("Borders", swEdge, palEdge),
        };
        for (int pi = 0; pi < palDefs.Length; pi++)
        {
            var (lbl, sw, box) = palDefs[pi];
            ToolTip.SetTip(sw, Loc.T("Pick color"));
            sw.Flyout = BuildColorPickerFlyout(lbl, box);
            box.TextChanged += (_, _) =>
            {
                var cur = (box.Text ?? "").Trim();
                var valid = HexParse(cur, out var c);
                sw.Background = valid ? new SolidColorBrush(c) : Surface2;
                if (suppressPalSync || (palLast.TryGetValue(box, out var prev) && string.Equals(prev, cur, StringComparison.OrdinalIgnoreCase)))
                    return;
                palLast[box] = cur;
                palDirty = true;
                if (valid)
                {
                    SyncPaletteToCss();
                    PreviewTheme();
                }
            };
            box.LostFocus += (_, _) =>
            {
                if (!suppressPalSync && palDirty)
                {
                    SyncPaletteToCss();
                    PreviewTheme();
                }
            };
            var meta = new StackPanel { Spacing = 2 };
            meta.Children.Add(T(lbl, 11, Text3));
            meta.Children.Add(box);
            var cellDock = new DockPanel();
            sw.Margin = new Thickness(0, 0, 8, 0);
            DockPanel.SetDock(sw, Dock.Left);
            cellDock.Children.Add(sw);
            cellDock.Children.Add(meta);
            var cellCard = Card(cellDock, Code, Edge, 7, 8);
            Grid.SetColumn(cellCard, (pi % 3) * 2);
            Grid.SetRow(cellCard, (pi / 3) * 2);
            palCards.Add(cellCard);
            palGrid.Children.Add(cellCard);
        }
        theme.SelectionChanged += (_, _) =>
        {
            suppressCssSync = true;
            customCss.Text = ThemeCss.ForPickedPreset(customCss.Text);
            suppressCssSync = false;
            palDirty = false;
            RefreshPalBoxes(CurVars());
            PreviewTheme();
        }; // a picked preset wins: the old @palette block would paint over it
        useSysAccent.IsCheckedChanged += (_, _) => { RefreshPalBoxes(CurVars()); PreviewTheme(); };
        customCss.TextChanged += (_, _) =>
        {
            if (suppressCssSync) return;
            palDirty = false;
            RefreshPalBoxes(CurVars());
            PreviewTheme();
        };
        var resetPal = Btn("Reset palette", () =>
        {
            suppressCssSync = true;
            customCss.Text = StripPalBlock(customCss.Text).Trim();
            suppressCssSync = false;
            palDirty = false;
            RefreshPalBoxes(CurVars());
            PreviewTheme();
        });
        var resetCss = Btn("Reset CSS", () =>
        {
            suppressCssSync = true;
            customCss.Text = "";
            suppressCssSync = false;
            palDirty = false;
            RefreshPalBoxes(CurVars(includeCss: false));
            PreviewTheme();
        });
        var cssHintRow = new DockPanel();
        resetCss.Margin = new Thickness(8, 0, 0, 0);
        DockPanel.SetDock(resetCss, Dock.Right);
        cssHintRow.Children.Add(resetCss);
        cssHintRow.Children.Add(T("Supports :root CSS variables in Desktop & Web, plus full CSS rules in Web UI.", 11.5, Text3, wrap: true));
        var cssBox = new StackPanel { Spacing = 6 };
        cssBox.Children.Add(customCss);
        cssBox.Children.Add(cssHintRow);
        var lan = new CheckBox { Content = "Phone over the same Wi-Fi", IsChecked = Js.Truthy(snap["lan"]) };
        var remote = new CheckBox { Content = "Phone over the internet (through the tunnel)", IsChecked = Js.Truthy(snap["remoteAccess"]) };
        var tunnelIds = KeylessHarness.App.TunnelProviders;
        var tunnel = new ComboBox { ItemsSource = new[] { "ngrok", "Cloudflare Tunnel", "Tailscale Funnel", "Automatic (sets itself up)" }.Select(Loc.T).ToArray(), SelectedIndex = Math.Max(0, Array.IndexOf(tunnelIds, Js.Str(snap["tunnelProvider"], "ngrok"))), MinWidth = 170, MaxWidth = 340 };
        var cfTok = Input("", Js.Truthy(snap["hasCloudflareToken"]) ? "Saved. Paste a new token to replace it, - to remove it" : "Empty: a quick tunnel (*.trycloudflare.com)", true, true);
        var pubUrl = Input(Js.Str(snap["publicUrl"]), "https://… (optional)", false, true);
        var proxyBox = Input(Js.Str(s["proxy"]), "http://127.0.0.1:7890 (empty: system default)", false, true);
        var pairOut = Sel("", 12.5, Green, mono: true);

        var browse = Btn("Browse…", () => SafeAsync(async () =>
        {
            var sp = host.Top?.StorageProvider;
            if (sp == null) return;
            var res = await sp.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Working folder", AllowMultiple = false });
            var p = res?.FirstOrDefault()?.TryGetLocalPath();
            if (!string.IsNullOrEmpty(p)) root.Text = p;
        }));
        var rootRow = new DockPanel();
        browse.Margin = new Thickness(8, 0, 0, 0);
        DockPanel.SetDock(browse, Dock.Right);
        rootRow.Children.Add(browse);
        rootRow.Children.Add(root);

        var browseDefWs = Btn("Browse…", () => SafeAsync(async () =>
        {
            var sp = host.Top?.StorageProvider;
            if (sp == null) return;
            var res = await sp.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Default workspace folder", AllowMultiple = false });
            var p = res?.FirstOrDefault()?.TryGetLocalPath();
            if (!string.IsNullOrEmpty(p)) defWs.Text = p;
        }));
        var defWsRow = new DockPanel();
        browseDefWs.Margin = new Thickness(8, 0, 0, 0);
        DockPanel.SetDock(browseDefWs, Dock.Right);
        defWsRow.Children.Add(browseDefWs);
        defWsRow.Children.Add(defWs);

        var langIds = new[] { "en", "ru" };
        var prevLang = Js.Str(s["lang"], Loc.Lang);
        var langBox = new ComboBox { ItemsSource = new[] { "English", "Русский" }, SelectedIndex = prevLang == "ru" ? 1 : 0, MinWidth = 140, MaxWidth = 260 };

        var body = new StackPanel { Spacing = 8 };
        body.Children.Add(Section("Confirmations"));
        body.Children.Add(full); body.Children.Add(auto); body.Children.Add(cc); body.Children.Add(cw); body.Children.Add(safe);
        body.Children.Add(LabeledRow("Wait for a confirmation, seconds (10–90)", at));
        body.Children.Add(Section("Agent"));
        body.Children.Add(LabeledRow("Code Mode", codeMode));
        body.Children.Add(LabeledRow("Wait for a message per call, seconds (5–90)", wait));
        body.Children.Add(LabeledRow("Default command timeout, seconds (1–95)", ct));
        body.Children.Add(mem); body.Children.Add(any);
        body.Children.Add(Field("Forbidden commands", deny));
        body.Children.Add(Row(Btn("API & local agents", () => host.OpenPanel(HostedAgents(app, host)), null, Ic.Code)));
        body.Children.Add(Section("Other devices"));
        body.Children.Add(lan); body.Children.Add(remote);
        body.Children.Add(Row(
            Btn("Get a pairing code", () => SafeAsync(async () =>
            {
                var r = await Core.GetAsync(async () =>
                {
                    if (!app.args.Lan && !app.args.Remote) return (JsonObject)null;
                    await app.RefreshPrimaryIp();
                    return app.OpenPairing();
                });
                if (r == null) { host.Toast("Turn on Wi-Fi or internet access and save first"); return; }
                var code = Js.Str(r["code"]);
                var urls = ((r["urls"] as JsonArray) ?? new JsonArray()).Select(x => Js.Str(x)).ToList();
                if (Js.Str(r["remoteUrl"]).Length > 0) urls.Add(Js.Str(r["remoteUrl"]));
                var codeFmt = code.Length >= 6 ? $"{code[..3]} {code[3..]}" : code;
                pairOut.Text = Loc.F("Code {0} · open {1}", codeFmt, urls.Count > 0 ? string.Join(" " + Loc.T("or") + " ", urls) : Loc.T("(no network address yet)"));
            })),
            Btn("Sign out all devices", () => SafeAsync(async () => { await Core.Do(app.RevokeDevices); host.Toast("All devices signed out"); }))));
        body.Children.Add(pairOut);
        body.Children.Add(Section("Connection"));
        body.Children.Add(Field("ngrok authtoken", ngrok, "Free account at dashboard.ngrok.com → Your Authtoken. The tunnel restarts as soon as you save."));
        body.Children.Add(LabeledRow("Tunnel for MCP", tunnel));
        body.Children.Add(Field("Cloudflare tunnel token", cfTok, "Optional. Empty: a quick tunnel without an account, at a new *.trycloudflare.com address on every start. A token of a named tunnel (Cloudflare dashboard → Networks → Tunnels) gives a fixed address: put it in Public address."));
        body.Children.Add(Field("Public address", pubUrl, "Optional fixed https address: your ngrok domain, or the hostname of the named Cloudflare tunnel. Tailscale Funnel uses this PC's *.ts.net name by itself. Automatic: Tailscale if it is installed (installs and signs in by itself on Windows, opens the sign-in page), otherwise ngrok with a token, otherwise a Cloudflare quick tunnel."));
        body.Children.Add(Field("Proxy for the internet", proxyBox, "http://host:port, https://host:port or socks5://host:port. Used by the web tools (fetch_url, http_request, download_file), the update check, the tool downloads and the tunnels (ngrok, cloudflared, tailscale). Empty: the system proxy of Windows, or a direct connection when it has none."));
        body.Children.Add(Field("Working folder", rootRow, "Active workspace folder (applies immediately)."));
        body.Children.Add(Field("Default workspace (\"No Project\" folder)", defWsRow, "Used when no project is selected (default: ~/.keyless/workspace)."));
        body.Children.Add(Section("Interface"));
        body.Children.Add(thoughts);
        body.Children.Add(sysInChat);
        body.Children.Add(soundNotif);
        body.Children.Add(LabeledRow("Text size", font));
        body.Children.Add(LabeledRow("Language", langBox));
        body.Children.Add(LabeledRow("Theme", theme));
        body.Children.Add(useSysAccent);
        body.Children.Add(Field("Custom palette", palGrid));
        body.Children.Add(Row(resetPal));
        body.Children.Add(LabeledRow("Interface scale (Ctrl+- / Ctrl+=)", uiScale));
        body.Children.Add(Field("Custom CSS (~/.keyless/theme.css)", cssBox));

        // Updates section
        var autoUpd = new CheckBox { Content = Loc.T("Check for updates automatically"), IsChecked = On("autoCheckUpdates", true) };
        var updStatusText = new TextBlock { FontSize = 12.5, Foreground = Text2, TextWrapping = TextWrapping.Wrap };
        var updNotesText = new SelectableTextBlock { FontSize = 12, Foreground = Text3, TextWrapping = TextWrapping.Wrap, FontFamily = Mono };
        var updNotesCard = Card(new ScrollViewer { MaxHeight = 140, Content = updNotesText }, Code, Edge, 8);
        updNotesCard.IsVisible = false;
        Button updInstallBtn = null, updOpenBtn = null;
        string updReleaseUrl = "https://github.com/" + KeylessHarness.App.UPDATE_REPO + "/releases";

        void RenderUpdateUi(JsonObject u)
        {
            var st = Js.Str(u?["state"], "idle");
            var cur = Js.Str(u?["current"], KeylessHarness.App.Version);
            var latest = Js.Str(u?["latest"]);
            var has = Js.Truthy(u?["hasUpdate"]);
            var canInst = Js.Truthy(u?["canInstall"]);
            var pct = (int)Js.NumOr(u?["progress"], 0);
            var err = Js.Str(u?["error"]);
            var notes = Js.Str(u?["notes"]);
            var url = Js.Str(u?["releaseUrl"]);
            if (url.Length > 0) updReleaseUrl = url;
            updStatusText.Foreground = st == "error" ? Red : (has ? Accent : Text2);
            updStatusText.Text = st switch
            {
                "checking" => Loc.T("Checking for updates..."),
                "available" => Loc.F("Version v{0} is available (installed: v{1}).", latest, cur),
                "up_to_date" => Loc.F("You are up to date (v{0}).", cur),
                "downloading" => Loc.F("Downloading v{0} ({1}%)...", latest, pct),
                "installing" => Loc.F("Installing v{0} and restarting...", latest),
                "downloaded" => Loc.F("Update v{0} downloaded: {1}", latest, Js.Str(u?["downloadedPath"])),
                "error" => Loc.F("Update check failed: {0}", err),
                _ => Loc.F("Installed version: v{0}", cur),
            };
            updNotesCard.IsVisible = notes.Length > 0 && has;
            if (updNotesCard.IsVisible) updNotesText.Text = notes;
            if (updInstallBtn != null)
            {
                updInstallBtn.IsVisible = has && canInst && st != "installing";
                updInstallBtn.IsEnabled = st != "downloading" && st != "installing";
            }
            if (updOpenBtn != null) updOpenBtn.IsVisible = has || updReleaseUrl.Length > 0;
        }

        updInstallBtn = Btn("Install & restart", () => SafeAsync(async () =>
        {
            updInstallBtn.IsEnabled = false;
            var poll = new Avalonia.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
            poll.Tick += (_, _) => SafeAsync(async () => RenderUpdateUi(await Core.Get(app.UpdateSnapshot)));
            poll.Start();
            try
            {
                var (ok, err) = await Core.GetAsync(() => app.InstallUpdateAsync());
                RenderUpdateUi(await Core.Get(app.UpdateSnapshot));
                if (!ok && !string.IsNullOrEmpty(err)) host.Toast(err);
            }
            finally { poll.Stop(); }
        }), "primary");
        var updCheckBtn = Btn("Check for updates", () => SafeAsync(async () =>
        {
            updStatusText.Text = Loc.T("Checking for updates...");
            var u = await Core.GetAsync(() => app.CheckForUpdatesAsync(manual: true));
            RenderUpdateUi(u);
        }));
        updOpenBtn = Btn("Releases", () => KeylessHarness.App.OpenInSystemShell(updReleaseUrl));
        RenderUpdateUi(snap["update"] as JsonObject);

        body.Children.Add(Section("Updates"));
        body.Children.Add(autoUpd);
        body.Children.Add(updStatusText);
        body.Children.Add(updNotesCard);
        body.Children.Add(Row(updCheckBtn, updInstallBtn, updOpenBtn));

        var save = Btn("Save", () => SafeAsync(async () =>
        {
            if (palDirty) SyncPaletteToCss();
            int I(TextBox b, int d) => int.TryParse(b.Text, out var v) && v > 0 ? v : d;
            var fs = font.SelectedIndex == 0 ? 13 : font.SelectedIndex == 2 ? 16 : 14;
            var patch = new JsonObject
            {
                ["fullAccess"] = full.IsChecked == true,
                ["mode"] = auto.IsChecked == true ? "auto" : "ask",
                ["confirmCommands"] = cc.IsChecked == true,
                ["confirmWrites"] = cw.IsChecked == true,
                ["autoSafe"] = safe.IsChecked == true,
                ["approveTimeout"] = I(at, 75),
                ["waitSeconds"] = I(wait, 30),
                ["commandTimeout"] = I(ct, 60),
                ["memory"] = mem.IsChecked == true,
                ["allowAnywhere"] = any.IsChecked == true,
                ["showThoughts"] = thoughts.IsChecked == true,
                ["systemInChat"] = sysInChat.IsChecked == true,
                ["soundNotifications"] = soundNotif.IsChecked == true,
                ["autoCheckUpdates"] = autoUpd.IsChecked == true,
                ["themePreset"] = themeIds[Math.Clamp(theme.SelectedIndex, 0, themeIds.Length - 1)],
                ["useSystemAccent"] = useSysAccent.IsChecked == true,
                ["uiScale"] = curScale,
                ["customCss"] = customCss.Text ?? "",
                ["denyPatterns"] = Js.StrArr((deny.Text ?? "").Split('\n')),
                ["lan"] = lan.IsChecked == true,
                ["remoteAccess"] = remote.IsChecked == true,
                ["root"] = (root.Text ?? "").Trim(),
                ["defaultWorkspaceDir"] = (defWs.Text ?? "").Trim(),
                ["codeMode"] = codeModes[Math.Clamp(codeMode.SelectedIndex, 0, codeModes.Length - 1)],
                ["ngrokToken"] = (ngrok.Text ?? "").Trim(),
                ["tunnelProvider"] = tunnelIds[Math.Clamp(tunnel.SelectedIndex, 0, tunnelIds.Length - 1)],
                ["cloudflareToken"] = (cfTok.Text ?? "").Trim(),
                ["publicUrl"] = (pubUrl.Text ?? "").Trim(),
                ["proxy"] = (proxyBox.Text ?? "").Trim(),
                ["lang"] = langIds[Math.Clamp(langBox.SelectedIndex, 0, langIds.Length - 1)],
            };
            var (ok, err) = await Core.GetAsync(() => app.UpdateSettingsFromUi(patch, true));
            if (!ok) { host.Toast(err); return; }
            saved = true;
            setFont(fs);
            var nextLang = Js.Str(patch["lang"], prevLang);
            host.Toast(nextLang != prevLang ? Loc.T("Language saved — restart app to apply everywhere") : Loc.T("Settings saved"));
            host.ClosePanel();
        }), "primary");

        return new PanelSpec
        {
            Title = "Settings",
            Width = 620,
            Body = body,
            Footer = Footer(Btn("Cancel", host.ClosePanel), save),
            OnClosed = () => { if (!saved) UiKit.ApplyTheme(origPreset, origCss, origUseSysAcc, sysAccHex); },
        };
    }

    // ───────────── P-40 & P-41: Telemetry HUD & Turn Inspector ─────────────
    internal static Control BuildTelemetryContent(JsonObject tel)
    {
        var body = new StackPanel { Spacing = 12 };
        static Control SectionTitle(string title) => T(title, 12.5, Text2, FontWeight.SemiBold);
        static Control KeyValueGrid((string k, string v)[] rows)
        {
            var sp = new StackPanel { Spacing = 4 };
            foreach (var (k, v) in rows)
            {
                var d = new DockPanel();
                var val = Raw(v, 12.5, Text);
                val.FontFamily = Mono;
                DockPanel.SetDock(val, Dock.Right);
                d.Children.Add(val);
                d.Children.Add(T(k, 12.5, Text2));
                sp.Children.Add(d);
            }
            return Card(sp, Surface, Edge, 10, 8);
        }
        tel ??= new JsonObject();
        var io = tel["io"] as JsonObject ?? new JsonObject();
        var timing = tel["timing"] as JsonObject ?? new JsonObject();
        var usage = tel["usage"] as JsonObject ?? new JsonObject();

        // 1. Timing & traffic rates (P-40)
        body.Children.Add(SectionTitle("Timing & traffic"));
        var thinkMs = (long)Js.NumOr(timing["modelThinkTimeMs"], 0);
        var toolMs = (long)Js.NumOr(timing["toolTimeMs"], 0);
        body.Children.Add(KeyValueGrid(new[]
        {
            ("Model Think Time", Loc.F("{0:0.00} s", thinkMs / 1000.0)),
            ("Tool Time", Loc.F("{0:0.00} s", toolMs / 1000.0)),
            ("In flight", ((int)Js.NumOr(timing["inFlight"], 0)).ToString()),
            ("Rate (10s / 60s)", $"{(int)Js.NumOr(timing["rate10s"], 0)} / {(int)Js.NumOr(timing["rate60s"], 0)} calls"),
        }));

        // 2. Cache Hit %, cached/uncached/output & session cost (P-41)
        body.Children.Add(SectionTitle("Cache & cost"));
        var inp = (long)Js.NumOr(usage["inputTokens"], 0);
        var cached = (long)Js.NumOr(usage["cachedTokens"], 0);
        var uncached = (long)Js.NumOr(usage["uncachedTokens"], 0);
        var outp = (long)Js.NumOr(usage["outputTokens"], 0);
        var hit = Js.NumOr(usage["cacheHitPct"], 0);
        var cost = Js.NumOr(usage["estimatedCostUsd"], 0);
        body.Children.Add(KeyValueGrid(new[]
        {
            ("Cache Hit %", $"{hit:0.#}%"),
            ("Input (cached / uncached)", $"{cached:N0} / {uncached:N0} ({inp:N0} total)"),
            ("Output tokens", $"{outp:N0}"),
            ("Estimated session cost", $"${cost:0.####}"),
        }));

        // 3. MCP Context I/O Ledger (P-40)
        body.Children.Add(SectionTitle("MCP Context I/O Ledger"));
        var listB = (long)Js.NumOr(io["toolsListBytes"], 0);
        var fullB = (long)Js.NumOr(io["fullToolsBytes"], 0);
        var savedB = (long)Js.NumOr(io["savedByCodeModeBytes"], 0);
        var instrB = (long)Js.NumOr(io["instructionsBytes"], 0);
        var callB = (long)Js.NumOr(io["totalCallBytes"], 0);
        var calls = (int)Js.NumOr(io["callsCount"], 0);
        body.Children.Add(KeyValueGrid(new[]
        {
            ("tools/list payload", $"{listB:N0} B (full {fullB:N0} B, Code Mode saves {savedB:N0} B)"),
            ("get_instructions", $"{instrB:N0} B"),
            ("CallTool total", $"{calls} calls · {callB:N0} B (~{(long)Js.NumOr(io["totalCallTokens"], 0):N0} tok)"),
        }));

        if (io["topHeavy"] is JsonArray heavy && heavy.Count > 0)
        {
            body.Children.Add(T("Heaviest tool calls", 12, Text2, FontWeight.SemiBold));
            var hList = new StackPanel { Spacing = 4 };
            foreach (var h in heavy.OfType<JsonObject>())
                hList.Children.Add(Raw($"#{Js.Num(h["seq"]):0} {Js.Str(h["tool"])} — {Js.Num(h["bytes"]):N0} B (~{Js.Num(h["tokens"]):N0} tok) · {Js.Num(h["durationMs"]):0} ms", 12, Text2));
            body.Children.Add(Card(hList, Surface, Edge, 10, 8));
        }

        // 4. Turn Inspector chronology (P-41)
        body.Children.Add(SectionTitle("Turn Inspector"));
        var turns = tel["turns"] as JsonArray ?? new JsonArray();
        if (turns.Count == 0)
        {
            body.Children.Add(T("No tool steps recorded yet.", 12.5, Text3));
        }
        else
        {
            var tList = new StackPanel { Spacing = 4 };
            foreach (var step in turns.OfType<JsonObject>().Reverse().Take(25))
            {
                var err = Js.Truthy(step["isError"]) ? " [ERR]" : "";
                var th = (long)Js.NumOr(step["thinkBeforeMs"], 0);
                var thTxt = th > 0 ? Loc.F("think {0}ms ->", th) + " " : "";
                tList.Children.Add(Raw($"#{Js.Num(step["seq"]):0} {thTxt}{Js.Str(step["tool"])}{err} · {Js.Num(step["durationMs"]):0}ms · in {Js.Num(step["reqBytes"]):N0}B / out {Js.Num(step["resBytes"]):N0}B", 11.5, Js.Truthy(step["isError"]) ? Red : Text2));
            }
            body.Children.Add(Card(tList, Surface, Edge, 10, 8));
        }
        return body;
    }

    public static PanelSpec Telemetry(KeylessHarness.App app, IPanelHost host)
    {
        var spec = Agent(app, host, null, null, initialTab: "Telemetry");
        spec.Title = "Telemetry & Turn Inspector";
        return spec;
    }

    // ───────────── Files ─────────────
    public static PanelSpec Files(KeylessHarness.App app, IPanelHost host, string openFile)
    {
        var path = T("", 12, Text3);
        path.FontFamily = Mono;
        var content = new ContentControl();
        string current = app.ROOT;
        string backDir = null; // while a file is open: the folder its Back button returns to (Esc does the same)

        async Task LoadDir(string rel)
        {
            var j = await Core.Get(() => app.UiListDir(rel));
            current = Js.Str(j["abs"]);
            path.Text = current;
            var list = new StackPanel { Spacing = 1 };
            if (j["parent"] is not null)
            {
                var par = Js.Str(j["parent"]);
                list.Children.Add(EntryBtn(Ic.Back, "..", "", () => SafeAsync(() => LoadDir(par))));
            }
            foreach (var e in (j["entries"] as JsonArray) ?? new JsonArray())
            {
                var p = Js.Str(Js.Get(e, "path"));
                var dir = Js.Truthy(Js.Get(e, "dir"));
                list.Children.Add(EntryBtn(dir ? Ic.Folder : Ic.File, Js.Str(Js.Get(e, "name")), dir ? "" : KeylessHarness.App.FmtSize(Js.NumOr(Js.Get(e, "size"), 0)),
                    () => SafeAsync(() => dir ? LoadDir(p) : OpenFile(p))));
            }
            if (list.Children.Count == 0 || (list.Children.Count == 1 && j["parent"] is not null)) list.Children.Add(T("This folder is empty.", 13, Text3));
            if (Js.Truthy(j["truncated"])) list.Children.Add(T("Only the first 1000 entries are shown.", 12, Text3));
            backDir = null;
            content.Content = list;
        }

        async Task OpenFile(string rel)
        {
            var j = await Core.GetAsync(() => app.UiReadFile(rel));
            var abs = await Core.Get(() => app.ResolveSafe(rel));
            current = abs;
            path.Text = abs;
            var sp = new StackPanel { Spacing = 10 };
            var dirRel = Js.Str(j["dir"], ".");
            backDir = dirRel;
            sp.Children.Add(Row(Btn("Back", () => SafeAsync(() => LoadDir(dirRel)), null, Ic.Back), Btn("Open with system app", () => KeylessHarness.App.OpenInSystemShell(abs))));
            if (Js.Truthy(j["image"]))
            {
                Bitmap bmp = null;
                try { bmp = new Bitmap(abs); } catch { }
                sp.Children.Add(bmp != null ? Card(new Image { Source = bmp, MaxHeight = 460, Stretch = Stretch.Uniform }, Code) : T("Could not show this image.", 13, Text3));
            }
            else if (Js.Truthy(j["tooBig"]) || Js.Truthy(j["binary"]))
                sp.Children.Add(T(Js.Truthy(j["binary"]) ? "Binary file — open it with a system app." : "The file is too large to preview.", 13, Text3));
            else
            {
                var lines = Js.Str(j["text"]).Replace("\r\n", "\n").Split('\n');
                var numbered = string.Join("\n", lines.Take(5000).Select((l, i) => $"{i + 1,5}  {l}"));
                sp.Children.Add(Card(new ScrollViewer
                {
                    HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                    Content = new SelectableTextBlock { Text = numbered, FontFamily = Mono, FontSize = 12.5, Foreground = Text },
                }, Code, Edge, 10));
            }
            content.Content = sp;
        }

        Control EntryBtn(string icon, string name, string size, Action click)
        {
            var d = new DockPanel();
            if (size.Length > 0) { var s = T(size, 11.5, Text3); DockPanel.SetDock(s, Dock.Right); d.Children.Add(s); }
            d.Children.Add(Row(Icon(icon, 15, Text3), Raw(name, 13, Text)));
            var b = new Button { Content = d, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(10, 6) };
            b.Classes.Add("nav");
            b.Click += (_, _) => Safe(click);
            return b;
        }

        var body = new StackPanel { Spacing = 10 };
        var bar = new DockPanel();
        var openFolder = Btn("Open folder", () => KeylessHarness.App.OpenInSystemShell(Directory.Exists(current) ? current : Path.GetDirectoryName(current) ?? app.ROOT), null, Ic.Folder);
        DockPanel.SetDock(openFolder, Dock.Right);
        bar.Children.Add(openFolder);
        bar.Children.Add(path);
        body.Children.Add(bar);
        body.Children.Add(content);

        SafeAsync(() => string.IsNullOrEmpty(openFile) ? LoadDir(".") : OpenFile(openFile));
        return new PanelSpec
        {
            Title = "Files", Width = 820, Body = body,
            OnBack = () => { if (backDir == null) return false; var back = backDir; SafeAsync(() => LoadDir(back)); return true; },
        };
    }

    // ───────────── Skills ─────────────
    public static PanelSpec Skills(KeylessHarness.App app, IPanelHost host)
    {
        var content = new ContentControl();
        static string ModeLabel(string m) => Loc.T(m == "auto" ? "Auto" : m == "off" ? "Off" : "Agent decides");
        bool editing = false; // the editor is shown instead of the list: Esc steps back to the list

        // "try a request": which skills would apply to it
        var tryBox = Input("", "Try a request, e.g. “почини падающий тест в api”");
        var tryOut = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
        async Task TryIt()
        {
            var t = tryBox.Text ?? "";
            var res = await Core.Get(() => t.Trim().Length == 0 ? new List<(string, bool, string)>() : app.SkillsFor(t, null, null, null));
            var others = await Core.Get(() => t.Trim().Length == 0 ? new List<KeylessHarness.App.SkillMatch>() : app.MatchSkills(t).Where(m => m.Skill.Mode != "auto").ToList());
            tryOut.Children.Clear();
            foreach (var (n, auto, why) in res) tryOut.Children.Add(new Border { Background = AccentBg, BorderBrush = AccentLine, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6), Padding = new Thickness(8, 2), Margin = new Thickness(0, 0, 6, 4), Child = T(Loc.F("/{0} — applied ({1})", n, why), 11.5, Text) });
            foreach (var m in others) tryOut.Children.Add(new Border { Background = Surface2, CornerRadius = new CornerRadius(RadiusPill), Padding = new Thickness(8, 2), Margin = new Thickness(0, 0, 6, 4), Child = T(Loc.F("{0} — offered to the agent ({1})", m.Skill.Name, string.Join(", ", m.Why)), 11.5, Text3) });
            if (tryOut.Children.Count == 0 && t.Trim().Length > 0) tryOut.Children.Add(T("No skill fits. The agent still sees the list and may load one itself.", 11.5, Text3, wrap: true));
        }
        var tryTimer = new Avalonia.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        tryTimer.Tick += (_, _) => { tryTimer.Stop(); SafeAsync(TryIt); };
        tryBox.TextChanged += (_, _) => { tryTimer.Stop(); tryTimer.Start(); };

        async Task List()
        {
            var skills = await Core.Get(() => app.LoadSkills().Values.OrderBy(s => s.Source == "user" ? 0 : s.Source == "project" ? 1 : 2).ThenBy(s => s.Name).ToList());
            var sp = new StackPanel { Spacing = 8 };
            sp.Children.Add(T("Skills are ready-made methods for a kind of task. You do not type commands: a skill whose words or file types fit your message is added to it by itself (you see it above the message box and can remove it), " +
                "and the agent can load any other skill when it decides one fits. Use the Skills menu in the message box or type / to add one by hand.", 12, Text2, wrap: true));
            sp.Children.Add(Section("Try it"));
            sp.Children.Add(Reparent.Free(tryBox));
            sp.Children.Add(Reparent.Free(tryOut));
            sp.Children.Add(new DockPanel { Margin = new Thickness(0, 6, 0, 0), Children = { Section("Your skills and built-in ones") } });
            sp.Children.Add(Row(Btn("New skill", () => Edit(null), "primary", Ic.Plus)));
            foreach (var sk in skills)
            {
                var d = new DockPanel();
                var mode = new ComboBox { ItemsSource = new[] { "Auto", "Agent decides", "Off" }.Select(Loc.T).ToArray(), SelectedIndex = !sk.Enabled ? 2 : sk.Mode == "auto" ? 0 : 1, MinWidth = 160, MaxWidth = 220, VerticalAlignment = VerticalAlignment.Top };
                ToolTip.SetTip(mode, Loc.T("Auto: added to a message by itself when it fits. Agent decides: only offered to the agent. Off: not used."));
                mode.SelectionChanged += (_, _) =>
                {
                    var m = mode.SelectedIndex == 0 ? "auto" : mode.SelectedIndex == 1 ? "suggest" : "off";
                    SafeAsync(async () => { await Core.Do(() => app.SetSkillMode(sk.Name, m)); host.Toast($"{sk.Name}: {ModeLabel(m)}"); });
                };
                var edit = Btn(sk.Source == "user" ? "Edit" : "Customize", () => Edit(sk), "link");
                ToolTip.SetTip(edit, Loc.T(sk.Source == "user" ? "Change this skill" : "Make your own copy of this skill and change it (it replaces the built-in one; delete the copy to go back)"));
                var right = new StackPanel { Spacing = 4, HorizontalAlignment = HorizontalAlignment.Right, Children = { mode, edit } };
                edit.HorizontalAlignment = HorizontalAlignment.Right;
                right.Margin = new Thickness(12, 0, 0, 0);
                DockPanel.SetDock(right, Dock.Right);
                d.Children.Add(right);
                var info = new StackPanel { Spacing = 4 };
                var nm = Raw(sk.Name, 11.5, Text3); nm.FontFamily = Mono;
                info.Children.Add(Row(Raw("/" + (sk.Title ?? sk.Name), 13.5, Text, FontWeight.SemiBold), nm, Pill(sk.Source, Text3), sk.Overrides != null ? Pill(Loc.F("overrides {0}", sk.Overrides), Amber) : null));
                info.Children.Add(string.IsNullOrEmpty(sk.Description) ? T("No description", 12, Text2, wrap: true) : Raw(sk.Description, 12, Text2, wrap: true));
                if (sk.Triggers.Count > 0 || sk.Globs.Count > 0)
                {
                    var wp = new WrapPanel();
                    foreach (var tr in sk.Triggers.Take(14).Concat(sk.Globs.Take(6)))
                    {
                        var c = tr.StartsWith("re:") ? T("regex", 10.5, Text3) : Raw(tr, 10.5, Text3); c.FontFamily = Mono;
                        wp.Children.Add(new Border { Background = Surface2, CornerRadius = new CornerRadius(RadiusPill), Padding = new Thickness(6, 2), Margin = new Thickness(0, 0, 4, 4), Child = c });
                    }
                    if (sk.Triggers.Count > 14) wp.Children.Add(T($"+{sk.Triggers.Count - 14}", 10.5, Text3));
                    info.Children.Add(wp);
                }
                else info.Children.Add(T("No trigger words: only the agent decides when to use it.", 11, Text3));
                d.Children.Add(info);
                sp.Children.Add(Card(d, Surface, Edge, 12));
            }
            editing = false;
            if (skills.Count == 0) sp.Children.Add(T("No skills yet.", 13, Text3));
            content.Content = sp;
        }

        void Edit(KeylessHarness.App.Skill sk)
        {
            editing = true;
            var custom = sk != null && sk.Source != "user"; // customizing a built-in or project skill: a user copy with the same name
            var name = Input(sk?.Name ?? "", "release-notes", false, true);
            var title = Input(sk?.Title ?? "", "Title shown in the window (optional)");
            var desc = Input(sk?.Description ?? "", "What it is for — the agent reads this to decide when to use it");
            var trig = new TextBox { Text = string.Join(", ", sk?.Triggers ?? new List<string>()), AcceptsReturn = false, TextWrapping = TextWrapping.Wrap, Watermark = "релиз, release notes, changelog, re:v\\d+\\.\\d+", FontFamily = Mono };
            var globs = Input(string.Join(", ", sk?.Globs ?? new List<string>()), "*.md, CHANGELOG*", false, true);
            var mode = new ComboBox { ItemsSource = new[] { "Auto: add it when it fits", "Agent decides" }.Select(Loc.T).ToArray(), SelectedIndex = sk == null || sk.Mode == "auto" ? 0 : 1, MinWidth = 170, MaxWidth = 380 };
            var text = new TextBox { Text = sk?.Body ?? Loc.T("# What to do\n\n1. …\n\nAnswer format: …"), AcceptsReturn = true, Height = 300, TextWrapping = TextWrapping.Wrap, FontFamily = Mono, Watermark = Loc.T("Step by step: what to do, what to check, what the answer should look like.") };
            var sp = new StackPanel { Spacing = 10 };
            if (custom) sp.Children.Add(Card(T(Loc.F("This is your copy of the {0} skill “{1}”. It replaces the original while it exists; delete it to go back to the original.", Loc.T(sk.Source), sk.Name), 12, Amber, wrap: true), AmberBg, AmberLine, 10, 8));
            sp.Children.Add(Field("Name", name, "a–z, 0–9, - and _. Used in lists and by the agent (use_skill)."));
            sp.Children.Add(Field("Title", title));
            sp.Children.Add(Field("When to use it", desc));
            sp.Children.Add(Field("Trigger words", trig, "Comma-separated, any language. A word matches at the start of a word in your message, so a stem like “ошибк” also catches “ошибка”, “ошибки”. Phrases count double; “re:” starts a regular expression."));
            sp.Children.Add(Field("File types", globs, "An attached or mentioned file like this makes the skill fit."));
            sp.Children.Add(Field("Mode", mode));
            sp.Children.Add(Field("Instructions", text));
            var bar = new DockPanel();
            var right = Row(Btn("Cancel", () => SafeAsync(List)), Btn("Save", () => SafeAsync(async () =>
            {
                var b = new JsonObject
                {
                    ["name"] = name.Text ?? "", ["was"] = custom ? "" : sk?.Name ?? "", ["title"] = title.Text ?? "", ["description"] = desc.Text ?? "",
                    ["triggers"] = trig.Text ?? "", ["files"] = globs.Text ?? "", ["mode"] = mode.SelectedIndex == 0 ? "auto" : "suggest", ["body"] = text.Text ?? "",
                };
                await Core.Do(() => app.SaveSkill(b));
                host.Toast("Skill saved");
                await List();
            }), "primary"));
            DockPanel.SetDock(right, Dock.Right);
            bar.Children.Add(right);
            if (sk is { Source: "user" })
                bar.Children.Add(Row(Btn(sk.Overrides != null ? "Delete my copy" : "Delete", () => SafeAsync(async () => { await Core.Do(() => app.DeleteSkill(sk.Name)); host.Toast("Skill deleted"); await List(); }), "danger")));
            sp.Children.Add(bar);
            content.Content = sp;
        }

        SafeAsync(List);
        return new PanelSpec
        {
            Title = "Skills", Width = 760, Body = content,
            OnBack = () => { if (!editing) return false; SafeAsync(List); return true; },
        };
    }

    // ───────────── Memory ─────────────
    public static PanelSpec Memory(KeylessHarness.App app, IPanelHost host)
    {
        var list = new StackPanel { Spacing = 6 };
        var input = Input("", "A new fact for the agent to remember…");

        async Task Reload()
        {
            var items = await Core.Get(() => app.memory.Select(m => (m.Id, m.Text, m.Chat)).ToList());
            list.Children.Clear();
            foreach (var (id, text, chat) in items)
            {
                var d = new DockPanel();
                var del = IconBtn(Ic.Trash, "Forget", () => SafeAsync(async () => { await Core.Do(() => app.MemForget(id)); await Reload(); }), 14);
                DockPanel.SetDock(del, Dock.Right);
                d.Children.Add(del);
                var sp = new StackPanel { Spacing = 2 };
                sp.Children.Add(Sel(text, 13, Text));
                if (chat != null) sp.Children.Add(T("this chat only", 11, Text3));
                d.Children.Add(sp);
                list.Children.Add(Card(d, Surface, Edge, 10));
            }
            if (items.Count == 0) list.Children.Add(T("Memory is empty.", 13, Text3));
        }

        async Task Add()
        {
            var t = (input.Text ?? "").Trim();
            if (t.Length == 0) return;
            input.Text = "";
            await Core.Do(() => app.MemAdd(t, null));
            await Reload();
        }
        input.KeyDown += (_, e) => { if (e.Key == Avalonia.Input.Key.Enter) { e.Handled = true; SafeAsync(Add); } };

        var foot = new DockPanel();
        var add = Btn("Add", () => SafeAsync(Add), "primary");
        add.Margin = new Thickness(8, 0, 0, 0);
        DockPanel.SetDock(add, Dock.Right);
        foot.Children.Add(add);
        foot.Children.Add(input);

        SafeAsync(Reload);
        return new PanelSpec { Title = "Agent memory", Width = 600, Body = list, Footer = foot };
    }

    // ───────────── Agent: thoughts, jobs, context, session, activity log ─────────────
    internal static Control BuildContextContent(KeylessHarness.App app, IPanelHost host, JsonObject c)
    {
        var sp = new StackPanel { Spacing = 10 };
        var tok = (int)Js.NumOr(c?["approxTokens"], 0);
        var pct = Math.Clamp((int)Js.NumOr(c?["pct"], 0), 0, 100);
        var msgs = (int)Js.NumOr(c?["messages"], 0);
        var maxMsgs = (int)Js.NumOr(c?["maxMessages"], 40);
        var msgChars = (int)Js.NumOr(c?["messageChars"], 0);
        var mem = (int)Js.NumOr(c?["memoryEntries"], 0);
        var maxMem = (int)Js.NumOr(c?["maxMemoryEntries"], 60);
        var memChars = (int)Js.NumOr(c?["memoryChars"], 0);
        var memOn = c?["memoryEnabled"] is null || Js.Truthy(c["memoryEnabled"]);
        var fillBrush = pct >= 90 ? Red : pct >= 70 ? Amber : Accent;

        sp.Children.Add(Raw(Loc.F("Context: ~{0} tokens ({1}%)", tok, pct), 13, Text, FontWeight.SemiBold));

        var barGrid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions
            {
                new ColumnDefinition(pct, GridUnitType.Star),
                new ColumnDefinition(Math.Max(0, 100 - pct), GridUnitType.Star),
            },
        };
        var fill = new Border
        {
            Name = "CtxBarFill",
            Background = fillBrush,
            CornerRadius = new CornerRadius(3),
            IsVisible = pct > 0,
        };
        Grid.SetColumn(fill, 0);
        barGrid.Children.Add(fill);
        var barWrap = new Border
        {
            Name = "CtxBarWrap",
            Height = 8,
            CornerRadius = new CornerRadius(4),
            Background = Surface2,
            BorderBrush = Edge,
            BorderThickness = new Thickness(1),
            ClipToBounds = true,
            Child = barGrid,
        };
        sp.Children.Add(barWrap);

        var kv = new StackPanel { Spacing = 4 };
        kv.Children.Add(Raw(Loc.F("Messages: {0}/{1} ({2} chars)", msgs, maxMsgs, msgChars), 12.5, Text2));
        kv.Children.Add(Raw(memOn ? Loc.F("Memory: {0}/{1} ({2} chars)", mem, maxMem, memChars) : Loc.T("Memory disabled"), 12.5, Text2));
        if (c?["breakdown"] is JsonObject bd)
            kv.Children.Add(Raw(Loc.F("Prompt & tools ({0}): ~{1} + ~{2} tok (total ~{3})", (int)Js.NumOr(bd["toolsCount"], 0), (int)Js.NumOr(bd["promptTokens"], 0), (int)Js.NumOr(bd["toolsTokens"], 0), (int)Js.NumOr(c["totalTokens"], tok)), 12.5, Text2));
        sp.Children.Add(kv);

        var compactBtn = Btn("Compact context", () => SafeAsync(async () =>
        {
            await Core.Do(() => app.ResetContext(true));
            host.ClosePanel();
        }));
        var clearBtn = Btn("Clear context", () => host.OpenPanel(Confirm(host, "Clear context", "Clear agent context", "Clear context", () => SafeAsync(async () =>
        {
            await Core.Do(() => app.ResetContext(false));
        }))), "danger");
        sp.Children.Add(Row(compactBtn, clearBtn));
        return sp;
    }

    public static PanelSpec Agent(KeylessHarness.App app, IPanelHost host, List<JsonObject> thoughts, List<JsonObject> log, string initialTab = null)
    {
        thoughts ??= new List<JsonObject>();
        log ??= new List<JsonObject>();

        var anchors = new WrapPanel { Name = "AgentAnchors", Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 12) };
        var anchorBtns = new List<Button>();
        var sectionsStack = new StackPanel { Name = "AgentSections", Spacing = 16 };
        var body = new StackPanel();
        body.Children.Add(anchors);
        body.Children.Add(sectionsStack);

        Control BuildThoughts()
        {
            var sp = new StackPanel { Spacing = 8 };
            foreach (var t in thoughts.AsEnumerable().Reverse().Take(60))
            {
                var c = new StackPanel { Spacing = 3 };
                c.Children.Add(Sel(Js.Str(t["text"]), 12.5, Text));
                c.Children.Add(T(KeylessHarness.App.Hhmm((long)Js.NumOr(t["at"], 0)) + (Js.Truthy(t["tool"]) ? " · " + Loc.F("before {0}", Js.Str(t["tool"])) : ""), 11, Text3));
                sp.Children.Add(Card(c, Surface, Edge, 10));
            }
            if (thoughts.Count == 0) sp.Children.Add(T("The agent has not shared any thoughts yet.", 13, Text3));
            return sp;
        }

        var jobsHost = new ContentControl();
        async Task<Control> BuildJobs()
        {
            var jobs = await Core.Get(() => app.jobs.Values.Select(j => (j.Id, j.Command, j.Running, j.ExitCode, Out: Js.Slice(j.Output, -20000))).ToList());
            var sp = new StackPanel { Spacing = 8 };
            var output = new SelectableTextBlock { FontFamily = Mono, FontSize = 12, Foreground = Text2, TextWrapping = TextWrapping.Wrap };
            var outBox = Card(new ScrollViewer { MaxHeight = 220, Content = output }, Code, Edge, 10);
            outBox.IsVisible = false;
            foreach (var j in jobs.AsEnumerable().Reverse())
            {
                var d = new DockPanel();
                var btns = Row(Btn("Output", () => { output.Text = j.Out.Length > 0 ? j.Out : Loc.T("(no output)"); outBox.IsVisible = true; }, "link"),
                    j.Running ? Btn("Stop", () => SafeAsync(async () => { await Core.Do(() => app.KillJob(j.Id)); host.Toast(Loc.F("Job #{0} stopped", j.Id)); jobsHost.Content = await BuildJobs(); }), "danger") : null);
                DockPanel.SetDock(btns, Dock.Right);
                d.Children.Add(btns);
                var cmdT = Raw($"#{j.Id}  {j.Command}", 12.5, Text);
                d.Children.Add(FlexRow(cmdT, Pill(j.Running ? "running" : Loc.F("exit {0}", j.ExitCode), j.Running ? Green : Text3), cmdT));
                sp.Children.Add(Card(d, Surface, Edge, 10));
            }
            if (jobs.Count == 0) sp.Children.Add(T("No background jobs.", 13, Text3));
            sp.Children.Add(outBox);
            return sp;
        }

        var changesHost = new ContentControl();
        Border changesCountPill = null;
        async Task<Control> BuildChanges()
        {
            var list = await Core.Get(() => app.fileChanges.AsEnumerable().Reverse().Select(c => (c.Id, c.Action, Rel: app.Rel(c.Path), c.Time, c.ExistedBefore)).ToList());
            if (changesCountPill != null && changesCountPill.Child is TextBlock ctb) ctb.Text = list.Count.ToString();
            var sp = new StackPanel { Spacing = 8 };
            foreach (var c in list)
            {
                var d = new DockPanel();
                var undo = Btn("Undo", null, null, Ic.Undo);
                undo.Click += (_, _) => SafeAsync(async () =>
                {
                    undo.IsEnabled = false;
                    var (ok, msg) = await Core.GetAsync(() => app.UndoFileChange(c.Id, false));
                    host.Toast(msg);
                    if (ok) changesHost.Content = await BuildChanges(); else undo.IsEnabled = true;
                });
                DockPanel.SetDock(undo, Dock.Right);
                d.Children.Add(undo);
                var info = new StackPanel { Spacing = 2 };
                var relT = Raw(c.Rel, 12.5, Text, FontWeight.Medium);
                info.Children.Add(FlexRow(relT, Pill(c.Action, Accent, AccentBg), relT));
                info.Children.Add(T(KeylessHarness.App.Hhmm(c.Time) + " · " + Loc.T(c.ExistedBefore ? "snapshot saved" : "created file"), 11, Text3));
                d.Children.Add(info);
                sp.Children.Add(Card(d, Surface, Edge, 10));
            }
            if (list.Count == 0) sp.Children.Add(T("No recorded file changes yet.", 13, Text3));
            return sp;
        }

        Control BuildSession(JsonObject s)
        {
            var ss = s?["session"] as JsonObject ?? new JsonObject();
            var sp = new StackPanel { Spacing = 8 };
            void Kv(string k, string v)
            {
                var g = new Grid { ColumnDefinitions = new ColumnDefinitions("170,*") };
                g.Children.Add(T(k, 12.5, Text3));
                var val = Sel(v, 12.5, Text);
                Grid.SetColumn(val, 1);
                g.Children.Add(val);
                sp.Children.Add(g);
            }
            Kv("Agent client", Js.Str(s?["client"], "—"));
            Kv("Agent state", Loc.T(Js.Str(s?["agentState"], "offline")));
            Kv("Session", Loc.T(Js.Truthy(ss["active"]) ? "active" : Js.Truthy(ss["lost"]) ? "lost — waiting for the agent" : "none"));
            Kv("Disconnects", Js.Str(ss["disconnects"], "0"));
            Kv("Attempts to leave", Js.Str(ss["nudges"], "0"));
            Kv("Working folder", Js.Str(s?["root"]));
            Kv("Tunnel", Js.Truthy(s?["tunnel"]) ? Js.Str(s?["mcpBase"]) : Loc.T("not running"));
            Kv("Session log", s?["logFile"] is null ? Loc.T("off") : Js.Str(s?["logFile"], Loc.T("off")));
            Kv("Crash log", CrashLog.PathOf);
            return sp;
        }

        Control BuildLog()
        {
            var sp = new StackPanel { Spacing = 4 };
            foreach (var e in log.AsEnumerable().Reverse().Take(300))
            {
                var lvl = Js.Str(e["level"]);
                var fg = lvl == "error" ? Red : lvl == "warn" ? Amber : lvl == "success" ? Green : Text2;
                var g = new Grid { ColumnDefinitions = new ColumnDefinitions("70,*") };
                g.Children.Add(T(KeylessHarness.App.Hhmm((long)Js.NumOr(e["at"], 0)), 11.5, Text3));
                var tx = Sel(Js.Str(e["text"]), 12, fg);
                Grid.SetColumn(tx, 1);
                g.Children.Add(tx);
                sp.Children.Add(g);
            }
            if (log.Count == 0) sp.Children.Add(T("Nothing here yet.", 13, Text3));
            return sp;
        }

        var telemetryHost = new ContentControl();
        var contextHost = new ContentControl();
        var sessionHost = new ContentControl();

        StackPanel MakeSection(string key, string heading, Control inner, Control badge = null, bool topRule = true)
        {
            var sec = new StackPanel { Name = $"InfoSection_{key}", Spacing = 8 };
            var hd = T(heading, 12.5, Text2, FontWeight.SemiBold);
            Control head = badge != null ? Row(hd, badge) : hd;
            if (topRule)
                head = new Border { BorderBrush = Edge, BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(0, 12, 0, 0), Child = head };
            sec.Children.Add(head);
            sec.Children.Add(inner);
            return sec;
        }

        changesCountPill = Pill("0", Text3);
        var thoughtsSec = MakeSection("Thoughts", "Thoughts", BuildThoughts(), Pill(thoughts.Count.ToString(), Text3), topRule: false);
        var jobsSec = MakeSection("Jobs", "Background jobs", jobsHost);
        var changesSec = MakeSection("Changes", "Changes", changesHost, changesCountPill);
        var telemetrySec = MakeSection("Telemetry", "Telemetry & Turn Inspector", telemetryHost);
        var contextSec = MakeSection("Context", "Context", contextHost);
        var sessionSec = MakeSection("Session", "Session", sessionHost);
        var activitySec = MakeSection("Activity", "Activity", BuildLog());

        sectionsStack.Children.Add(thoughtsSec);
        sectionsStack.Children.Add(jobsSec);
        sectionsStack.Children.Add(changesSec);
        sectionsStack.Children.Add(telemetrySec);
        sectionsStack.Children.Add(contextSec);
        sectionsStack.Children.Add(sessionSec);
        sectionsStack.Children.Add(activitySec);

        var defs = new (string name, StackPanel target)[]
        {
            ("Thoughts", thoughtsSec),
            ("Background jobs", jobsSec),
            ("Changes", changesSec),
            ("Telemetry", telemetrySec),
            ("Context", contextSec),
            ("Session", sessionSec),
            ("Activity", activitySec),
        };

        void ScrollToSection(StackPanel sec, bool top = false)
        {
            var sv = Avalonia.VisualTree.VisualExtensions.FindAncestorOfType<ScrollViewer>(body);
            if (sv == null || sec == null) return;
            if (top) { sv.Offset = new Vector(0, 0); return; }
            sv.UpdateLayout();
            var pt = sec.TranslatePoint(new Point(0, 0), sv);
            if (pt.HasValue)
                sv.Offset = new Vector(0, Math.Max(0, sv.Offset.Y + pt.Value.Y));
            else
                sec.BringIntoView();
        }

        bool userPickedAnchor = false;
        int startIdx = 0;
        if (!string.IsNullOrEmpty(initialTab))
        {
            var found = Array.FindIndex(defs, d => string.Equals(d.name, initialTab, StringComparison.OrdinalIgnoreCase));
            if (found >= 0) startIdx = found;
        }

        void SelectAnchor(int i, bool scroll)
        {
            for (int k = 0; k < anchorBtns.Count; k++)
            {
                anchorBtns[k].Classes.Remove("active");
                if (k == i) anchorBtns[k].Classes.Add("active");
            }
            if (scroll) ScrollToSection(defs[i].target, top: i == 0);
        }

        for (int i = 0; i < defs.Length; i++)
        {
            var idx = i;
            var b = Btn(defs[i].name, () => { userPickedAnchor = true; SelectAnchor(idx, scroll: true); }, "nav");
            b.Margin = new Thickness(0, 0, 4, 4);
            anchorBtns.Add(b);
            anchors.Children.Add(b);
        }
        SelectAnchor(startIdx, scroll: false);

        if (!string.IsNullOrEmpty(initialTab))
        {
            body.AttachedToVisualTree += (_, _) =>
                Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                {
                    if (!userPickedAnchor) ScrollToSection(defs[startIdx].target);
                }, Avalonia.Threading.DispatcherPriority.Loaded);
        }

        SafeAsync(async () =>
        {
            var jobsCtrl = await BuildJobs();
            var changesCtrl = await BuildChanges();
            var snap = await Core.Get(() => app.Snapshot());
            var tel = await Core.Get(() => app.TelemetrySnapshot());
            jobsHost.Content = jobsCtrl;
            changesHost.Content = changesCtrl;
            telemetryHost.Content = BuildTelemetryContent(tel);
            contextHost.Content = BuildContextContent(app, host, snap["context"] as JsonObject);
            sessionHost.Content = BuildSession(snap);
            if (!string.IsNullOrEmpty(initialTab) && !userPickedAnchor)
            {
                Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                {
                    if (!userPickedAnchor) ScrollToSection(defs[startIdx].target);
                }, Avalonia.Threading.DispatcherPriority.Loaded);
            }
        });

        return new PanelSpec { Title = "Agent", Width = 720, Body = body };
    }

    // ───────────── Projects & "No Project" ─────────────
    public static PanelSpec Projects(KeylessHarness.App app, IPanelHost host)
    {
        var body = new StackPanel { Spacing = 10 };
        var listHost = new StackPanel { Spacing = 8 };
        var formHost = new StackPanel { Spacing = 10, IsVisible = false };
        var formTitle = T("New project", 14, Text, FontWeight.SemiBold);
        var nameIn = Input("", "my-app");
        var rootIn = Input("", @"C:\Users\...\project", false, true);
        var browse = Btn("Browse…", () => SafeAsync(async () =>
        {
            var sp = host.Top?.StorageProvider;
            if (sp == null) return;
            var res = await sp.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Project folder", AllowMultiple = false });
            var p = res?.FirstOrDefault()?.TryGetLocalPath();
            if (!string.IsNullOrEmpty(p)) rootIn.Text = p;
        }));
        var rootRow = new DockPanel();
        browse.Margin = new Thickness(8, 0, 0, 0);
        DockPanel.SetDock(browse, Dock.Right);
        rootRow.Children.Add(browse); rootRow.Children.Add(rootIn);
        var modes = new[] { "", "ask", "auto" };
        var modeBox = new ComboBox { ItemsSource = new[] { "Inherit global setting", "Ask before changes", "Auto (no confirmations)" }.Select(Loc.T).ToArray(), SelectedIndex = 0, MinWidth = 170, MaxWidth = 360 };
        var cmModes = new[] { "", "off", "hybrid", "strict" };
        var cmBox = new ComboBox { ItemsSource = new[] { "Inherit global setting", "Off", "Hybrid", "Strict" }.Select(Loc.T).ToArray(), SelectedIndex = 0, MinWidth = 170, MaxWidth = 360 };
        var instrIn = new TextBox { AcceptsReturn = true, Height = 120, TextWrapping = TextWrapping.Wrap, FontFamily = Mono, Watermark = "Project instructions injected alongside KEYLESS.md / CLAUDE.md…" };
        string editingId = null;
        Button delBtn = null;

        void ShowList() { formHost.IsVisible = false; listHost.IsVisible = true; SafeAsync(Reload); }
        void OpenForm(JsonObject p)
        {
            editingId = p != null ? Js.Str(p["id"]) : null;
            formTitle.Text = Loc.T(p != null ? "Project settings" : "New project");
            nameIn.Text = p != null ? Js.Str(p["name"]) : "";
            rootIn.Text = p != null ? Js.Str(p["root"]) : "";
            modeBox.SelectedIndex = Math.Max(0, Array.IndexOf(modes, p != null ? Js.Str(p["mode"]) : ""));
            cmBox.SelectedIndex = Math.Max(0, Array.IndexOf(cmModes, p != null ? Js.Str(p["codeMode"]) : ""));
            instrIn.Text = p != null ? Js.Str(p["instructions"]) : "";
            if (delBtn != null) delBtn.IsVisible = editingId != null;
            listHost.IsVisible = false;
            formHost.IsVisible = true;
        }

        delBtn = Btn("Delete", () => SafeAsync(async () =>
        {
            if (editingId == null) return;
            var ok = await Core.Get(() => app.DeleteProject(editingId));
            if (ok) { host.Toast("Project removed"); ShowList(); } else host.Toast("Could not delete project");
        }), "danger");
        var saveBtn = Btn("Save", () => SafeAsync(async () =>
        {
            var nm = (nameIn.Text ?? "").Trim();
            var rt = (rootIn.Text ?? "").Trim();
            var md = modes[Math.Clamp(modeBox.SelectedIndex, 0, modes.Length - 1)];
            var cm = cmModes[Math.Clamp(cmBox.SelectedIndex, 0, cmModes.Length - 1)];
            var ins = instrIn.Text ?? "";
            (bool ok, string error) r;
            if (editingId == null)
            {
                var cr = await Core.Get(() => app.CreateProject(nm, rt, ins, md.Length > 0 ? md : null, cm.Length > 0 ? cm : null, true));
                r = (cr.ok, cr.error);
            }
            else
            {
                var patch = new JsonObject
                {
                    ["name"] = nm,
                    ["root"] = rt,
                    ["mode"] = md,
                    ["codeMode"] = cm,
                    ["instructions"] = ins,
                };
                r = await Core.Get(() => app.UpdateProject(editingId, patch));
            }
            if (r.ok) { host.Toast(editingId == null ? "Project created" : "Project updated"); ShowList(); } else host.Toast(r.error);
        }), "primary");

        formHost.Children.Add(formTitle);
        formHost.Children.Add(Field("Project name", nameIn));
        formHost.Children.Add(Field("Folder path on disk", rootRow));
        formHost.Children.Add(LabeledRow("Confirmation override", modeBox));
        formHost.Children.Add(LabeledRow("Code Mode override", cmBox));
        formHost.Children.Add(Field("Project instructions", instrIn));
        formHost.Children.Add(Footer(delBtn, Btn("Cancel", ShowList), saveBtn));

        async Task Reload()
        {
            var s = await Core.Get(() => app.Snapshot());
            listHost.Children.Clear();
            var activeId = Js.Str(s["activeProjectId"]);
            var defDir = Js.Str(s["defaultWorkspaceDir"]);
            var newBtn = Btn("New project", () => OpenForm(null), "primary", Ic.Plus);
            listHost.Children.Add(Row(newBtn, T("Switch project without restarting.", 12, Text3)));

            var npHead = new DockPanel();
            var npAct = Row(activeId.Length == 0 ? Pill("Active", Green, GreenBg) : Btn("Switch", () => SafeAsync(async () =>
            {
                await Core.Get(() => app.SwitchProject(null));
                host.Toast("Switched to No Project");
                await Reload();
            }), "primary"));
            DockPanel.SetDock(npAct, Dock.Right);
            npHead.Children.Add(npAct);
            var npInfo = new StackPanel { Spacing = 2 };
            npInfo.Children.Add(Row(Icon(Ic.Folder, 14, Text2), T("No Project", 13, Text, FontWeight.SemiBold)));
            npInfo.Children.Add(Raw(defDir, 11.5, Text3));
            npHead.Children.Add(npInfo);
            listHost.Children.Add(Card(npHead, Surface, activeId.Length == 0 ? AccentLine : Edge, 10));

            foreach (var p in (s["projects"] as JsonArray ?? new JsonArray()).OfType<JsonObject>())
            {
                var id = Js.Str(p["id"]);
                var on = id == activeId;
                var d = new DockPanel();
                var acts = Row(
                    on ? Pill("Active", Green, GreenBg) : Btn("Switch", () => SafeAsync(async () =>
                    {
                        var r = await Core.Get(() => app.SwitchProject(id));
                        if (r.ok) { host.Toast(Loc.F("Switched to {0}", Js.Str(p["name"]))); await Reload(); } else host.Toast(r.error);
                    }), "primary"),
                    IconBtn(Ic.Pencil, "Edit project", () => OpenForm(p), 13));
                DockPanel.SetDock(acts, Dock.Right);
                d.Children.Add(acts);
                var info = new StackPanel { Spacing = 2 };
                var pName = Raw(Js.Str(p["name"]), 13, Text, FontWeight.SemiBold);
                info.Children.Add(FlexRow(pName, Icon(Ic.Folder, 14, Accent), pName, Js.Str(p["codeMode"]).Length > 0 ? Pill(Js.Str(p["codeMode"]), Accent, AccentBg) : null));
                info.Children.Add(Raw(Js.Str(p["root"]), 11.5, Text3));
                d.Children.Add(info);
                listHost.Children.Add(Card(d, Surface, on ? AccentLine : Edge, 10));
            }
        }

        body.Children.Add(listHost);
        body.Children.Add(formHost);
        SafeAsync(Reload);
        return new PanelSpec
        {
            Title = "Projects", Width = 680, Body = body, Footer = Footer(Btn("Close", host.ClosePanel)),
            OnBack = () => { if (!formHost.IsVisible) return false; ShowList(); return true; }, // the project form steps back to the list
        };
    }

    // ───────────── Global & Project Instructions ─────────────
    public static PanelSpec Instructions(KeylessHarness.App app, IPanelHost host)
    {
        var body = new StackPanel { Spacing = 10 };
        var metaRow = new WrapPanel();
        var readClaude = new CheckBox { Content = "Also read CLAUDE.md / AGENTS.md" };
        var globalIn = new TextBox { AcceptsReturn = true, Height = 220, TextWrapping = TextWrapping.Wrap, FontFamily = Mono, Watermark = "Global instructions applied across all projects (~/.keyless/KEYLESS.md)…" };
        var projLbl = T("Project instructions", 12.5, Text2);
        var projIn = new TextBox { AcceptsReturn = true, Height = 220, TextWrapping = TextWrapping.Wrap, FontFamily = Mono, Watermark = "Instructions specific to the active project or workspace…" };

        body.Children.Add(metaRow);
        body.Children.Add(readClaude);
        var insGrid = new Grid { Name = "InstructionsGrid", ColumnDefinitions = new ColumnDefinitions("*,12,*") };
        var globalBlock = Field("Global instructions (~/.keyless/KEYLESS.md)", globalIn);
        Grid.SetColumn(globalBlock, 0);
        var projBlock = new StackPanel { Spacing = 5 };
        projBlock.Children.Add(projLbl);
        projBlock.Children.Add(projIn);
        Grid.SetColumn(projBlock, 2);
        insGrid.Children.Add(globalBlock);
        insGrid.Children.Add(projBlock);
        bool? insTwoCol = true;
        insGrid.SizeChanged += (_, e) =>
        {
            var w = e.NewSize.Width;
            if (w <= 0) return;
            var two = w >= 500;
            if (insTwoCol == two) return;
            insTwoCol = two;
            if (two)
            {
                insGrid.ColumnDefinitions = new ColumnDefinitions("*,12,*");
                insGrid.RowDefinitions = new RowDefinitions("Auto");
                Grid.SetColumn(globalBlock, 0); Grid.SetRow(globalBlock, 0);
                Grid.SetColumn(projBlock, 2); Grid.SetRow(projBlock, 0);
            }
            else
            {
                insGrid.ColumnDefinitions = new ColumnDefinitions("*");
                insGrid.RowDefinitions = new RowDefinitions("Auto,12,Auto");
                Grid.SetColumn(globalBlock, 0); Grid.SetRow(globalBlock, 0);
                Grid.SetColumn(projBlock, 0); Grid.SetRow(projBlock, 2);
            }
        };
        body.Children.Add(insGrid);

        var loaded = false;
        var save = Btn("Save", () => SafeAsync(async () =>
        {
            if (!loaded) return;
            var g = globalIn.Text ?? "";
            var pt = projIn.Text ?? "";
            var rc = readClaude.IsChecked == true;
            await Core.Do(() =>
            {
                app.WriteGlobalInstructionsRaw(g);
                if (app.ActiveProject != null) app.UpdateProject(app.ActiveProject.Id, new JsonObject { ["instructions"] = pt });
                else
                {
                    var fp = app.ProjectInstructionsFilePath();
                    if (!string.IsNullOrEmpty(fp))
                    {
                        if (string.IsNullOrWhiteSpace(pt)) { if (File.Exists(fp)) File.Delete(fp); }
                        else Js.WriteAllTextPrivateSync(fp, pt);
                    }
                }
                app.ApplySettings(new JsonObject { ["readClaudeMd"] = rc }, true);
                app.ScheduleState();
            });
            host.Toast("Instructions saved");
            host.ClosePanel();
        }), "primary");
        save.IsEnabled = false;

        SafeAsync(async () =>
        {
            var d = await Core.Get(() => app.InstructionsPayload());
            globalIn.Text = Js.Str(d["globalText"]);
            var pt = d["projectText"] is not null ? Js.Str(d["projectText"]) : Js.Str(d["projectFileText"]);
            projIn.Text = pt;
            readClaude.IsChecked = Js.Truthy(d["readClaudeMd"]);
            var pid = Js.Str(d["projectId"]);
            var pname = Js.Str(d["projectName"]);
            projLbl.Text = pid.Length > 0 ? Loc.F("Project instructions — {0}", pname) : Loc.T("Workspace instructions (KEYLESS.md)");
            metaRow.Children.Clear();
            metaRow.Children.Add(Pill(Js.Str(d["globalPath"], "~/.keyless/KEYLESS.md"), Text2));
            if (Js.Truthy(d["claudeGlobalDetected"])) { var p = Pill("~/.claude/CLAUDE.md", Green, GreenBg); p.Margin = new Thickness(6, 0, 0, 0); metaRow.Children.Add(p); }
            if (Js.Truthy(d["claudeProjectDetected"])) { var p = Pill("CLAUDE.md / AGENTS.md", Green, GreenBg); p.Margin = new Thickness(6, 0, 0, 0); metaRow.Children.Add(p); }
            var rc = (int)Js.NumOr(d["rulesCount"], 0);
            if (rc > 0) { var p = Pill(Loc.F("{0} rules", rc), Accent, AccentBg); p.Margin = new Thickness(6, 0, 0, 0); metaRow.Children.Add(p); }
            loaded = true;
            save.IsEnabled = true;
        });

        return new PanelSpec { Title = "Instructions & rules", Width = 700, Body = body, Footer = Footer(Btn("Cancel", host.ClosePanel), save) };
    }

    // ───────────── REST API for your own programs ─────────────
    public static PanelSpec Api(KeylessHarness.App app, IPanelHost host)
    {
        var body = new StackPanel { Spacing = 10 };
        var keysList = new StackPanel { Spacing = 6 };
        var created = new ContentControl();
        var urls = new StackPanel { Spacing = 6 };
        string lastKey = null;

        Control UrlRow(string label, string url)
        {
            var d = new DockPanel();
            var c = Btn("Copy", () => SafeAsync(() => Copy(host.Top, url)));
            c.Margin = new Thickness(8, 0, 0, 0);
            DockPanel.SetDock(c, Dock.Right); d.Children.Add(c);
            d.Children.Add(Card(Sel(url, 12.5, Text, mono: true), Code, Edge, 9, 8));
            return Field(label, d);
        }

        string Fmt(long t) => t <= 0 ? Loc.T("never") : DateTimeOffset.FromUnixTimeMilliseconds(t).ToLocalTime().ToString("dd.MM.yyyy HH:mm");

        async Task Reload()
        {
            var (keys, snap) = await Core.Get(() => (app.ApiKeyList(), app.Snapshot()));
            urls.Children.Clear();
            var port = app.args.Port;
            urls.Children.Add(UrlRow("On this PC", $"http://127.0.0.1:{port}/api/v1"));
            var pub = Js.Truthy(snap["tunnel"]) ? Regex.Replace(Js.Str(snap["mcpBase"]), "/mcp$", "") + "/api/v1" : null;
            if (pub != null) urls.Children.Add(UrlRow("Over the internet (only keys allowed to)", pub));
            keysList.Children.Clear();
            foreach (var k in keys)
            {
                var id = Js.Str(Js.Get(k, "id")); var name = Js.Str(Js.Get(k, "name"));
                var d = new DockPanel();
                var revoke = Btn("Revoke", () => OpenPanel(Confirm(host, "Revoke key", Loc.F("Programs using “{0}” lose access at once.", name), "Revoke", () => SafeAsync(async () => { await Core.Get(() => app.RevokeApiKey(id)); host.OpenPanel(Api(app, host)); }))), "danger");
                revoke.Padding = new Thickness(10, 4);
                DockPanel.SetDock(revoke, Dock.Right); d.Children.Add(revoke);
                var info = new StackPanel { Spacing = 2 };
                var pre = T(Js.Str(Js.Get(k, "prefix")) + "…", 11.5, Text3); pre.FontFamily = Mono;
                var keyMeta = new WrapPanel { Orientation = Orientation.Horizontal };
                foreach (Control part in new Control[]
                {
                    Raw(name, 13, Text, FontWeight.SemiBold),
                    Pill(Js.Str(Js.Get(k, "scope")) == "read" ? "read only" : "full access", Js.Str(Js.Get(k, "scope")) == "read" ? Text2 : Amber),
                    Pill(Js.Truthy(Js.Get(k, "internet")) ? "internet + this PC" : "this PC only", Text3),
                    pre,
                })
                {
                    part.Margin = new Thickness(0, 0, 6, 4);
                    keyMeta.Children.Add(part);
                }
                info.Children.Add(keyMeta);
                info.Children.Add(T(Loc.F("created {0} · last used {1}", Fmt((long)Js.NumOr(Js.Get(k, "created"), 0)), Fmt((long)Js.NumOr(Js.Get(k, "lastUsed"), 0))), 11, Text3));
                d.Children.Add(info);
                keysList.Children.Add(Card(d, Surface, Edge, 10));
            }
            if (keys.Count == 0) keysList.Children.Add(T("No keys yet. The API answers nothing until you create one.", 12.5, Text3, wrap: true));
        }
        void OpenPanel(PanelSpec p) => host.OpenPanel(p);

        var name = Input("", "Name: what uses this key (e.g. “CI”, “my bot”)");
        var scope = new ComboBox { ItemsSource = new[] { "Full access: messages, tools, commands", "Read only: status, chat, events, files" }.Select(Loc.T).ToArray(), SelectedIndex = 0, MinWidth = 170, HorizontalAlignment = HorizontalAlignment.Stretch };
        var internet = new CheckBox { Content = "Also over the internet (through the tunnel)", IsChecked = false };
        var create = Btn("Create key", () => SafeAsync(async () =>
        {
            var n = name.Text ?? ""; var sc = scope.SelectedIndex == 1 ? "read" : "full"; var net = internet.IsChecked == true;
            var (key, err) = await Core.Get(() => app.CreateApiKey(n, sc, net));
            if (key == null) { host.Toast(err); return; }
            lastKey = key;
            name.Text = "";
            var sp = new StackPanel { Spacing = 8 };
            sp.Children.Add(Row(Icon(Ic.Check, 14, Green), T("Key created. Copy it now: it is shown only once.", 12.5, Green, FontWeight.SemiBold)));
            var d = new DockPanel();
            var c = Btn("Copy key", () => SafeAsync(() => Copy(host.Top, key)), "primary");
            c.Margin = new Thickness(8, 0, 0, 0);
            DockPanel.SetDock(c, Dock.Right); d.Children.Add(c);
            d.Children.Add(Card(Sel(key, 12.5, Text, mono: true), Code, Edge, 9, 8));
            sp.Children.Add(d);
            created.Content = Card(sp, GreenBg, GreenLine, 12, 10);
            await Reload();
        }), "primary", Ic.Plus);

        body.Children.Add(T("Your own programs, scripts and services can work with Keyless Harness over HTTP: send the agent messages, read the chat and the events as they happen, " +
            "call the same tools the agent has (files, commands, the web) and answer confirmations. Every call needs a key. Confirmations still apply: a command sent through the API asks you first unless confirmations are off.", 12.5, Text2, wrap: true));
        body.Children.Add(Section("Address"));
        body.Children.Add(urls);
        body.Children.Add(Section("Keys"));
        body.Children.Add(keysList);
        body.Children.Add(created);
        body.Children.Add(Section("New key"));
        body.Children.Add(name);
        body.Children.Add(Row(scope));
        body.Children.Add(internet);
        body.Children.Add(Row(create));
        body.Children.Add(Section("Examples"));
        var port = app.args.Port;
        var ex = string.Join("\n", new[]
        {
            $"API=http://127.0.0.1:{port}/api/v1",
            "KEY=nck_…   # your key",
            "",
            "# send the agent a message (like typing in the chat)",
            "curl -s -X POST $API/messages -H \"Authorization: Bearer $KEY\" \\",
            "  -H 'Content-Type: application/json' -d '{\"text\": \"Run the tests and fix what fails\"}'",
            "",
            "# wait for the agent's answers (long-poll up to 60 s; pass the last eid you saw)",
            "curl -s \"$API/events?since=0&wait=30&types=agent\" -H \"Authorization: Bearer $KEY\"",
            "",
            "# or follow everything live (server-sent events)",
            "curl -N $API/stream -H \"Authorization: Bearer $KEY\"",
            "",
            "# call a tool directly, without the agent",
            "curl -s -X POST $API/tools/run_command -H \"Authorization: Bearer $KEY\" \\",
            "  -H 'Content-Type: application/json' -d '{\"command\": \"git status\"}'",
            "",
            "# everything the API offers",
            "curl -s $API -H \"Authorization: Bearer $KEY\"",
        });
        var exBox = new Border { Background = Code, BorderBrush = Edge, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10), Child = new ScrollViewer { HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, Content = Feed.CodeView(ex, "sh") } };
        body.Children.Add(exBox);

        SafeAsync(Reload);
        return new PanelSpec
        {
            Title = "API",
            Width = 760,
            Body = body,
            Footer = Footer(Btn("Copy examples", () => SafeAsync(() => Copy(host.Top, lastKey != null ? ex.Replace("nck_…   # your key", lastKey) : ex)), null, Ic.Copy), Btn("Done", host.ClosePanel, "primary")),
        };
    }

    // ───────────── Small prompts ─────────────
    public static PanelSpec Prompt(IPanelHost host, string title, string initial, Action<string> done)
    {
        var tb = Input(initial);
        void Ok() { var v = (tb.Text ?? "").Trim(); host.ClosePanel(); if (v.Length > 0) done(v); }
        tb.KeyDown += (_, e) => { if (e.Key == Avalonia.Input.Key.Enter) { e.Handled = true; Safe(Ok); } };
        tb.AttachedToVisualTree += (_, _) => { tb.Focus(); tb.SelectAll(); };
        return new PanelSpec { Title = title, Width = 440, Body = tb, Footer = Footer(Btn("Cancel", host.ClosePanel), Btn("Save", Ok, "primary")) };
    }

    public static PanelSpec Confirm(IPanelHost host, string title, string message, string okText, Action ok) => new()
    {
        Title = title,
        Width = 440,
        Body = T(message, 13.5, Text2, wrap: true),
        Footer = Footer(Btn("Cancel", host.ClosePanel), Btn(okText, () => { host.ClosePanel(); ok(); }, "danger")),
    };
}
