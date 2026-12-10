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

namespace KeylessHarness.Desktop;

/// <summary>What a panel shows inside the main window's overlay.</summary>
public sealed class PanelSpec
{
    public string Title;
    public double Width = 600;
    public Control Body;
    public Control Footer;
    public Action OnClosed;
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
        var tb = T(t.ToUpperInvariant(), 11, Text3, FontWeight.SemiBold);
        tb.Margin = new Thickness(0, 12, 0, 4);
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
        var d = new DockPanel { Margin = new Thickness(0, 2) };
        DockPanel.SetDock(right, Dock.Right);
        d.Children.Add(right);
        d.Children.Add(T(label, 13, Text));
        return d;
    }

    static Control Footer(params Control[] right)
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
        foreach (var r in right) sp.Children.Add(r);
        return sp;
    }

    // ───────────── Connect an agent ─────────────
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
        var eye = Btn("Show", null);

        void Render()
        {
            if (snap == null) return;
            var tunnel = Js.Truthy(snap["tunnel"]);
            var hasTok = Js.Truthy(snap["hasNgrokToken"]);
            var bearer = Js.Str(snap["bearer"]);
            var url = Js.Str(snap["mcpUrl"]);
            baseV.Text = Js.Str(snap["mcpBase"], "—");
            tokV.Text = show ? bearer : Mask(bearer);
            urlV.Text = show ? url : Regex.Replace(url, @"/mcp/.+$", "/mcp/••••••••");
            eye.Content = show ? "Hide" : "Show";
            (banner.Background, banner.BorderBrush, bannerText.Foreground, bannerText.Text) = tunnel
                ? (GreenBg, GreenLine, Green, "The tunnel is up. Your agent can reach this PC with the details below.")
                : hasTok
                    ? (AmberBg, AmberLine, Amber, "Starting the ngrok tunnel… the address below changes to a public one in a few seconds.")
                    : (AmberBg, AmberLine, Amber, "Your agent can't reach this PC yet. Add a free ngrok authtoken in Settings (dashboard.ngrok.com → Your Authtoken).");
        }
        eye.Click += (_, _) => Safe(() => { show = !show; Render(); });

        Control CopyRow(string label, SelectableTextBlock v, Func<string> get, Control extra = null)
        {
            var d = new DockPanel();
            var r = Row(extra, Btn("Copy", () => SafeAsync(() => Copy(host.Top, get()))));
            r.Margin = new Thickness(8, 0, 0, 0);
            DockPanel.SetDock(r, Dock.Right);
            d.Children.Add(r);
            d.Children.Add(Card(v, Code, Edge, 9, 8));
            return Field(label, d);
        }

        var body = new StackPanel { Spacing = 14 };
        body.Children.Add(T("In your AI agent's settings add a custom MCP server (Streamable HTTP). Use the server URL with the Bearer token, or just the single link.", 12.5, Text2, wrap: true));
        body.Children.Add(banner);
        body.Children.Add(CopyRow("Server URL", baseV, () => Js.Str(snap?["mcpBase"])));
        body.Children.Add(CopyRow("Bearer token", tokV, () => Js.Str(snap?["bearer"]), eye));
        body.Children.Add(CopyRow("Single link (token inside)", urlV, () => Js.Str(snap?["mcpUrl"])));
        body.Children.Add(T("Then paste the agent prompt into the agent's instructions and tell it: “Connect to keyless and listen to me.” Anyone with the token controls this PC — keep it private.", 11.5, Text3, wrap: true));

        // ── team: several agents in one chat, each with its own link ──
        body.Children.Add(Section("Team — several agents in one chat"));
        body.Children.Add(T("Set up several AI agents and give each its own link below. They work in this chat at the same time and agree among themselves: " +
            "a shared task board, messages between agents, and claimed files so two agents never edit the same file. Your messages go to the lead (the first one); " +
            "@name writes to one agent, @all to everyone. An agent that connects with a new name joins by itself.", 11.5, Text2, wrap: true));
        var rows = new StackPanel { Spacing = 6 };
        var links = new StackPanel { Spacing = 6 };
        var draft = new List<(TextBox name, TextBox role)>();
        string teamKey = null;

        void RenderRows()
        {
            rows.Children.Clear();
            for (int i = 0; i < draft.Count; i++)
            {
                var idx = i;
                var (n, r) = draft[i];
                var d = new DockPanel();
                var up = IconBtn(Ic.Up, "Move up (the first one is the lead)", () => { if (idx > 0) { (draft[idx - 1], draft[idx]) = (draft[idx], draft[idx - 1]); RenderRows(); } }, 13);
                var del = IconBtn(Ic.Trash, "Remove", () => { draft.RemoveAt(idx); RenderRows(); }, 13);
                var acts = Row(idx > 0 ? up : null, del);
                ((StackPanel)acts).Spacing = 0;
                DockPanel.SetDock(acts, Dock.Right);
                d.Children.Add(acts);
                var tag = idx == 0 ? Pill("lead", Text2) : Pill(" " + (idx + 1) + " ", Text3);
                tag.Width = 44; tag.Margin = new Thickness(0, 0, 8, 0);
                DockPanel.SetDock(tag, Dock.Left); d.Children.Add(tag);
                n.Width = 130; n.Margin = new Thickness(0, 0, 8, 0);
                DockPanel.SetDock(n, Dock.Left); d.Children.Add(n);
                d.Children.Add(r);
                rows.Children.Add(d);
            }
        }
        void AddRow(string n, string r) => draft.Add((Input(n, "name", false, true), Input(r, "role: what this agent does (optional)")));

        void RenderLinks()
        {
            if (snap?["team"] is not JsonObject team) return;
            var key = Js.Stringify(team["agents"]?.DeepClone()) + Js.Stringify(snap["agentLinks"]?.DeepClone()) + show;
            if (key == teamKey) return;
            var first = teamKey == null;
            teamKey = key;
            var agents = team["agents"] as JsonArray ?? new JsonArray();
            var own = ((snap["agentLinks"] as JsonArray) ?? new JsonArray()).Where(x => x != null).ToDictionary(x => Js.Str(Js.Get(x, "name")), x => x);
            // joined agents are in the list too, so saving keeps them and the trash button can remove them
            if (first) { draft.Clear(); foreach (var ag in agents.Where(x => own.ContainsKey(Js.Str(Js.Get(x, "name"))))) AddRow(Js.Str(Js.Get(ag, "name")), Js.Str(Js.Get(ag, "role"))); if (draft.Count == 0) AddRow("agent", ""); RenderRows(); }
            links.Children.Clear();
            var url = Js.Str(snap["mcpUrl"]); var bas = Js.Str(snap["mcpBase"]);
            foreach (var ag in agents)
            {
                var n = Js.Str(Js.Get(ag, "name")); var lead = Js.Truthy(Js.Get(ag, "lead"));
                var akey = own.TryGetValue(n, out var o) ? Js.Str(Js.Get(o, "key")) : "";
                // each agent's own link and key; the shared-key link only for an agent without a key
                var link = akey.Length > 0 ? Js.Str(Js.Get(o, "url")) : lead ? url : url + "/" + n;
                var blink = akey.Length > 0 ? bas : lead ? bas : bas + "/" + n;
                var st = Js.Str(Js.Get(ag, "state"), "offline");
                var shown = show ? link : Regex.Replace(link, @"/mcp/[^/]+", "/mcp/••••••••");
                var d = new DockPanel();
                var btns = Row(
                    Btn("Copy link", () => SafeAsync(() => Copy(host.Top, link))),
                    Btn("Bearer URL", () => SafeAsync(() => Copy(host.Top, blink))),
                    akey.Length > 0 ? Btn("Copy key", () => SafeAsync(() => Copy(host.Top, akey))) : null,
                    akey.Length > 0 ? Btn("New key", () => SafeAsync(async () =>
                    {
                        var (ok, err) = await Core.Get(() => app.RegenerateAgentKey(n));
                        host.Toast(ok ? $"New key for {n}: paste its new link into that agent's settings" : err);
                        if (ok) { teamKey = ""; snap = await Core.Get(() => app.Snapshot()); RenderLinks(); }
                    })) : null,
                    akey.Length > 0 ? Btn("Remove", () => SafeAsync(async () =>
                    {
                        var (ok, err) = await Core.Get(() => app.RemoveAgent(n));
                        host.Toast(ok ? $"{n} removed: its link no longer works" : err);
                        if (ok) { teamKey = null; snap = await Core.Get(() => app.Snapshot()); RenderLinks(); }
                    })) : null);
                ToolTip.SetTip(((StackPanel)btns).Children[1], akey.Length > 0 ? "For the Bearer-token way: this URL plus this agent's key (Copy key) as the Bearer token" : "For the Bearer-token way: this URL plus the Bearer token above");
                btns.Margin = new Thickness(8, 0, 0, 0);
                DockPanel.SetDock(btns, Dock.Right); d.Children.Add(btns);
                var info = new StackPanel { Spacing = 2 };
                info.Children.Add(Row(new Avalonia.Controls.Shapes.Ellipse { Width = 7, Height = 7, Fill = st == "offline" ? Text3 : Green }, T(n, 12.5, Text, FontWeight.SemiBold), lead ? Pill("lead", Text2) : null, T(st, 11, Text3)));
                info.Children.Add(Sel(shown, 11.5, Text2, mono: true));
                d.Children.Add(info);
                links.Children.Add(Card(d, Code, Edge, 9, 8));
            }
        }

        eye.Click += (_, _) => Safe(RenderLinks);
        var addBtn = Btn("Add agent", () => { AddRow($"agent{draft.Count + 1}", ""); RenderRows(); }, null, Ic.Plus);
        var saveTeam = Btn("Save team", () => SafeAsync(async () =>
        {
            var list = new JsonArray();
            foreach (var (n, r) in draft) list.Add(new JsonObject { ["name"] = (n.Text ?? "").Trim(), ["role"] = (r.Text ?? "").Trim() });
            var (ok, err) = await Core.Get(() => app.SaveTeam(list));
            host.Toast(ok ? "Team saved — copy each agent its link" : err);
            if (ok) { teamKey = ""; snap = await Core.Get(() => app.Snapshot()); RenderLinks(); }
        }), "primary");
        body.Children.Add(rows);
        body.Children.Add(Row(addBtn, saveTeam));
        body.Children.Add(T("Each agent has its own link and its own Bearer key. Paste the link (or the Bearer URL plus that agent's key) into that agent's custom MCP server settings, and the same agent prompt into its instructions. Never give one link to two agents: they would take each other's messages. New key makes the old link stop working.", 11.5, Text3, wrap: true));
        body.Children.Add(links);

        Action<JsonObject> onState = s => UiKit.Ui(() => { snap = s; Render(); RenderLinks(); });
        app.OnUiState += onState;
        SafeAsync(async () => { snap = await Core.Get(() => app.Snapshot()); Render(); RenderLinks(); });

        return new PanelSpec
        {
            Title = "Connect an agent",
            Width = 700,
            Body = body,
            Footer = Footer(
                Btn("Settings", () => { host.ClosePanel(); openSettings(); }),
                Btn("Copy agent prompt", () => SafeAsync(() => Copy(host.Top, KeylessHarness.App.AGENT_PROMPT)), null, Ic.Copy),
                Btn("Done", host.ClosePanel, "primary")),
            OnClosed = () => app.OnUiState -= onState,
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
        var full = new CheckBox { Content = "Full access: any folder, no confirmations (dangerous)", IsChecked = On("fullAccess", false) };
        var auto = new CheckBox { Content = "Do not ask for confirmations (auto mode)", IsChecked = Js.Str(s["mode"]) == "auto" };
        var cc = new CheckBox { Content = "Confirm terminal commands", IsChecked = On("confirmCommands", true) };
        var cw = new CheckBox { Content = "Confirm file writes and edits", IsChecked = On("confirmWrites", true) };
        var safe = new CheckBox { Content = "Run safe read-only commands without asking (ls, git status…)", IsChecked = On("autoSafe", false) };
        var mem = new CheckBox { Content = "Long-term memory for the agent", IsChecked = On("memory", true) };
        var any = new CheckBox { Content = "Allow access outside the working folder", IsChecked = On("allowAnywhere", false) };
        var thoughts = new CheckBox { Content = "Show the agent's thoughts in the chat", IsChecked = On("showThoughts", true) };
        var sysInChat = new CheckBox { Content = "Show program notices in the chat (errors, warnings, connections; otherwise only in the activity log)", IsChecked = On("systemInChat", false) };
        TextBox Num(int v) => new() { Text = v.ToString(), Width = 80, HorizontalContentAlignment = HorizontalAlignment.Right };
        var at = Num(N("approveTimeout", 75));
        var wait = Num(N("waitSeconds", 30));
        var ct = Num(N("commandTimeout", 60));
        var deny = new TextBox
        {
            AcceptsReturn = true, Height = 80, TextWrapping = TextWrapping.Wrap, FontFamily = Mono, Watermark = "One per line, text or regex. Example: git push",
            Text = string.Join("\n", ((s["denyPatterns"] as JsonArray) ?? new JsonArray()).Select(x => Js.Str(x))),
        };
        var font = new ComboBox { ItemsSource = new[] { "Small", "Normal", "Large" }, SelectedIndex = fontSize <= 13 ? 0 : fontSize >= 16 ? 2 : 1, Width = 130 };
        var lan = new CheckBox { Content = "Phone over the same Wi-Fi", IsChecked = Js.Truthy(snap["lan"]) };
        var remote = new CheckBox { Content = "Phone over the internet (through the tunnel)", IsChecked = Js.Truthy(snap["remoteAccess"]) };
        var tunnelIds = KeylessHarness.App.TunnelProviders;
        var tunnel = new ComboBox { ItemsSource = new[] { "ngrok", "Cloudflare Tunnel", "Tailscale Funnel", "Automatic (sets itself up)" }, SelectedIndex = Math.Max(0, Array.IndexOf(tunnelIds, Js.Str(snap["tunnelProvider"], "ngrok"))), Width = 200 };
        var cfTok = Input("", Js.Truthy(snap["hasCloudflareToken"]) ? "Saved. Paste a new token to replace it, - to remove it" : "Empty: a quick tunnel (*.trycloudflare.com)", true, true);
        var pubUrl = Input(Js.Str(snap["publicUrl"]), "https://… (optional)", false, true);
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

        var body = new StackPanel { Spacing = 8 };
        body.Children.Add(Section("Connection"));
        body.Children.Add(LabeledRow("Tunnel for MCP", tunnel));
        body.Children.Add(Field("ngrok authtoken", ngrok, "Free account at dashboard.ngrok.com → Your Authtoken. The tunnel restarts as soon as you save."));
        body.Children.Add(Field("Cloudflare tunnel token", cfTok, "Optional. Empty: a quick tunnel without an account, at a new *.trycloudflare.com address on every start. A token of a named tunnel (Cloudflare dashboard → Networks → Tunnels) gives a fixed address: put it in Public address."));
        body.Children.Add(Field("Public address", pubUrl, "Optional fixed https address: your ngrok domain, or the hostname of the named Cloudflare tunnel. Tailscale Funnel uses this PC's *.ts.net name by itself. Automatic: Tailscale if it is installed (installs and signs in by itself on Windows, opens the sign-in page), otherwise ngrok with a token, otherwise a Cloudflare quick tunnel."));
        body.Children.Add(Field("Working folder", rootRow, "The agent works here. Applies after a restart."));
        body.Children.Add(Section("Confirmations"));
        body.Children.Add(auto); body.Children.Add(cc); body.Children.Add(cw); body.Children.Add(safe); body.Children.Add(full);
        body.Children.Add(LabeledRow("Wait for a confirmation, seconds (10–90)", at));
        body.Children.Add(Section("Agent"));
        body.Children.Add(LabeledRow("Wait for a message per call, seconds (5–90)", wait));
        body.Children.Add(LabeledRow("Default command timeout, seconds (1–95)", ct));
        body.Children.Add(mem); body.Children.Add(any);
        body.Children.Add(Field("Forbidden commands", deny));
        body.Children.Add(Section("Interface"));
        body.Children.Add(thoughts);
        body.Children.Add(sysInChat);
        body.Children.Add(LabeledRow("Text size", font));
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
                pairOut.Text = $"Code {code[..3]} {code[3..]} · open {(urls.Count > 0 ? string.Join(" or ", urls) : "(no network address yet)")}";
            })),
            Btn("Sign out all devices", () => SafeAsync(async () => { await Core.Do(app.RevokeDevices); host.Toast("All devices signed out"); }))));
        body.Children.Add(pairOut);

        var save = Btn("Save", () => SafeAsync(async () =>
        {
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
                ["denyPatterns"] = Js.StrArr((deny.Text ?? "").Split('\n')),
                ["lan"] = lan.IsChecked == true,
                ["remoteAccess"] = remote.IsChecked == true,
                ["root"] = (root.Text ?? "").Trim(),
                ["ngrokToken"] = (ngrok.Text ?? "").Trim(),
                ["tunnelProvider"] = tunnelIds[Math.Clamp(tunnel.SelectedIndex, 0, tunnelIds.Length - 1)],
                ["cloudflareToken"] = (cfTok.Text ?? "").Trim(),
                ["publicUrl"] = (pubUrl.Text ?? "").Trim(),
            };
            var (ok, err) = await Core.GetAsync(() => app.UpdateSettingsFromUi(patch, true));
            if (!ok) { host.Toast(err); return; }
            setFont(fs);
            host.Toast("Settings saved");
            host.ClosePanel();
        }), "primary");

        return new PanelSpec { Title = "Settings", Width = 620, Body = body, Footer = Footer(Btn("Cancel", host.ClosePanel), save) };
    }

    // ───────────── Files ─────────────
    public static PanelSpec Files(KeylessHarness.App app, IPanelHost host, string openFile)
    {
        var path = T("", 12, Text3);
        path.FontFamily = Mono;
        var content = new ContentControl();
        string current = app.ROOT;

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
            d.Children.Add(Row(Icon(icon, 15, Text3), T(name, 13, Text)));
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
        return new PanelSpec { Title = "Files", Width = 820, Body = body };
    }

    // ───────────── Skills ─────────────
    public static PanelSpec Skills(KeylessHarness.App app, IPanelHost host)
    {
        var content = new ContentControl();
        static string ModeLabel(string m) => m == "auto" ? "Auto" : m == "off" ? "Off" : "Agent decides";

        // "try a request": which skills would apply to it
        var tryBox = Input("", "Try a request, e.g. “почини падающий тест в api”");
        var tryOut = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
        async Task TryIt()
        {
            var t = tryBox.Text ?? "";
            var res = await Core.Get(() => t.Trim().Length == 0 ? new List<(string, bool, string)>() : app.SkillsFor(t, null, null, null));
            var others = await Core.Get(() => t.Trim().Length == 0 ? new List<KeylessHarness.App.SkillMatch>() : app.MatchSkills(t).Where(m => m.Skill.Mode != "auto").ToList());
            tryOut.Children.Clear();
            foreach (var (n, auto, why) in res) tryOut.Children.Add(new Border { Background = AccentBg, BorderBrush = AccentLine, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10), Padding = new Thickness(8, 2), Margin = new Thickness(0, 0, 6, 4), Child = T($"✦ {n} — applied ({why})", 11.5, Text) });
            foreach (var m in others) tryOut.Children.Add(new Border { Background = Surface2, CornerRadius = new CornerRadius(10), Padding = new Thickness(8, 2), Margin = new Thickness(0, 0, 6, 4), Child = T($"{m.Skill.Name} — offered to the agent ({string.Join(", ", m.Why)})", 11.5, Text3) });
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
                "and the agent can load any other skill when it decides one fits. Pick a skill with ✦ in the message box to add it by hand.", 12, Text2, wrap: true));
            sp.Children.Add(Section("Try it"));
            sp.Children.Add(tryBox);
            sp.Children.Add(tryOut);
            sp.Children.Add(new DockPanel { Margin = new Thickness(0, 6, 0, 0), Children = { Section("Your skills and built-in ones") } });
            sp.Children.Add(Row(Btn("New skill", () => Edit(null), "primary", Ic.Plus)));
            foreach (var sk in skills)
            {
                var d = new DockPanel();
                var mode = new ComboBox { ItemsSource = new[] { "Auto", "Agent decides", "Off" }, SelectedIndex = !sk.Enabled ? 2 : sk.Mode == "auto" ? 0 : 1, Width = 150, VerticalAlignment = VerticalAlignment.Top };
                ToolTip.SetTip(mode, "Auto: added to a message by itself when it fits. Agent decides: only offered to the agent. Off: not used.");
                mode.SelectionChanged += (_, _) =>
                {
                    var m = mode.SelectedIndex == 0 ? "auto" : mode.SelectedIndex == 1 ? "suggest" : "off";
                    SafeAsync(async () => { await Core.Do(() => app.SetSkillMode(sk.Name, m)); host.Toast($"{sk.Name}: {ModeLabel(m)}"); });
                };
                var edit = Btn(sk.Source == "user" ? "Edit" : "Customize", () => Edit(sk), "link");
                ToolTip.SetTip(edit, sk.Source == "user" ? "Change this skill" : "Make your own copy of this skill and change it (it replaces the built-in one; delete the copy to go back)");
                var right = new StackPanel { Spacing = 4, HorizontalAlignment = HorizontalAlignment.Right, Children = { mode, edit } };
                edit.HorizontalAlignment = HorizontalAlignment.Right;
                right.Margin = new Thickness(12, 0, 0, 0);
                DockPanel.SetDock(right, Dock.Right);
                d.Children.Add(right);
                var info = new StackPanel { Spacing = 4 };
                var nm = T(sk.Name, 11.5, Text3); nm.FontFamily = Mono;
                info.Children.Add(Row(T((sk.Icon ?? "✦") + " " + (sk.Title ?? sk.Name), 13.5, Text, FontWeight.SemiBold), nm, Pill(sk.Source, Text3), sk.Overrides != null ? Pill("overrides " + sk.Overrides, Amber) : null));
                info.Children.Add(T(string.IsNullOrEmpty(sk.Description) ? "No description" : sk.Description, 12, Text2, wrap: true));
                if (sk.Triggers.Count > 0 || sk.Globs.Count > 0)
                {
                    var wp = new WrapPanel();
                    foreach (var tr in sk.Triggers.Take(14).Concat(sk.Globs.Take(6)))
                    {
                        var c = T(tr.StartsWith("re:") ? "regex" : tr, 10.5, Text3); c.FontFamily = Mono;
                        wp.Children.Add(new Border { Background = Surface2, CornerRadius = new CornerRadius(5), Padding = new Thickness(6, 1), Margin = new Thickness(0, 0, 4, 4), Child = c });
                    }
                    if (sk.Triggers.Count > 14) wp.Children.Add(T($"+{sk.Triggers.Count - 14}", 10.5, Text3));
                    info.Children.Add(wp);
                }
                else info.Children.Add(T("No trigger words: only the agent decides when to use it.", 11, Text3));
                d.Children.Add(info);
                sp.Children.Add(Card(d, Surface, Edge, 12));
            }
            if (skills.Count == 0) sp.Children.Add(T("No skills yet.", 13, Text3));
            content.Content = sp;
        }

        void Edit(KeylessHarness.App.Skill sk)
        {
            var custom = sk != null && sk.Source != "user"; // customizing a built-in or project skill: a user copy with the same name
            var name = Input(sk?.Name ?? "", "release-notes", false, true);
            var title = Input(sk?.Title ?? "", "Title shown in the window (optional)");
            var desc = Input(sk?.Description ?? "", "What it is for — the agent reads this to decide when to use it");
            var trig = new TextBox { Text = string.Join(", ", sk?.Triggers ?? new List<string>()), AcceptsReturn = false, TextWrapping = TextWrapping.Wrap, Watermark = "релиз, release notes, changelog, re:v\\d+\\.\\d+", FontFamily = Mono };
            var globs = Input(string.Join(", ", sk?.Globs ?? new List<string>()), "*.md, CHANGELOG*", false, true);
            var mode = new ComboBox { ItemsSource = new[] { "Auto: add it when it fits", "Agent decides" }, SelectedIndex = sk == null || sk.Mode == "auto" ? 0 : 1, Width = 260 };
            var text = new TextBox { Text = sk?.Body ?? "# What to do\n\n1. …\n\nAnswer format: …", AcceptsReturn = true, Height = 300, TextWrapping = TextWrapping.Wrap, FontFamily = Mono, Watermark = "Step by step: what to do, what to check, what the answer should look like." };
            var sp = new StackPanel { Spacing = 10 };
            if (custom) sp.Children.Add(Card(T($"This is your copy of the {sk.Source} skill “{sk.Name}”. It replaces the original while it exists; delete it to go back to the original.", 12, Amber, wrap: true), AmberBg, AmberLine, 10, 8));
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
        return new PanelSpec { Title = "Skills", Width = 760, Body = content };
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

    // ───────────── Agent: thoughts, jobs, session, activity log ─────────────
    public static PanelSpec Agent(KeylessHarness.App app, IPanelHost host, List<JsonObject> thoughts, List<JsonObject> log)
    {
        var content = new ContentControl();
        var tabs = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Margin = new Thickness(0, 0, 0, 12) };
        var tabBtns = new List<Button>();

        void Select(int i, Func<Task<Control>> build)
        {
            for (int k = 0; k < tabBtns.Count; k++) { tabBtns[k].Classes.Remove("active"); if (k == i) tabBtns[k].Classes.Add("active"); }
            SafeAsync(async () => content.Content = await build());
        }

        Task<Control> Thoughts()
        {
            var sp = new StackPanel { Spacing = 8 };
            foreach (var t in thoughts.AsEnumerable().Reverse().Take(60))
            {
                var c = new StackPanel { Spacing = 3 };
                c.Children.Add(Sel(Js.Str(t["text"]), 12.5, Text));
                c.Children.Add(T(KeylessHarness.App.Hhmm((long)Js.NumOr(t["at"], 0)) + (Js.Truthy(t["tool"]) ? " · before " + Js.Str(t["tool"]) : ""), 11, Text3));
                sp.Children.Add(Card(c, Surface, Edge, 10));
            }
            if (thoughts.Count == 0) sp.Children.Add(T("The agent has not shared any thoughts yet.", 13, Text3));
            return Task.FromResult<Control>(sp);
        }

        async Task<Control> Jobs()
        {
            var jobs = await Core.Get(() => app.jobs.Values.Select(j => (j.Id, j.Command, j.Running, j.ExitCode, Out: Js.Slice(j.Output, -20000))).ToList());
            var sp = new StackPanel { Spacing = 8 };
            var output = new SelectableTextBlock { FontFamily = Mono, FontSize = 12, Foreground = Text2, TextWrapping = TextWrapping.Wrap };
            var outBox = Card(new ScrollViewer { MaxHeight = 220, Content = output }, Code, Edge, 10);
            outBox.IsVisible = false;
            foreach (var j in jobs.AsEnumerable().Reverse())
            {
                var d = new DockPanel();
                var btns = Row(Btn("Output", () => { output.Text = j.Out.Length > 0 ? j.Out : "(no output)"; outBox.IsVisible = true; }, "link"),
                    j.Running ? Btn("Stop", () => SafeAsync(async () => { await Core.Do(() => app.KillJob(j.Id)); host.Toast($"Job #{j.Id} stopped"); content.Content = await Jobs(); }), "danger") : null);
                DockPanel.SetDock(btns, Dock.Right);
                d.Children.Add(btns);
                d.Children.Add(Row(Pill(j.Running ? "running" : $"exit {j.ExitCode}", j.Running ? Green : Text3), T($"#{j.Id}  {j.Command}", 12.5, Text)));
                sp.Children.Add(Card(d, Surface, Edge, 10));
            }
            if (jobs.Count == 0) sp.Children.Add(T("No background jobs.", 13, Text3));
            sp.Children.Add(outBox);
            return sp;
        }

        async Task<Control> Session()
        {
            var s = await Core.Get(() => app.Snapshot());
            var ss = s["session"] as JsonObject ?? new JsonObject();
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
            Kv("Agent client", Js.Str(s["client"], "—"));
            Kv("Agent state", Js.Str(s["agentState"], "offline"));
            Kv("Session", Js.Truthy(ss["active"]) ? "active" : Js.Truthy(ss["lost"]) ? "lost — waiting for the agent" : "none");
            Kv("Disconnects", Js.Str(ss["disconnects"], "0"));
            Kv("Attempts to leave", Js.Str(ss["nudges"], "0"));
            Kv("Working folder", Js.Str(s["root"]));
            Kv("Tunnel", Js.Truthy(s["tunnel"]) ? Js.Str(s["mcpBase"]) : "not running");
            Kv("Session log", Js.Str(s["logFile"], "off"));
            Kv("Crash log", CrashLog.PathOf);
            return sp;
        }

        Task<Control> Log()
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
            return Task.FromResult<Control>(sp);
        }

        var defs = new (string name, Func<Task<Control>> build)[] { ("Activity", Log), ("Thoughts", Thoughts), ("Background jobs", Jobs), ("Session", Session) };
        for (int i = 0; i < defs.Length; i++)
        {
            var idx = i;
            var b = Btn(defs[i].name, () => Select(idx, defs[idx].build), "nav");
            b.HorizontalAlignment = HorizontalAlignment.Left;
            tabBtns.Add(b);
            tabs.Children.Add(b);
        }
        var body = new StackPanel();
        body.Children.Add(tabs);
        body.Children.Add(content);
        Select(0, Log);
        return new PanelSpec { Title = "Agent", Width = 720, Body = body };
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

        string Fmt(long t) => t <= 0 ? "never" : DateTimeOffset.FromUnixTimeMilliseconds(t).ToLocalTime().ToString("dd.MM.yyyy HH:mm");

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
                var revoke = Btn("Revoke", () => OpenPanel(Confirm(host, "Revoke key", $"Programs using “{name}” lose access at once.", "Revoke", () => SafeAsync(async () => { await Core.Get(() => app.RevokeApiKey(id)); host.OpenPanel(Api(app, host)); }))), "danger");
                revoke.Padding = new Thickness(10, 4);
                DockPanel.SetDock(revoke, Dock.Right); d.Children.Add(revoke);
                var info = new StackPanel { Spacing = 2 };
                var pre = T(Js.Str(Js.Get(k, "prefix")) + "…", 11.5, Text3); pre.FontFamily = Mono;
                info.Children.Add(Row(T(name, 13, Text, FontWeight.SemiBold), Pill(Js.Str(Js.Get(k, "scope")) == "read" ? "read only" : "full access", Js.Str(Js.Get(k, "scope")) == "read" ? Text2 : Amber),
                    Pill(Js.Truthy(Js.Get(k, "internet")) ? "internet + this PC" : "this PC only", Text3), pre));
                info.Children.Add(T($"created {Fmt((long)Js.NumOr(Js.Get(k, "created"), 0))} · last used {Fmt((long)Js.NumOr(Js.Get(k, "lastUsed"), 0))}", 11, Text3));
                d.Children.Add(info);
                keysList.Children.Add(Card(d, Surface, Edge, 10));
            }
            if (keys.Count == 0) keysList.Children.Add(T("No keys yet. The API answers nothing until you create one.", 12.5, Text3, wrap: true));
        }
        void OpenPanel(PanelSpec p) => host.OpenPanel(p);

        var name = Input("", "Name: what uses this key (e.g. “CI”, “my bot”)");
        var scope = new ComboBox { ItemsSource = new[] { "Full access: messages, tools, commands", "Read only: status, chat, events, files" }, SelectedIndex = 0, MinWidth = 300 };
        var internet = new CheckBox { Content = "Also over the internet (through the ngrok tunnel)", IsChecked = false };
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

        body.Children.Add(T("Your own programs, scripts and services can work with keyless over HTTP: send the agent messages, read the chat and the events as they happen, " +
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
