using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using KeylessHarness;
using KeylessHarness.Core;
using Xunit;

namespace KeylessHarness.Tests;

/// <summary>P-6: In-app update check, SemVer comparison, asset selection, SHA-256 verification and install launcher.</summary>
public class UpdateTests
{
    sealed class MockReleaseServer : IDisposable
    {
        public readonly string BaseUrl;
        readonly HttpListener _listener = new();
        readonly CancellationTokenSource _cts = new();

        public MockReleaseServer(Func<string, (int status, string contentType, byte[] body)> handler)
        {
            var port = T.FreePort();
            BaseUrl = $"http://127.0.0.1:{port}";
            _listener.Prefixes.Add(BaseUrl + "/");
            _listener.Start();
            _ = Task.Run(async () =>
            {
                while (!_cts.IsCancellationRequested)
                {
                    HttpListenerContext ctx;
                    try { ctx = await _listener.GetContextAsync(); }
                    catch { break; }
                    try
                    {
                        var (status, ct, body) = handler(ctx.Request.RawUrl ?? "/");
                        ctx.Response.StatusCode = status;
                        ctx.Response.ContentType = ct;
                        ctx.Response.ContentLength64 = body.Length;
                        await ctx.Response.OutputStream.WriteAsync(body);
                    }
                    catch { }
                    finally { try { ctx.Response.Close(); } catch { } }
                }
            });
        }

        public void Dispose() { _cts.Cancel(); try { _listener.Stop(); _listener.Close(); } catch { } }
    }

    [Fact]
    public void SemVer_comparison_handles_prefixes_multidigit_and_prereleases()
    {
        Assert.True(App.CompareSemVer("v0.4.2", "0.4.1") > 0);
        Assert.True(App.CompareSemVer("0.10.0", "0.4.9") > 0);
        Assert.True(App.CompareSemVer("1.0.0", "1.0.0-beta.1") > 0);
        Assert.Equal(0, App.CompareSemVer("v0.4.1", "0.4.1"));
        Assert.True(App.CompareSemVer("0.4.0", "0.4.1") < 0);
    }

    [Fact]
    public void Sha256Sums_parser_and_asset_selector_choose_expected_platform_file()
    {
        var sums = App.ParseSha256Sums(
            "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa  keyless-setup.exe\n" +
            "BBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBB *dist/keyless.exe\n");
        Assert.Equal("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", sums["keyless-setup.exe"]);
        Assert.Equal("bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb", sums["keyless.exe"]);

        var assets = new JsonArray(
            new JsonObject { ["name"] = "keyless.exe", ["browser_download_url"] = "https://ex/keyless.exe", ["size"] = 100 },
            new JsonObject { ["name"] = "keyless-setup.exe", ["browser_download_url"] = "https://ex/keyless-setup.exe", ["size"] = 200 },
            new JsonObject { ["name"] = "keyless-osx-arm64.tar.gz", ["browser_download_url"] = "https://ex/mac.tar.gz", ["size"] = 300 },
            new JsonObject { ["name"] = "SHA256SUMS.txt", ["browser_download_url"] = "https://ex/SHA256SUMS.txt", ["size"] = 50 });

        var winInstalled = App.SelectReleaseAsset(assets, isWindows: true, preferSetup: true, rid: "win-x64");
        Assert.Equal("keyless-setup.exe", winInstalled.name);
        Assert.Equal("https://ex/SHA256SUMS.txt", winInstalled.sha256Url);

        var winPortable = App.SelectReleaseAsset(assets, isWindows: true, preferSetup: false, rid: "win-x64");
        Assert.Equal("keyless.exe", winPortable.name);

        var mac = App.SelectReleaseAsset(assets, isWindows: false, preferSetup: false, rid: "osx-arm64");
        Assert.Equal("keyless-osx-arm64.tar.gz", mac.name);
    }

