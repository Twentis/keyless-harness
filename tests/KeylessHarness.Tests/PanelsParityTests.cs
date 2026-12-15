using System.Diagnostics;
using System.Net;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using KeylessHarness.Core;
using KeylessHarness.Desktop;
using KeylessHarness.Llm;
using Xunit;

namespace KeylessHarness.Tests;

public class PanelsParityTests
{
    static string Shots { get { var d = T.RepoFile("bin/b27-check"); Directory.CreateDirectory(d); return d; } }

    sealed class FakeModelsProvider : ILlmProvider
    {
        public string Id => "fake";
        readonly List<string> _models;
        public FakeModelsProvider(params string[] models) => _models = models.ToList();
        public Task<LlmReply> Complete(LlmRequest req, CancellationToken ct) => Task.FromResult(new LlmReply { Text = "ok" });
        public Task<List<string>> ListModels(CancellationToken ct) => Task.FromResult(_models);
    }

    sealed class StubHost : IPanelHost
    {
        public Window Window { get; }
        public PanelSpec LastOpened { get; private set; }
        public string LastToast { get; private set; }
        public int CloseCount { get; private set; }

        public StubHost(Window window) => Window = window;
        public TopLevel Top => Window;
        public void Toast(string text) => LastToast = text;
        public void ClosePanel() => CloseCount++;
        public void OpenPanel(PanelSpec spec) => LastOpened = spec;
    }

