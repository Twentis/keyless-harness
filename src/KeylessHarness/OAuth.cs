using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.WebUtilities;
using KeylessHarness.Core;

namespace KeylessHarness;

/// <summary>OAuth 2.1 authorization-code + PKCE for MCP clients. Consent is granted by the user in a browser.</summary>
public partial class App
{
    const string OAUTH_SCOPE = "mcp:tools";
    const int OAUTH_ACCESS_SECONDS = 3600;
    const int OAUTH_REFRESH_SECONDS = 30 * 24 * 3600;
    const int OAUTH_CODE_SECONDS = 180;

    sealed class OAuthClient
    {
        public string Id, Name;
        public bool AllowRefresh = true;
        public long RegisteredAt;
        public List<string> RedirectUris = new();
    }

    sealed class OAuthPending
    {
        public string Id, ClientId, ClientName, RedirectUri, State, Challenge, Resource, Scope;
        public string Decision, Code, AgentName;
        public long ExpiresAt;
    }

    sealed class OAuthCode
    {
        public string RequestId, ClientId, RedirectUri, State, Challenge, Resource, Scope, AgentName;
        public long ExpiresAt;
    }

    sealed class OAuthGrant
    {
        public string AccessHash, RefreshHash, ClientId, AgentName, Resource, Scope;
        public long CreatedAt, AccessExpiresAt, RefreshExpiresAt;
    }

    readonly Dictionary<string, OAuthClient> _oauthClients = new(StringComparer.Ordinal);
    readonly Dictionary<string, OAuthPending> _oauthPending = new(StringComparer.Ordinal);
    readonly Dictionary<string, OAuthCode> _oauthCodes = new(StringComparer.Ordinal);
    readonly List<OAuthGrant> _oauthGrants = new();
    readonly List<long> _oauthRegistrationTimes = new();

    static long UnixNow => DateTimeOffset.UtcNow.ToUnixTimeSeconds();

