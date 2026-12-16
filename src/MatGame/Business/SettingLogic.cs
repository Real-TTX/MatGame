using MatGame.Data;
using Microsoft.EntityFrameworkCore;

namespace MatGame.Business;

/// <summary>
/// The settings of the master (name, registration, guests, a new address, the MatCloud its players sign in with: <see cref="MatCloud"/> null = no sign-in with
/// MatCloud; unset it is <see cref="DefaultMatCloud"/>).
/// </summary>
public sealed record ServerSettings(string Name, bool RegistrationOpen, bool GuestsAllowed, string? MovedTo, string? MatCloud = ServerSettings.DefaultMatCloud)
{
    public const string DefaultMatCloud = "https://matcloud.info";

    public static readonly ServerSettings Default = new("MatGame", true, true, null);
}

public static class SettingLogic
{
    private const string NameKey = "ServerName";
    private const string RegistrationKey = "RegistrationOpen";
    private const string GuestsKey = "GuestsAllowed";
    private const string MovedKey = "MovedTo";
    private const string CloudKey = "MatCloud";

    /// <summary>Anyone may read them (the discovery and the portal show them).</summary>
    public static async Task<ServerSettings> GetAsync(AppDbContext db, CancellationToken ct = default)
    {
        var values = await db.Settings.AsNoTracking().ToDictionaryAsync(s => s.Key, s => s.Value, ct);
        var d = ServerSettings.Default;
        return new ServerSettings(
            values.TryGetValue(NameKey, out var name) && !string.IsNullOrWhiteSpace(name) ? name : d.Name,
            values.TryGetValue(RegistrationKey, out var reg) ? reg == "1" : d.RegistrationOpen,
            values.TryGetValue(GuestsKey, out var guests) ? guests == "1" : d.GuestsAllowed,
            values.TryGetValue(MovedKey, out var moved) && !string.IsNullOrWhiteSpace(moved) ? moved : null,
            values.TryGetValue(CloudKey, out var cloud) ? (string.IsNullOrWhiteSpace(cloud) ? null : cloud) : d.MatCloud);
    }

    public static async Task SaveAsync(AppDbContext db, Actor actor, ServerSettings input, CancellationToken ct = default)
    {
        Guard.Admin(actor);
        var name = input.Name?.Trim() ?? string.Empty;
        if (name.Length is < 2 or > 60)
        {
            throw new BusinessException("Der Name braucht 2 bis 60 Zeichen.", "Name");
        }

        var moved = Address(input.MovedTo, "MovedTo");
        var cloud = Address(input.MatCloud, "MatCloud");

        db.ActingAs(actor.AuditId);
        await SetAsync(db, NameKey, name, ct);
        await SetAsync(db, RegistrationKey, input.RegistrationOpen ? "1" : "0", ct);
        await SetAsync(db, GuestsKey, input.GuestsAllowed ? "1" : "0", ct);
        await SetAsync(db, MovedKey, moved ?? string.Empty, ct);
        await SetAsync(db, CloudKey, cloud ?? string.Empty, ct);
        await db.SaveChangesAsync(ct);
    }

    /// <summary>An empty value is null; anything else must be a whole http(s) address (without the slash at the end).</summary>
    private static string? Address(string? value, string field)
    {
        var address = string.IsNullOrWhiteSpace(value) ? null : value.Trim().TrimEnd('/');
        if (address is not null && (!Uri.TryCreate(address, UriKind.Absolute, out var uri) || (uri.Scheme != "https" && uri.Scheme != "http")))
        {
            throw new BusinessException("Eine vollständige Adresse mit https://.", field);
        }

        return address;
    }

    /// <summary>Changes single values (the platform API's configure): registration and guests.</summary>
    public static async Task SetFlagsAsync(AppDbContext db, Actor actor, bool? registrationOpen, bool? guestsAllowed, CancellationToken ct = default)
    {
        Guard.Admin(actor);
        db.ActingAs(actor.AuditId);
        if (registrationOpen is { } r)
        {
            await SetAsync(db, RegistrationKey, r ? "1" : "0", ct);
        }

        if (guestsAllowed is { } g)
        {
            await SetAsync(db, GuestsKey, g ? "1" : "0", ct);
        }

        await db.SaveChangesAsync(ct);
    }

    private static async Task SetAsync(AppDbContext db, string key, string value, CancellationToken ct)
    {
        var setting = await db.Settings.FirstOrDefaultAsync(s => s.Key == key, ct);
        if (setting is null)
        {
            db.Settings.Add(new Setting { Key = key, Value = value });
        }
        else if (setting.Value != value)
        {
            setting.Value = value;
        }
    }
}
