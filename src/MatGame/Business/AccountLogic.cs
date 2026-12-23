using System.Security.Cryptography;
using System.Text.RegularExpressions;
using MatGame.Data;
using MatGame.Sdk;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace MatGame.Business;

/// <summary>A row of the account list of the administration. <see cref="Linked"/>: MatIdentity, <see cref="Cloud"/>: MatCloud.</summary>
public sealed record AccountRow(long Id, string LoginName, string DisplayName, bool IsAdmin, bool IsActive, bool IsGuest, bool Linked, bool Cloud, int Devices, DateTime? LastLoginDate,
    DateTime CreateDate);

/// <summary>A MatCloud account as its sign-in in the browser named it (MatCloud's AccountInfo: the id stays, the user name may be renamed).</summary>
public sealed record CloudPerson(long UserId, string UserName, string DisplayName);

/// <summary>What a sign-in with MatCloud did.</summary>
public enum CloudSignInKind
{
    /// <summary>The account connected to the MatCloud account is signed in.</summary>
    SignedIn,

    /// <summary>A new account was made: the player picks the name for the games next.</summary>
    Created,

    /// <summary>The signed-in account (or guest) is connected to the MatCloud account now.</summary>
    Connected,

    /// <summary>An account with the same login name exists: its password proves it is the same person, then it is connected (<see cref="AccountLogic.ConnectCloudAsync"/>).</summary>
    NeedsPassword,
}

/// <summary>The answer of <see cref="AccountLogic.CloudSignInAsync"/>: the account to sign in (not for <see cref="CloudSignInKind.NeedsPassword"/>) or the login name to ask the password of.</summary>
public sealed record CloudSignInResult(CloudSignInKind Kind, Account? Account, string? LoginName = null);

/// <summary>What the administration may change of an account.</summary>
public sealed record AccountInput(long? Id, string? DisplayName, string? LoginName, string? Password, bool IsAdmin, bool IsActive);

/// <summary>
/// Accounts: registration, sign-in, guests and their upgrade, the profile, and the administration of accounts. The first account of a master becomes its
/// administrator. Names are checked here (German messages at the field).
/// </summary>
public static partial class AccountLogic
{
    public const int PasswordMinLength = 8;

    private static readonly PasswordHasher<Account> Hasher = new();

    [GeneratedRegex("^[a-zA-Z0-9._-]{3,40}$")]
    private static partial Regex LoginRegex();

    private static IQueryable<Account> Alive(AppDbContext db) => db.Accounts.Where(a => a.UpdateState != UpdateState.Deleted);

    public static GameAccount ToGameAccount(Account a) => new(a.Id, a.DisplayName, a.IsAdmin, a.IsGuest);

    public static async Task<bool> HasAnyAsync(AppDbContext db, CancellationToken ct = default) => await Alive(db).AnyAsync(a => !a.IsGuest, ct);

    /// <summary>Registration is open when the setting says so, and always for the first account (it becomes the administrator).</summary>
    public static async Task<bool> CanRegisterAsync(AppDbContext db, CancellationToken ct = default)
        => !await HasAnyAsync(db, ct) || (await SettingLogic.GetAsync(db, ct)).RegistrationOpen;

    public static async Task<Account?> FindActiveAsync(AppDbContext db, long id, CancellationToken ct = default)
        => await Alive(db).AsNoTracking().FirstOrDefaultAsync(a => a.Id == id && a.IsActive, ct);

    public static async Task<Account> RegisterAsync(AppDbContext db, string? displayName, string? loginName, string? password, CancellationToken ct = default)
    {
        if (!await CanRegisterAsync(db, ct))
        {
            throw new BusinessException("Neue Konten legt hier nur die Administration an.");
        }

        var first = !await HasAnyAsync(db, ct);
        var account = new Account
        {
            DisplayName = CheckDisplayName(displayName),
            LoginName = await CheckLoginNameAsync(db, loginName, null, ct),
            IsAdmin = first,
            LastLoginDate = DateTime.UtcNow,
        };
        account.PasswordHash = Hasher.HashPassword(account, CheckPassword(password, "Password"));
        db.ActingAs(null);
        db.Accounts.Add(account);
        await db.SaveChangesAsync(ct);
        return account;
    }

