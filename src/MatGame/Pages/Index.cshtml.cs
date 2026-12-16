using MatGame.Business;
using MatGame.Data;
using MatGame.Sdk;
using MatGame.Sdk.Web;
using MatGame.Web;

namespace MatGame.Pages;

/// <summary>A game card of the portal. <see cref="Accent"/> is a #rrggbb colour, <see cref="OnAccent"/> the text colour that reads on it.</summary>
public sealed record PortalGame(string Id, string Name, string Tagline, string Path, string Accent, string? Cover, string? Icon, bool IsEnabled, GameStats Stats, GameProfile? Profile)
{
    public string OnAccent => PortalColors.On(Accent);

    /// <summary>"3 online · 1 Partie".</summary>
    public string StatsText => $"{Stats.PlayersOnline} online · {Stats.RunningMatches} {(Stats.RunningMatches == 1 ? "Partie" : "Partien")}";
}

/// <summary>A game in the spotlight of the portal, with the line above its name.</summary>
public sealed record SpotlightGame(PortalGame Game, string Eyebrow);

/// <summary>The colours of the portal's game accents.</summary>
public static class PortalColors
{
    public const string Fallback = "#7c3aed";

    /// <summary>The accent if it is a #rrggbb colour, else the portal's violet.</summary>
    public static string Accent(string? color) => Ui.IsColor(color) ? color! : Fallback;

    /// <summary>Dark text on light accents, white text on dark ones.</summary>
    public static string On(string color)
    {
        var value = Convert.ToInt32(Accent(color)[1..], 16);
        var light = 0.299 * (value >> 16) + 0.587 * ((value >> 8) & 255) + 0.114 * (value & 255);
        return light > 150 ? "#140b02" : "#ffffff";
    }
}

/// <summary>The portal: the games of this master, the sign-in (account or guest) and the profile.</summary>
public sealed class IndexModel(AppDbContext db, GameHost host) : HostPageModel(db)
{
    public ServerSettings Settings { get; private set; } = ServerSettings.Default;

    public IReadOnlyList<PortalGame> Games { get; private set; } = [];

    /// <summary>Up to four games for the carousel at the top: the ones with the most players first, the rest change every day.</summary>
    public IReadOnlyList<SpotlightGame> Spotlight { get; private set; } = [];

    public Data.Account? Account { get; private set; }

    public IReadOnlyList<DeviceRow> Devices { get; private set; } = [];

    public bool CanRegister { get; private set; }

    public bool FirstRun { get; private set; }

    public bool IdentityEnabled { get; private set; }

    public string? ReturnUrl { get; private set; }

    /// <summary>Which panel opens at once: "login", "register", "guest", "profile" (from the query), or null.</summary>
    public string? OpenPanel { get; private set; }

    public async Task OnGetAsync(string? returnUrl, string? login, string? profile, string? register)
    {
        Settings = await SettingLogic.GetAsync(Db);
        CanRegister = await AccountLogic.CanRegisterAsync(Db);
        FirstRun = !await AccountLogic.HasAnyAsync(Db);
        IdentityEnabled = HttpContext.RequestServices.GetService<MatPlatform.MatPlatformSettings>()?.IdentityEnabled == true;
        ReturnUrl = returnUrl is not null && returnUrl.StartsWith('/') && !returnUrl.StartsWith("//", StringComparison.Ordinal) ? returnUrl : null;

        var me = Me;
        Account = me.IsSignedIn ? await AccountLogic.FindActiveAsync(Db, me.AccountId) : null;
        var states = await host.StatesAsync(HttpContext.RequestAborted);
        var stats = await host.StatsAsync(HttpContext.RequestServices, HttpContext.RequestAborted);
        var profiles = Account is null ? null : await host.ProfilesAsync(HttpContext.RequestServices, Account.Id, HttpContext.RequestAborted);
        Games = host.Games.Select(g => new PortalGame(g.Id, g.Info.Name, g.Info.Tagline, g.Environment.BasePath + "/", PortalColors.Accent(g.Info.Accent),
            GameHost.Asset(g, g.Info.Cover), GameHost.Asset(g, g.Info.Icon), states[g.Id].IsEnabled, stats[g.Id], profiles?.GetValueOrDefault(g.Id))).ToList();
        Spotlight = ChooseSpotlight(Games, DateTime.UtcNow);
        if (Account is not null)
        {
            Devices = await DeviceLogic.ListOwnAsync(Db, me);
        }

        ViewData["ServerName"] = Settings.Name;
        OpenPanel = Account is null
            ? (register is not null || FirstRun ? "register" : login is not null || ReturnUrl is not null ? "login" : null)
            : (profile is not null ? "profile" : null);
    }

    /// <summary>The spotlight: switched-on games, the busiest first; when nobody plays, the order of the host shifted by the day of the year.</summary>
    public static IReadOnlyList<SpotlightGame> ChooseSpotlight(IReadOnlyList<PortalGame> games, DateTime now)
    {
        var enabled = games.Where(g => g.IsEnabled).ToList();
        if (enabled.Count == 0)
        {
            return [];
        }

        var shift = now.DayOfYear % enabled.Count;
        return enabled
            .Select((game, index) => (game, order: (index - shift + enabled.Count) % enabled.Count))
            .OrderByDescending(x => x.game.Stats.PlayersOnline)
            .ThenByDescending(x => x.game.Stats.RunningMatches)
            .ThenBy(x => x.order)
            .Take(4)
            .Select(x => new SpotlightGame(x.game, x.game.Stats.PlayersOnline switch
            {
                0 => "Empfohlen",
                1 => "1 spielt gerade",
                var n => $"{n} spielen gerade",
            }))
            .ToList();
    }
}
