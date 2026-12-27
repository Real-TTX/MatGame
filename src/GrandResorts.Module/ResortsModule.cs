using MatGame.Sdk;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.Extensions.DependencyInjection;
using System.Security.Cryptography;

namespace GrandResorts;

public sealed class ResortsModule : IGameModule
{
    private readonly Dictionary<string, Room> rooms = new();
    public GameInfo Info { get; } = new("grandresorts", "Grand Resorts",
        "Erwirb Hotels, gestalte Parks und hol dir die meisten Gäste. Spiele allein oder mit bis zu drei Freunden.", "1.0.0", 1, null, "#f7b751", "cover.svg");
    public IReadOnlyList<AdminLink> Admin => [];
    public void AddServices(IServiceCollection services, GameEnvironment environment) { }
    public Task StartAsync(IServiceProvider services, CancellationToken ct) => Task.CompletedTask;
    public Task AccountDeletedAsync(IServiceProvider services, long accountId, CancellationToken ct) => Task.CompletedTask;
    public Task<GameProfile?> ProfileAsync(IServiceProvider services, long accountId, CancellationToken ct) => Task.FromResult<GameProfile?>(null);

    public Task<GameStats> StatsAsync(IServiceProvider services, CancellationToken ct)
    {
        lock (rooms)
        {
            Clean();
            var active = rooms.Values.Where(r => r.Last > DateTime.UtcNow.AddSeconds(-45)).ToList();
            return Task.FromResult(new GameStats(active.Sum(r => r.Online), active.Count(r => r.Playing)));
        }
    }

    private void Clean()
    {
        foreach (var key in rooms.Where(p => p.Value.Last < DateTime.UtcNow.AddHours(-2)).Select(p => p.Key).ToList())
            rooms.Remove(key);
    }

    public void MapGame(IEndpointRouteBuilder game, GameEnvironment environment)
    {
        using var reader = new StreamReader(typeof(ResortsModule).Assembly.GetManifestResourceStream("GrandResorts.Game.html")!);
        var html = reader.ReadToEnd();
        game.MapGet("/", () => Results.Content(html, "text/html; charset=utf-8"));
        var api = game.MapGroup("/api").ForGame(Info);
        api.MapGet("/session", (HttpContext http, IAntiforgery csrf) =>
            Results.Ok(new { token = csrf.GetAndStoreTokens(http).RequestToken }));
        api.MapPost("/play", (Command command) => Handle(command));
    }

    public sealed record Command(string Action, string? Code, string? Ticket, string? Name, int Revision);

    public IResult Handle(Command cmd)
    {
        lock (rooms)
        {
            var code = cmd.Code ?? "";
            if (cmd.Action is "create" or "solo")
            {
                Clean();
                if (rooms.Count >= 300) return Results.StatusCode(503);
                do code = Convert.ToHexString(RandomNumberGenerator.GetBytes(5)); while (rooms.ContainsKey(code));
                rooms[code] = new Room();
            }
            if (!rooms.TryGetValue(code, out var room)) return Results.NotFound(new { error = "Raum nicht gefunden oder abgelaufen." });
            return room.Handle(cmd, code);
        }
    }
}

internal sealed class Room
{
    private sealed class Seat(string name, bool bot)
    {
        public string Name { get; } = name;
        public bool Bot { get; set; } = bot;
        public int Cash { get; set; } = 5200;
        public int Pos { get; set; }
        public string Ticket { get; } = Guid.NewGuid().ToString("N");
        public DateTime Seen { get; set; } = DateTime.UtcNow;
    }

    private readonly List<Seat> seats = [];
    private readonly int[] owner = Enumerable.Repeat(-1, 8).ToArray();
    private readonly int[] stars = new int[8];
    private readonly string[] names = ["Meridian","Aurum","Mirador","Shinrin","Laguna","Bellavista","Maris","Orangerie"];
    private readonly List<string> log = [];
    private int turn, revision, die;
    private string phase = "lobby";
    private DateTime since = DateTime.UtcNow;
    public DateTime Last { get; private set; } = DateTime.UtcNow;
    public bool Playing => phase is "roll" or "offer";
    public int Online => seats.Count(s => !s.Bot && s.Seen > DateTime.UtcNow.AddSeconds(-45));
    private int Active => turn % seats.Count;
    private int Plot => seats[Active].Pos / 4;
    private int Cost => stars[Plot] == 0 ? 1200 : 600;
    private int Value(int id) => seats[id].Cash + Enumerable.Range(0,8).Where(i => owner[i] == id).Sum(i => 600 + stars[i]*700);