    public static async Task<Account?> SignInAsync(AppDbContext db, string? loginName, string? password, CancellationToken ct = default)
    {
        var login = loginName?.Trim().ToLowerInvariant() ?? string.Empty;
        if (login.Length == 0 || string.IsNullOrEmpty(password))
        {
            return null;
        }

        var account = await Alive(db).FirstOrDefaultAsync(a => a.LoginName == login && !a.IsGuest, ct);
        if (account is null || !account.IsActive || account.PasswordHash.Length == 0)
        {
            return null;
        }

        var check = Hasher.VerifyHashedPassword(account, account.PasswordHash, password);
        if (check == PasswordVerificationResult.Failed)
        {
            return null;
        }

        if (check == PasswordVerificationResult.SuccessRehashNeeded)
        {
            account.PasswordHash = Hasher.HashPassword(account, password);
        }

        account.LastLoginDate = DateTime.UtcNow;
        db.ActingAs(account.Id);
        await db.SaveChangesAsync(ct);
        return account;
    }

    /// <summary>A guest account (when the master allows guests): the chosen name, a generated login name, no password.</summary>
    public static async Task<Account> CreateGuestAsync(AppDbContext db, string? name, CancellationToken ct = default)
    {
        if (!(await SettingLogic.GetAsync(db, ct)).GuestsAllowed)
        {
            throw new BusinessException("Auf diesem Server kann man nicht als Gast spielen. Bitte anmelden.");
        }

        var display = name?.Trim() ?? string.Empty;
        if (display.Length is < 2 or > 24)
        {
            throw new BusinessException("Der Name braucht 2 bis 24 Zeichen.", "Name");
        }

        var account = new Account
        {
            DisplayName = display,
            LoginName = "gast-" + Convert.ToHexString(RandomNumberGenerator.GetBytes(6)).ToLowerInvariant(),
            IsGuest = true,
            LastLoginDate = DateTime.UtcNow,
        };
        db.ActingAs(null);
        db.Accounts.Add(account);
        await db.SaveChangesAsync(ct);
        return account;
    }

    /// <summary>The guest becomes a full account (same id: everything the games keep stays with it).</summary>
    public static async Task<Account> UpgradeAsync(AppDbContext db, Actor actor, string? displayName, string? loginName, string? password, CancellationToken ct = default)
    {
        Guard.SignedIn(actor);
        var account = await Alive(db).FirstOrDefaultAsync(a => a.Id == actor.AccountId, ct) ?? throw new AccessDeniedException("Bitte zuerst anmelden.");
        if (!account.IsGuest)
        {
            throw new BusinessException("Das ist schon ein richtiges Konto.");
        }

        account.DisplayName = CheckDisplayName(displayName);
        account.LoginName = await CheckLoginNameAsync(db, loginName, account.Id, ct);
        account.PasswordHash = Hasher.HashPassword(account, CheckPassword(password, "Password"));
        account.IsGuest = false;
        db.ActingAs(account.Id);
        await db.SaveChangesAsync(ct);
        return account;
    }

    public static async Task<Account> UpdateProfileAsync(AppDbContext db, Actor actor, string? displayName, CancellationToken ct = default)
    {
        Guard.SignedIn(actor);
        var account = await Alive(db).FirstOrDefaultAsync(a => a.Id == actor.AccountId, ct) ?? throw new AccessDeniedException("Bitte zuerst anmelden.");
        var max = account.IsGuest ? 24 : 60;
        var name = displayName?.Trim() ?? string.Empty;
        if (name.Length < 2 || name.Length > max)
        {
            throw new BusinessException($"Der Name braucht 2 bis {max} Zeichen.", "DisplayName");
        }

        account.DisplayName = name;
        db.ActingAs(account.Id);
        await db.SaveChangesAsync(ct);
        return account;
    }

    public static async Task ChangePasswordAsync(AppDbContext db, Actor actor, string? currentPassword, string? newPassword, CancellationToken ct = default)
    {
        Guard.SignedIn(actor);
        var account = await Alive(db).FirstOrDefaultAsync(a => a.Id == actor.AccountId, ct) ?? throw new AccessDeniedException("Bitte zuerst anmelden.");
        if (account.IsGuest)
        {
            throw new BusinessException("Ein Gast hat kein Passwort. Mach zuerst ein Konto daraus.");
        }

        if (account.PasswordHash.Length > 0 && Hasher.VerifyHashedPassword(account, account.PasswordHash, currentPassword ?? string.Empty) == PasswordVerificationResult.Failed)
        {
            throw new BusinessException("Das bisherige Passwort stimmt nicht.", "CurrentPassword");
        }

        account.PasswordHash = Hasher.HashPassword(account, CheckPassword(newPassword, "NewPassword"));
        db.ActingAs(account.Id);
        await db.SaveChangesAsync(ct);
    }

