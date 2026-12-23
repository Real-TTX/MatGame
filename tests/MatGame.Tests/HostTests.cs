using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using MatGame.Business;
using MatGame.Data;
using MatGame.Tests.SampleGame;
using MatGame.Web;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace MatGame.Tests;

/// <summary>A database of its own for a test class on the server of MATGAME_TEST_DB (made and dropped).</summary>
public sealed class TestDatabase : IDisposable
{
    public static readonly string? Server = Environment.GetEnvironmentVariable("MATGAME_TEST_DB");

    private readonly string name = "mgtest_" + Guid.NewGuid().ToString("N")[..12];

    public TestDatabase()
    {
        if (Server is null)
        {
            return;
        }

        using var connection = new NpgsqlConnection(Server);
        connection.Open();
        using var command = new NpgsqlCommand($"CREATE DATABASE \"{name}\"", connection);
        command.ExecuteNonQuery();
        ConnectionString = new NpgsqlConnectionStringBuilder(Server) { Database = name, Pooling = false }.ConnectionString;
    }

    public string ConnectionString { get; } = string.Empty;

    public void Dispose()
    {
        if (Server is null)
        {
            return;
        }

        using var connection = new NpgsqlConnection(Server);
        connection.Open();
        using var command = new NpgsqlCommand($"DROP DATABASE IF EXISTS \"{name}\" WITH (FORCE)", connection);
        command.ExecuteNonQuery();
    }
}

/// <summary>The whole host in memory (with the sample game) against a real PostgreSQL: discovery, sign-in, guests, tokens, device link, version check, the plugin path.</summary>
public sealed class HostTests : IDisposable
{
    private const string FpsScript = "/js/game-fps.js";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    static HostTests()
    {
        if (!Games.Extra.OfType<SampleModule>().Any())
        {
            Games.Extra.Add(new SampleModule());
        }
    }

    private readonly TestDatabase database = new();
    private readonly string data = Path.Combine(Path.GetTempPath(), "matgame-tests", Guid.NewGuid().ToString("N"));
    private readonly WebApplicationFactory<Program>? app;
    private readonly FakeCloud cloud = new();
    private string? lastAttempt;

