using System.Text.Json.Nodes;
using KeylessHarness.Core;
using Xunit;

namespace KeylessHarness.Tests;

/// <summary>
/// P-5, P-9 and B9 in the web UI: the context meter, team management and the OAuth agent picker.
/// The markup and its helpers are checked as text; the backends are covered by ContextTests, TeamApiTests and TeamOAuthTests.
/// </summary>
public class WebUiFeatureTests
{
    static string Ui() => File.ReadAllText(T.RepoFile("src/KeylessHarness/Web/ui.html"));
    static JsonObject Ru() => (JsonObject)JsonNode.Parse(File.ReadAllText(T.RepoFile("src/KeylessHarness/Resources/ru.json")))!;

    [Fact]
    public void The_context_meter_is_in_the_top_bar_and_opens_the_info_sheet()
    {
        var ui = Ui();
        Assert.Contains("id=\"ctxPill\"", ui);
        Assert.Contains("id=\"ctxText\"", ui);
        Assert.Contains("renderContext(s.context)", ui);
        Assert.Contains("tr('~{0} tok · {1}%'", ui);
        Assert.Contains("id=\"ctxBar\"", ui);
        Assert.Contains("tr('Context: ~{0} tokens ({1}%)'", ui);
        Assert.Contains("tr('Messages: {0}/{1} ({2} chars)'", ui);
        Assert.Contains("tr('Memory: {0}/{1} ({2} chars)'", ui);
        Assert.Contains("tr('Memory disabled')", ui);
    }

    [Fact]
    public void The_context_sheet_can_compact_and_clear_the_context()
    {
        var ui = Ui();
        Assert.Contains("id=\"ctxCompact\"", ui);
        Assert.Contains("id=\"ctxClear\"", ui);
        Assert.Contains("post('/api/context', { mode: 'compact' })", ui);
        Assert.Contains("post('/api/context', { mode: 'reset' })", ui);
        Assert.Contains("$('#ctxPill').onclick", ui);
    }

    [Fact]
    public void The_context_meter_turns_amber_and_red_when_the_window_fills()
    {
        var ui = Ui();
        Assert.Contains("pct >= 90 ? 'hot' : pct >= 70 ? 'warn' : ''", ui);
        Assert.Contains(".ctx-pill.warn{color:var(--warn)", ui);
        Assert.Contains(".ctx-pill.hot{color:var(--bad)", ui);
        Assert.Contains(".ctx-bar.warn i{background:var(--warn)}", ui);
        Assert.Contains(".ctx-bar.hot i{background:var(--bad)}", ui);
    }

    [Fact]
    public void An_oauth_approval_offers_the_agent_to_sign_in_as()
    {
        var ui = Ui();
        Assert.Contains("data-oauth-agent", ui);
        Assert.Contains("(a.agents || []).length > 1", ui);
        Assert.Contains("tr('Sign in as agent')", ui);
        Assert.Contains("x.name === a.agent ? ' selected' : ''", ui);
        Assert.Contains("agent: card.querySelector('[data-oauth-agent]')?.value", ui);
    }

    [Fact]
    public void The_team_sheet_manages_agents_on_this_computer()
    {
        var ui = Ui();
        Assert.Contains("id=\"openTeam\"", ui);
        Assert.Contains("id=\"team\"", ui);
        Assert.Contains("getJson('/api/team')", ui);
        Assert.Contains("post('/api/team/save', { team })", ui);
        Assert.Contains("post('/api/team/rotate', { name: cur() })", ui);
        Assert.Contains("post('/api/team/remove', { name: cur() })", ui);
        Assert.Contains("<b>Team management</b>", ui);
        Assert.Contains("tr('Rotate key')", ui);
        Assert.Contains("tr('Role (optional)')", ui);
        Assert.Contains("id=\"teamAdd\"", ui);
        Assert.Contains("id=\"teamSave\"", ui);
    }

    [Fact]
    public void A_read_only_view_never_shows_team_keys_or_save_controls()
    {
        var ui = Ui();
        Assert.Contains("const writable = !!t.writable;", ui);
        Assert.Contains("$('#teamAdd').hidden = !writable;", ui);
        Assert.Contains("$('#teamSave').hidden = !writable;", ui);
        Assert.Contains("tr('Read-only: team changes are allowed only on the computer running Keyless Harness.')", ui);
        // Keys come from links, and the backend sends an empty links list to LAN and remote views.
        Assert.Contains("for (const l of (t.links || [])) links[l.name] = l;", ui);
    }