    // ---------------------------------------------------------------- administration

    public static async Task<PagedResult<AccountRow>> ListAsync(AppDbContext db, Actor actor, ListRequest request, CancellationToken ct = default)
    {
        Guard.Admin(actor);
        var all = Alive(db);
        var query = all;
        if (!string.IsNullOrWhiteSpace(request.Search))
        {
            var s = request.Search.Trim().ToLower();
            query = query.Where(a => a.DisplayName.ToLower().Contains(s) || a.LoginName.Contains(s));
        }

        query = request.Filter("kind") switch
        {
            "admin" => query.Where(a => a.IsAdmin),
            "player" => query.Where(a => !a.IsAdmin && !a.IsGuest),
            "guest" => query.Where(a => a.IsGuest),
            _ => query,
        };
        query = request.Filter("status") switch
        {
            "active" => query.Where(a => a.IsActive),
            "disabled" => query.Where(a => !a.IsActive),
            _ => query,
        };

        var matching = await query.CountAsync(ct);
        var total = await all.CountAsync(ct);
        query = request.Sort switch
        {
            "login" => query.SortBy(a => a.LastLoginDate, !request.Descending),
            "created" => query.SortBy(a => a.CreateDate, !request.Descending),
            _ => query.SortBy(a => a.DisplayName, request.Descending),
        };

        var items = await query.Page(request)
            .Select(a => new AccountRow(a.Id, a.LoginName, a.DisplayName, a.IsAdmin, a.IsActive, a.IsGuest, a.IdentitySubject != null, a.CloudUserId != null,
                db.Devices.Count(d => d.AccountId == a.Id), a.LastLoginDate, a.CreateDate))
            .ToListAsync(ct);
        return new PagedResult<AccountRow>(items, matching, total);
    }

    public static async Task<Account?> GetAsync(AppDbContext db, Actor actor, long id, CancellationToken ct = default)
    {
        Guard.AdminOrSelf(actor, id);
        return await Alive(db).AsNoTracking().FirstOrDefaultAsync(a => a.Id == id, ct);
    }

    public static async Task<long> SaveAsync(AppDbContext db, Actor actor, AccountInput input, CancellationToken ct = default)
    {
        Guard.Admin(actor);
        Account account;
        if (input.Id is { } id)
        {
            account = await Alive(db).FirstOrDefaultAsync(a => a.Id == id, ct) ?? throw new BusinessException("Dieses Konto gibt es nicht mehr.");
        }
        else
        {
            account = new Account();
            db.Accounts.Add(account);
        }

        account.DisplayName = CheckDisplayName(input.DisplayName);
        if (!account.IsGuest || input.Id is null)
        {
            account.LoginName = await CheckLoginNameAsync(db, input.LoginName, input.Id, ct);
        }

        if (input.Id is null || !string.IsNullOrEmpty(input.Password))
        {
            account.PasswordHash = Hasher.HashPassword(account, CheckPassword(input.Password, "Password"));
        }

        if (input.Id == actor.AccountId && (!input.IsAdmin || !input.IsActive))
        {
            throw new BusinessException("Das eigene Konto kann sich nicht selbst die Administration nehmen oder sperren.", input.IsAdmin ? "IsActive" : "IsAdmin");
        }

        account.IsAdmin = input.IsAdmin && !account.IsGuest;
        account.IsActive = input.IsActive;
        db.ActingAs(actor.AuditId);
        await db.SaveChangesAsync(ct);
        return account.Id;
    }

    /// <summary>Marks the account deleted, signs out its devices; the games are told by the caller (<see cref="Web.GameHost"/>).</summary>
    public static async Task DeleteAsync(AppDbContext db, Actor actor, long id, CancellationToken ct = default)
    {
        Guard.Admin(actor);
        if (id == actor.AccountId)
        {
            throw new BusinessException("Das eigene Konto lässt sich hier nicht löschen.");
        }

        await RemoveAsync(db, actor, id, ct);
    }