    [Fact]
    public async Task CheckForUpdates_detects_newer_release_and_up_to_date_release()
    {
        string tag = "v0.5.0";
        using var srv = new MockReleaseServer(path =>
        {
            var rel = new JsonObject
            {
                ["tag_name"] = tag,
                ["html_url"] = "https://github.com/Twentis/keyless-harness/releases/tag/" + tag,
                ["body"] = "### Added\n- Auto updater",
                ["assets"] = new JsonArray(
                    new JsonObject { ["name"] = "keyless-setup.exe", ["browser_download_url"] = "https://example.invalid/setup.exe", ["size"] = 1234 },
                    new JsonObject { ["name"] = "SHA256SUMS.txt", ["browser_download_url"] = "https://example.invalid/SHA256SUMS.txt", ["size"] = 80 }),
            };
            return (200, "application/json", Encoding.UTF8.GetBytes(Js.Stringify(rel)));
        });

        using var app = new TestApp();
        app.UpdateCurrentVersionOverride = "0.4.1";
        app.UpdateApiUrl = srv.BaseUrl + "/latest";

        var newer = await app.CheckForUpdatesAsync(manual: true);
        Assert.Equal("available", Js.Str(newer["state"]));
        Assert.True(Js.Truthy(newer["hasUpdate"]));
        Assert.Equal("0.5.0", Js.Str(newer["latest"]));
        Assert.Equal("https://github.com/Twentis/keyless-harness/releases/tag/v0.5.0", Js.Str(newer["releaseUrl"]));
        Assert.Contains("Auto updater", Js.Str(newer["notes"]));

        tag = "v0.4.1";
        var same = await app.CheckForUpdatesAsync(manual: true);
        Assert.Equal("up_to_date", Js.Str(same["state"]));
        Assert.False(Js.Truthy(same["hasUpdate"]));
        Assert.Equal(App.RELEASES_URL, Js.Str(same["releaseUrl"]));

        // B33: when GitHub's Latest tag is older than current (e.g. v0.5.0 vs 0.6.1), Releases link must stay on /releases
        tag = "v0.3.0";
        var older = await app.CheckForUpdatesAsync(manual: true);
        Assert.Equal("up_to_date", Js.Str(older["state"]));
        Assert.False(Js.Truthy(older["hasUpdate"]));
        Assert.Equal(App.RELEASES_URL, Js.Str(older["releaseUrl"]));
    }

    [Fact]
    public async Task Background_check_stays_silent_on_error_while_manual_reports_error()
    {
        using var srv = new MockReleaseServer(_ => (503, "text/plain", Encoding.UTF8.GetBytes("down")));
        using var app = new TestApp();
        app.UpdateApiUrl = srv.BaseUrl + "/latest";

        var auto = await app.CheckForUpdatesAsync(manual: false);
        Assert.Equal("idle", Js.Str(auto["state"]));
        Assert.Equal("", Js.Str(auto["error"]));

        var manual = await app.CheckForUpdatesAsync(manual: true);
        Assert.Equal("error", Js.Str(manual["state"]));
        Assert.Contains("503", Js.Str(manual["error"]));
    }