    [Fact]
    public void The_new_screens_have_russian_translations()
    {
        var ru = Ru();
        var keys = new[]
        {
            "~{0} tok · {1}%", "Context", "Context: ~{0} tokens ({1}%)", "Messages: {0}/{1} ({2} chars)",
            "Memory: {0}/{1} ({2} chars)", "Memory disabled", "Sign in as agent", "Team management", "Rotate key",
            "Role (optional)", "No agents yet.", "Every agent needs a name.", "Add at least one agent.",
            "Agent names must be unique.", "Give this agent a new key? Its old link will stop working.",
            "Remove agent {0} from the team?", "Pasted {0}",
            "Changes are saved on this computer. Each agent joins through its own link.",
            "Read-only: team changes are allowed only on the computer running Keyless Harness.",
        };
        foreach (var k in keys)
        {
            var v = Js.StrOrNull(ru[k]);
            Assert.False(string.IsNullOrWhiteSpace(v), $"no Russian translation for: {k}");
            Assert.NotEqual(k, v);
            Assert.Contains(v!, ch => ch >= '\u0400' && ch <= '\u04FF'); // really Russian, not an English copy
        }
    }

    [Fact]
    public void The_pages_have_no_broken_characters()
    {
        Assert.DoesNotContain("\uFFFD", Ui());
        Assert.DoesNotContain("\uFFFD", File.ReadAllText(T.RepoFile("src/KeylessHarness/Resources/ru.json")));
    }

    [Fact]
    public void B19_team_modal_is_in_the_fixed_overlay_selector()
    {
        var ui = Ui();
        Assert.Contains("#info,#memory,#settings,#skills,#viewer,#welcome,#projects,#instructions,#team{position:fixed;inset:0;", ui);
    }

    [Fact]
    public void B19_web_skill_editor_exposes_and_sends_title_triggers_files_and_mode()
    {
        var ui = Ui();
        foreach (var id in new[] { "skTitle", "skTriggers", "skFiles", "skMode" })
        {
            Assert.Contains($"id=\"{id}\"", ui);
            Assert.Contains($"$('#{id}').value", ui);
        }
        Assert.Contains("title: $('#skTitle').value,", ui);
        Assert.Contains("triggers: $('#skTriggers').value,", ui);
        Assert.Contains("files: $('#skFiles').value,", ui);
        Assert.Contains("mode: $('#skMode').value,", ui);
    }

    [Fact]
    public void B19_SaveSkill_preserves_omitted_metadata_and_clears_explicit_empty()
    {
        using var env = new TestApp();
        env.SaveSkill(new JsonObject
        {
            ["name"] = "demo-b19",
            ["title"] = "Demo Title",
            ["description"] = "Initial description",
            ["triggers"] = "deploy, release",
            ["files"] = "*.yml, Dockerfile",
            ["mode"] = "auto",
            ["body"] = "Step 1: run checks.",
        });

        // Partial update omitting title/triggers/files/mode must NOT clobber them
        env.SaveSkill(new JsonObject
        {
            ["name"] = "demo-b19",
            ["was"] = "demo-b19",
            ["description"] = "Updated description",
            ["body"] = "Step 1: run checks.\nStep 2: ship.",
        });

        var kept = env.LoadSkills()["demo-b19"];
        Assert.Equal("Demo Title", kept.Title);
        Assert.Equal(new[] { "deploy", "release" }, kept.Triggers);
        Assert.Equal(new[] { "*.yml", "Dockerfile" }, kept.Globs);
        Assert.Equal("auto", kept.Mode);
        Assert.Equal("Updated description", kept.Description);

        // Explicit empty values DO clear metadata
        env.SaveSkill(new JsonObject
        {
            ["name"] = "demo-b19",
            ["was"] = "demo-b19",
            ["title"] = "",
            ["description"] = "Cleared",
            ["triggers"] = "",
            ["files"] = "",
            ["mode"] = "suggest",
            ["body"] = "Body",
        });

        var cleared = env.LoadSkills()["demo-b19"];
        Assert.True(string.IsNullOrEmpty(cleared.Title));
        Assert.Empty(cleared.Triggers);
        Assert.Empty(cleared.Globs);
        Assert.Equal("suggest", cleared.Mode);
    }

    [Fact]
    public void B19_openInstructions_locks_save_while_loading_with_race_guard()
    {
        var ui = Ui();
        var start = ui.IndexOf("async function openInstructions()", StringComparison.Ordinal);
        var end = ui.IndexOf("sheet('instructions');", start, StringComparison.Ordinal);
        Assert.True(start > 0 && end > start);
        var body = ui[start..end];
        var lockPos = body.IndexOf("$('#insSave').disabled = true;", StringComparison.Ordinal);
        var fetchPos = body.IndexOf("await getJson('/api/instructions')", StringComparison.Ordinal);
        var unlockPos = body.IndexOf("$('#insSave').disabled = false;", StringComparison.Ordinal);
        Assert.True(lockPos > 0 && fetchPos > lockPos && unlockPos > fetchPos);
        Assert.Contains("if (seq !== insLoadSeq) return;", body);
    }

    [Fact]
    public void B21_web_escape_closes_subscreens_and_modals_and_drop_prevents_default()
    {
        var ui = Ui();
        Assert.Contains("if (!$('#skillEdit').hidden) listSkills();", ui);
        Assert.Contains("for (const id of ['team', 'projects', 'instructions', 'viewer', 'memory', 'info', 'welcome'])", ui);
        Assert.Contains("cbox.addEventListener('drop', (e) => { e.preventDefault();", ui);
    }
}