    static void Pump(int ms = 60)
    {
        var sw = Stopwatch.StartNew();
        do
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Thread.Sleep(4);
        } while (sw.ElapsedMilliseconds < ms);
        Dispatcher.UIThread.RunJobs();
    }

    static void ClickButton(Window w, Button b)
    {
        b.BringIntoView();
        w.UpdateLayout();
        Pump(40);
        var sv = b.FindAncestorOfType<ScrollViewer>();
        if (sv != null)
        {
            var inSv = b.TranslatePoint(new Point(b.Bounds.Width / 2, b.Bounds.Height / 2), sv);
            if (inSv.HasValue && (inSv.Value.Y < 16 || inSv.Value.Y > sv.Bounds.Height - 16))
            {
                sv.Offset = new Vector(0, Math.Max(0, sv.Offset.Y + inSv.Value.Y - sv.Bounds.Height / 2));
                w.UpdateLayout();
                Pump(40);
            }
        }
        var center = b.TranslatePoint(new Point(b.Bounds.Width / 2, b.Bounds.Height / 2), w)!.Value;
        w.MouseDown(center, MouseButton.Left);
        w.MouseUp(center, MouseButton.Left);
        Pump(40);
    }

    static (Window w, StubHost host) ShowSpec(PanelSpec spec)
    {
        var w = new Window
        {
            Width = 900,
            Height = 760,
            Background = UiKit.Surface,
            Content = new ScrollViewer { Content = spec.Body, Padding = new Thickness(18) },
        };
        var host = new StubHost(w);
        w.Show();
        Pump(80);
        return (w, host);
    }

    [AvaloniaFact]
    public void B26c_Connect_uses_eye_icon_button_to_toggle_bearer_token()
    {
        T.Run(() => Task.CompletedTask);
        using var app = new TestApp();
        var w = new Window { Width = 900, Height = 760, Background = UiKit.Surface };
        var host = new StubHost(w);
        var spec = Panels.Connect(app, host, () => { });
        w.Content = new ScrollViewer { Content = spec.Body, Padding = new Thickness(18) };
        w.Show();
        Pump(150);

        var eye = w.GetVisualDescendants().OfType<Button>()
            .First(b => b.Classes.Contains("icon") && Equals(ToolTip.GetTip(b), Loc.T("Show")));
        Assert.IsType<Viewbox>(eye.Content);

        var bearerBox = w.GetVisualDescendants().OfType<SelectableTextBlock>()
            .First(tb => (tb.Text ?? "").Contains('•'));
        Assert.Contains("•", bearerBox.Text);

        ClickButton(w, eye);
        Assert.Equal(Loc.T("Hide"), ToolTip.GetTip(eye));
        Assert.IsType<Viewbox>(eye.Content);
        Assert.DoesNotContain("•", bearerBox.Text);
        Assert.False(string.IsNullOrWhiteSpace(bearerBox.Text));
        w.CaptureRenderedFrame()?.Save(Path.Combine(Shots, "desktop-b26c-connect.png"));

        ClickButton(w, eye);
        Assert.Equal(Loc.T("Show"), ToolTip.GetTip(eye));
        Assert.Contains("•", bearerBox.Text);

        spec.OnClosed?.Invoke();
        w.Close();
    }

    [AvaloniaFact]
    public void B26c_Settings_orders_sections_like_Web_and_wires_ResetCss_SystemAccentDot_and_ScaleStepper()
    {
        var snap = new JsonObject
        {
            ["systemAccent"] = "#3B82F6",
            ["customCss"] = "body { color: red; }",
            ["settings"] = new JsonObject { ["uiScale"] = 1.0 },
        };
        var w = new Window { Width = 900, Height = 900, Background = UiKit.Surface };
        var host = new StubHost(w);
        var spec = Panels.Settings(null!, host, snap, 14, _ => { });
        w.Content = new ScrollViewer { Content = spec.Body, Padding = new Thickness(18) };
        w.Show();
        Pump(80);

        var body = Assert.IsType<StackPanel>(spec.Body);
        var sections = body.Children.OfType<TextBlock>()
            .Where(tb => tb.FontWeight == FontWeight.SemiBold)
            .Select(tb => tb.Text)
            .ToArray();
        Assert.Equal(
            new[] { "Confirmations", "Agent", "Other devices", "Connection", "Interface", "Updates" }.Select(Loc.T).ToArray(),
            sections);

        var dot = w.GetVisualDescendants().OfType<Border>().First(b => b.Name == "SysAccentDot");
        Assert.True(dot.IsVisible);
        var dotBrush = Assert.IsType<SolidColorBrush>(dot.Background);
        Assert.Equal(Color.Parse("#3B82F6"), dotBrush.Color);

        var scaleVal = w.GetVisualDescendants().OfType<TextBlock>().First(tb => tb.Name == "ScaleValueText");
        Assert.Equal("100%", scaleVal.Text);
        var dnBtn = w.GetVisualDescendants().OfType<Button>().First(b => Equals(b.Content, "−"));
        var upBtn = w.GetVisualDescendants().OfType<Button>().First(b => Equals(b.Content, "+"));
        var rstBtn = w.GetVisualDescendants().OfType<Button>().First(b => Equals(b.Content, "100%"));
        ClickButton(w, upBtn);
        Assert.Equal("110%", scaleVal.Text);
        ClickButton(w, dnBtn);
        ClickButton(w, dnBtn);
        Assert.Equal("90%", scaleVal.Text);
        ClickButton(w, rstBtn);
        Assert.Equal("100%", scaleVal.Text);

        var cssBox = w.GetVisualDescendants().OfType<TextBox>().First(tb => tb.Watermark == ":root { --accent: #c3c6d7; --bg: #060608; }");
        Assert.Equal("body { color: red; }", cssBox.Text);
        w.CaptureRenderedFrame()?.Save(Path.Combine(Shots, "desktop-b26c-settings.png"));
        var resetCss = w.GetVisualDescendants().OfType<Button>().First(b => Equals(b.Content, Loc.T("Reset CSS")));
        ClickButton(w, resetCss);
        Assert.Equal("", cssBox.Text);
        spec.OnClosed?.Invoke();
        w.Close();

        var snapNoAcc = new JsonObject { ["settings"] = new JsonObject() };
        var w2 = new Window { Width = 900, Height = 900 };
        var specNoAcc = Panels.Settings(null!, new StubHost(w2), snapNoAcc, 14, _ => { });
        w2.Content = new ScrollViewer { Content = specNoAcc.Body };
        w2.Show();
        Pump(60);
        var dotHidden = w2.GetVisualDescendants().OfType<Border>().First(b => b.Name == "SysAccentDot");
        Assert.False(dotHidden.IsVisible);
        specNoAcc.OnClosed?.Invoke();
        w2.Close();
    }

    [AvaloniaFact]
    public void B26c_Agent_Context_tab_renders_progress_bar_breakdown_and_actions()
    {
        T.Run(() => Task.CompletedTask);
        using var app = new TestApp();
        var w = new Window { Width = 800, Height = 600, Background = UiKit.Surface };
        var host = new StubHost(w);

        var ctxWarn = new JsonObject
        {
            ["approxTokens"] = 1234,
            ["pct"] = 75,
            ["messages"] = 10,
            ["maxMessages"] = 40,
            ["messageChars"] = 5000,
            ["memoryEntries"] = 5,
            ["maxMemoryEntries"] = 60,
            ["memoryChars"] = 400,
            ["memoryEnabled"] = true,
            ["totalTokens"] = 1500,
            ["breakdown"] = new JsonObject
            {
                ["toolsCount"] = 12,
                ["promptTokens"] = 200,
                ["toolsTokens"] = 300,
            },
        };
        var ctrl = Panels.BuildContextContent(app, host, ctxWarn);
        w.Content = new Border { Padding = new Thickness(18), Child = ctrl };
        w.Show();
        Pump(60);
        w.CaptureRenderedFrame()?.Save(Path.Combine(Shots, "desktop-b26c-context.png"));

        var fill = w.GetVisualDescendants().OfType<Border>().First(b => b.Name == "CtxBarFill");
        Assert.True(fill.IsVisible);
        Assert.Same(UiKit.Amber, fill.Background);
        var barGrid = Assert.IsType<Grid>(fill.Parent);
        Assert.Equal(75, barGrid.ColumnDefinitions[0].Width.Value);
        Assert.Equal(25, barGrid.ColumnDefinitions[1].Width.Value);

        var texts = w.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text ?? "").ToList();
        Assert.Contains(texts, t => t.Contains("1234") && t.Contains("75%"));
        Assert.Contains(texts, t => t.Contains("10/40") && t.Contains("5000"));
        Assert.Contains(texts, t => t.Contains("5/60") && t.Contains("400"));
        Assert.Contains(texts, t => t.Contains("12") && t.Contains("200") && t.Contains("300"));
        Assert.Contains(w.GetVisualDescendants().OfType<Button>(), b => Equals(b.Content, Loc.T("Compact context")));
        Assert.Contains(w.GetVisualDescendants().OfType<Button>(), b => Equals(b.Content, Loc.T("Clear context")));

        var hotCtrl = Panels.BuildContextContent(app, host, new JsonObject { ["pct"] = 95 });
        w.Content = hotCtrl;
        Pump(40);
        var hotFill = w.GetVisualDescendants().OfType<Border>().First(b => b.Name == "CtxBarFill");
        Assert.Same(UiKit.Red, hotFill.Background);

        var agentSpec = Panels.Agent(app, host, new List<JsonObject>(), new List<JsonObject>(), initialTab: "Context");
        w.Content = agentSpec.Body;
        Pump(100);
        var ctxTab = w.GetVisualDescendants().OfType<Button>().First(b => Equals(b.Content, Loc.T("Context")));
        Assert.Contains("active", ctxTab.Classes);

        w.Close();
    }

    [AvaloniaFact]
    public void B26c_Instructions_uses_two_column_grid_for_global_and_project_editors()
    {
        T.Run(() => Task.CompletedTask);
        using var app = new TestApp();
        var spec = Panels.Instructions(app, new StubHost(new Window()));
        var (w, _) = ShowSpec(spec);

        var grid = w.GetVisualDescendants().OfType<Grid>().First(g => g.Name == "InstructionsGrid");
        Assert.Equal(3, grid.ColumnDefinitions.Count);
        Assert.True(grid.ColumnDefinitions[0].Width.IsStar);
        Assert.Equal(12, grid.ColumnDefinitions[1].Width.Value);
        Assert.True(grid.ColumnDefinitions[2].Width.IsStar);

        var editors = grid.GetVisualDescendants().OfType<TextBox>().ToList();
        Assert.Equal(2, editors.Count);
        Assert.Equal(0, Grid.GetColumn(grid.Children[0]));
        Assert.Equal(2, Grid.GetColumn(grid.Children[1]));
        w.CaptureRenderedFrame()?.Save(Path.Combine(Shots, "desktop-b26c-instructions.png"));

        w.Close();
    }

    [AvaloniaFact]
    public void B26e_Connect_excludes_Team_and_renders_OAuth_clients_with_Confirm_revoke()
    {
        T.Run(() => Task.CompletedTask);
        using var app = new TestApp();
        var port = T.FreePort();
        app.args.Port = port;
        var server = app.MakeServer(IPAddress.Loopback, port);
        string clientId = null;
        Task.Run(async () =>
        {
            await server.StartAsync();
            using var handler = new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.Zero };
            using var http = new HttpClient(handler);
            var body = new JsonObject
            {
                ["client_name"] = "Desktop OAuth Client",
                ["redirect_uris"] = new JsonArray(JsonValue.Create("http://127.0.0.1:49123/oauth/callback")),
                ["token_endpoint_auth_method"] = "none",
            };
            using var r = await http.PostAsync($"http://127.0.0.1:{port}/oauth/register", new StringContent(Js.Stringify(body), Js.Utf8, "application/json"));
            r.EnsureSuccessStatusCode();
            clientId = Js.Str(JsonNode.Parse(await r.Content.ReadAsStringAsync())?["client_id"]);
        }).GetAwaiter().GetResult();

        try
        {
            Assert.False(string.IsNullOrEmpty(clientId));
            var w = new Window { Width = 760, Height = 760, Background = UiKit.Surface };
            var host = new StubHost(w);
            var spec = Panels.Connect(app, host, () => { });
            w.Content = new ScrollViewer { Content = spec.Body, Padding = new Thickness(18) };
            w.Show();
            Pump(150);

            // Connect stays purely about connection + OAuth (no Team editor/board here)
            Assert.DoesNotContain(w.GetVisualDescendants().OfType<StackPanel>(), p => p.Name is "TeamBoardList" or "TeamClaimsList");
            Assert.DoesNotContain(w.GetVisualDescendants().OfType<Button>(), b => Equals(b.Content, Loc.T("Save team")));

            var oauthList = w.GetVisualDescendants().OfType<StackPanel>().First(p => p.Name == "OAuthClientsList");
            Assert.True(oauthList.IsVisible);
            var texts = oauthList.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text ?? "").ToList();
            Assert.Contains("Desktop OAuth Client", texts);
            Assert.Contains(Loc.T("Not authorized yet"), texts);
            w.CaptureRenderedFrame()?.Save(Path.Combine(Shots, "desktop-b26e-connect-oauth.png"));

            var revokeBtn = oauthList.GetVisualDescendants().OfType<Button>().First(b => Equals(b.Content, Loc.T("Revoke")));
            ClickButton(w, revokeBtn);
            Assert.NotNull(host.LastOpened);
            Assert.Equal("OAuth clients", host.LastOpened!.Title);

            // Confirm panel actually revokes the client via app.RevokeOAuthClient
            var confirmWin = new Window { Width = 500, Height = 260, Background = UiKit.Surface, Content = new StackPanel { Spacing = 12, Children = { host.LastOpened.Body, host.LastOpened.Footer } } };
            confirmWin.Show();
            Pump(60);
            var confirmBtn = confirmWin.GetVisualDescendants().OfType<Button>().First(b => b.Classes.Contains("danger"));
            ClickButton(confirmWin, confirmBtn);
            Pump(100);
            confirmWin.Close();

            var remaining = T.Run(() => Task.FromResult((JsonArray)app.Snapshot()["oauthClients"]!));
            Assert.Empty(remaining);
            spec.OnClosed?.Invoke();
            w.Close();
        }
        finally
        {
            Task.Run(async () =>
            {
                using var cts = new CancellationTokenSource(2000);
                try { await server.StopAsync(cts.Token); } catch { }
                await server.DisposeAsync();
            }).GetAwaiter().GetResult();
        }
    }

    [AvaloniaFact]
    public void B26e_Team_panel_renders_agents_board_and_claimed_files()
    {
        T.Run(() => Task.CompletedTask);
        using var app = new TestApp();
        T.Run(() =>
        {
            app.SaveTeam(new JsonArray
            {
                new JsonObject { ["name"] = "opus", ["role"] = "lead architect" },
                new JsonObject { ["name"] = "hydrogen", ["role"] = "panels" },
            });
            var h = app.agents.First(a => a.Name == "hydrogen");
            h.State = "working";
            h.LastSeen = Js.Now();
            app.board.Add(new App.TeamTask { Id = 1, Title = "Split Team panel", Assignee = "hydrogen", Status = "doing", Note = "Panels.Team", By = "opus", Updated = Js.Now() });
            app.board.Add(new App.TeamTask { Id = 2, Title = "Audit UI", Assignee = "neon", Status = "done", Note = "Completed", By = "opus", Updated = Js.Now() });
            app.claims[Path.Combine(app.ROOT, "src", "Panels.cs")] = new App.Claim { Agent = "hydrogen", Until = Js.Now() + 60_000, Auto = false };
            return Task.CompletedTask;
        });

        var w = new Window { Width = 860, Height = 900, Background = UiKit.Surface };
        var host = new StubHost(w);
        var spec = Panels.Team(app, host);
        Assert.Equal("Team management", spec.Title);
        w.Content = new ScrollViewer { Content = spec.Body, Padding = new Thickness(18) };
        w.Show();
        Pump(150);

        var texts = w.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text ?? "").ToList();
        Assert.Contains(texts, t => t == "opus");
        Assert.Contains(texts, t => t == "hydrogen");
        Assert.Contains(texts, t => t.Contains("Split Team panel"));

        var boardList = w.GetVisualDescendants().OfType<StackPanel>().First(p => p.Name == "TeamBoardList");
        var boardTexts = boardList.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text ?? "").ToList();
        Assert.Contains("#1", boardTexts);
        Assert.Contains("doing", boardTexts);
        Assert.Contains("Split Team panel", boardTexts);

        var claimsList = w.GetVisualDescendants().OfType<StackPanel>().First(p => p.Name == "TeamClaimsList");
        var claimsTexts = claimsList.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text ?? "").ToList();
        Assert.Contains(claimsTexts, t => t.Contains("Panels.cs"));
        Assert.Contains(claimsTexts, t => t == "hydrogen");

        w.CaptureRenderedFrame()?.Save(Path.Combine(Shots, "desktop-b26e-team.png"));

        // Eye toggle inside Team reveals agent MCP link tokens
        var linkBoxes = w.GetVisualDescendants().OfType<SelectableTextBlock>().Where(tb => (tb.Text ?? "").Contains("/mcp/")).ToList();
        Assert.NotEmpty(linkBoxes);
        Assert.All(linkBoxes, tb => Assert.Contains("••••••••", tb.Text));
        var eye = w.GetVisualDescendants().OfType<Button>().First(b => b.Classes.Contains("icon") && Equals(ToolTip.GetTip(b), Loc.T("Show")));
        ClickButton(w, eye);
        Assert.Equal(Loc.T("Hide"), ToolTip.GetTip(eye));
        var unmaskedLinkBoxes = w.GetVisualDescendants().OfType<SelectableTextBlock>().Where(tb => (tb.Text ?? "").Contains("/mcp/")).ToList();
        Assert.NotEmpty(unmaskedLinkBoxes);
        Assert.All(unmaskedLinkBoxes, tb => Assert.DoesNotContain("••••••••", tb.Text));

        spec.OnClosed?.Invoke();
        w.Close();
    }

    [AvaloniaFact]
    public void B26g_Settings_palette_has_6_pickers_live_preview_reset_and_saves_to_theme_css()
    {
        T.Run(() => Task.CompletedTask);
        using var app = new TestApp();
        UiKit.ApplyTheme("keyless", "", false, "");
        try
        {
            var snap = T.Run(() => Task.FromResult(app.Snapshot()));
            var w = new Window { Width = 900, Height = 900, Background = UiKit.Surface };
            var host = new StubHost(w);
            var spec = Panels.Settings(app, host, snap, 14, _ => { });
            w.Content = new DockPanel
            {
                Children =
                {
                    new Border { Padding = new Thickness(18, 10), [DockPanel.DockProperty] = Dock.Bottom, Child = spec.Footer },
                    new ScrollViewer { Content = spec.Body, Padding = new Thickness(18) },
                },
            };
            w.Show();
            Pump(100);

            var palGrid = w.GetVisualDescendants().OfType<Grid>().First(g => g.Name == "PaletteGrid");
            var keys = new[] { "bg", "side", "panel", "text", "accent", "edge" };
            foreach (var k in keys)
            {
                var sw = palGrid.GetVisualDescendants().OfType<Button>().First(b => b.Name == $"PalSwatch_{k}");
                var hex = palGrid.GetVisualDescendants().OfType<TextBox>().First(t => t.Name == $"PalHex_{k}");
                Assert.NotNull(sw.Flyout);
                Assert.Matches(@"^#[0-9A-Fa-f]{6}$", hex.Text);
            }

            // Open visual color picker Flyout on Accent swatch and pick a color
            var accSwatch = palGrid.GetVisualDescendants().OfType<Button>().First(b => b.Name == "PalSwatch_accent");
            var accHex = palGrid.GetVisualDescendants().OfType<TextBox>().First(t => t.Name == "PalHex_accent");
            ClickButton(w, accSwatch);
            var fly = Assert.IsType<Flyout>(accSwatch.Flyout);
            Assert.True(fly.IsOpen);
            var flyContent = Assert.IsAssignableFrom<Control>(fly.Content);
            var svCanvas = flyContent.GetVisualDescendants().OfType<Canvas>().First(c => c.Name == "ColorSvCanvas");
            var hueCanvas = flyContent.GetVisualDescendants().OfType<Canvas>().First(c => c.Name == "ColorHueCanvas");
            Assert.NotNull(svCanvas);
            Assert.NotNull(hueCanvas);

            // Pick a quick swatch inside the color picker (#7DD3FC) and verify live preview updates UiKit.Accent & customCss
            var skyBtn = flyContent.GetVisualDescendants().OfType<Button>().First(b => Equals(ToolTip.GetTip(b), "#7DD3FC"));
            skyBtn.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Pump(50);
            Assert.Equal("#7DD3FC", accHex.Text);
            Assert.Equal(Color.Parse("#7DD3FC"), ((ISolidColorBrush)UiKit.Accent).Color);
            var cssBox = w.GetVisualDescendants().OfType<TextBox>().First(tb => tb.Watermark == ":root { --accent: #c3c6d7; --bg: #060608; }");
            Assert.Contains("/* @palette */", cssBox.Text);
            Assert.Contains("--accent: #7DD3FC;", cssBox.Text);
            w.CaptureRenderedFrame()?.Save(Path.Combine(Shots, "desktop-b26g-palette.png"));
            fly.Hide();
            Pump(40);

            // Reset palette strips @palette while keeping any custom rule, and updates live preview
            cssBox.Text = cssBox.Text + "\n/* custom-keep */\n";
            Pump(30);
            var resetPal = w.GetVisualDescendants().OfType<Button>().First(b => Equals(b.Content, Loc.T("Reset palette")));
            ClickButton(w, resetPal);
            Assert.DoesNotContain("/* @palette */", cssBox.Text);
            Assert.Contains("/* custom-keep */", cssBox.Text);
            Assert.Equal("#C3C6D7", accHex.Text);
            Assert.Equal(Color.Parse("#C3C6D7"), ((ISolidColorBrush)UiKit.Accent).Color);

            // Edit hex directly -> live preview -> Save -> persisted to theme.css (same place Web writes)
            accHex.Text = "#3FD68A";
            Pump(50);
            Assert.Equal(Color.Parse("#3FD68A"), ((ISolidColorBrush)UiKit.Accent).Color);
            var saveBtn = w.GetVisualDescendants().OfType<Button>().First(b => Equals(b.Content, Loc.T("Save")));
            ClickButton(w, saveBtn);
            Pump(150);

            Assert.True(File.Exists(app.THEME_FILE));
            var savedCss = File.ReadAllText(app.THEME_FILE);
            Assert.Contains("/* @palette */", savedCss);
            Assert.Contains("--accent: #3FD68A;", savedCss);
            Assert.Equal(savedCss, app.ReadThemeCss());
            spec.OnClosed?.Invoke();
            w.Close();

            // Cancel / OnClosed reverts unsaved live preview back to persisted theme
            var snap2 = T.Run(() => Task.FromResult(app.Snapshot()));
            var w2 = new Window { Width = 900, Height = 900, Background = UiKit.Surface };
            var spec2 = Panels.Settings(app, new StubHost(w2), snap2, 14, _ => { });
            w2.Content = new ScrollViewer { Content = spec2.Body, Padding = new Thickness(18) };
            w2.Show();
            Pump(60);
            var accHex2 = w2.GetVisualDescendants().OfType<TextBox>().First(t => t.Name == "PalHex_accent");
            accHex2.Text = "#F47272";
            Pump(40);
            Assert.Equal(Color.Parse("#F47272"), ((ISolidColorBrush)UiKit.Accent).Color);
            spec2.OnClosed?.Invoke();
            Pump(30);
            Assert.Equal(Color.Parse("#3FD68A"), ((ISolidColorBrush)UiKit.Accent).Color);
            w2.Close();
        }
        finally
        {
            UiKit.ApplyTheme("keyless", "", false, "");
        }
    }

    [AvaloniaFact]
    public void B26j_HostedAgents_form_uses_two_columns_at_wide_one_column_when_narrow_and_picks_fetched_models()
    {
        T.Run(() => Task.CompletedTask);
        using var app = new TestApp();
        app.HostedProviderFactory = (_, _) => new FakeModelsProvider("qwen2.5-coder:14b", "llama3.3", "deepseek-r1:32b");

        var w = new Window { Width = 760, Height = 820, Background = UiKit.Surface };
        var host = new StubHost(w);
        var spec = Panels.HostedAgents(app, host);
        w.Content = new ScrollViewer { Content = spec.Body, Padding = new Thickness(18) };
        w.Show();
        Pump(100);

        var addBtn = w.GetVisualDescendants().OfType<Button>()
            .First(b => b.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == Loc.T("Add API agent")));
        ClickButton(w, addBtn);
        Pump(80);

        var grids = w.GetVisualDescendants().OfType<Grid>().Where(g => g.Name == "HostedPairGrid").ToList();
        Assert.Equal(4, grids.Count);
        foreach (var g in grids)
        {
            Assert.Equal(3, g.ColumnDefinitions.Count);
            Assert.Single(g.RowDefinitions);
            Assert.Equal(0, Grid.GetColumn(g.Children[0]));
            Assert.Equal(2, Grid.GetColumn(g.Children[1]));
        }

        // Fetch models & pick from dropdown Flyout
        var testBtn = w.GetVisualDescendants().OfType<Button>().First(b => Equals(b.Content, Loc.T("Test & fetch models")));
        ClickButton(w, testBtn);
        Pump(150);

        var modelPickBtn = w.GetVisualDescendants().OfType<Button>().First(b => b.Name == "ModelPickerBtn");
        Assert.True(modelPickBtn.IsVisible);
        ClickButton(w, modelPickBtn);
        var fly = Assert.IsType<Flyout>(modelPickBtn.Flyout);
        Assert.True(fly.IsOpen);
        var flyContent = Assert.IsAssignableFrom<Control>(fly.Content);
        var pickDeepseek = flyContent.GetVisualDescendants().OfType<Button>()
            .First(b => b.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == "deepseek-r1:32b"));
        pickDeepseek.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Pump(50);
        Assert.False(fly.IsOpen);

        var modelBox = w.GetVisualDescendants().OfType<TextBox>().First(tb => tb.Watermark == "qwen2.5-coder:14b");
        Assert.Equal("deepseek-r1:32b", modelBox.Text);
        w.CaptureRenderedFrame()?.Save(Path.Combine(Shots, "desktop-b26j-hosted-wide.png"));

        // Narrow window (< 560px): switches all 4 pair grids to 1 column
        w.Width = 500;
        w.UpdateLayout();
        Pump(80);
        foreach (var g in grids)
        {
            Assert.Single(g.ColumnDefinitions);
            Assert.Equal(3, g.RowDefinitions.Count);
            Assert.Equal(0, Grid.GetColumn(g.Children[0]));
            Assert.Equal(0, Grid.GetRow(g.Children[0]));
            Assert.Equal(0, Grid.GetColumn(g.Children[1]));
            Assert.Equal(2, Grid.GetRow(g.Children[1]));
        }
        w.CaptureRenderedFrame()?.Save(Path.Combine(Shots, "desktop-b26j-hosted-narrow.png"));

        spec.OnClosed?.Invoke();
        w.Close();
    }

    [AvaloniaFact]
    public void B26l_Agent_info_panel_combines_all_sections_in_one_scrollable_card_and_scrolls_to_anchor()
    {
        T.Run(() => Task.CompletedTask);
        using var app = new TestApp();
        var thoughts = new List<JsonObject>
        {
            new() { ["text"] = "Checking telemetry and context in one card", ["at"] = Js.Now(), ["tool"] = "read_file" },
        };
        var log = new List<JsonObject>
        {
            new() { ["text"] = "Agent connected", ["at"] = Js.Now(), ["level"] = "success" },
        };

        // 1. Unified Agent panel has all 7 sections simultaneously in one scrollable view
        var w = new Window { Width = 760, Height = 560, Background = UiKit.Surface };
        var host = new StubHost(w);
        var spec = Panels.Agent(app, host, thoughts, log, initialTab: "Context");
        var sv = new ScrollViewer { Content = spec.Body, Padding = new Thickness(18) };
        w.Content = sv;
        w.Show();
        Pump(200);

        foreach (var secKey in new[] { "Thoughts", "Jobs", "Changes", "Telemetry", "Context", "Session", "Activity" })
        {
            var sec = w.GetVisualDescendants().OfType<StackPanel>().FirstOrDefault(p => p.Name == $"InfoSection_{secKey}");
            Assert.NotNull(sec);
        }

        // Initial anchor "Context" is active and scrolled down toward Context section
        var ctxAnchor = w.GetVisualDescendants().OfType<Button>()
            .First(b => b.Classes.Contains("nav") && b.Classes.Contains("active") && Equals(b.Content, Loc.T("Context")));
        Assert.NotNull(ctxAnchor);
        Assert.True(sv.Offset.Y > 0, $"Expected ScrollViewer to scroll to Context section, offset was {sv.Offset.Y}");
        w.CaptureRenderedFrame()?.Save(Path.Combine(Shots, "desktop-b26l-agent-context.png"));

        // Clicking Telemetry anchor jumps to Telemetry section and marks it active
        var telAnchor = w.GetVisualDescendants().OfType<Button>()
            .First(b => b.Classes.Contains("nav") && Equals(b.Content, Loc.T("Telemetry")));
        ClickButton(w, telAnchor);
        Pump(80);
        Assert.Contains("active", telAnchor.Classes);
        Assert.DoesNotContain("active", ctxAnchor.Classes);

        // Clicking Thoughts anchor scrolls back to top
        var thoughtsAnchor = w.GetVisualDescendants().OfType<Button>()
            .First(b => b.Classes.Contains("nav") && Equals(b.Content, Loc.T("Thoughts")));
        ClickButton(w, thoughtsAnchor);
        Pump(80);
        Assert.Contains("active", thoughtsAnchor.Classes);
        Assert.True(sv.Offset.Y < 40, $"Expected top scroll on Thoughts anchor, got {sv.Offset.Y}");
        w.Close();

        // 2. Legacy Panels.Telemetry wrapper still works and opens unified view anchored on Telemetry
        var wTel = new Window { Width = 760, Height = 560, Background = UiKit.Surface };
        var telSpec = Panels.Telemetry(app, new StubHost(wTel));
        Assert.Equal("Telemetry & Turn Inspector", telSpec.Title);
        var svTel = new ScrollViewer { Content = telSpec.Body, Padding = new Thickness(18) };
        wTel.Content = svTel;
        wTel.Show();
        Pump(200);
        var telActive = wTel.GetVisualDescendants().OfType<Button>()
            .FirstOrDefault(b => b.Classes.Contains("nav") && b.Classes.Contains("active") && Equals(b.Content, Loc.T("Telemetry")));
        Assert.NotNull(telActive);
        Assert.True(svTel.Offset.Y > 0);
        wTel.CaptureRenderedFrame()?.Save(Path.Combine(Shots, "desktop-b26l-telemetry.png"));
        wTel.Close();
    }

    [AvaloniaFact]
    public void P50_HostedAgents_keeps_several_models_and_switches_the_active_one_from_the_list()
    {
        T.Run(() => Task.CompletedTask);
        using var app = new TestApp();
        var (ok, err, rt) = app.SaveHostedAgent(new JsonObject { ["name"] = "local", ["provider"] = "openai", ["baseUrl"] = "http://localhost:11434/v1", ["model"] = "qwen2.5-coder:14b", ["models"] = new JsonArray("llama3.3"), ["enabled"] = false });
        Assert.True(ok, err);

        var w = new Window { Width = 760, Height = 820, Background = UiKit.Surface };
        var host = new StubHost(w);
        var spec = Panels.HostedAgents(app, host);
        w.Content = new ScrollViewer { Content = spec.Body, Padding = new Thickness(18) };
        w.Show();
        Pump(150);

        var sw = w.GetVisualDescendants().OfType<WrapPanel>().First(p => p.Name == "HostedModelSwitch");
        var llama = sw.Children.OfType<Button>().First(b => Equals(b.Tag, "llama3.3"));
        Assert.True(llama.IsEnabled);
        Assert.False(sw.Children.OfType<Button>().First(b => Equals(b.Tag, "qwen2.5-coder:14b")).IsEnabled); // the active one
        ClickButton(w, llama);
        Pump(150);
        Assert.Equal("llama3.3", rt.Config.Model);
        w.CaptureRenderedFrame()?.Save(Path.Combine(Shots, "desktop-p50-model-switch.png"));

        // the form shows the list, keeps a new model and sends the list with Save
        var edit = w.GetVisualDescendants().OfType<Button>().First(b => b.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == Loc.T("Edit")));
        ClickButton(w, edit);
        Pump(100);
        var saved = w.GetVisualDescendants().OfType<WrapPanel>().First(p => p.Name == "HostedSavedModels");
        Assert.Equal(2, saved.GetVisualDescendants().OfType<Button>().Count(b => b.Name == "HostedSavedModel"));
        var modelBox = w.GetVisualDescendants().OfType<TextBox>().First(tb => tb.Watermark == "qwen2.5-coder:14b");
        modelBox.Text = "gemma3:12b";
        ClickButton(w, saved.GetVisualDescendants().OfType<Button>().First(b => b.Name == "HostedKeepModelBtn"));
        Pump(50);
        Assert.Equal(3, saved.GetVisualDescendants().OfType<Button>().Count(b => b.Name == "HostedSavedModel"));
        var save = w.GetVisualDescendants().OfType<Button>().First(b => b.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == Loc.T("Save")));
        ClickButton(w, save);
        Pump(200);
        Assert.Equal("gemma3:12b", rt.Config.Model);
        Assert.Equal(new[] { "gemma3:12b", "llama3.3", "qwen2.5-coder:14b" }, rt.Config.Models.OrderBy(x => x, StringComparer.Ordinal));
        w.Close();
    }
}
