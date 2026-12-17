using Microsoft.EntityFrameworkCore;
using ModeSync.Api.Localization;
using ModeSync.Api.Sessions;
using ModeSync.Application;
using ModeSync.Domain.Users;
using ModeSync.Infrastructure.GeoIp;
using ModeSync.Infrastructure.Persistence;

namespace ModeSync.Api.Auth;

public sealed class AuthService(
    ModeSyncDbContext db,
    IConfiguration configuration,
    GoogleIdTokenValidator google,
    TokenIssuer tokens,
    CurrentUser currentUser,
    SecurityJournal journal,
    GeoIpLocator geo,
    IHttpContextAccessor http,
    TimeProvider time)
{
    /// <summary>Вхід через Google: знаходить користувача за способом входу, інакше за email, інакше створює.</summary>
    public async Task<TokenPair> SignInWithGoogleAsync(string? idToken, DeviceRequest? deviceRequest, CancellationToken ct) =>
        await SignInAsync(await google.ValidateAsync(idToken, ct), deviceRequest, ct);

    /// <summary>
    /// Лише Development з <c>DevSignIn:Enabled</c>: вхід за email без Google, для тестування з пристроїв у локальній мережі,
    /// де вхід через Google у браузері недоступний (Google приймає лише https або localhost).
    /// </summary>
    public Task<TokenPair> DevSignInAsync(string? email, DeviceRequest? deviceRequest, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(email) || !email.Contains('@', StringComparison.Ordinal))
        {
            throw Locations.LocationAccess.Invalid("email", "invalid");
        }

        var normalized = email.Trim().ToLowerInvariant();
        return SignInAsync(new GoogleAccount("dev:" + normalized, normalized, normalized.Split('@')[0], null), deviceRequest, ct);
    }

    private async Task<TokenPair> SignInAsync(GoogleAccount account, DeviceRequest? deviceRequest, CancellationToken ct)
    {
        var now = time.GetUtcNow();

        var identity = await db.UserIdentities.Include(i => i.User)
            .SingleOrDefaultAsync(i => i.Provider == IdentityProvider.Google && i.Subject == account.Subject, ct);
        if (identity is null)
        {
            // Email підтверджений Google, тож новий Google-акаунт з тим самим email — та сама людина.
            var user = await db.Users.SingleOrDefaultAsync(u => u.Email == account.Email, ct);
            var linked = user is not null;
            user ??= db.Users.Add(new User
            {
                Email = account.Email,
                DisplayName = account.Name,
                AvatarUrl = account.Picture,
                Language = LocalizationSetup.UiCulture(http.HttpContext!).TwoLetterISOLanguageName,
            }).Entity;

            identity = db.UserIdentities.Add(new UserIdentity
            {
                User = user,
                Provider = IdentityProvider.Google,
                Subject = account.Subject,
                CreatedAt = now,
            }).Entity;
            if (linked)
            {
                Event(user.Id, SecurityEventType.IdentityLinked, null, new { provider = "GOOGLE" });
            }
        }

        EnsureNotBlocked(identity.User, now);
        identity.Email = account.Email;
        identity.LastUsedAt = now;
        await BootstrapAdminAsync(identity.User, ct);

        var device = DeviceDetector.Detect(deviceRequest, http.HttpContext!.Request.Headers);
        var ip = SecurityJournal.RequestIp(http.HttpContext);
        var location = geo.Locate(ip);
        var newSignIn = await NewDeviceOrCityAsync(identity.User.Id, device, location, ct);
        var session = StartSession(identity.User.Id, device, now);
        Event(identity.User.Id, newSignIn is null ? SecurityEventType.SignIn : SecurityEventType.SignInNewDevice, session.Id,
            newSignIn is null ? null : new { New = newSignIn });
        var pair = tokens.Issue(identity.User, session);
        await db.SaveChangesAsync(ct);
        await journal.NotifyAsync(ct);
        return pair;
    }

    /// <summary>
    /// Вхід за посиланням відновлення: Google-акаунт прив'язується до користувача з посилання (якщо ще не прив'язаний),
    /// усі старі сесії завершуються, посилання стає використаним.
    /// </summary>
    public async Task<TokenPair> RecoverAsync(string? recoveryToken, string? idToken, DeviceRequest? deviceRequest, CancellationToken ct)
    {
        var account = await google.ValidateAsync(idToken, ct);
        var now = time.GetUtcNow();
        var hash = TokenIssuer.Hash(recoveryToken ?? "");
        var link = await db.AccountRecoveryLinks.Include(l => l.User)
            .SingleOrDefaultAsync(l => l.TokenHash == hash && l.UsedAt == null && l.RevokedAt == null && l.ExpiresAt > now, ct)
            ?? throw new AppException(ErrorKind.Unauthorized, "recovery_link_invalid");
        var user = link.User;
        EnsureNotBlocked(user, now);

        var identity = await db.UserIdentities
            .SingleOrDefaultAsync(i => i.Provider == IdentityProvider.Google && i.Subject == account.Subject, ct);
        if (identity is not null && identity.UserId != user.Id)
        {
            throw new AppException(ErrorKind.Conflict, "identity_in_use");
        }

        await using var transaction = await db.Database.BeginTransactionAsync(ct);

        // Атомарно: з двох одночасних запитів з тим самим посиланням пройде лише один.
        if (await db.AccountRecoveryLinks.Where(l => l.Id == link.Id && l.UsedAt == null)
                .ExecuteUpdateAsync(s => s.SetProperty(l => l.UsedAt, now), ct) == 0)
        {
            throw new AppException(ErrorKind.Unauthorized, "recovery_link_invalid");
        }

        var revoked = await SessionEndpoints.RevokeAllAsync(db, user.Id, now, ct);
        if (identity is null)
        {
            identity = db.UserIdentities.Add(new UserIdentity
            {
                UserId = user.Id,
                Provider = IdentityProvider.Google,
                Subject = account.Subject,
                CreatedAt = now,
            }).Entity;
            Event(user.Id, SecurityEventType.IdentityLinked, null, new { Provider = IdentityProvider.Google, Email = account.Email, Via = "recovery" });
        }

        identity.Email = account.Email;
        identity.LastUsedAt = now;
        var session = StartSession(user.Id, DeviceDetector.Detect(deviceRequest, http.HttpContext!.Request.Headers), now);
        Event(user.Id, SecurityEventType.RecoveryUsed, session.Id, new { LinkId = link.Id, RevokedSessions = revoked });
        var pair = tokens.Issue(user, session);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return pair;
    }

    /// <summary>Заблокований користувач отримує <c>403 account_blocked</c> з причиною й датою розблокування.</summary>
    public static void EnsureNotBlocked(User user, DateTimeOffset now)
    {
        if (user.IsBlocked(now))
        {
            throw new AppException(ErrorKind.Forbidden, "account_blocked", user.BlockedReason, extensions: new Dictionary<string, object?>
            {
                ["reason"] = user.BlockedReason,
                ["blocked_until"] = user.BlockedUntil,
            });
        }
    }

    private UserSession StartSession(Guid userId, DeviceInfo device, DateTimeOffset now)
    {
        var ip = SecurityJournal.RequestIp(http.HttpContext);
        var location = geo.Locate(ip);
        return db.UserSessions.Add(new UserSession
        {
            UserId = userId,
            Client = device.Client,
            DeviceKind = device.Kind,
            DeviceName = device.Name,
            OsName = device.OsName,
            OsVersion = device.OsVersion,
            Ip = ip,
            IpUpdatedAt = now,
            IpCountry = location.Country,
            IpCity = location.City,
            CreatedAt = now,
            LastActiveAt = now,
        }).Entity;
    }

    /// <summary>
    /// Перший адмін: користувач з <c>Bootstrap:AdminEmail</c> (змінна <c>BOOTSTRAP_ADMIN_EMAIL</c>) стає адміном при вході,
    /// поки в системі немає жодного адміна. Далі ролями керують адміни.
    /// </summary>
    private async Task BootstrapAdminAsync(User user, CancellationToken ct)
    {
        var email = configuration["Bootstrap:AdminEmail"];
        if (user.SystemRole == SystemRole.Admin
            || string.IsNullOrWhiteSpace(email)
            || !string.Equals(email.Trim(), user.Email, StringComparison.OrdinalIgnoreCase)
            || await db.Users.AnyAsync(u => u.SystemRole == SystemRole.Admin, ct))
        {
            return;
        }

        user.SystemRole = SystemRole.Admin;
        journal.Record(user.Id, SecurityEventType.SystemRoleChanged,
            details: new { From = SystemRole.User, To = SystemRole.Admin, Source = "bootstrap" }, actor: SecurityActor.System);
    }

    /// <summary>Ротація: старий токен стає використаним, видається новий. Повторне використання відкликає сесію.</summary>
    public async Task<TokenPair> RefreshAsync(string? refreshToken, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var hash = TokenIssuer.Hash(refreshToken ?? "");
        var token = await db.RefreshTokens.Include(t => t.Session).SingleOrDefaultAsync(t => t.TokenHash == hash, ct);
        if (token is not null && await db.Users.SingleOrDefaultAsync(u => u.Id == token.Session.UserId, ct) is { } owner)
        {
            // Блокування відкликає сесії, але застосунок має показати причину, а не просто вийти.
            EnsureNotBlocked(owner, now);
        }

        if (token is null || token.ExpiresAt <= now || token.Session.RevokedAt is not null)
        {
            throw InvalidRefreshToken();
        }

        // Атомарно: з двох одночасних запитів з тим самим токеном пройде лише один.
        var claimed = await db.RefreshTokens.Where(t => t.Id == token.Id && t.UsedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.UsedAt, now), ct);
        if (claimed == 0)
        {
            // ponytail: два одночасні оновлення з одного клієнта теж сюди потрапляють; клієнти оновлюють токен з одного місця.
            token.Session.RevokedAt = now;
            Event(token.Session.UserId, SecurityEventType.SessionRevoked, token.SessionId, new { reason = "refresh_token_reuse" }, SecurityActor.System);
            await db.SaveChangesAsync(ct);
            throw InvalidRefreshToken();
        }

        token.Session.LastActiveAt = now;
        var user = await db.Users.SingleOrDefaultAsync(u => u.Id == token.Session.UserId, ct) ?? throw InvalidRefreshToken();
        var pair = tokens.Issue(user, token.Session);
        await db.SaveChangesAsync(ct);
        return pair;
    }

    /// <summary>Вихід з поточного пристрою: сесія відкликається, її refresh-токени більше не діють.</summary>
    public async Task LogoutAsync(CancellationToken ct)
    {
        var session = await db.UserSessions.SingleAsync(s => s.Id == currentUser.SessionId, ct);
        if (session.RevokedAt is null)
        {
            session.RevokedAt = time.GetUtcNow();
            Event(session.UserId, SecurityEventType.SignOut, session.Id);
            await db.SaveChangesAsync(ct);
        }
    }

    public async Task<List<IdentityResponse>> IdentitiesAsync(CancellationToken ct) =>
        await db.UserIdentities.Where(i => i.UserId == currentUser.UserId)
            .OrderBy(i => i.CreatedAt)
            .Select(i => new IdentityResponse(i.Id, i.Provider, i.Email, i.CreatedAt, i.LastUsedAt))
            .ToListAsync(ct);

    public async Task UnlinkIdentityAsync(Guid id, CancellationToken ct)
    {
        var identities = await db.UserIdentities.Where(i => i.UserId == currentUser.UserId).ToListAsync(ct);
        var identity = identities.SingleOrDefault(i => i.Id == id) ?? throw new AppException(ErrorKind.NotFound, "identity_not_found");
        if (identities.Count == 1)
        {
            throw new AppException(ErrorKind.Conflict, "last_identity");
        }

        db.UserIdentities.Remove(identity);
        Event(identity.UserId, SecurityEventType.IdentityUnlinked, currentUser.SessionId, new { provider = "GOOGLE", email = identity.Email });
        await db.SaveChangesAsync(ct);
    }

    /// <summary>
    /// <c>device</c> — такого пристрою (застосунок, назва, ОС) ще не було, <c>city</c> — з цього міста ще не входили;
    /// <c>null</c> — звичний вхід або перший вхід в акаунт.
    /// </summary>
    private async Task<string?> NewDeviceOrCityAsync(Guid userId, DeviceInfo device, IpLocation location, CancellationToken ct)
    {
        var sessions = db.UserSessions.Where(s => s.UserId == userId);
        if (!await sessions.AnyAsync(ct))
        {
            return null;
        }

        if (!await sessions.AnyAsync(s => s.Client == device.Client && s.DeviceName == device.Name && s.OsName == device.OsName, ct))
        {
            return "device";
        }

        return location.City is not null && !await sessions.AnyAsync(s => s.IpCountry == location.Country && s.IpCity == location.City, ct)
            ? "city"
            : null;
    }

    private void Event(Guid userId, SecurityEventType type, Guid? sessionId, object? details = null, SecurityActor actor = SecurityActor.User) =>
        journal.Record(userId, type, sessionId, details, actor);

    private static AppException InvalidRefreshToken() => new(ErrorKind.Unauthorized, "invalid_refresh_token");
}

public sealed record IdentityResponse(Guid Id, IdentityProvider Provider, string? Email, DateTimeOffset CreatedAt, DateTimeOffset LastUsedAt);