    private void Note(string line)
    {
        log.Insert(0,line);
        if (log.Count > 6) log.RemoveAt(6);
    }

    public IResult Handle(ResortsModule.Command cmd, string code)
    {
        var now = DateTime.UtcNow;
        int me = seats.FindIndex(s => !s.Bot && s.Ticket == cmd.Ticket);
        if (cmd.Action is "create" or "solo" or "join")
        {
            if (phase != "lobby" || seats.Count == 4) return Results.Conflict(new {error="Partie läuft bereits oder ist voll."});
            me = seats.Count;
            string name = new((cmd.Name ?? "").Where(c => char.IsLetterOrDigit(c) || c == ' ').Take(18).ToArray());
            seats.Add(new Seat(string.IsNullOrWhiteSpace(name) ? $"Gast {me+1}" : name.Trim(), false));
            if (cmd.Action == "solo") Start();
            revision++;
        }
        else
        {
            if (me < 0) return Results.NotFound(new {error="Sitzung beendet."});
            if (cmd.Revision == revision)
            {
                if (cmd.Action == "start" && me == 0 && phase == "lobby") { Start(); revision++; }
                else if (Playing && me == Active && (cmd.Action == phase || (phase == "offer" && cmd.Action == "pass")))
                    Step(cmd.Action);
                else if (cmd.Action == "takeover" && Playing && me != Active && !seats[Active].Bot &&
                         now - seats[Active].Seen > TimeSpan.FromSeconds(60))
                {
                    seats[Active].Bot = true;
                    revision++;
                }
            }
        }
        Last = seats[me].Seen = now;
        if (Playing && seats[Active].Bot && now - since > TimeSpan.FromMilliseconds(850))
            Step(phase == "roll" ? "roll" : seats[Active].Cash >= Cost + 220 ? "offer" : "pass");
        return Results.Json(new {
            code, me, ticket = seats[me].Ticket, revision, phase, die, active = Active, plot = Plot, cost = Cost,
            takeover = Playing && !seats[Active].Bot && now - seats[Active].Seen > TimeSpan.FromSeconds(60),
            round = Math.Min(16, 1 + turn / seats.Count), log = log.ToArray(), owner = owner.ToArray(), stars = stars.ToArray(),
            players = seats.Select((p,i) => new {p.Name,p.Bot,p.Cash,p.Pos,score=Value(i)}).ToArray()
        });
    }

    private void Start()
    {
        while (seats.Count < 4) seats.Add(new Seat(new[]{"Mia","Ben","Lia","Tom"}[seats.Count],true));
        phase = "roll";
        since = DateTime.UtcNow;
    }

    private void Step(string action)
    {
        var p = seats[Active];
        if (action == "offer" && p.Cash < Cost) return;
        revision++;
        since = DateTime.UtcNow;
        if (action == "roll")
        {
            die = RandomNumberGenerator.GetInt32(1,7);
            p.Pos += die;
            if (p.Pos >= 32) { p.Pos -= 32; p.Cash += 900; Note($"{p.Name} erhält 900 € Rundenbonus."); }
            int hotel = Plot;
            var target = owner[hotel];
            Note($"{p.Name} würfelt {die} und erreicht {names[hotel]}.");
            if (target >= 0 && target != Active)
            {
                var fee = Math.Min(p.Cash, stars[hotel] * (p.Pos % 4 == 3 ? 360 : 220));
                p.Cash -= fee;
                seats[target].Cash += fee;
                Note($"{p.Name} zahlt {fee} € an {seats[target].Name}.");
            }
            else if (stars[hotel] < 4 && p.Cash >= Cost) { phase = "offer"; return; }
        }
        if (action == "offer")
        {
            p.Cash -= Cost;
            owner[Plot] = Active;
            stars[Plot]++;
            Note($"{p.Name} investiert in {names[Plot]} · {stars[Plot]} ★");
        }
        turn++;
        phase = turn >= 16 * seats.Count ? "end" : "roll";
    }
}
