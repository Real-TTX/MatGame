using MatGame.Business;
using MatGame.Pages;
using MatGame.Sdk;
using MatGame.Tests.SampleGame;
using MatGame.Web;

namespace MatGame.Tests;

/// <summary>Rules without the host: versions, the client header, codes and tokens, the choice of games.</summary>
public sealed class RulesTests
{
    [Theory]
    [InlineData("1.4.12-20261118", "1.4.0", true)]
    [InlineData("1.4.0-20261118", "1.4.12", false)]
    [InlineData("2.0.0-20261118", "1.9", true)]
    [InlineData("0.9.3-20261118", "1.0", false)]
    [InlineData("nightly-42-20261118", "9.0", true)]
    [InlineData("local-20261118", "9.0", true)]
    [InlineData("1.0.0", null, true)]
    [InlineData(null, "1.0", false)]
    public void Versions_compare_like_the_family_writes_them(string? version, string? minimum, bool ok)
        => Assert.Equal(ok, GameVersion.AtLeast(version, minimum));

    [Fact]
    public void The_client_header_names_game_version_and_platform()
    {
        Assert.Equal(("bunnywarfare", "1.4.0", "windows"), MatGameProtocol.ParseClient("bunnywarfare/1.4.0 (windows)"));
        Assert.Equal(("kingbee", null, null), MatGameProtocol.ParseClient("kingbee"));
        Assert.Equal(((string?)null, (string?)null, (string?)null), MatGameProtocol.ParseClient(" "));
    }

    [Fact]
    public void Codes_have_eight_letters_without_look_alikes_and_are_read_loosely()
    {
        for (var i = 0; i < 200; i++)
        {
            var code = DeviceLogic.NewCode();
            Assert.Matches("^[A-HJ-NP-Z2-9]{4}-[A-HJ-NP-Z2-9]{4}$", code);
        }

        Assert.Equal("ABCD-EFGH", DeviceLogic.NormalizeCode(" abcd efgh "));
        Assert.Null(DeviceLogic.NormalizeCode("ABC"));
    }

    [Fact]
    public void Tokens_are_random_and_only_their_hash_is_kept()
    {
        var a = DeviceLogic.NewToken();
        var b = DeviceLogic.NewToken();
        Assert.NotEqual(a, b);
        Assert.Equal(43, a.Length);
        Assert.Equal(64, DeviceLogic.Hash(a).Length);
        Assert.Equal(DeviceLogic.Hash(a), DeviceLogic.Hash(a));
        Assert.NotEqual(DeviceLogic.Hash(a), DeviceLogic.Hash(b));
    }

    [Fact]
    public void A_token_expires_after_half_a_year_without_use()
    {
        var now = new DateTime(2026, 11, 18, 12, 0, 0, DateTimeKind.Utc);
        Assert.False(DeviceLogic.IsExpired(now.AddDays(-179), now));
        Assert.True(DeviceLogic.IsExpired(now.AddDays(-181), now));
    }

    [Fact]
    public void MATGAME_GAMES_chooses_the_games()
    {
        IGameModule[] all = [new SampleModule()];
        Assert.Single(GameHost.Choose(all, null));
        Assert.Single(GameHost.Choose(all, "sample, other"));
        Assert.Empty(GameHost.Choose(all, "kingbee"));
    }

    [Fact]
    public void The_assets_of_a_game_live_below_its_path()
    {
        var game = new HostedGame(new SampleModule(), new GameEnvironment("", "", "/sample", false));
        Assert.Equal("/sample/img/cover.svg", GameHost.Asset(game, "img/cover.svg"));
        Assert.Equal("/elsewhere.png", GameHost.Asset(game, "/elsewhere.png"));
        Assert.Null(GameHost.Asset(game, null));
    }

    [Fact]
    public void The_permission_checks_refuse_what_is_not_allowed()
    {
        Assert.Throws<AccessDeniedException>(() => Guard.Admin(new Actor(5, "Hoppel", false)));
        Assert.Throws<AccessDeniedException>(() => Guard.SignedIn(Actor.Anonymous));
        Assert.Throws<AccessDeniedException>(() => Guard.AdminOrSelf(new Actor(5, "Hoppel", false), 6));
        Guard.AdminOrSelf(new Actor(5, "Hoppel", false), 5);
        Guard.Admin(Actor.System);
    }

    [Fact]
    public void The_spotlight_shows_the_busiest_games_first_and_otherwise_turns_daily()
    {
        static PortalGame Game(string id, int online, bool enabled = true) =>
            new(id, id, "", $"/{id}/", "#123456", null, null, enabled, new GameStats(online, 0), null);
        var games = new[] { Game("a", 0), Game("b", 0), Game("c", 3), Game("d", 0, enabled: false), Game("e", 1), Game("f", 0), Game("g", 0) };

        var day1 = IndexModel.ChooseSpotlight(games, new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        Assert.Equal(["c", "e", "b", "f"], day1.Select(s => s.Game.Id));
        Assert.Equal(["3 spielen gerade", "1 spielt gerade", "Empfohlen", "Empfohlen"], day1.Select(s => s.Eyebrow));

        var day2 = IndexModel.ChooseSpotlight(games, new DateTime(2026, 1, 2, 0, 0, 0, DateTimeKind.Utc));
        Assert.Equal(["c", "e", "f", "g"], day2.Select(s => s.Game.Id));
        Assert.Empty(IndexModel.ChooseSpotlight([Game("x", 5, enabled: false)], DateTime.UtcNow));
    }

    [Theory]
    [InlineData("#ff8a3d", "#140b02")]
    [InlineData("#126968", "#ffffff")]
    [InlineData("red", "#ffffff")]
    public void A_light_accent_gets_dark_text(string accent, string text) => Assert.Equal(text, PortalColors.On(accent));
}
