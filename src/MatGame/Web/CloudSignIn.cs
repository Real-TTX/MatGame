using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using MatGame.Business;
using Microsoft.Extensions.Caching.Memory;

namespace MatGame.Web;

/// <summary>
/// The sign-in with a MatCloud account (docs/PROTOCOL.md "Sign-in with MatCloud"; MatCloud contract 1.36.0, app <c>matgame</c>). The server, not the browser,
/// talks to MatCloud: <see cref="StartAsync"/> starts MatCloud's sign-in in the browser and keeps its poll token here, the page shows the code and opens
/// MatCloud's confirmation page; <see cref="PollAsync"/> asks MatCloud until the person confirmed it, takes the account (id, user name, name) and signs the
/// device out at once, so no MatGame device stays behind in MatCloud. The browser only ever holds the id of its attempt.
/// </summary>
public sealed class CloudSignIn(IHttpClientFactory clients, IMemoryCache cache, ILogger<CloudSignIn> log)
{
    public const string HttpClientName = "matcloud";

    /// <summary>MatGame's app id in MatCloud (CloudApps.MatGame).</summary>
    public const string App = "matgame";

    private const string LinkRoute = "/api/v1/devices/link";
    private const string PollRoute = "/api/v1/devices/link/poll";
    private const string LogoutRoute = "/api/v1/devices/logout";

    /// <summary>MatCloud's code lives ten minutes.</summary>
    private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(10);

    private static readonly JsonSerializerOptions Json = CreateJson();

    public enum State
    {
        Pending,
        Approved,
        Denied,
        Expired,
    }

    /// <summary>A started sign-in: the id the browser polls with, the code it shows, MatCloud's page to open, how often to ask.</summary>
    public sealed record Started(string Attempt, string Code, string Url, int IntervalSeconds);

    /// <summary>Where an attempt stands; once approved, the MatCloud account and the account that started it (null: nobody was signed in).</summary>
    public sealed record Polled(State State, CloudPerson? Person = null, long? AccountId = null);