    public HostTests()
    {
        if (TestDatabase.Server is null)
        {
            return;
        }

        app = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseEnvironment("Testing");
            b.UseSetting("MATGAME_DB", database.ConnectionString);
            b.UseSetting("DataDirectory", data);
            b.ConfigureTestServices(s => s.AddHttpClient(CloudSignIn.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => cloud));
        });
    }

    public void Dispose()
    {
        app?.Dispose();
        database.Dispose();
    }

    private HttpClient Browser() => app!.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = true });

    /// <summary>A browser with the antiforgery token of its session in the header.</summary>
    private static async Task<HttpClient> WithAntiforgeryAsync(HttpClient client)
    {
        var session = await client.GetFromJsonAsync<JsonElement>("/api/matgame/session");
        client.DefaultRequestHeaders.Remove("RequestVerificationToken");
        client.DefaultRequestHeaders.Add("RequestVerificationToken", session.GetProperty("antiforgery").GetString());
        return client;
    }

    private async Task<HttpClient> SignedInBrowserAsync(string login, bool register)
    {
        var client = await WithAntiforgeryAsync(Browser());
        var response = register
            ? await client.PostAsJsonAsync("/api/matgame/session/register", new { displayName = login, loginName = login, password = "geheim123" })
            : await client.PostAsJsonAsync("/api/matgame/session/login", new { loginName = login, password = "geheim123" });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var session = await response.Content.ReadFromJsonAsync<JsonElement>();
        client.DefaultRequestHeaders.Remove("RequestVerificationToken");
        client.DefaultRequestHeaders.Add("RequestVerificationToken", session.GetProperty("antiforgery").GetString());
        return client;
    }

    private HttpClient App(string? token = null, string client = "sample/1.5.0 (windows)")
    {
        var http = app!.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = false });
        http.DefaultRequestHeaders.Add("X-MatGame-Protocol", "1");
        http.DefaultRequestHeaders.Add("X-MatGame-Client", client);
        if (token is not null)
        {
            http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        return http;
    }

    [Fact]
    public async Task The_discovery_names_the_master_and_its_games()
    {
        if (app is null)
        {
            return;
        }

        var doc = await Browser().GetFromJsonAsync<JsonElement>("/.well-known/matgame");
        Assert.Equal("matgame", doc.GetProperty("kind").GetString());
        Assert.Equal(1, doc.GetProperty("protocol").GetInt32());
        Assert.True(doc.GetProperty("guests").GetBoolean());
        var sample = doc.GetProperty("games").EnumerateArray().Single(g => g.GetProperty("id").GetString() == "sample");
        Assert.Equal("/sample", sample.GetProperty("path").GetString());
        Assert.Equal("1.2.0", sample.GetProperty("minClient").GetString());
        Assert.Equal("/sample/img/cover.svg", sample.GetProperty("cover").GetString());
        Assert.Equal("ok", sample.GetProperty("status").GetString());
        Assert.True(app.Services.GetRequiredService<SampleState>().Started);
    }

    [Fact]
    public async Task The_first_account_becomes_the_administrator_and_sees_the_plugin_admin_inside_the_host_layout()
    {
        if (app is null)
        {
            return;
        }

        var anonymous = await Browser().GetAsync("/Admin");
        Assert.Equal(HttpStatusCode.Redirect, anonymous.StatusCode);
        Assert.Contains("/Account/Login", anonymous.Headers.Location!.OriginalString, StringComparison.Ordinal);

        var admin = await SignedInBrowserAsync("chef", register: true);
        var session = await admin.GetFromJsonAsync<JsonElement>("/api/matgame/session");
        Assert.True(session.GetProperty("account").GetProperty("isAdmin").GetBoolean());

        var page = await admin.GetStringAsync("/Admin/Sample");
        Assert.Contains("mat-nav", page, StringComparison.Ordinal);                   // the host's admin layout
        Assert.Contains("href=\"/Admin/Sample\"", page, StringComparison.Ordinal);    // the plugin's entry in the menu
        Assert.Contains("id=\"sample-admin\"", page, StringComparison.Ordinal);      // the plugin's page
        Assert.Contains("mat-field", page, StringComparison.Ordinal);                // md-field of the SDK rendered
        Assert.DoesNotContain(FpsScript, page, StringComparison.Ordinal);

        var dashboard = await admin.GetStringAsync("/Admin");
        Assert.Contains("Beispielspiel", dashboard, StringComparison.Ordinal);
        foreach (var path in new[] { "/Admin/Accounts", "/Admin/Devices", "/Admin/Games", "/Admin/Games/Edit?id=sample", "/Admin/Settings", "/Admin/Accounts/Edit" })
        {
            var response = await admin.GetAsync(path);
            Assert.True(response.StatusCode == HttpStatusCode.OK, $"{path}: {response.StatusCode}");
        }

        // the second account is a player: no administration
        await admin.PostAsJsonAsync("/api/matgame/session/logout", new { });
        var player = await SignedInBrowserAsync("hoppel", register: true);
        var denied = await player.GetAsync("/Admin");
        Assert.Equal(HttpStatusCode.Redirect, denied.StatusCode);
        Assert.Contains("/Account/Denied", denied.Headers.Location!.OriginalString, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_change_from_the_browser_needs_the_antiforgery_token()
    {
        if (app is null)
        {
            return;
        }

        var response = await Browser().PostAsJsonAsync("/api/matgame/session/guest", new { name = "Flausch" });
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task A_guest_plays_and_becomes_an_account_with_the_same_id()
    {
        if (app is null)
        {
            return;
        }

        await SignedInBrowserAsync("chef", register: true);
        var guest = await WithAntiforgeryAsync(Browser());
        var created = await (await guest.PostAsJsonAsync("/api/matgame/session/guest", new { name = "Flausch" })).Content.ReadFromJsonAsync<JsonElement>();
        var account = created.GetProperty("account");
        Assert.True(account.GetProperty("isGuest").GetBoolean());
        var id = account.GetProperty("id").GetInt64();

        guest.DefaultRequestHeaders.Remove("RequestVerificationToken");
        guest.DefaultRequestHeaders.Add("RequestVerificationToken", created.GetProperty("antiforgery").GetString());
        var ping = await guest.GetFromJsonAsync<JsonElement>("/sample/api/ping");
        Assert.True(ping.GetProperty("account").GetProperty("isGuest").GetBoolean());

        var upgraded = await guest.PostAsJsonAsync("/api/matgame/account/upgrade", new { displayName = "Flausch", loginName = "flausch", password = "geheim123" });
        var after = (await upgraded.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("account");
        Assert.Equal(id, after.GetProperty("id").GetInt64());
        Assert.False(after.GetProperty("isGuest").GetBoolean());
    }

    [Fact]
    public async Task An_app_signs_in_with_a_token_reaches_the_game_and_signs_out()
    {
        if (app is null)
        {
            return;
        }

        var answer = await App().PostAsJsonAsync("/api/matgame/token/register",
            new { displayName = "Möhre", loginName = "moehre", password = "geheim123", device = new { name = "Sample · Windows", platform = "windows", game = "sample" } });
        Assert.Equal(HttpStatusCode.OK, answer.StatusCode);
        var token = (await answer.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("token").GetString()!;

        var app1 = App(token);
        var session = await app1.GetFromJsonAsync<JsonElement>("/api/matgame/session");
        Assert.Equal("moehre", session.GetProperty("account").GetProperty("loginName").GetString());
        Assert.Equal(JsonValueKind.Null, session.GetProperty("antiforgery").ValueKind);

        var ping = await app1.GetFromJsonAsync<JsonElement>("/sample/api/ping");
        Assert.True(ping.GetProperty("device").GetBoolean());
        var echo = await app1.PostAsJsonAsync("/sample/api/echo", new { text = "hi" }); // no antiforgery for a token
        Assert.Equal(HttpStatusCode.OK, echo.StatusCode);

        var devices = await app1.GetFromJsonAsync<JsonElement>("/api/matgame/account/devices");
        Assert.Single(devices.EnumerateArray());

        Assert.Equal(HttpStatusCode.OK, (await app1.PostAsJsonAsync("/api/matgame/token/revoke", new { })).StatusCode);
        var gone = await app1.GetFromJsonAsync<JsonElement>("/api/matgame/session");
        Assert.False(gone.GetProperty("signedIn").GetBoolean());
        Assert.Equal(HttpStatusCode.Unauthorized, (await app1.GetAsync("/api/matgame/account/devices")).StatusCode);
    }

    [Fact]
    public async Task A_device_signs_in_through_the_browser_with_a_code()
    {
        if (app is null)
        {
            return;
        }

        var browser = await SignedInBrowserAsync("chef", register: true);
        var start = await (await App().PostAsJsonAsync("/api/matgame/device/start", new { device = new { name = "Sample · Android", platform = "android", game = "sample" } }))
            .Content.ReadFromJsonAsync<JsonElement>();
        var code = start.GetProperty("code").GetString()!;
        var deviceCode = start.GetProperty("deviceCode").GetString()!;
        Assert.Contains("/link?code=", start.GetProperty("verifyUrl").GetString(), StringComparison.Ordinal);

        var pending = await App().PostAsJsonAsync("/api/matgame/device/poll", new { deviceCode });
        Assert.Equal(HttpStatusCode.Accepted, pending.StatusCode);

        var page = await browser.GetStringAsync($"/link?code={code}");
        Assert.Contains(code, page, StringComparison.Ordinal);
        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var chef = (await AccountLogic.SignInAsync(db, "chef", "geheim123"))!;
            await DeviceLogic.DecideLinkAsync(db, new Actor(chef.Id, chef.DisplayName, chef.IsAdmin), code, approve: true);
        }

        var done = await App().PostAsJsonAsync("/api/matgame/device/poll", new { deviceCode });
        Assert.Equal(HttpStatusCode.OK, done.StatusCode);
        var token = (await done.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("token").GetString();
        var session = await App(token).GetFromJsonAsync<JsonElement>("/api/matgame/session");
        Assert.Equal("chef", session.GetProperty("account").GetProperty("loginName").GetString());

        // a code is used once
        Assert.Equal(HttpStatusCode.Gone, (await App().PostAsJsonAsync("/api/matgame/device/poll", new { deviceCode })).StatusCode);
    }

    [Fact]
    public async Task An_app_too_old_for_the_game_gets_426_and_a_switched_off_game_is_gone()
    {
        if (app is null)
        {
            return;
        }

        var old = await App(client: "sample/1.1.0 (windows)").GetAsync("/sample/api/ping");
        Assert.Equal((HttpStatusCode)426, old.StatusCode);
        Assert.True((await old.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("update").GetBoolean());
        Assert.Equal(HttpStatusCode.OK, (await App(client: "sample/1.5.0 (windows)").GetAsync("/sample/api/ping")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await App(client: "sample/nightly-7-20261118 (windows)").GetAsync("/sample/api/ping")).StatusCode);
        var other = App();
        other.DefaultRequestHeaders.Remove("X-MatGame-Protocol");
        other.DefaultRequestHeaders.Add("X-MatGame-Protocol", "99");
        Assert.Equal((HttpStatusCode)426, (await other.GetAsync("/api/matgame/session")).StatusCode);

        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            await GameLogic.SaveAsync(db, Actor.System, "sample", false, "1.6");
            await scope.ServiceProvider.GetRequiredService<GameHost>().RefreshAsync();
        }

        Assert.Equal(HttpStatusCode.NotFound, (await App().GetAsync("/sample/api/ping")).StatusCode);
        using var off = await Browser().GetAsync("/sample/");
        Assert.Equal(HttpStatusCode.NotFound, off.StatusCode);
        Assert.Equal("text/html", off.Content.Headers.ContentType?.MediaType);
        Assert.DoesNotContain(FpsScript, await off.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        var doc = await Browser().GetFromJsonAsync<JsonElement>("/.well-known/matgame");
        var sample = doc.GetProperty("games").EnumerateArray().Single(g => g.GetProperty("id").GetString() == "sample");
        Assert.Equal("off", sample.GetProperty("status").GetString());
        Assert.Equal("1.6", sample.GetProperty("minClient").GetString());
    }

    [Fact]
    public async Task Game_pages_load_the_fps_script_once_including_streamed_and_compressed_html()
    {
        if (app is null)
        {
            return;
        }

        using var browser = Browser();
        using var menu = await browser.GetAsync("/sample/", HttpCompletionOption.ResponseHeadersRead);
        menu.EnsureSuccessStatusCode();
        var length = menu.Content.Headers.ContentLength;
        var bytes = await menu.Content.ReadAsByteArrayAsync();
        Assert.Equal(bytes.LongLength, length);
        CheckPage(System.Text.Encoding.UTF8.GetString(bytes), "Spielmenü");
        CheckPage(await browser.GetStringAsync("/sample/index.html"), "Beispielspiel");
        CheckPage(await browser.GetStringAsync("/sample/fahren"), "Rennstrecke");

        browser.DefaultRequestHeaders.AcceptEncoding.ParseAdd("gzip");
        using var compressed = await browser.GetAsync("/sample/");
        Assert.Contains("gzip", compressed.Content.Headers.ContentEncoding);
        using var gzip = new GZipStream(await compressed.Content.ReadAsStreamAsync(), CompressionMode.Decompress);
        using var reader = new StreamReader(gzip);
        CheckPage(await reader.ReadToEndAsync(), "Spielmenü");

        static void CheckPage(string html, string original)
        {
            Assert.Contains(original, html, StringComparison.Ordinal);
            Assert.Contains($"src=\"{FpsScript}", html, StringComparison.Ordinal);
            Assert.Equal(html.IndexOf(FpsScript, StringComparison.Ordinal), html.LastIndexOf(FpsScript, StringComparison.Ordinal));
        }
    }

    [Fact]
    public async Task The_fps_script_skips_redirects_apis_non_html_and_other_pages()
    {
        if (app is null)
        {
            return;
        }

        using var browser = Browser();
        using var redirect = await browser.GetAsync("/sample");
        Assert.Equal(HttpStatusCode.Redirect, redirect.StatusCode);
        Assert.Empty(await redirect.Content.ReadAsStringAsync());
        Assert.Equal("OK", await browser.GetStringAsync("/sample/status"));
        Assert.Equal("<p>Vorschau</p>", await browser.GetStringAsync("/sample/api/preview"));
        Assert.DoesNotContain(FpsScript, await browser.GetStringAsync("/About"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Beyond_the_Map_saves_belong_to_one_account_and_reject_stale_changes()
    {
        if (app is null || app.Services.GetRequiredService<GameHost>().Find("beyondthemap") is null) return;

        const string endpoint = "/beyondthemap/api/save";
        using var visitor = Browser();
        Assert.Contains("href=\"/beyondthemap/\"", await visitor.GetStringAsync("/"), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Redirect, (await visitor.GetAsync("/beyondthemap")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await visitor.GetAsync(endpoint)).StatusCode);

        using var admin = await SignedInBrowserAsync("chef", register: true);
        using var player = await SignedInBrowserAsync("jules", register: true);
        var empty = await player.GetFromJsonAsync<JsonElement>(endpoint);
        Assert.Equal(0, empty.GetProperty("revision").GetInt64());
        Assert.Equal(JsonValueKind.Null, empty.GetProperty("state").ValueKind);

        var save = new { state = new { place = "Mühlendorf" }, rings = 1, won = false, revision = 0 };
        player.DefaultRequestHeaders.Remove("RequestVerificationToken");
        Assert.Equal(HttpStatusCode.BadRequest, (await player.PutAsJsonAsync(endpoint, save)).StatusCode);
        await WithAntiforgeryAsync(player);
        Assert.Equal(HttpStatusCode.BadRequest, (await player.PutAsJsonAsync(endpoint, save with { won = true })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await player.PutAsJsonAsync(endpoint, save with { rings = 4 })).StatusCode);
        var first = await player.PutAsJsonAsync(endpoint, save);
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(1, (await first.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("revision").GetInt64());
        Assert.Equal(HttpStatusCode.Conflict, (await player.PutAsJsonAsync(endpoint, save)).StatusCode);
        var next = save with { revision = 1, rings = 3, won = true };
        Assert.Equal(HttpStatusCode.OK, (await player.PutAsJsonAsync(endpoint, next)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await player.PutAsJsonAsync(endpoint, next)).StatusCode);
        var loaded = await player.GetFromJsonAsync<JsonElement>(endpoint);
        Assert.Equal(2, loaded.GetProperty("revision").GetInt64());
        Assert.Equal("Mühlendorf", loaded.GetProperty("state").GetProperty("place").GetString());
        var other = await admin.GetFromJsonAsync<JsonElement>(endpoint);
        Assert.NotEqual(empty.GetProperty("accountId").GetInt64(), other.GetProperty("accountId").GetInt64());
        Assert.Equal(JsonValueKind.Null, other.GetProperty("state").ValueKind);
        Assert.Contains("Den Kartografen besiegt", await player.GetStringAsync("/"), StringComparison.Ordinal);
        Assert.Contains("Spielfortschritt", await admin.GetStringAsync("/Admin/BeyondTheMap"), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Redirect, (await player.GetAsync("/Admin/BeyondTheMap")).StatusCode);

        var session = await player.GetFromJsonAsync<JsonElement>("/api/matgame/session");
        await app.Services.GetRequiredService<GameHost>().AccountDeletedAsync(
            app.Services, session.GetProperty("account").GetProperty("id").GetInt64());
        Assert.Equal(empty.GetRawText(), (await player.GetFromJsonAsync<JsonElement>(endpoint)).GetRawText());
    }

    [Fact]
    public async Task A_player_deletes_the_own_account()
    {
        if (TestDatabase.Server is null)
        {
            return;
        }

        using var admin = await SignedInBrowserAsync("chef", register: true);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.DeleteAsync("/api/matgame/account")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await (await WithAntiforgeryAsync(Browser())).DeleteAsync("/api/matgame/account")).StatusCode);

        // in the browser: signed out at once, and the name is free again
        using var player = await SignedInBrowserAsync("jules", register: true);
        Assert.Equal(HttpStatusCode.NoContent, (await player.DeleteAsync("/api/matgame/account")).StatusCode);
        Assert.Equal(JsonValueKind.Null, (await player.GetFromJsonAsync<JsonElement>("/api/matgame/session")).GetProperty("account").ValueKind);
        using var again = await WithAntiforgeryAsync(Browser());
        Assert.Equal(HttpStatusCode.BadRequest, (await again.PostAsJsonAsync("/api/matgame/session/login", new { loginName = "jules", password = "geheim123" })).StatusCode);
        using var next = await SignedInBrowserAsync("jules", register: true);

        // in an app: the token is worth nothing any more
        var signedIn = await App().PostAsJsonAsync("/api/matgame/token/register",
            new { displayName = "Fuchs", loginName = "fuchs", password = "geheim123", device = new { name = "iPhone", platform = "ios" } });
        var token = (await signedIn.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("token").GetString();
        using var app1 = App(token);
        Assert.Equal(HttpStatusCode.NoContent, (await app1.DeleteAsync("/api/matgame/account")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await app1.DeleteAsync("/api/matgame/account")).StatusCode);
    }

    /// <summary>The page of an admin and the deletion of an account really empty the tables of VectorWings (skipped in a build without the game).</summary>
    [Fact]
    public async Task VectorWings_forgets_a_pilot()
    {
        if (TestDatabase.Server is null)
        {
            return;
        }

        using var admin = await SignedInBrowserAsync("chef", register: true);
        using var player = await SignedInBrowserAsync("jules", register: true);
        if ((await player.GetAsync("/vectorwings/api/profile")).StatusCode == HttpStatusCode.NotFound
            && (await player.GetAsync("/vectorwings/api/progress")).StatusCode == HttpStatusCode.NotFound)
        {
            return;
        }

        var id = (await player.GetFromJsonAsync<JsonElement>("/api/matgame/session")).GetProperty("account").GetProperty("id").GetInt64();
        Assert.Equal(HttpStatusCode.OK, (await player.PutAsJsonAsync("/vectorwings/api/profile", new { callsign = "Nova", avatar = "pip", ship = 1 })).StatusCode);
        await using var connection = new NpgsqlConnection(database.ConnectionString);
        await connection.OpenAsync();
        async Task<long> RunAsync(string sql) => Convert.ToInt64(await new NpgsqlCommand(sql.Replace("@id", id.ToString(), StringComparison.Ordinal), connection).ExecuteScalarAsync() ?? 0L);
        const string Flown = """
            WITH m AS (INSERT INTO vectorwings."Match" ("Token", "Mode", "Mission", "Success") VALUES (gen_random_uuid(), 'Campaign', 0, true) RETURNING "Id")
            INSERT INTO vectorwings."PilotResult" ("MatchId", "AccountId", "Score") SELECT "Id", @id, 4200 FROM m RETURNING 1
            """;
        const string Results = """SELECT count(*) FROM vectorwings."PilotResult" WHERE "AccountId" = @id""";
        const string Pilots = """SELECT count(*) FROM vectorwings."Pilot" WHERE "Id" = @id""";

        await RunAsync(Flown);
        Assert.Equal(1, await RunAsync(Results));
        var page = await admin.GetStringAsync($"/Admin/VectorWings/Player?Id={id}");
        var token = System.Text.RegularExpressions.Regex.Match(page, "__RequestVerificationToken[^>]*value=\"([^\"]+)\"").Groups[1].Value;
        var reset = await admin.PostAsync($"/Admin/VectorWings/Player?Id={id}&handler=Reset",
            new FormUrlEncodedContent(new Dictionary<string, string> { ["__RequestVerificationToken"] = token }));
        Assert.Equal(HttpStatusCode.Redirect, reset.StatusCode);
        Assert.Equal((0, 1), (await RunAsync(Results), await RunAsync(Pilots)));

        await RunAsync(Flown);
        Assert.Equal(HttpStatusCode.NoContent, (await player.DeleteAsync("/api/matgame/account")).StatusCode);
        Assert.Equal((0, 0), (await RunAsync(Results), await RunAsync(Pilots)));
    }

    /// <summary>Starts the sign-in with MatCloud in the browser, lets <paramref name="person"/> confirm it in the fake MatCloud and polls until it is decided.</summary>
    private async Task<JsonElement> SignInWithCloudAsync(HttpClient browser, CloudPerson person)
    {
        var start = await browser.PostAsJsonAsync("/api/matgame/session/matcloud", new { });
        Assert.Equal(HttpStatusCode.OK, start.StatusCode);
        var started = await start.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("ABCD-EFGH", started.GetProperty("code").GetString());
        Assert.StartsWith("https://cloud.test/Connect?code=", started.GetProperty("url").GetString(), StringComparison.Ordinal);
        Assert.Equal("matgame", cloud.LastApp);

        var attempt = lastAttempt = started.GetProperty("attempt").GetString();
        var pending = await (await browser.PostAsJsonAsync("/api/matgame/session/matcloud/poll", new { attempt })).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("pending", pending.GetProperty("state").GetString());

        cloud.Approve(person);
        var answer = await (await browser.PostAsJsonAsync("/api/matgame/session/matcloud/poll", new { attempt })).Content.ReadFromJsonAsync<JsonElement>();
        if (answer.TryGetProperty("antiforgery", out var token))
        {
            browser.DefaultRequestHeaders.Remove("RequestVerificationToken");
            browser.DefaultRequestHeaders.Add("RequestVerificationToken", token.GetString());
        }

        return answer;
    }

    [Fact]
    public async Task A_new_player_signs_in_with_MatCloud_picks_a_name_and_comes_back_to_the_same_account()
    {
        if (app is null)
        {
            return;
        }

        var browser = await WithAntiforgeryAsync(Browser());
        Assert.True((await browser.GetFromJsonAsync<JsonElement>("/api/matgame/session")).GetProperty("matcloud").GetBoolean());
        var answer = await SignInWithCloudAsync(browser, new CloudPerson(41, "Anna", "Anna Beispiel"));
        Assert.Equal("created", answer.GetProperty("state").GetString());
        Assert.Equal("Anna Beispiel", answer.GetProperty("account").GetProperty("name").GetString());
        Assert.Equal(1, cloud.Logouts);   // MatGame keeps no device in MatCloud

        Assert.Equal(HttpStatusCode.OK, (await browser.PutAsJsonAsync("/api/matgame/account", new { displayName = "Hasenkönigin" })).StatusCode);
        var session = await browser.GetFromJsonAsync<JsonElement>("/api/matgame/session");
        Assert.Equal("Hasenkönigin", session.GetProperty("account").GetProperty("name").GetString());
        Assert.Equal("anna", session.GetProperty("account").GetProperty("loginName").GetString());
        var id = session.GetProperty("account").GetProperty("id").GetInt64();

        // a cloud-only account cannot cut its only way in
        var cut = await browser.DeleteAsync("/api/matgame/account/matcloud");
        Assert.Equal(HttpStatusCode.BadRequest, cut.StatusCode);

        // another browser, same MatCloud account (renamed there meanwhile): the same player
        var again = await SignInWithCloudAsync(await WithAntiforgeryAsync(Browser()), new CloudPerson(41, "anna.b", "Anna Beispiel"));
        Assert.Equal("signedIn", again.GetProperty("state").GetString());
        Assert.Equal(id, again.GetProperty("account").GetProperty("id").GetInt64());
        Assert.Equal("Hasenkönigin", again.GetProperty("account").GetProperty("name").GetString());

        // refused in MatCloud
        var refused = await WithAntiforgeryAsync(Browser());
        var start = await (await refused.PostAsJsonAsync("/api/matgame/session/matcloud", new { })).Content.ReadFromJsonAsync<JsonElement>();
        cloud.Deny();
        var denied = await (await refused.PostAsJsonAsync("/api/matgame/session/matcloud/poll", new { attempt = start.GetProperty("attempt").GetString() })).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("denied", denied.GetProperty("state").GetString());
        Assert.False((await refused.GetFromJsonAsync<JsonElement>("/api/matgame/session")).GetProperty("signedIn").GetBoolean());
    }

    [Fact]
    public async Task An_account_connects_MatCloud_and_one_with_the_same_name_proves_its_password_first()
    {
        if (app is null)
        {
            return;
        }

        // signed in: the sign-in with MatCloud connects the account
        var chef = await SignedInBrowserAsync("chef", register: true);
        var chefId = (await chef.GetFromJsonAsync<JsonElement>("/api/matgame/session")).GetProperty("account").GetProperty("id").GetInt64();
        var connected = await SignInWithCloudAsync(chef, new CloudPerson(7, "boss", "Boss"));
        Assert.Equal("connected", connected.GetProperty("state").GetString());
        Assert.Equal(chefId, connected.GetProperty("account").GetProperty("id").GetInt64());
        var viaCloud = await SignInWithCloudAsync(await WithAntiforgeryAsync(Browser()), new CloudPerson(7, "boss", "Boss"));
        Assert.Equal(chefId, viaCloud.GetProperty("account").GetProperty("id").GetInt64());

        // another account cannot take the same MatCloud account
        var bert = await SignedInBrowserAsync("bert", register: true);
        var bertId = (await bert.GetFromJsonAsync<JsonElement>("/api/matgame/session")).GetProperty("account").GetProperty("id").GetInt64();
        var start = await (await bert.PostAsJsonAsync("/api/matgame/session/matcloud", new { })).Content.ReadFromJsonAsync<JsonElement>();
        cloud.Approve(new CloudPerson(7, "boss", "Boss"));
        var taken = await bert.PostAsJsonAsync("/api/matgame/session/matcloud/poll", new { attempt = start.GetProperty("attempt").GetString() });
        Assert.Equal(HttpStatusCode.BadRequest, taken.StatusCode);

        // a MatCloud account named like a local one: never connected by the name alone
        var stranger = await WithAntiforgeryAsync(Browser());
        var answer = await SignInWithCloudAsync(stranger, new CloudPerson(9, "bert", "Bert"));
        Assert.Equal("password", answer.GetProperty("state").GetString());
        Assert.Equal("bert", answer.GetProperty("loginName").GetString());
        Assert.False((await stranger.GetFromJsonAsync<JsonElement>("/api/matgame/session")).GetProperty("signedIn").GetBoolean());
        var attempt = lastAttempt;

        var wrong = await stranger.PostAsJsonAsync("/api/matgame/session/login", new { loginName = "bert", password = "falsch123", cloudAttempt = attempt });
        Assert.Equal(HttpStatusCode.BadRequest, wrong.StatusCode);
        var login = await stranger.PostAsJsonAsync("/api/matgame/session/login", new { loginName = "bert", password = "geheim123", cloudAttempt = attempt });
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        var bertViaCloud = await SignInWithCloudAsync(await WithAntiforgeryAsync(Browser()), new CloudPerson(9, "bert", "Bert"));
        Assert.Equal("signedIn", bertViaCloud.GetProperty("state").GetString());
        Assert.Equal(bertId, bertViaCloud.GetProperty("account").GetProperty("id").GetInt64());

        // with a password left, the account may cut MatCloud off again
        Assert.Equal(HttpStatusCode.NoContent, (await chef.DeleteAsync("/api/matgame/account/matcloud")).StatusCode);
        var fresh = await SignInWithCloudAsync(await WithAntiforgeryAsync(Browser()), new CloudPerson(7, "boss", "Boss"));
        Assert.Equal("created", fresh.GetProperty("state").GetString());
        Assert.NotEqual(chefId, fresh.GetProperty("account").GetProperty("id").GetInt64());
    }

    [Fact]
    public async Task The_portal_and_the_platform_contract_answer()
    {
        if (app is null)
        {
            return;
        }

        var portal = await Browser().GetStringAsync("/");
        Assert.Contains("Beispielspiel", portal, StringComparison.Ordinal);
        Assert.Contains("href=\"/sample/\"", portal, StringComparison.Ordinal);
        Assert.Contains("data-mg-fps-toggle", portal, StringComparison.Ordinal);
        Assert.Contains(FpsScript, portal, StringComparison.Ordinal);

        var definition = await Browser().GetFromJsonAsync<JsonElement>("/api");
        Assert.Equal("matgame", definition.GetProperty("app").GetProperty("id").GetString());
        Assert.Equal(HttpStatusCode.OK, (await Browser().GetAsync("/api/health")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Browser().GetAsync("/api/state")).StatusCode);

        var games = await Browser().GetFromJsonAsync<JsonElement>("/api/matgame/games");
        Assert.Equal(2, games.EnumerateArray().Single(g => g.GetProperty("id").GetString() == "sample").GetProperty("stats").GetProperty("playersOnline").GetInt32());
    }
}

/// <summary>
/// A MatCloud for the tests (MatCloud contract 1.36.0, only the sign-in in the browser): one sign-in at a time, confirmed or refused by the test, the device
/// signed out by MatGame counted.
/// </summary>
public sealed class FakeCloud : HttpMessageHandler
{
    private CloudPerson? approved;
    private bool denied;

    public string? LastApp { get; private set; }

    public int Logouts { get; private set; }

    public void Approve(CloudPerson person) => (approved, denied) = (person, false);

    public void Deny() => (approved, denied) = (null, true);

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Assert.Equal("1", request.Headers.GetValues("X-MatCloud-Protocol").Single());
        switch (request.RequestUri!.AbsolutePath)
        {
            case "/api/v1/devices/link":
                var body = await request.Content!.ReadFromJsonAsync<JsonElement>(cancellationToken);
                LastApp = body.GetProperty("app").GetString();
                (approved, denied) = (null, false);
                return JsonContent(new { code = "ABCD-EFGH", verificationUrl = "https://cloud.test/Connect?code=ABCD-EFGH", pollToken = Guid.NewGuid().ToString("D"), expiresInSeconds = 600, intervalSeconds = 2 });
            case "/api/v1/devices/link/poll":
                if (denied)
                {
                    return JsonContent(new { state = "Denied" });
                }

                if (approved is not { } person)
                {
                    return JsonContent(new { state = "Pending" });
                }

                approved = null;
                return JsonContent(new
                {
                    state = "Approved",
                    login = new
                    {
                        token = Guid.NewGuid().ToString("D"),
                        deviceId = 1,
                        account = new { userName = person.UserName, displayName = person.DisplayName, deviceName = "MatGame", app = "matgame", serverVersion = "test", userId = person.UserId },
                    },
                });
            case "/api/v1/devices/logout":
                Assert.Equal("Bearer", request.Headers.Authorization?.Scheme);
                Logouts++;
                return new HttpResponseMessage(HttpStatusCode.NoContent);
            default:
                return new HttpResponseMessage(HttpStatusCode.NotFound);
        }
    }

    private static HttpResponseMessage JsonContent(object value) => new(HttpStatusCode.OK) { Content = System.Net.Http.Json.JsonContent.Create(value) };
}