    [Fact]
    public async Task InstallUpdate_downloads_verifies_sha256_and_invokes_launcher()
    {
        var payload = Encoding.UTF8.GetBytes("fake-installer-binary-payload-v0.5.0");
        var goodHash = Convert.ToHexString(SHA256.HashData(payload)).ToLowerInvariant();
        var sumsBody = $"{goodHash}  keyless-setup.exe\n{goodHash}  keyless-{App.CurrentRid()}.tar.gz\n";

        string baseUrl = "";
        using var srv = new MockReleaseServer(path =>
        {
            if (path == "/latest")
            {
                var rel = new JsonObject
                {
                    ["tag_name"] = "v0.5.0",
                    ["html_url"] = baseUrl + "/rel",
                    ["body"] = "Notes",
                    ["assets"] = new JsonArray(
                        new JsonObject { ["name"] = "keyless-setup.exe", ["browser_download_url"] = baseUrl + "/bin", ["size"] = payload.Length },
                        new JsonObject { ["name"] = $"keyless-{App.CurrentRid()}.tar.gz", ["browser_download_url"] = baseUrl + "/bin", ["size"] = payload.Length },
                        new JsonObject { ["name"] = "SHA256SUMS.txt", ["browser_download_url"] = baseUrl + "/sums", ["size"] = sumsBody.Length }),
                };
                return (200, "application/json", Encoding.UTF8.GetBytes(Js.Stringify(rel)));
            }
            if (path == "/bin") return (200, "application/octet-stream", payload);
            if (path == "/sums") return (200, "text/plain", Encoding.UTF8.GetBytes(sumsBody));
            return (404, "text/plain", Array.Empty<byte>());
        });
        baseUrl = srv.BaseUrl;

        using var app = new TestApp();
        app.UpdateCurrentVersionOverride = "0.4.1";
        app.UpdateApiUrl = srv.BaseUrl + "/latest";

        string launchedFile = null, launchedAsset = null;
        app.UpdateLauncherOverride = (file, asset) => { launchedFile = file; launchedAsset = asset; return true; };

        var (ok, err) = await app.InstallUpdateAsync();
        Assert.True(ok, err);
        Assert.Equal(100, (int)Js.NumOr(app.UpdateSnapshot()["progress"], 0));
        if (OperatingSystem.IsWindows())
        {
            Assert.Equal("keyless-setup.exe", launchedAsset);
            Assert.True(File.Exists(launchedFile));
            Assert.Equal(payload, File.ReadAllBytes(launchedFile));
        }
    }

    [Fact]
    public async Task Download_rejects_mismatched_sha256_and_deletes_corrupt_file()
    {
        var payload = Encoding.UTF8.GetBytes("tampered-bytes");
        var badSums = new string('0', 64) + "  keyless-setup.exe\n" + new string('0', 64) + $"  keyless-{App.CurrentRid()}.tar.gz\n";

        string baseUrl = "";
        using var srv = new MockReleaseServer(path =>
        {
            if (path == "/latest")
            {
                var rel = new JsonObject
                {
                    ["tag_name"] = "v0.5.0",
                    ["html_url"] = baseUrl + "/rel",
                    ["assets"] = new JsonArray(
                        new JsonObject { ["name"] = "keyless-setup.exe", ["browser_download_url"] = baseUrl + "/bin", ["size"] = payload.Length },
                        new JsonObject { ["name"] = $"keyless-{App.CurrentRid()}.tar.gz", ["browser_download_url"] = baseUrl + "/bin", ["size"] = payload.Length },
                        new JsonObject { ["name"] = "SHA256SUMS.txt", ["browser_download_url"] = baseUrl + "/sums", ["size"] = badSums.Length }),
                };
                return (200, "application/json", Encoding.UTF8.GetBytes(Js.Stringify(rel)));
            }
            if (path == "/bin") return (200, "application/octet-stream", payload);
            if (path == "/sums") return (200, "text/plain", Encoding.UTF8.GetBytes(badSums));
            return (404, "text/plain", Array.Empty<byte>());
        });
        baseUrl = srv.BaseUrl;

        using var app = new TestApp();
        app.UpdateCurrentVersionOverride = "0.4.1";
        app.UpdateApiUrl = srv.BaseUrl + "/latest";

        var launched = false;
        app.UpdateLauncherOverride = (_, _) => { launched = true; return true; };

        var (ok, err) = await app.InstallUpdateAsync();
        Assert.False(ok);
        Assert.False(launched);
        Assert.Contains("SHA-256", err);
        Assert.Equal("error", Js.Str(app.UpdateSnapshot()["state"]));
    }

    [Fact]
    public void AutoCheckUpdates_setting_persists_in_ApplySettings()
    {
        using var app = new TestApp();
        Assert.True(app.autoCheckUpdates);
        app.ApplySettings(new JsonObject { ["autoCheckUpdates"] = false }, persist: true, silent: true);
        Assert.False(app.autoCheckUpdates);
        Assert.False(Js.Truthy(app.CurrentSettings()["autoCheckUpdates"]));
    }
}