    /// <summary>Configures the HTTP client of MatCloud (Program.cs).</summary>
    public static void Configure(HttpClient http)
    {
        http.Timeout = TimeSpan.FromSeconds(15);
        http.DefaultRequestHeaders.Add("X-MatCloud-Protocol", "1");
        http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("MatGame", AppInfo.Version.Replace(' ', '-')));
        http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("(server)"));
    }

    public async Task<Started> StartAsync(string cloud, string deviceName, long? accountId, CancellationToken ct)
    {
        var request = new LinkRequest(deviceName.Length > 100 ? deviceName[..100] : deviceName, "web", AppInfo.Version, App);
        var start = await SendAsync<LinkStart>(cloud, LinkRoute, request, ct);
        var id = Convert.ToBase64String(RandomNumberGenerator.GetBytes(24)).Replace('+', '-').Replace('/', '_').TrimEnd('=');
        cache.Set(Key(id), new Attempt(cloud, start.PollToken, accountId), Lifetime);
        return new Started(id, start.Code, start.VerificationUrl, Math.Clamp(start.IntervalSeconds, 1, 10));
    }

    public async Task<Polled> PollAsync(string? attemptId, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(attemptId) || !cache.TryGetValue<Attempt>(Key(attemptId), out var attempt) || attempt is null)
        {
            return new Polled(State.Expired);
        }

        if (attempt.Person is { } known)
        {
            return new Polled(State.Approved, known, attempt.AccountId);
        }

        var poll = await SendAsync<PollResponse>(attempt.Cloud, PollRoute, new PollRequest(attempt.PollToken), ct);
        switch (poll.State)
        {
            case State.Pending:
                return new Polled(State.Pending);
            case State.Approved when poll.Login is { } login:
                await LogoutAsync(attempt.Cloud, login.Token);
                if (login.Account.UserId is not { } userId)
                {
                    Forget(attemptId);
                    throw new BusinessException("Diese MatCloud ist zu alt für die Anmeldung bei MatGame. Bitte die MatCloud aktualisieren.");
                }

                attempt.Person = new CloudPerson(userId, login.Account.UserName, login.Account.DisplayName);
                return new Polled(State.Approved, attempt.Person, attempt.AccountId);
            default:
                Forget(attemptId);
                return new Polled(poll.State == State.Denied ? State.Denied : State.Expired);
        }
    }

    /// <summary>The approved MatCloud account of an attempt, once (the password step of an account with the same name); null when there is none.</summary>
    public CloudPerson? Take(string? attemptId)
    {
        if (string.IsNullOrEmpty(attemptId) || !cache.TryGetValue<Attempt>(Key(attemptId), out var attempt) || attempt?.Person is null)
        {
            return null;
        }

        Forget(attemptId);
        return attempt.Person;
    }

    public void Forget(string attemptId) => cache.Remove(Key(attemptId));

    private static string Key(string id) => "matcloud-signin:" + id;

    /// <summary>The device MatCloud made for this sign-in is not needed: its token ends at once. A failure is only logged (the person can remove it in MatCloud).</summary>
    private async Task LogoutAsync(string cloud, string token)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, cloud.TrimEnd('/') + LogoutRoute);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            using var response = await clients.CreateClient(HttpClientName).SendAsync(request, CancellationToken.None);
            if (!response.IsSuccessStatusCode)
            {
                log.LogWarning("MatCloud did not sign the device of a sign-in out: {Status}", (int)response.StatusCode);
            }
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException)
        {
            log.LogWarning(e, "MatCloud did not sign the device of a sign-in out");
        }
    }

    private async Task<T> SendAsync<T>(string cloud, string route, object body, CancellationToken ct)
    {
        HttpResponseMessage response;
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, cloud.TrimEnd('/') + route) { Content = JsonContent.Create(body, options: Json) };
            response = await clients.CreateClient(HttpClientName).SendAsync(request, ct);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            log.LogWarning(e, "MatCloud {Cloud} is not reachable", cloud);
            throw new BusinessException("MatCloud ist gerade nicht erreichbar. Bitte später noch einmal.");
        }

        using (response)
        {
            if (!response.IsSuccessStatusCode)
            {
                var error = await ReadAsync<ApiError>(response, ct);
                log.LogWarning("MatCloud answered {Status} to {Route}: {Message}", (int)response.StatusCode, route, error?.Message);
                throw new BusinessException(error?.Message is { Length: > 0 } message ? "MatCloud: " + message : "MatCloud ist gerade nicht erreichbar. Bitte später noch einmal.");
            }

            return await ReadAsync<T>(response, ct) ?? throw new BusinessException("MatCloud hat unverständlich geantwortet. Bitte später noch einmal.");
        }
    }

    private static async Task<T?> ReadAsync<T>(HttpResponseMessage response, CancellationToken ct)
    {
        try
        {
            return await response.Content.ReadFromJsonAsync<T>(Json, ct);
        }
        catch (JsonException)
        {
            return default;
        }
    }

    private static JsonSerializerOptions CreateJson()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };
        options.Converters.Add(new JsonStringEnumConverter());
        return options;
    }

    private sealed class Attempt(string cloud, string pollToken, long? accountId)
    {
        public string Cloud { get; } = cloud;

        public string PollToken { get; } = pollToken;

        public long? AccountId { get; } = accountId;

        public CloudPerson? Person { get; set; }
    }

    // ---- MatCloud's contract (MatCloud.Contract 1.36.0, Devices.cs), only what MatGame reads ----

    private sealed record LinkRequest(string DeviceName, string Platform, string AppVersion, string App);

    private sealed record LinkStart(string Code, string VerificationUrl, string PollToken, int ExpiresInSeconds, int IntervalSeconds);

    private sealed record PollRequest(string PollToken);

    private sealed record PollResponse(State State, LoginResponse? Login);

    private sealed record LoginResponse(string Token, long DeviceId, AccountInfo Account);

    private sealed record AccountInfo(string UserName, string DisplayName, string DeviceName, string App, string ServerVersion, long? UserId);

    private sealed record ApiError(string? Message, string? Field);
}