    /// <summary>
    /// The player deletes the own account or guest, in the profile or in a game (the App Store wants it inside the app). An administrator is deleted by another one, so a
    /// master never loses its last. The games are told by the caller.
    /// </summary>
    public static async Task DeleteOwnAsync(AppDbContext db, Actor actor, CancellationToken ct = default)
    {
        Guard.SignedIn(actor);
        if (actor.IsAdmin)
        {
            throw new BusinessException("Ein Administrator kann sein Konto nicht selbst löschen. Das macht ein anderer Administrator.");
        }

        await RemoveAsync(db, actor, actor.AccountId, ct);
    }

    private static async Task RemoveAsync(AppDbContext db, Actor actor, long id, CancellationToken ct)
    {
        var account = await Alive(db).FirstOrDefaultAsync(a => a.Id == id, ct) ?? throw new BusinessException("Dieses Konto gibt es nicht mehr.");
        account.UpdateState = UpdateState.Deleted;
        account.DisplayName = "Gelöscht";
        account.PasswordHash = string.Empty;
        account.IsActive = false;
        account.LoginName = $"deleted-{account.Id}-{account.LoginName}";
        if (account.LoginName.Length > 60)
        {
            account.LoginName = account.LoginName[..60];
        }

        account.IdentitySubject = null;
        account.CloudUserId = null;
        account.CloudUserName = null;
        db.Devices.RemoveRange(db.Devices.Where(d => d.AccountId == id));
        db.ActingAs(actor.AuditId);
        await db.SaveChangesAsync(ct);
    }

    // ---------------------------------------------------------------- for the plugins and MatIdentity

    public static async Task<IReadOnlyDictionary<long, GameAccount>> FindManyAsync(AppDbContext db, IEnumerable<long> ids, CancellationToken ct = default)
    {
        var list = ids.Distinct().ToList();
        return await Alive(db).AsNoTracking().Where(a => list.Contains(a.Id)).ToDictionaryAsync(a => a.Id, ToGameAccount, ct);
    }

    /// <summary>An account of an old stand-alone server: the existing one with the login name, or a new one with the old hash.</summary>
    public static async Task<long> ImportAsync(AppDbContext db, ImportedAccount input, CancellationToken ct = default)
    {
        var login = input.LoginName.Trim().ToLowerInvariant();
        var existing = await Alive(db).FirstOrDefaultAsync(a => a.LoginName == login, ct);
        if (existing is not null)
        {
            return existing.Id;
        }

        var first = !await HasAnyAsync(db, ct);
        var account = new Account
        {
            LoginName = login.Length > 60 ? login[..60] : login,
            DisplayName = string.IsNullOrWhiteSpace(input.DisplayName) ? login : input.DisplayName.Trim(),
            PasswordHash = input.PasswordHash,
            IsAdmin = input.IsAdmin || first,
            IsActive = input.IsActive,
            LastLoginDate = input.LastLoginDate,
        };
        db.ActingAs(null);
        db.Accounts.Add(account);
        await db.SaveChangesAsync(ct);
        return account.Id;
    }

    /// <summary>
    /// The sign-in through MatIdentity: the account linked to <paramref name="subject"/>, else a new one. An unlinked local account with the same login name is
    /// never linked by the name alone: the answer is (null, its id) and the caller asks for its password first (MatIdentityPendingLink).
    /// </summary>
    public static async Task<(Account? Account, long? LinkAccountId)> IdentitySignInAsync(AppDbContext db, string subject, string? name, string? preferredUserName, string? role,
        CancellationToken ct = default)
    {
        var account = await Alive(db).FirstOrDefaultAsync(a => a.IdentitySubject == subject, ct);
        if (account is null)
        {
            var login = Clean(preferredUserName) ?? Clean(name) ?? ("id-" + subject);
            var match = await Alive(db).FirstOrDefaultAsync(a => a.LoginName == login && !a.IsGuest, ct);
            if (match is not null)
            {
                return (null, match.Id);
            }

            account = new Account { LoginName = login, DisplayName = name?.Trim() is { Length: >= 2 } n ? (n.Length > 60 ? n[..60] : n) : login, IdentitySubject = subject };
            account.IsAdmin = !await HasAnyAsync(db, ct);
            db.Accounts.Add(account);
        }

        if (!account.IsActive)
        {
            return (null, null);
        }

        if (role is not null)
        {
            account.IsAdmin = string.Equals(role, "admin", StringComparison.OrdinalIgnoreCase);
        }

        account.LastLoginDate = DateTime.UtcNow;
        db.ActingAs(null);
        await db.SaveChangesAsync(ct);
        return (account, null);

        static string? Clean(string? value)
        {
            var text = value?.Trim().ToLowerInvariant().Replace(' ', '.');
            return text is not null && LoginRegex().IsMatch(text) ? text : null;
        }
    }

