using System.Text.Json.Nodes;
using KeylessHarness.Core;
using Microsoft.AspNetCore.Http;

namespace KeylessHarness;

public partial class App
{
    /// <summary>
    /// P-9: team endpoints for the web UI. Reads work in every keyless view; changes are allowed only on this PC
    /// (a phone or another paired device must not redesign the team), so a LAN/remote view gets 403 for mutations.
    /// The caller has already parsed the JSON body and passes the path after the UI token.
    ///
    /// GET  /api/team          → {ok, writable, team:{...}, links:[{name,url,base,key}] (local only)}
    /// POST /api/team/save     → {team:[{name, role, was?}]}
    /// POST /api/team/rename   → {name|from, to|new}
    /// POST /api/team/remove   → {name}
    /// POST /api/team/rotate   → {name}   (a fresh key for that agent; its old link stops working)
    /// Every successful mutation answers {ok:true, team:{...}} so the UI can redraw at once.
    /// </summary>
    internal async Task<bool> HandleTeamApi(HttpContext ctx, string method, string sub, JsonObject body, bool lan)
    {
        var route = (sub ?? "").Trim().ToLowerInvariant();
        if (route.StartsWith("/api/team", StringComparison.Ordinal)) route = route["/api/team".Length..];
        route = route.Trim('/');
        body ??= new JsonObject();
        method = (method ?? "").ToUpperInvariant();

        if (method == "GET")
        {
            if (route.Length > 0) { await SendJson(ctx, 404, TeamApiError("no such endpoint")); return true; }
            var result = new JsonObject { ["ok"] = true, ["writable"] = !lan, ["team"] = TeamSnapshot() };
            // Keys and links belong to this PC: another device only sees the team and the board.
            result["links"] = lan ? new JsonArray() : AgentLinksJson();
            await SendJson(ctx, 200, result, Hd(("Cache-Control", "no-store")));
            return true;
        }
        if (method != "POST") { await SendJson(ctx, 405, TeamApiError("method not allowed")); return true; }
        if (route is not ("save" or "rename" or "remove" or "rotate"))
        {
            await SendJson(ctx, 404, TeamApiError("no such endpoint"));
            return true;
        }
        if (lan) { await SendJson(ctx, 403, TeamApiError("Team changes are allowed only on the computer running Keyless Harness.")); return true; }

        switch (route)
        {
            case "save":
                {
                    var list = body["team"] as JsonArray ?? body["agents"] as JsonArray;
                    if (list == null) { await SendJson(ctx, 400, TeamApiError("team: expected a list of {name, role} objects")); return true; }
                    var (ok, error) = SaveTeam(list);
                    await SendJson(ctx, ok ? 200 : 400, TeamApiDone(ok, error));
                    return true;
                }
            case "rename":
                {
                    var from = Js.StrOrNull(body["from"]) ?? Js.StrOrNull(body["name"]) ?? Js.StrOrNull(body["was"]);
                    var to = Js.StrOrNull(body["to"]) ?? Js.StrOrNull(body["new"]);
                    if (string.IsNullOrWhiteSpace(from) || string.IsNullOrWhiteSpace(to))
                    { await SendJson(ctx, 400, TeamApiError("name and to are required")); return true; }
                    var (ok, error) = RenameAgent(from, to);
                    await SendJson(ctx, ok ? 200 : 400, TeamApiDone(ok, error));
                    return true;
                }
            case "remove":
                {
                    var name = Js.StrOrNull(body["name"]);
                    if (string.IsNullOrWhiteSpace(name)) { await SendJson(ctx, 400, TeamApiError("name is required")); return true; }
                    var (ok, error) = RemoveAgent(name);
                    await SendJson(ctx, ok ? 200 : 400, TeamApiDone(ok, error));
                    return true;
                }
            default: // rotate
                {
                    var name = Js.StrOrNull(body["name"]);
                    if (string.IsNullOrWhiteSpace(name)) { await SendJson(ctx, 400, TeamApiError("name is required")); return true; }
                    var (ok, error) = RegenerateAgentKey(name);
                    await SendJson(ctx, ok ? 200 : 400, TeamApiDone(ok, error));
                    return true;
                }
        }
    }

    static JsonObject TeamApiError(string error) => new() { ["ok"] = false, ["error"] = error };

    /// <summary>A finished mutation: ok/error plus the fresh team so the UI does not need a second request.</summary>
    JsonObject TeamApiDone(bool ok, string error)
    {
        var o = new JsonObject { ["ok"] = ok };
        if (!ok) o["error"] = error ?? "failed";
        if (ok) o["team"] = TeamSnapshot();
        return o;
    }
}
