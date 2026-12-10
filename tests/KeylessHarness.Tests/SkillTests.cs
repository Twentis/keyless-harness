using System.Text.Json.Nodes;
using KeylessHarness;
using KeylessHarness.Core;
using Xunit;

namespace KeylessHarness.Tests;

/// <summary>Skills apply by themselves when a request fits, can be picked or removed, and have modes.</summary>
public class SkillTests
{
    static TestApp WithBuiltins()
    {
        var app = new TestApp();
        T.Run(async () => Embedded.UnpackSkills(app.BUILTIN_SKILLS));
        return app;
    }

    static List<string> Auto(App app, string text, params string[] files) =>
        T.Run(async () => app.SkillsFor(text, files, null, null).Where(s => s.auto).Select(s => s.name).ToList());

    [Fact]
    public void Built_in_skills_load_with_triggers_and_modes()
    {
        using var app = WithBuiltins();
        var all = T.Run(async () => app.LoadSkills());
        foreach (var n in new[] { "debug", "tests", "commit", "review", "web", "animation", "connect", "feature", "docs", "refactor" })
        {
            Assert.True(all.ContainsKey(n), n);
            Assert.NotEmpty(all[n].Triggers);
            Assert.Equal("auto", all[n].Mode);
        }
        Assert.Contains("*.blend", all["connect"].Globs);
    }

    [Theory]
    [InlineData("почини ошибку в логине, падает с traceback", "debug")]
    [InlineData("сделай коммит этих изменений", "commit")]
    [InlineData("сверстай лендинг для кофейни", "web")]
    [InlineData("Please review the pull request before merge", "review")]
    [InlineData("напиши тесты для парсера", "tests")]
    [InlineData("сделай анимацию вращающегося куба в gif", "animation")]
    [InlineData("отрефактори модуль оплаты, там дублирование", "refactor")]
    [InlineData("обнови README и опиши установку", "docs")]
    [InlineData("реализуй экспорт в CSV", "feature")]
    public void A_request_gets_the_skill_that_fits(string text, string skill)
    {
        using var app = WithBuiltins();
        Assert.Contains(skill, Auto(app, text));
    }

    [Fact]
    public void Plain_talk_gets_no_skill_and_at_most_two_apply()
    {
        using var app = WithBuiltins();
        Assert.Empty(Auto(app, "привет, как дела?"));
        Assert.True(Auto(app, "почини баг, напиши тесты, сделай коммит и ревью, обнови readme").Count <= 2);
    }

    [Fact]
    public void A_file_type_makes_a_skill_fit()
    {
        using var app = WithBuiltins();
        Assert.Contains("connect", Auto(app, "посмотри сцену", "scene.blend"));
        Assert.Contains("web", Auto(app, "поправь отступы в index.html"));
    }

    [Fact]
    public void Picked_skills_stay_removed_ones_go_and_modes_apply()
    {
        using var app = WithBuiltins();
        var r = T.Run(async () => app.SkillsFor("почини ошибку", null, new[] { "docs" }, new[] { "debug" }));
        Assert.Contains(r, s => s.name == "docs" && !s.auto);
        Assert.DoesNotContain(r, s => s.name == "debug");
        T.Run(async () => app.SetSkillMode("debug", "suggest"));
        Assert.DoesNotContain("debug", Auto(app, "почини ошибку"));
        T.Run(async () => app.SetSkillMode("debug", "off"));
        Assert.DoesNotContain(T.Run(async () => app.MatchSkills("почини ошибку")), m => m.Skill.Name == "debug");
        T.Run(async () => app.SetSkillMode("debug", "auto"));
        Assert.Contains("debug", Auto(app, "почини ошибку"));
    }

    [Fact]
    public void The_message_carries_the_skill_instructions_to_the_agent()
    {
        using var app = WithBuiltins();
        T.Run(async () => app.PushUserMessage("сделай коммит"));
        var m = Assert.Single(app.Lead.Inbox);
        Assert.Contains("commit", m.Skills);
        var ev = app.Emitted.Last(e => e.type == "user").data;
        Assert.Equal("commit", Js.Str(ev["skills"]![0]!["name"]));
        Assert.True(Js.Truthy(ev["skills"]![0]!["auto"]));
    }

    [Fact]
    public void A_user_skill_with_triggers_and_a_customized_built_in()
    {
        using var app = WithBuiltins();
        T.Run(async () => app.SaveSkill(new JsonObject { ["name"] = "release", ["description"] = "Release notes", ["triggers"] = "релиз, release notes", ["mode"] = "auto", ["body"] = "Write notes" }));
        Assert.Contains("release", Auto(app, "подготовь релиз 2.0"));
        // customizing a built-in: a user copy with the same name replaces it and keeps its extra files
        T.Run(async () => app.SaveSkill(new JsonObject { ["name"] = "web", ["was"] = "", ["description"] = "My web", ["triggers"] = "сайт", ["body"] = "My rules" }));
        var web = T.Run(async () => app.LoadSkills()["web"]);
        Assert.Equal("user", web.Source);
        Assert.Equal("built-in", web.Overrides);
        Assert.True(File.Exists(Path.Combine(web.Dir, "template_page.html")));
    }
}