    static string RandomSecret(string prefix) => prefix + Js.RandomB64Url(32);
    static string HashSecret(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value))).ToLowerInvariant();
    static string B64Url(byte[] value) => Convert.ToBase64String(value).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    void LoadOAuthState()
    {
        try
        {
            var cfg = ReadConfig();
            if (cfg["oauthClients"] is JsonArray clients)
                foreach (var node in clients.OfType<JsonObject>())
                {
                    var id = Js.Str(node["id"]);
                    var name = Js.Str(node["name"]);
                    var uris = node["redirectUris"] is JsonArray a ? a.Select(x => Js.Str(x)).Where(x => x.Length > 0).Distinct(StringComparer.Ordinal).ToList() : new();
                    if (id.StartsWith("klc_") && name.Length > 0 && uris.Count > 0 && uris.All(IsAllowedRedirectUri))
                        _oauthClients[id] = new OAuthClient { Id = id, Name = name, AllowRefresh = !node.ContainsKey("allowRefresh") || Js.Truthy(node["allowRefresh"]), RegisteredAt = (long)Js.NumOr(node["registeredAt"], 0), RedirectUris = uris };
                }
            if (cfg["oauthGrants"] is JsonArray grants)
                foreach (var node in grants.OfType<JsonObject>())
                {
                    var g = new OAuthGrant
                    {
                        AccessHash = Js.Str(node["accessHash"]), RefreshHash = Js.Str(node["refreshHash"]),
                        ClientId = Js.Str(node["clientId"]), AgentName = Js.Str(node["agentName"]),
                        Resource = Js.Str(node["resource"]), Scope = Js.Str(node["scope"]),
                        CreatedAt = (long)Js.NumOr(node["createdAt"], 0),
                        AccessExpiresAt = (long)Js.NumOr(node["accessExpiresAt"], 0), RefreshExpiresAt = (long)Js.NumOr(node["refreshExpiresAt"], 0),
                    };
                    var accessValid = g.AccessHash.Length == 64 && g.AccessExpiresAt > UnixNow;
                    var refreshValid = g.RefreshHash.Length == 64 && g.RefreshExpiresAt > UnixNow;
                    if ((accessValid || refreshValid) && _oauthClients.ContainsKey(g.ClientId) && agents.Any(a => !a.IsApi && a.Name == g.AgentName)) _oauthGrants.Add(g);
                }
            PruneOAuthState();
        }
        catch { _oauthClients.Clear(); _oauthGrants.Clear(); }
    }

    void PersistOAuthState()
    {
        PruneOAuthState();
        WriteConfig(new JsonObject
        {
            // Client registrations survive restarts so OAuth-capable MCP clients keep their client_id.
            // Registrations are public metadata only, capped/rate-limited, and ungranted entries expire.
            ["oauthClients"] = Js.Arr(_oauthClients.Values.Select(c => (JsonNode)new JsonObject
            {
                ["id"] = c.Id, ["name"] = c.Name, ["registeredAt"] = c.RegisteredAt, ["allowRefresh"] = c.AllowRefresh, ["redirectUris"] = Js.StrArr(c.RedirectUris),
            })),
            // Persist only SHA-256 digests of opaque random tokens, never the usable bearer/refresh tokens.
            ["oauthGrants"] = Js.Arr(_oauthGrants.Select(g => (JsonNode)new JsonObject
            {
                ["accessHash"] = g.AccessHash, ["refreshHash"] = g.RefreshHash, ["clientId"] = g.ClientId,
                ["agentName"] = g.AgentName, ["resource"] = g.Resource, ["scope"] = g.Scope,
                ["createdAt"] = g.CreatedAt, ["accessExpiresAt"] = g.AccessExpiresAt, ["refreshExpiresAt"] = g.RefreshExpiresAt,
            })),
        });
    }

    /// <summary>An agent got a new name: its OAuth sign-ins, codes and pending approvals follow it.</summary>
    void RenameOAuthAgents(Func<string, string> rename)
    {
        var changed = false;
        foreach (var g in _oauthGrants) { var n = rename(g.AgentName); if (n != g.AgentName) { g.AgentName = n; changed = true; } }
        foreach (var c in _oauthCodes.Values) c.AgentName = rename(c.AgentName);
        foreach (var p in _oauthPending.Values) p.AgentName = rename(p.AgentName);
        if (changed) PersistOAuthState();
    }

    void PruneOAuthState()
    {
        var now = UnixNow;
        _oauthPending.Where(kv => kv.Value.ExpiresAt <= now).Select(kv => kv.Key).ToList().ForEach(k => _oauthPending.Remove(k));
        _oauthCodes.Where(kv => kv.Value.ExpiresAt <= now).Select(kv => kv.Key).ToList().ForEach(k => _oauthCodes.Remove(k));
        _oauthGrants.RemoveAll(g => g.AccessExpiresAt <= now && g.RefreshExpiresAt <= now);
        var registeredWithoutGrant = _oauthClients.Values
            .Where(c => !_oauthGrants.Any(g => g.ClientId == c.Id && (g.AccessExpiresAt > now || g.RefreshExpiresAt > now))
                && (c.RegisteredAt == 0 || c.RegisteredAt < now - 3600))
            .Select(c => c.Id).ToList();
        foreach (var id in registeredWithoutGrant) _oauthClients.Remove(id);
        while (_oauthPending.Count > 100) _oauthPending.Remove(_oauthPending.OrderBy(kv => kv.Value.ExpiresAt).First().Key);
        while (_oauthCodes.Count > 500) _oauthCodes.Remove(_oauthCodes.OrderBy(kv => kv.Value.ExpiresAt).First().Key);
    }

    bool IsOAuthTunnelRequest(HttpContext ctx)
    {
        if (string.IsNullOrWhiteSpace(PUBLIC_URL) || !ViaProxy(ctx) || !IsLoopbackIp(RemoteIp(ctx))) return false;
        try
        {
            var expected = new Uri(PUBLIC_URL);
            var forwarded = (H(ctx, "x-forwarded-host") ?? H(ctx, "host") ?? "").Split(',')[0].Trim();
            if (forwarded.Length == 0 || !Uri.TryCreate(expected.Scheme + "://" + forwarded, UriKind.Absolute, out var actual)) return false;
            return actual.Host.Equals(expected.Host, StringComparison.OrdinalIgnoreCase) && actual.Port == expected.Port;
        }
        catch { return false; }
    }

    string OAuthIssuer(HttpContext ctx)
    {
        // Use the externally advertised origin only for traffic actually arriving through that tunnel.
        // Local/loopback MCP clients must discover and receive tokens for their own resource URL.
        if (IsOAuthTunnelRequest(ctx)) return PUBLIC_URL.TrimEnd('/');
        var host = ctx.Request.Host;
        var requestPort = host.Port ?? 80;
        if (IsLocalRequest(ctx) && host.HasValue && requestPort == args.Port)
        {
            var h = host.Host.Trim('[', ']');
            if (h.Equals("localhost", StringComparison.OrdinalIgnoreCase)
                || IPAddress.TryParse(h, out var loop) && IPAddress.IsLoopback(loop))
                return "http://" + host.Value.TrimEnd('/');
        }
        // LAN clients need metadata pointing back to the same verified LAN address they used for MCP.
        if (args.Lan && IsPrivateIp(RemoteIp(ctx)) && !ViaProxy(ctx)
            && host.HasValue && requestPort == args.Port && LanIps().all.Contains(host.Host))
            return "http://" + host.Value.TrimEnd('/');
        return $"http://127.0.0.1:{args.Port}";
    }

    string OAuthResource(HttpContext ctx) => OAuthIssuer(ctx) + "/mcp";

    static bool IsAllowedRedirectUri(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw) || raw.Length > 2048 || !Uri.TryCreate(raw, UriKind.Absolute, out var u)) return false;
        if (!string.IsNullOrEmpty(u.Fragment) || !string.IsNullOrEmpty(u.UserInfo)) return false;
        return u.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase)
            || (u.Scheme.Equals("http", StringComparison.OrdinalIgnoreCase) && u.IsLoopback);
    }

    static string Form(IFormCollection form, string key) => form.TryGetValue(key, out var v) ? v.ToString() : "";

    static async Task<IFormCollection> ReadOAuthForm(HttpContext ctx)
    {
        if (!(ctx.Request.ContentType ?? "").StartsWith("application/x-www-form-urlencoded", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Expected application/x-www-form-urlencoded.");
        var body = await ReadBody(ctx, 16_384);
        var values = QueryHelpers.ParseQuery(body);
        return new FormCollection(values);
    }

    static string Query(HttpRequest request, string key) => request.Query.TryGetValue(key, out var v) ? v.ToString() : "";

    static async Task OAuthError(HttpContext ctx, int status, string error, string description = null)
    {
        await SendJson(ctx, status, new JsonObject { ["error"] = error, ["error_description"] = description ?? error }, Hd(("Cache-Control", "no-store"), ("Pragma", "no-cache"), ("Access-Control-Allow-Origin", "*")));
    }

    async Task OAuthMetadata(HttpContext ctx, bool resource)
    {
        var issuer = OAuthIssuer(ctx);
        var data = resource
            ? new JsonObject
            {
                ["resource"] = issuer + "/mcp",
                ["authorization_servers"] = new JsonArray(JsonValue.Create(issuer)),
                ["scopes_supported"] = new JsonArray(JsonValue.Create(OAUTH_SCOPE)),
                ["bearer_methods_supported"] = new JsonArray(JsonValue.Create("header")),
            }
            : new JsonObject
            {
                ["issuer"] = issuer,
                ["authorization_endpoint"] = issuer + "/oauth/authorize",
                ["token_endpoint"] = issuer + "/oauth/token",
                ["registration_endpoint"] = issuer + "/oauth/register",
                ["revocation_endpoint"] = issuer + "/oauth/revoke",
                ["response_types_supported"] = new JsonArray(JsonValue.Create("code")),
                ["grant_types_supported"] = new JsonArray(JsonValue.Create("authorization_code"), JsonValue.Create("refresh_token")),
                ["token_endpoint_auth_methods_supported"] = new JsonArray(JsonValue.Create("none")),
                ["revocation_endpoint_auth_methods_supported"] = new JsonArray(JsonValue.Create("none")),
                ["code_challenge_methods_supported"] = new JsonArray(JsonValue.Create("S256")),
                ["scopes_supported"] = new JsonArray(JsonValue.Create(OAUTH_SCOPE)),
            };
        await SendJson(ctx, 200, data, Hd(("Cache-Control", "no-store"), ("Access-Control-Allow-Origin", "*")));
    }

    async Task<bool> HandleOAuth(HttpContext ctx, string path)
    {
        var method = ctx.Request.Method;
        if (method == "OPTIONS" && path is "/oauth/register" or "/oauth/token" or "/oauth/revoke")
        {
            ctx.Response.StatusCode = 204;
            ctx.Response.Headers["Access-Control-Allow-Origin"] = "*";
            ctx.Response.Headers["Access-Control-Allow-Methods"] = "POST, OPTIONS";
            ctx.Response.Headers["Access-Control-Allow-Headers"] = "Content-Type, Authorization";
            ctx.Response.Headers["Access-Control-Max-Age"] = "600";
            return true;
        }
        if (method == "GET" && path is "/.well-known/oauth-protected-resource" or "/.well-known/oauth-protected-resource/mcp")
        { await OAuthMetadata(ctx, true); return true; }
        if (method == "GET" && path == "/.well-known/oauth-authorization-server")
        { await OAuthMetadata(ctx, false); return true; }
        if (path == "/oauth/register" && method == "POST") { await OAuthRegister(ctx); return true; }
        if (path == "/oauth/authorize/status" && method == "GET") { await OAuthAuthorizeStatus(ctx); return true; }
        if (path == "/oauth/authorize" && method == "GET") { await OAuthAuthorize(ctx); return true; }
        if (path == "/oauth/token" && method == "POST") { await OAuthToken(ctx); return true; }
        if (path == "/oauth/revoke" && method == "POST") { await OAuthRevoke(ctx); return true; }
        return false;
    }

    async Task OAuthRegister(HttpContext ctx)
    {
        if (!ctx.Request.HasJsonContentType()) { await OAuthError(ctx, 415, "invalid_client_metadata"); return; }
        JsonObject body;
        try { body = JsonNode.Parse(await ReadBody(ctx, 16_384)) as JsonObject; }
        catch { body = null; }
        if (body == null) { await OAuthError(ctx, 400, "invalid_client_metadata"); return; }
        var name = Regex.Replace(Js.Str(body["client_name"], "MCP client"), @"[\p{Cc}\s]+", " ").Trim();
        var redirects = body["redirect_uris"] is JsonArray a ? a.Select(x => Js.Str(x)).Distinct(StringComparer.Ordinal).ToList() : new();
        var authMethod = Js.Str(body["token_endpoint_auth_method"], "none");
        var requestedGrants = body["grant_types"] is JsonArray ga ? ga.Select(x => Js.Str(x)).ToList() : null;
        var requestedResponses = body["response_types"] is JsonArray ra ? ra.Select(x => Js.Str(x)).ToList() : null;
        var grantsValid = requestedGrants == null || (requestedGrants.Contains("authorization_code") && requestedGrants.All(x => x is "authorization_code" or "refresh_token"));
        var responsesValid = requestedResponses == null || (requestedResponses.Contains("code") && requestedResponses.All(x => x == "code"));
        if (name.Length is < 1 or > 120 || redirects.Count is < 1 or > 20 || redirects.Any(x => !IsAllowedRedirectUri(x))
            || authMethod != "none" || !grantsValid || !responsesValid)
        { await OAuthError(ctx, 400, "invalid_client_metadata", "Public clients need a name, valid HTTPS/loopback redirects, token_endpoint_auth_method=none, response_type=code, and authorization_code."); return; }
        PruneOAuthState();
        _oauthRegistrationTimes.RemoveAll(t => t <= UnixNow - 60);
        if (_oauthRegistrationTimes.Count >= 10) { await OAuthError(ctx, 429, "registration_not_allowed", "Too many MCP client registrations. Try again in a minute."); return; }
        _oauthRegistrationTimes.Add(UnixNow);
        if (_oauthClients.Count >= 100)
        {
            var activeGrant = _oauthGrants.Select(g => g.ClientId).ToHashSet(StringComparer.Ordinal);
            var pendingClient = _oauthPending.Values.Select(p => p.ClientId).Concat(_oauthCodes.Values.Select(c => c.ClientId)).ToHashSet(StringComparer.Ordinal);
            var evict = _oauthClients.Values.Where(c => !activeGrant.Contains(c.Id) && !pendingClient.Contains(c.Id))
                .OrderBy(c => c.RegisteredAt).FirstOrDefault();
            if (evict == null) { await OAuthError(ctx, 429, "registration_not_allowed", "The local client registration limit has been reached."); return; }
            _oauthClients.Remove(evict.Id);
        }
        var allowRefresh = requestedGrants == null || requestedGrants.Contains("refresh_token");
        var client = new OAuthClient { Id = RandomSecret("klc_"), Name = name, AllowRefresh = allowRefresh, RegisteredAt = UnixNow, RedirectUris = redirects };
        _oauthClients[client.Id] = client;
        PersistOAuthState();
        await SendJson(ctx, 201, new JsonObject
        {
            ["client_id"] = client.Id,
            ["client_id_issued_at"] = UnixNow,
            ["client_name"] = client.Name,
            ["redirect_uris"] = Js.StrArr(client.RedirectUris),
            ["grant_types"] = client.AllowRefresh ? new JsonArray(JsonValue.Create("authorization_code"), JsonValue.Create("refresh_token")) : new JsonArray(JsonValue.Create("authorization_code")),
            ["response_types"] = new JsonArray(JsonValue.Create("code")),
            ["token_endpoint_auth_method"] = "none",
        }, Hd(("Cache-Control", "no-store"), ("Access-Control-Allow-Origin", "*")));
    }

    async Task OAuthAuthorize(HttpContext ctx)
    {
        var clientId = Query(ctx.Request, "client_id");
        var redirect = Query(ctx.Request, "redirect_uri");
        var state = Query(ctx.Request, "state");
        var challenge = Query(ctx.Request, "code_challenge");
        var challengeMethod = Query(ctx.Request, "code_challenge_method");
        var resource = Query(ctx.Request, "resource");
        var scope = Query(ctx.Request, "scope");
        var responseType = Query(ctx.Request, "response_type");
        if (!_oauthClients.TryGetValue(clientId, out var client) || responseType != "code" || !client.RedirectUris.Contains(redirect, StringComparer.Ordinal)
            || state.Length is < 1 or > 512 || challengeMethod != "S256" || challenge.Length != 43
            || !Regex.IsMatch(challenge, @"^[A-Za-z0-9_-]+$") || resource != OAuthResource(ctx) || (scope.Length > 0 && scope != OAUTH_SCOPE))
        { await OAuthError(ctx, 400, "invalid_request", "Invalid client, redirect URI, PKCE parameters, state or resource."); return; }

        // Multi-agent target: a link or the approval card can name the agent this MCP client should act as.
        // Without a name the client signs in as the lead, exactly as before.
        var requestedAgent = Query(ctx.Request, "agent").Trim().ToLowerInvariant();
        var targetAgent = requestedAgent.Length == 0 ? FirstAgent : agents.FirstOrDefault(a => !a.IsApi && a.Name == requestedAgent);
        if (targetAgent == null) { await OAuthError(ctx, 400, "invalid_request", "Unknown agent."); return; }

        PruneOAuthState();
        var outstanding = _oauthPending.Values.Where(p => p.Decision == null && p.ExpiresAt > UnixNow).ToList();
        if (outstanding.Any(p => p.ClientId == client.Id))
        { await OAuthError(ctx, 429, "temporarily_unavailable", "This MCP client already has a sign-in request waiting for confirmation."); return; }
        if (outstanding.Count >= 10)
        { await OAuthError(ctx, 429, "temporarily_unavailable", "Too many sign-in requests are awaiting confirmation."); return; }
        var id = Js.RandomB64Url(24);
        var pending = new OAuthPending
        {
            Id = id, ClientId = client.Id, ClientName = client.Name, RedirectUri = redirect, State = state,
            Challenge = challenge, Resource = resource, Scope = OAUTH_SCOPE, ExpiresAt = UnixNow + 600,
            AgentName = targetAgent.Name,
        };
        _oauthPending[id] = pending;
        // Never put the secret browser transaction id into history/SSE: unpaired LAN views may read history.
        Emit("oauth_request", new JsonObject { ["client"] = client.Name, ["redirectHost"] = new Uri(redirect).Host, ["agent"] = targetAgent.Name });
        ScheduleState();

        var safeId = System.Text.Json.JsonSerializer.Serialize(id);
        var safeClient = WebUtility.HtmlEncode(client.Name);
        var safeTitle = WebUtility.HtmlEncode(Loc.T("Sign in to keyless"));
        var safeHeading = WebUtility.HtmlEncode(Loc.T("Confirm sign-in"));
        var safeIntro = WebUtility.HtmlEncode(Loc.T("is requesting access to keyless tools on this computer."));
        var safeInstructions = WebUtility.HtmlEncode(Loc.T("Approve the request in the keyless app on this computer or a trusted keyless interface."));
        var safeWaiting = WebUtility.HtmlEncode(Loc.T("Waiting for approval…"));
        var safeExpiredJson = System.Text.Json.JsonSerializer.Serialize(Loc.T("The request expired. Return to the MCP client and try again."));
        var pageLang = Loc.Ru ? "ru" : "en";
        var nonce = Js.RandomB64Url(18);
        var html = $$"""
            <!doctype html>
            <html lang="{{pageLang}}"><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">
            <title>{{safeTitle}}</title>
            <style>
            body { margin:0; background:#111; color:#eee; font:16px system-ui; display:grid; place-items:center; min-height:100vh }
            main { max-width:540px; margin:20px; padding:28px; background:#1a1a1d; border:1px solid #333; border-radius:16px }
            h1 { font-size:22px } p { line-height:1.55; color:#ccc } strong { color:#fff } #status { color:#aaa }
            </style>
            <main>
              <h1>{{safeHeading}}</h1>
              <p><strong>{{safeClient}}</strong> {{safeIntro}} <strong>{{WebUtility.HtmlEncode(pending.AgentName ?? FirstAgent.Name)}}</strong></p>
              <p>{{safeInstructions}}</p>
              <p id="status">{{safeWaiting}}</p>
            </main>
            <script nonce="{{nonce}}">
            const id = {{safeId}};
            async function check() {
              try {
                const r = await fetch('/oauth/authorize/status?id=' + encodeURIComponent(id), { cache: 'no-store' });
                const x = await r.json();
                if ((x.status === 'approved' || x.status === 'denied') && x.location) {
                  location.replace(x.location);
                  return;
                }
                if (x.status === 'expired') {
                  document.getElementById('status').textContent = {{safeExpiredJson}};
                  return;
                }
              } catch {}
              setTimeout(check, 1500);
            }
            check();
            </script>
            </html>
            """;
        await Text(ctx, 200, html, "text/html; charset=utf-8", Hd(("Cache-Control", "no-store"), ("Referrer-Policy", "no-referrer"), ("X-Frame-Options", "DENY"), ("Content-Security-Policy", $"default-src 'none'; style-src 'unsafe-inline'; script-src 'nonce-{nonce}'; connect-src 'self'; base-uri 'none'; frame-ancestors 'none'")));
    }

    async Task OAuthAuthorizeStatus(HttpContext ctx)
    {
        var id = Query(ctx.Request, "id");
        if (!_oauthPending.TryGetValue(id, out var p) || p.ExpiresAt <= UnixNow
            || p.Decision == "approved" && (string.IsNullOrEmpty(p.Code) || !_oauthCodes.ContainsKey(HashSecret(p.Code))))
        {
            if (_oauthPending.Remove(id)) ScheduleState();
            await SendJson(ctx, 200, new JsonObject { ["status"] = "expired" }, Hd(("Cache-Control", "no-store")));
            return;
        }
        var result = new JsonObject { ["status"] = p.Decision == "consumed" ? "expired" : p.Decision ?? "pending" };
        if (p.Decision == "approved")
            result["location"] = AddQuery(p.RedirectUri, new Dictionary<string, string> { ["code"] = p.Code, ["state"] = p.State });
        else if (p.Decision == "denied")
            result["location"] = AddQuery(p.RedirectUri, new Dictionary<string, string> { ["error"] = "access_denied", ["state"] = p.State });
        await SendJson(ctx, 200, result, Hd(("Cache-Control", "no-store")));
    }

    static string AddQuery(string uri, Dictionary<string, string> parameters)
    {
        var separator = uri.Contains('?') ? '&' : '?';
        var query = string.Join("&", parameters.Select(kv => Uri.EscapeDataString(kv.Key) + "=" + Uri.EscapeDataString(kv.Value)));
        return uri + separator + query;
    }

    /// <param name="agentName">The team member this client signs in as; null/empty keeps the requested agent (the lead by default).</param>
    public bool ResolveOAuthRequest(string id, bool allow, string source = "ui", string agentName = null)
    {
        if (!_oauthPending.TryGetValue(id ?? "", out var p) || p.Decision != null || p.ExpiresAt <= UnixNow || !_oauthClients.ContainsKey(p.ClientId)) return false;
        if (!allow)
        {
            p.Decision = "denied";
        }
        else
        {
            // An approval for a removed agent must not silently bind the lead: reject it instead.
            var wanted = string.IsNullOrWhiteSpace(agentName) ? (p.AgentName ?? FirstAgent.Name) : agentName.Trim().ToLowerInvariant();
            var target = agents.FirstOrDefault(a => !a.IsApi && a.Name == wanted);
            if (target == null) return false;
            p.Decision = "approved";
            p.AgentName = target.Name;
            p.Code = RandomSecret("klc_code_");
            _oauthCodes[HashSecret(p.Code)] = new OAuthCode
            {
                RequestId = p.Id, ClientId = p.ClientId, RedirectUri = p.RedirectUri, State = p.State,
                Challenge = p.Challenge, Resource = p.Resource, Scope = p.Scope, AgentName = p.AgentName,
                ExpiresAt = UnixNow + OAUTH_CODE_SECONDS,
            };
            PruneOAuthState();
        }
        Emit("oauth_decision", new JsonObject { ["client"] = p.ClientName, ["result"] = p.Decision, ["source"] = source });
        ScheduleState();
        return true;
    }

    public int OAuthPendingCount => _oauthPending.Values.Count(p => p.Decision == null && p.ExpiresAt > UnixNow);

    JsonArray OAuthClientsJson() => Js.Arr(_oauthClients.Values
        .Select(c => (client: c, grant: _oauthGrants.Where(g => g.ClientId == c.Id && (g.RefreshExpiresAt > UnixNow || g.AccessExpiresAt > UnixNow)).OrderByDescending(g => g.CreatedAt).FirstOrDefault()))
        .Select(x => (JsonNode)new JsonObject
        {
            ["clientId"] = x.client.Id, ["name"] = x.client.Name, ["authorized"] = x.grant != null,
            ["agent"] = x.grant?.AgentName ?? "", ["createdAt"] = x.grant?.CreatedAt ?? x.client.RegisteredAt,
            ["accessExpiresAt"] = x.grant?.AccessExpiresAt ?? 0,
        }));

    public bool RevokeOAuthClient(string clientId, string source = "ui")
    {
        if (string.IsNullOrEmpty(clientId) || !_oauthClients.Remove(clientId)) return false;
        _oauthGrants.RemoveAll(g => g.ClientId == clientId);
        foreach (var key in _oauthCodes.Where(kv => kv.Value.ClientId == clientId).Select(kv => kv.Key).ToList()) _oauthCodes.Remove(key);
        foreach (var p in _oauthPending.Values.Where(p => p.ClientId == clientId && p.Decision == null)) p.Decision = "denied";
        PersistOAuthState();
        Emit("oauth_revoked", new JsonObject { ["clientId"] = clientId, ["source"] = source });
        ScheduleState();
        return true;
    }

    JsonArray OAuthApprovalsJson() => Js.Arr(_oauthPending.Values
        .Where(p => p.Decision == null && p.ExpiresAt > UnixNow)
        .Select(p => (JsonNode)new JsonObject
        {
            ["id"] = p.Id, ["client"] = p.ClientName, ["redirectHost"] = new Uri(p.RedirectUri).Host,
            ["agent"] = p.AgentName ?? FirstAgent.Name, ["title"] = Loc.T("MCP client requests access"),
            // The approval card can pick the agent this client signs in as when the team has more than one member.
            ["agents"] = Js.Arr(agents.Where(a => !a.IsApi).Select(a => (JsonNode)new JsonObject { ["name"] = a.Name, ["lead"] = a == FirstAgent })),
            ["details"] = $"{Loc.T("Client")}: {p.ClientName}\n{Loc.T("Callback host")}: {new Uri(p.RedirectUri).Host}\n{Loc.T("Agent")}: {p.AgentName ?? FirstAgent.Name}\n{Loc.T("Access")}: {Loc.T("all enabled MCP tools")}\n{Loc.T("Approve only if you started this sign-in and trust this client.")}",
        }));

    bool AnswerOAuthLine(string line)
    {
        var pending = _oauthPending.Values.Where(p => p.Decision == null && p.ExpiresAt > UnixNow).OrderBy(p => p.ExpiresAt).FirstOrDefault();
        if (pending == null) return false;
        var low = (line ?? "").Trim().ToLowerInvariant();
        if (new[] { "y", "yes", "д", "да", "+" }.Contains(low)) return ResolveOAuthRequest(pending.Id, true, "console");
        if (new[] { "n", "no", "н", "нет", "-" }.Contains(low)) return ResolveOAuthRequest(pending.Id, false, "console");
        return false;
    }

    async Task OAuthToken(HttpContext ctx)
    {
        if (!ctx.Request.HasFormContentType) { await OAuthError(ctx, 400, "invalid_request"); return; }
        IFormCollection form;
        try { form = await ReadOAuthForm(ctx); } catch { await OAuthError(ctx, 400, "invalid_request"); return; }
        var grantType = Form(form, "grant_type");
        var clientId = Form(form, "client_id");
        if (!_oauthClients.TryGetValue(clientId, out var client)) { await OAuthError(ctx, 400, "invalid_client"); return; }
        var currentResource = OAuthResource(ctx);
        if (grantType == "authorization_code")
        {
            var resource = Form(form, "resource");
            if (resource != currentResource) { await OAuthError(ctx, 400, "invalid_target"); return; }
            var rawCode = Form(form, "code");
            var hash = HashSecret(rawCode);
            if (!_oauthCodes.TryGetValue(hash, out var code) || code.ExpiresAt <= UnixNow || code.ClientId != clientId
                || code.RedirectUri != Form(form, "redirect_uri") || code.Resource != resource)
            { await OAuthError(ctx, 400, "invalid_grant"); return; }
            var verifier = Form(form, "code_verifier");
            if (verifier.Length is < 43 or > 128 || !Regex.IsMatch(verifier, @"^[A-Za-z0-9._~-]+$"))
            { await OAuthError(ctx, 400, "invalid_grant"); return; }
            var challenge = B64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
            if (!Js.SafeEqual(challenge, code.Challenge)) { await OAuthError(ctx, 400, "invalid_grant"); return; }
            _oauthCodes.Remove(hash); // one-time redemption, after all client/redirect/PKCE checks pass
            if (_oauthPending.TryGetValue(code.RequestId, out var request)) { request.Decision = "consumed"; request.Code = null; }
            await IssueOAuthTokens(ctx, clientId, code.AgentName, resource, code.Scope, client.AllowRefresh);
            return;
        }
        if (grantType == "refresh_token")
        {
            if (!client.AllowRefresh) { await OAuthError(ctx, 400, "unsupported_grant_type"); return; }
            var refreshHash = HashSecret(Form(form, "refresh_token"));
            var grant = _oauthGrants.FirstOrDefault(g => g.RefreshExpiresAt > UnixNow && g.ClientId == clientId && Js.SafeEqual(g.RefreshHash, refreshHash));
            if (grant == null) { await OAuthError(ctx, 400, "invalid_grant"); return; }
            var resource = Form(form, "resource");
            if (resource.Length == 0) resource = grant.Resource; // RFC 8707: omitted on refresh means keep the existing audience.
            if (resource != grant.Resource || grant.Resource != currentResource) { await OAuthError(ctx, 400, "invalid_target"); return; }
            var agentName = grant.AgentName; var scope = grant.Scope;
            if (!agents.Any(a => !a.IsApi && a.Name == agentName))
            {
                _oauthGrants.Remove(grant); PersistOAuthState();
                await OAuthError(ctx, 400, "invalid_grant"); return;
            }
            // Rotate the refresh token but let an unexpired prior access token reach its own expiry.
            grant.RefreshHash = ""; grant.RefreshExpiresAt = 0;
            await IssueOAuthTokens(ctx, clientId, agentName, resource, scope, client.AllowRefresh);
            return;
        }
        await OAuthError(ctx, 400, "unsupported_grant_type");
    }

    async Task IssueOAuthTokens(HttpContext ctx, string clientId, string agentName, string resource, string scope, bool allowRefresh)
    {
        if (!agents.Any(a => !a.IsApi && a.Name == agentName)) { await OAuthError(ctx, 400, "invalid_grant"); return; }
        PruneOAuthState();
        var oldAccessOnly = _oauthGrants.Where(g => g.ClientId == clientId && g.RefreshHash.Length == 0 && g.AccessExpiresAt > UnixNow)
            .OrderBy(g => g.CreatedAt).ToList();
        while (oldAccessOnly.Count >= 5) { _oauthGrants.Remove(oldAccessOnly[0]); oldAccessOnly.RemoveAt(0); }
        var access = RandomSecret("kls_at_");
        var refresh = allowRefresh ? RandomSecret("kls_rt_") : null;
        _oauthGrants.Add(new OAuthGrant
        {
            AccessHash = HashSecret(access), RefreshHash = allowRefresh ? HashSecret(refresh) : "", ClientId = clientId,
            AgentName = agentName, Resource = resource, Scope = scope, CreatedAt = UnixNow,
            AccessExpiresAt = UnixNow + OAUTH_ACCESS_SECONDS, RefreshExpiresAt = allowRefresh ? UnixNow + OAUTH_REFRESH_SECONDS : 0,
        });
        PersistOAuthState();
        ScheduleState();
        var response = new JsonObject
        {
            ["access_token"] = access, ["token_type"] = "Bearer", ["expires_in"] = OAUTH_ACCESS_SECONDS,
            ["scope"] = scope, ["resource"] = resource,
        };
        if (allowRefresh) response["refresh_token"] = refresh;
        await SendJson(ctx, 200, response, Hd(("Cache-Control", "no-store"), ("Pragma", "no-cache"), ("Access-Control-Allow-Origin", "*")));
    }

    async Task OAuthRevoke(HttpContext ctx)
    {
        void Headers()
        {
            ctx.Response.Headers["Cache-Control"] = "no-store";
            ctx.Response.Headers["Access-Control-Allow-Origin"] = "*";
        }
        if (!ctx.Request.HasFormContentType) { ctx.Response.StatusCode = 200; Headers(); return; }
        IFormCollection form;
        try { form = await ReadOAuthForm(ctx); } catch { ctx.Response.StatusCode = 200; Headers(); return; }
        var token = Form(form, "token");
        if (token.Length > 0)
        {
            var tokenHash = HashSecret(token);
            var clientId = Form(form, "client_id"); // optional for public clients per RFC 7009
            var removed = _oauthGrants.RemoveAll(g => (clientId.Length == 0 || g.ClientId == clientId)
                && (Js.SafeEqual(g.AccessHash, tokenHash) || (g.RefreshHash.Length > 0 && Js.SafeEqual(g.RefreshHash, tokenHash))));
            if (removed > 0) { PersistOAuthState(); ScheduleState(); }
        }
        ctx.Response.StatusCode = 200;
        Headers();
    }

    AgentSlot OAuthAgent(string token, HttpContext ctx)
    {
        if (string.IsNullOrEmpty(token)) return null;
        var hash = HashSecret(token);
        var resource = OAuthResource(ctx);
        var grant = _oauthGrants.FirstOrDefault(g => g.AccessExpiresAt > UnixNow && g.Resource == resource && Js.SafeEqual(g.AccessHash, hash));
        return grant == null ? null : agents.FirstOrDefault(a => !a.IsApi && a.Name == grant.AgentName);
    }

    async Task OAuthChallenge(HttpContext ctx)
    {
        var issuer = OAuthIssuer(ctx);
        ctx.Response.StatusCode = 401;
        ctx.Response.Headers["WWW-Authenticate"] = $"Bearer resource_metadata=\"{issuer}/.well-known/oauth-protected-resource\", scope=\"{OAUTH_SCOPE}\"";
        await SendJson(ctx, 401, new JsonObject { ["error"] = "unauthorized", ["error_description"] = "Authorize this MCP client in your browser." }, Hd(("Cache-Control", "no-store"), ("Access-Control-Allow-Origin", "*")));
    }
}