    /// <summary>Links the local account (whose password was just checked) to the MatIdentity person.</summary>
    public static async Task LinkIdentityAsync(AppDbContext db, long accountId, string subject, CancellationToken ct = default)
    {
        var account = await Alive(db).FirstOrDefaultAsync(a => a.Id == accountId, ct);
        if (account is null || await Alive(db).AnyAsync(a => a.IdentitySubject == subject && a.Id != accountId, ct))
        {
            return;
        }

        account.IdentitySubject = subject;
        db.ActingAs(accountId);
        await db.SaveChangesAsync(ct);
    }

    // ---------------------------------------------------------------- MatCloud

    /// <summary>
    /// The sign-in with a MatCloud account (its sign-in in the browser was confirmed). <paramref name="actor"/> is the account that started it, if any: then the
    /// MatCloud account is connected to it (a guest becomes a full account, same id). Otherwise the connected account signs in, or a new one is made (when
    /// registration is open; the first account becomes the administrator). An account with the same login name is never connected by the name alone: the
    /// answer is <see cref="CloudSignInKind.NeedsPassword"/> and the caller asks for its password first.
    /// </summary>
    public static async Task<CloudSignInResult> CloudSignInAsync(AppDbContext db, Actor actor, CloudPerson person, CancellationToken ct = default)
    {
        var connected = await Alive(db).FirstOrDefaultAsync(a => a.CloudUserId == person.UserId, ct);
        if (actor.IsSignedIn)
        {
            var account = await Alive(db).FirstOrDefaultAsync(a => a.Id == actor.AccountId && a.IsActive, ct) ?? throw new AccessDeniedException("Bitte zuerst anmelden.");
            if (connected is not null && connected.Id != account.Id)
            {
                throw new BusinessException("Dieses MatCloud-Konto ist schon mit einem anderen Spielerkonto verbunden.");
            }

            if (account.IsGuest)
            {
                account.LoginName = await FreeLoginNameAsync(db, person.UserName, ct);
                account.IsGuest = false;
            }

            Connect(account, person);
            db.ActingAs(account.Id);
            await db.SaveChangesAsync(ct);
            return new CloudSignInResult(CloudSignInKind.Connected, account);
        }

        if (connected is not null)
        {
            if (!connected.IsActive)
            {
                throw new BusinessException("Dieses Konto ist gesperrt.");
            }

            connected.CloudUserName = Clip(person.UserName, 100);
            connected.LastLoginDate = DateTime.UtcNow;
            db.ActingAs(connected.Id);
            await db.SaveChangesAsync(ct);
            return new CloudSignInResult(CloudSignInKind.SignedIn, connected);
        }

        var login = CleanLogin(person.UserName);
        var namesake = login is null ? null : await Alive(db).AsNoTracking()
            .FirstOrDefaultAsync(a => a.LoginName == login && !a.IsGuest && a.CloudUserId == null && a.PasswordHash != string.Empty, ct);
        if (namesake is not null)
        {
            return new CloudSignInResult(CloudSignInKind.NeedsPassword, null, namesake.LoginName);
        }

        if (!await CanRegisterAsync(db, ct))
        {
            throw new BusinessException("Neue Konten legt hier nur die Administration an. Wer schon ein Konto hat, verbindet es im Profil mit MatCloud.");
        }

        var display = person.DisplayName.Trim() is { Length: >= 2 } d ? d : person.UserName.Trim();
        var created = new Account
        {
            LoginName = await FreeLoginNameAsync(db, person.UserName, ct),
            DisplayName = display.Length < 2 ? "Spieler" : Clip(display, 60),
            IsAdmin = !await HasAnyAsync(db, ct),
            LastLoginDate = DateTime.UtcNow,
        };
        Connect(created, person);
        db.ActingAs(null);
        db.Accounts.Add(created);
        await db.SaveChangesAsync(ct);
        return new CloudSignInResult(CloudSignInKind.Created, created);
    }

    /// <summary>Connects the account (whose password was just checked) to the MatCloud account, unless another account has it already.</summary>
    public static async Task ConnectCloudAsync(AppDbContext db, long accountId, CloudPerson person, CancellationToken ct = default)
    {
        var account = await Alive(db).FirstOrDefaultAsync(a => a.Id == accountId, ct);
        if (account is null || await Alive(db).AnyAsync(a => a.CloudUserId == person.UserId && a.Id != accountId, ct))
        {
            return;
        }

        Connect(account, person);
        db.ActingAs(accountId);
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Disconnects the account from MatCloud. Only with a password (or MatIdentity) left to sign in with.</summary>
    public static async Task DisconnectCloudAsync(AppDbContext db, Actor actor, CancellationToken ct = default)
    {
        Guard.SignedIn(actor);
        var account = await Alive(db).FirstOrDefaultAsync(a => a.Id == actor.AccountId, ct) ?? throw new AccessDeniedException("Bitte zuerst anmelden.");
        if (account.CloudUserId is null)
        {
            return;
        }

        if (account.PasswordHash.Length == 0 && account.IdentitySubject is null)
        {
            throw new BusinessException("Ohne MatCloud kannst du dich sonst nicht mehr anmelden. Leg zuerst ein Passwort fest.");
        }

        account.CloudUserId = null;
        account.CloudUserName = null;
        db.ActingAs(account.Id);
        await db.SaveChangesAsync(ct);
    }

    private static void Connect(Account account, CloudPerson person)
    {
        account.CloudUserId = person.UserId;
        account.CloudUserName = Clip(person.UserName, 100);
        account.LastLoginDate = DateTime.UtcNow;
    }

    /// <summary>A free login name from the MatCloud user name: the name itself, else with a number ("anna2"), else "cloud-&lt;id&gt;".</summary>
    private static async Task<string> FreeLoginNameAsync(AppDbContext db, string userName, CancellationToken ct)
    {
        var stem = CleanLogin(userName) ?? "spieler";
        if (stem.StartsWith("gast-", StringComparison.Ordinal) || stem.StartsWith("deleted-", StringComparison.Ordinal))
        {
            stem = "mc-" + stem;
        }

        stem = Clip(stem, 36);
        var taken = await db.Accounts.Where(a => a.LoginName.StartsWith(stem)).Select(a => a.LoginName).ToListAsync(ct);
        if (!taken.Contains(stem))
        {
            return stem;
        }

        for (var i = 2; i < 1000; i++)
        {
            if (!taken.Contains(stem + i.ToString(System.Globalization.CultureInfo.InvariantCulture)))
            {
                return stem + i.ToString(System.Globalization.CultureInfo.InvariantCulture);
            }
        }

        return "cloud-" + Convert.ToHexString(RandomNumberGenerator.GetBytes(6)).ToLowerInvariant();
    }

    private static string? CleanLogin(string? value)
    {
        var text = value?.Trim().ToLowerInvariant().Replace(' ', '.');
        return text is not null && LoginRegex().IsMatch(text) ? text : null;
    }

    private static string Clip(string value, int max) => value.Length > max ? value[..max] : value;

    // ---------------------------------------------------------------- rules

    private static string CheckDisplayName(string? value)
    {
        var name = value?.Trim() ?? string.Empty;
        if (name.Length is < 2 or > 60)
        {
            throw new BusinessException("Der Name braucht 2 bis 60 Zeichen.", "DisplayName");
        }

        return name;
    }

    private static async Task<string> CheckLoginNameAsync(AppDbContext db, string? value, long? id, CancellationToken ct)
    {
        var login = value?.Trim().ToLowerInvariant() ?? string.Empty;
        if (!LoginRegex().IsMatch(login))
        {
            throw new BusinessException("Der Anmeldename braucht 3 bis 40 Zeichen: Buchstaben, Ziffern, Punkt, Strich.", "LoginName");
        }

        if (login.StartsWith("gast-", StringComparison.Ordinal) || login.StartsWith("deleted-", StringComparison.Ordinal))
        {
            throw new BusinessException("Dieser Anmeldename ist reserviert.", "LoginName");
        }

        if (await db.Accounts.AnyAsync(a => a.LoginName == login && a.Id != id, ct))
        {
            throw new BusinessException("Diesen Anmeldenamen gibt es schon.", "LoginName");
        }

        return login;
    }

    private static string CheckPassword(string? value, string field)
    {
        if (string.IsNullOrEmpty(value) || value.Length < PasswordMinLength)
        {
            throw new BusinessException($"Das Passwort braucht mindestens {PasswordMinLength} Zeichen.", field);
        }

        return value;
    }
}
