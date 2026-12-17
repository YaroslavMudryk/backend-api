using System.Globalization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using ModeSync.Api.Locations;
using ModeSync.Application;
using ModeSync.Domain.Notifications;
using ModeSync.Domain.Tasks;
using ModeSync.Domain.Users;
using ModeSync.Infrastructure.Notifications;
using ModeSync.Infrastructure.Persistence;

namespace ModeSync.Api.Notifications;

public sealed record NotificationResponse(
    Guid Id, string TypeKey, NotificationGroup Group, Guid? LocationId, string Title, string? Body, string? TargetType, Guid? TargetId,
    DateTimeOffset CreatedAt, DateTimeOffset? ReadAt);

public sealed record UnreadCount(int Total, IReadOnlyDictionary<NotificationGroup, int> ByGroup);

/// <param name="SetByAdmin">Встановив адміністратор: клієнт показує «встановлено адміністратором».</param>
/// <param name="Locked">Адмін заблокував зміну: користувач бачить, але не змінює.</param>
/// <param name="Threshold">Лише для типів з порогом: <c>power.off_soon</c> — хвилин до відключення, <c>fx.changed</c> — відсоток зміни курсу.</param>
public sealed record TypeState(
    string Key, IReadOnlyList<string> Channels, DeliveryMode Delivery, NotificationPolicy Policy, bool Locked, bool Enabled, bool SetByAdmin = false, decimal? Threshold = null);

/// <param name="State"><c>ON</c>, <c>OFF</c> або <c>PARTIAL</c> — увімкнені не всі типи групи.</param>
public sealed record GroupState(NotificationGroup Group, string State, IReadOnlyList<TypeState> Types);

public sealed record NotificationSettingsResponse(
    string? QuietHoursStart, string? QuietHoursEnd, string DailyDigestTime, DateTimeOffset? PauseUntil, bool PauseAllowAlerts, Guid? DefaultPresetId,
    Guid? AppliedPresetId, bool PresetModified, IReadOnlyList<GroupState> Groups, bool OnlyMine = false, IReadOnlyList<LocationMute>? Locations = null);

/// <summary>Звук сповіщень локації вимкнено до <c>MutedUntil</c> (минулий час — увімкнено).</summary>
public sealed record LocationMute(Guid LocationId, DateTimeOffset MutedUntil);

/// <param name="QuietHoursStart"><c>HH:mm</c>; порожній рядок вимикає тихі години.</param>
public sealed record NotificationSettingsRequest(
    string? QuietHoursStart = null, string? QuietHoursEnd = null, string? DailyDigestTime = null, bool? PauseAllowAlerts = null, Guid? DefaultPresetId = null, bool? OnlyMine = null);

/// <summary>Налаштування для типу або групи, загальне або для локації. Порожній <c>channels</c> вимикає.</summary>
/// <param name="Threshold">Поріг типу (<c>power.off_soon</c>: 5–240 хв, <c>fx.changed</c>: 0.1–20 %); лише разом із <c>type_key</c>.</param>
public sealed record PreferenceRequest(
    string? TypeKey = null, NotificationGroup? Group = null, Guid? LocationId = null, IReadOnlyList<string>? Channels = null, DeliveryMode? Delivery = null,
    DateTimeOffset? MutedUntil = null, decimal? Threshold = null);

public enum PauseMode
{
    Hour,
    UntilMorning,
    Until,
    Forever,
}

public enum PauseScope
{
    Account,
    Device,
}

public sealed record PauseRequest(PauseMode Mode, DateTimeOffset? Until = null, PauseScope Scope = PauseScope.Account, Guid? SessionId = null, bool? AllowAlerts = null);

public sealed record PresetRequest(string? Name = null, string? NameEn = null, IReadOnlyList<string>? Types = null, string? Reason = null);

public sealed record ApplyPresetRequest(PauseScope Scope = PauseScope.Account, Guid? SessionId = null);

public sealed record PresetResponse(Guid Id, string Name, string? NameEn, bool IsSystem, IReadOnlyList<string> Types);

public sealed record DeviceProfileResponse(
    Guid SessionId, IReadOnlyList<string> Types, Guid? PresetId, bool PresetModified, DateTimeOffset? PauseUntil, bool PauseAllowAlerts, IReadOnlyList<GroupState> Groups);

/// <summary><c>types</c> і <c>groups</c>: увімкнути чи вимкнути на цьому пристрої.</summary>
public sealed record DeviceProfileRequest(IReadOnlyDictionary<string, bool>? Types = null, IReadOnlyDictionary<NotificationGroup, bool>? Groups = null);

public sealed record NotificationTypeRequest(
    NotificationPolicy? Policy = null, IReadOnlyList<string>? DefaultChannels = null, DeliveryMode? DefaultDelivery = null, bool? AllowedInQuietHours = null, string? Reason = null);

/// <summary>Налаштування типу для конкретного користувача від адміна; <c>locked</c> забороняє йому змінювати.</summary>
public sealed record AdminPreferenceRequest(string? TypeKey, IReadOnlyList<string>? Channels, DeliveryMode? Delivery, bool Locked, string? Reason);

public sealed record TemplateRequest(string? TitleTemplate, string? BodyTemplate, string? Reason);

/// <summary>Попередній перегляд: шаблон, підставлений у приклад стандартного тексту.</summary>
public sealed record TemplatePreviewRequest(string? TitleTemplate, string? BodyTemplate, string? Title = null, string? Body = null);

public sealed record TemplatePreview(string Title, string? Body);

/// <param name="MaxPushPerUserPerHour">0 знімає ліміт.</param>
public sealed record GlobalSettingsRequest(IReadOnlyList<string>? DisabledChannels, int? MaxPushPerUserPerHour, string? Reason);

/// <summary>
/// Центр сповіщень, матриця «тип × канал», тихі години, дайджести, пауза (акаунт або пристрій), готові профілі
/// й профіль кожного пристрою; для адміна — політики типів і склад системних профілів.
/// </summary>
public static partial class NotificationEndpoints
{
    public static void MapNotificationEndpoints(this RouteGroupBuilder api)
    {
        var group = api.MapGroup("").WithTags("Notifications");
        group.MapGet("/notifications", List);
        group.MapGet("/notifications/unread-count", Unread);
        group.MapPost("/notifications/{id:guid}/read", Read);
        group.MapPost("/notifications/read-all", ReadAll);
        group.MapGet("/me/notification-settings", Settings);
        group.MapPatch("/me/notification-settings", UpdateSettings);
        group.MapPut("/me/notification-preferences", SetPreference);
        group.MapPost("/me/notification-pause", Pause);
        group.MapDelete("/me/notification-pause", Resume);
        group.MapGet("/notification-presets", Presets);
        group.MapPost("/notification-presets", SavePreset);
        group.MapDelete("/notification-presets/{id:guid}", DeletePreset);
        group.MapPost("/notification-presets/{id:guid}/apply", ApplyPreset);
        group.MapGet("/me/sessions/{session}/notification-profile", DeviceProfile);
        group.MapPatch("/me/sessions/{session}/notification-profile", UpdateDeviceProfile);
        MapDeviceEndpoints(group);
    }

    public static void MapAdminNotifications(this RouteGroupBuilder admin)
    {
        var group = admin.MapGroup("").WithTags("Admin");
        group.MapGet("/notification-types", async (ModeSyncDbContext db, CancellationToken ct) => await db.NotificationTypes.AsNoTracking().OrderBy(t => t.Group).ThenBy(t => t.Key).ToListAsync(ct));
        group.MapPatch("/notification-types/{key}", UpdateType);
        group.MapPut("/notification-presets/{id:guid}", UpdateSystemPreset);
        group.MapGet("/notification-stats", Stats);
        group.MapGet("/notification-templates", async (ModeSyncDbContext db, CancellationToken ct) =>
            await db.NotificationTemplates.AsNoTracking().OrderBy(t => t.TypeKey).ThenBy(t => t.Channel).ThenBy(t => t.Language).ToListAsync(ct));
        group.MapPut("/notification-templates/{type}/{channel}/{lang}", PutTemplate);
        group.MapDelete("/notification-templates/{type}/{channel}/{lang}", DeleteTemplate);
        group.MapPost("/notification-templates/preview", (TemplatePreviewRequest r) =>
        {
            var (title, body) = NotificationTemplate.Render(
                r.TitleTemplate ?? "{title}", r.BodyTemplate, r.Title ?? "Полити розсаду", r.Body ?? "Квартира · сьогодні о 19:00");
            return new TemplatePreview(title, body);
        });
        group.MapGet("/notification-settings", async (ModeSyncDbContext db, CancellationToken ct) => await db.NotificationGlobalSettings.AsNoTracking().SingleAsync(ct));
        group.MapPatch("/notification-settings", UpdateGlobal);
        group.MapGet("/users/{id:guid}/notification-settings", (Guid id, ModeSyncDbContext db, CancellationToken ct) => SettingsFor(db, id, ct)).WithTags("Admin: users");
        group.MapPut("/users/{id:guid}/notification-preferences", SetUserPreference).WithTags("Admin: users");
    }

    private static async Task<NotificationTemplate> PutTemplate(
        string type, string channel, string lang, TemplateRequest r, ModeSyncDbContext db, CurrentUser me, IAuditLog audit, TimeProvider time, CancellationToken ct)
    {
        channel = channel.ToUpperInvariant();
        if (!await db.NotificationTypes.AnyAsync(t => t.Key == type, ct))
        {
            throw new AppException(ErrorKind.NotFound, "notification_type_not_found");
        }

        if (!NotificationChannels.All.Contains(channel) || lang is not (Messages.Ukrainian or Messages.English))
        {
            throw LocationAccess.Invalid(NotificationChannels.All.Contains(channel) ? "lang" : "channel", "unknown_value");
        }

        var title = r.TitleTemplate?.Trim() is { Length: > 0 and <= 500 } t ? t : throw LocationAccess.Invalid("title_template", "required");
        var template = await db.NotificationTemplates.SingleOrDefaultAsync(x => x.TypeKey == type && x.Channel == channel && x.Language == lang, ct);
        var before = template is null ? null : new { template.TitleTemplate, template.BodyTemplate };
        if (template is null)
        {
            template = new NotificationTemplate { TypeKey = type, Channel = channel, Language = lang, TitleTemplate = title };
            db.NotificationTemplates.Add(template);
        }

        (template.TitleTemplate, template.BodyTemplate) = (title, string.IsNullOrWhiteSpace(r.BodyTemplate) ? null : r.BodyTemplate.Trim());
        (template.UpdatedBy, template.UpdatedAt) = (me.UserId!.Value, time.GetUtcNow());
        audit.Record("notification_template.update", before, new { template.TitleTemplate, template.BodyTemplate }, r.Reason, targetRef: $"{type}/{channel}/{lang}");
        await db.SaveChangesAsync(ct);
        return template;
    }

    private static async Task<IResult> DeleteTemplate(string type, string channel, string lang, string? reason, ModeSyncDbContext db, IAuditLog audit, CancellationToken ct)
    {
        channel = channel.ToUpperInvariant();
        var template = await db.NotificationTemplates.SingleOrDefaultAsync(x => x.TypeKey == type && x.Channel == channel && x.Language == lang, ct)
            ?? throw new AppException(ErrorKind.NotFound, "notification_template_not_found");
        db.NotificationTemplates.Remove(template);
        audit.Record("notification_template.delete", new { template.TitleTemplate, template.BodyTemplate }, null, reason, targetRef: $"{type}/{channel}/{lang}");
        await db.SaveChangesAsync(ct);
        return Results.NoContent();
    }

    private static async Task<NotificationGlobalSettings> UpdateGlobal(GlobalSettingsRequest r, ModeSyncDbContext db, IAuditLog audit, TimeProvider time, CancellationToken ct)
    {
        var settings = await db.NotificationGlobalSettings.SingleAsync(ct);
        var before = new { settings.DisabledChannels, settings.MaxPushPerUserPerHour };
        settings.DisabledChannels = r.DisabledChannels is null ? settings.DisabledChannels : Channels(r.DisabledChannels);
        settings.MaxPushPerUserPerHour = r.MaxPushPerUserPerHour switch
        {
            null => settings.MaxPushPerUserPerHour,
            0 => null,
            > 0 and <= 1000 and var max => max,
            _ => throw LocationAccess.Invalid("max_push_per_user_per_hour", "out_of_range"),
        };
        settings.UpdatedAt = time.GetUtcNow();
        audit.Record("notification_settings.update", before, new { settings.DisabledChannels, settings.MaxPushPerUserPerHour }, r.Reason);
        await db.SaveChangesAsync(ct);
        return settings;
    }

    /// <summary>Адмін задає тип для користувача: позначка «встановлено адміністратором», за потреби — блокування. Причина обов'язкова.</summary>
    private static async Task<NotificationSettingsResponse> SetUserPreference(
        Guid id, AdminPreferenceRequest r, ModeSyncDbContext db, IAuditLog audit, TimeProvider time, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(r.Reason))
        {
            throw LocationAccess.Invalid("reason", "required");
        }

        if (r.TypeKey is null || !await db.NotificationTypes.AnyAsync(t => t.Key == r.TypeKey && t.Audience == NotificationAudience.User, ct))
        {
            throw LocationAccess.Invalid("type_key", r.TypeKey is null ? "required" : "not_found");
        }

        if (!await db.Users.AnyAsync(u => u.Id == id, ct))
        {
            throw new AppException(ErrorKind.NotFound, "user_not_found");
        }

        var pref = await db.NotificationPreferences.SingleOrDefaultAsync(p => p.UserId == id && p.LocationId == null && p.TypeKey == r.TypeKey && p.Group == null, ct);
        var before = pref is null ? null : new { pref.Channels, pref.Delivery, pref.LockedByAdmin };
        if (pref is null)
        {
            pref = new NotificationPreference { UserId = id, TypeKey = r.TypeKey };
            db.NotificationPreferences.Add(pref);
        }

        pref.Channels = r.Channels is null ? pref.Channels : Channels(r.Channels);
        pref.Delivery = r.Delivery ?? pref.Delivery;
        (pref.SetByAdmin, pref.LockedByAdmin, pref.UpdatedAt) = (true, r.Locked, time.GetUtcNow());
        audit.Record("user.notification_preference.update", before, new { pref.TypeKey, pref.Channels, pref.Delivery, pref.LockedByAdmin }, r.Reason, targetUserId: id, targetRef: r.TypeKey);
        await db.SaveChangesAsync(ct);
        return await SettingsFor(db, id, ct);
    }

    private static async Task<List<NotificationResponse>> List(
        bool? unread, NotificationGroup? group, DateTimeOffset? before, int? limit, ModeSyncDbContext db, CurrentUser me, CancellationToken ct)
    {
        var keys = group is { } g ? await db.NotificationTypes.Where(t => t.Group == g).Select(t => t.Key).ToListAsync(ct) : null;
        var groups = await db.NotificationTypes.AsNoTracking().ToDictionaryAsync(t => t.Key, t => t.Group, ct);
        var items = await db.Notifications.AsNoTracking().Where(n => n.UserId == me.UserId)
            .Where(n => unread != true || n.ReadAt == null)
            .Where(n => keys == null || keys.Contains(n.TypeKey))
            .Where(n => before == null || n.CreatedAt < before)
            .OrderByDescending(n => n.CreatedAt).Take(Math.Clamp(limit ?? 50, 1, 200)).ToListAsync(ct);
        return [.. items.Select(n => new NotificationResponse(n.Id, n.TypeKey, groups.GetValueOrDefault(n.TypeKey), n.LocationId, n.Title, n.Body, n.TargetType, n.TargetId, n.CreatedAt, n.ReadAt))];
    }

    private static async Task<UnreadCount> Unread(ModeSyncDbContext db, CurrentUser me, CancellationToken ct)
    {
        var counts = await db.Notifications.Where(n => n.UserId == me.UserId && n.ReadAt == null)
            .Join(db.NotificationTypes, n => n.TypeKey, t => t.Key, (n, t) => t.Group).GroupBy(g => g).Select(g => new { g.Key, Count = g.Count() }).ToListAsync(ct);
        return new(counts.Sum(c => c.Count), counts.ToDictionary(c => c.Key, c => c.Count));
    }

    private static async Task<IResult> Read(Guid id, ModeSyncDbContext db, CurrentUser me, TimeProvider time, CancellationToken ct)
    {
        var updated = await db.Notifications.Where(n => n.Id == id && n.UserId == me.UserId && n.ReadAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(n => n.ReadAt, time.GetUtcNow()), ct);
        return updated > 0 || await db.Notifications.AnyAsync(n => n.Id == id && n.UserId == me.UserId, ct)
            ? Results.NoContent() : throw new AppException(ErrorKind.NotFound, "notification_not_found");
    }

    private static async Task<IResult> ReadAll(NotificationGroup? group, ModeSyncDbContext db, CurrentUser me, TimeProvider time, CancellationToken ct)
    {
        var keys = group is { } g ? await db.NotificationTypes.Where(t => t.Group == g).Select(t => t.Key).ToListAsync(ct) : null;
        await db.Notifications.Where(n => n.UserId == me.UserId && n.ReadAt == null && (keys == null || keys.Contains(n.TypeKey)))
            .ExecuteUpdateAsync(s => s.SetProperty(n => n.ReadAt, time.GetUtcNow()), ct);
        return Results.NoContent();
    }

    private static Task<NotificationSettingsResponse> Settings(ModeSyncDbContext db, CurrentUser me, CancellationToken ct) => SettingsFor(db, me.UserId!.Value, ct);

    private static async Task<NotificationSettingsResponse> SettingsFor(ModeSyncDbContext db, Guid userId, CancellationToken ct)
    {
        var s = (await Notifier.SettingsAsync(db, [userId], ct))[userId];
        await db.SaveChangesAsync(ct);
        var (types, prefs) = await MatrixAsync(db, userId, ct);
        static string? Hm(TimeOnly? t) => t?.ToString("HH:mm", CultureInfo.InvariantCulture);
        var mutes = await db.NotificationPreferences.AsNoTracking()
            .Where(p => p.UserId == userId && p.LocationId != null && p.TypeKey == null && p.Group == null && p.MutedUntil != null)
            .Select(p => new LocationMute(p.LocationId!.Value, p.MutedUntil!.Value))
            .ToListAsync(ct);
        return new(Hm(s.QuietHoursStart), Hm(s.QuietHoursEnd), Hm(s.DailyDigestTime)!, s.PauseUntil, s.PauseAllowAlerts, s.DefaultPresetId, s.AppliedPresetId,
            s.PresetModified, Groups(types, t => Enabled(prefs, t), prefs), s.OnlyMine, mutes);
    }

    private static async Task<NotificationSettingsResponse> UpdateSettings(NotificationSettingsRequest r, ModeSyncDbContext db, CurrentUser me, CancellationToken ct)
    {
        var userId = me.UserId!.Value;
        var s = (await Notifier.SettingsAsync(db, [userId], ct))[userId];
        s.QuietHoursStart = r.QuietHoursStart is null ? s.QuietHoursStart : Time(r.QuietHoursStart, "quiet_hours_start");
        s.QuietHoursEnd = r.QuietHoursEnd is null ? s.QuietHoursEnd : Time(r.QuietHoursEnd, "quiet_hours_end");
        s.DailyDigestTime = r.DailyDigestTime is null ? s.DailyDigestTime : Time(r.DailyDigestTime, "daily_digest_time") ?? throw LocationAccess.Invalid("daily_digest_time", "required");
        s.PauseAllowAlerts = r.PauseAllowAlerts ?? s.PauseAllowAlerts;
        s.OnlyMine = r.OnlyMine ?? s.OnlyMine;
        if (r.DefaultPresetId is { } preset)
        {
            s.DefaultPresetId = await PresetVisible(db, userId).AnyAsync(p => p.Id == preset, ct) ? preset : throw LocationAccess.Invalid("default_preset_id", "not_found");
        }

        await db.SaveChangesAsync(ct);
        return await Settings(db, me, ct);
    }

    /// <summary>Обов'язковий тип не вимикається, параметр, заблокований адміном, не змінюється; ручна правка позначає профіль «змінено».</summary>
    private static async Task<NotificationSettingsResponse> SetPreference(PreferenceRequest r, ModeSyncDbContext db, CurrentUser me, TimeProvider time, CancellationToken ct)
    {
        var userId = me.UserId!.Value;
        if (r.TypeKey is { } key)
        {
            var type = await db.NotificationTypes.AsNoTracking().SingleOrDefaultAsync(t => t.Key == key, ct) ?? throw LocationAccess.Invalid("type_key", "not_found");
            if (type.Policy == NotificationPolicy.Mandatory && r.Channels is not null && !type.DefaultChannels.All(r.Channels.Contains))
            {
                throw new AppException(ErrorKind.Validation, "notification_mandatory");
            }
        }
        else if (r.Group is null && r.LocationId is null)
        {
            throw LocationAccess.Invalid("type_key", "required");
        }

        if (r.LocationId is { } location)
        {
            await LocationAccess.RequireAsync(db, me, location, Domain.Locations.LocationRole.Viewer, ct);
        }

        if (r.Threshold is { } threshold
            && (r.TypeKey is null || !NotificationThresholds.Types.TryGetValue(r.TypeKey, out var range) || threshold < range.Min || threshold > range.Max))
        {
            throw LocationAccess.Invalid("threshold", "out_of_range");
        }

        var group = r.TypeKey is null ? r.Group : null;
        var pref = await db.NotificationPreferences.SingleOrDefaultAsync(p => p.UserId == userId && p.LocationId == r.LocationId && p.TypeKey == r.TypeKey && p.Group == group, ct);
        if (pref?.LockedByAdmin == true)
        {
            throw new AppException(ErrorKind.Forbidden, "notification_locked");
        }

        if (pref is null)
        {
            pref = new NotificationPreference { UserId = userId, LocationId = r.LocationId, TypeKey = r.TypeKey, Group = group };
            db.NotificationPreferences.Add(pref);
        }

        pref.Channels = r.Channels is null ? pref.Channels : Channels(r.Channels);
        pref.Delivery = r.Delivery ?? pref.Delivery;
        pref.MutedUntil = r.MutedUntil ?? pref.MutedUntil;
        pref.Threshold = r.Threshold ?? pref.Threshold;
        pref.UpdatedAt = time.GetUtcNow();
        var s = (await Notifier.SettingsAsync(db, [userId], ct))[userId];
        s.PresetModified = s.AppliedPresetId is not null;
        await db.SaveChangesAsync(ct);
        return await Settings(db, me, ct);
    }

    private static async Task<IResult> Pause(PauseRequest r, ModeSyncDbContext db, CurrentUser me, TimeProvider time, CancellationToken ct)
    {
        var userId = me.UserId!.Value;
        var now = time.GetUtcNow();
        var s = (await Notifier.SettingsAsync(db, [userId], ct))[userId];
        var zone = LocalTime.Zone(await db.Users.Where(u => u.Id == userId).Select(u => u.Timezone).SingleAsync(ct));
        var until = r.Mode switch
        {
            PauseMode.Hour => now.AddHours(1),
            PauseMode.UntilMorning => NextLocal(s.QuietHoursEnd ?? new TimeOnly(7, 0), zone, now),
            PauseMode.Until => r.Until is { } u && u > now ? u : throw LocationAccess.Invalid("until", "in_future"),
            _ => DateTimeOffset.MaxValue,
        };
        if (r.Scope == PauseScope.Device)
        {
            var session = await SessionAsync(db, me, r.SessionId?.ToString(), ct);
            (session.PauseUntil, session.PauseAllowAlerts) = (until, r.AllowAlerts ?? session.PauseAllowAlerts);
        }
        else
        {
            (s.PauseUntil, s.PauseAllowAlerts) = (until, r.AllowAlerts ?? s.PauseAllowAlerts);
        }

        await db.SaveChangesAsync(ct);
        return Results.Ok(new { pause_until = until });
    }

    /// <summary>Зняти паузу; для акаунта підсумок прийде з наступним запуском дайджесту.</summary>
    private static async Task<IResult> Resume(PauseScope? scope, [FromQuery(Name = "session_id")] Guid? sessionId, ModeSyncDbContext db, CurrentUser me, TimeProvider time, CancellationToken ct)
    {
        var userId = me.UserId!.Value;
        if (scope == PauseScope.Device)
        {
            (await SessionAsync(db, me, sessionId?.ToString(), ct)).PauseUntil = null;
        }
        else
        {
            var s = (await Notifier.SettingsAsync(db, [userId], ct))[userId];
            s.PauseUntil = s.PauseUntil is null ? null : time.GetUtcNow();
        }

        await db.SaveChangesAsync(ct);
        return Results.NoContent();
    }

    private static IQueryable<NotificationPreset> PresetVisible(ModeSyncDbContext db, Guid userId) =>
        db.NotificationPresets.Where(p => p.OwnerUserId == null || p.OwnerUserId == userId);

    private static async Task<List<PresetResponse>> Presets(ModeSyncDbContext db, CurrentUser me, CancellationToken ct) =>
        [.. (await PresetVisible(db, me.UserId!.Value).AsNoTracking().OrderBy(p => p.OwnerUserId != null).ThenBy(p => p.SortOrder).ThenBy(p => p.Name).ToListAsync(ct))
            .Select(p => new PresetResponse(p.Id, p.Name, p.NameEn, p.OwnerUserId is null, p.Types))];

    /// <summary>Зберегти поточні налаштування (або переданий перелік типів) як власний профіль.</summary>
    private static async Task<IResult> SavePreset(PresetRequest r, ModeSyncDbContext db, CurrentUser me, CancellationToken ct)
    {
        var userId = me.UserId!.Value;
        var (types, prefs) = await MatrixAsync(db, userId, ct);
        var preset = new NotificationPreset
        {
            OwnerUserId = userId,
            Name = LocationAccess.Name(r.Name, 60),
            Types = r.Types is null ? [.. types.Where(t => Enabled(prefs, t)).Select(t => t.Key)] : await KnownTypesAsync(db, r.Types, ct),
            SortOrder = 100,
        };
        db.NotificationPresets.Add(preset);
        await db.SaveChangesAsync(ct);
        return Results.Created($"/notification-presets/{preset.Id}", new PresetResponse(preset.Id, preset.Name, null, false, preset.Types));
    }

    private static async Task<IResult> DeletePreset(Guid id, ModeSyncDbContext db, CurrentUser me, CancellationToken ct)
    {
        var preset = await db.NotificationPresets.SingleOrDefaultAsync(p => p.Id == id && p.OwnerUserId == me.UserId, ct) ?? throw new AppException(ErrorKind.NotFound, "preset_not_found");
        db.NotificationPresets.Remove(preset);
        await db.SaveChangesAsync(ct);
        return Results.NoContent();
    }

    /// <summary>
    /// До пристрою — його перелік типів; до акаунта — типи поза профілем вимикаються в загальних налаштуваннях, решта
    /// повертаються до типових каналів. Обов'язкові типи не змінюються.
    /// </summary>
    private static async Task<IResult> ApplyPreset(Guid id, ApplyPresetRequest r, ModeSyncDbContext db, CurrentUser me, TimeProvider time, CancellationToken ct)
    {
        var userId = me.UserId!.Value;
        var preset = await PresetVisible(db, userId).SingleOrDefaultAsync(p => p.Id == id, ct) ?? throw new AppException(ErrorKind.NotFound, "preset_not_found");
        if (r.Scope == PauseScope.Device)
        {
            (await SessionAsync(db, me, r.SessionId?.ToString(), ct)).Apply(preset);
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        }

        var types = await db.NotificationTypes.AsNoTracking().Where(t => t.Policy == NotificationPolicy.Optional && t.Audience == NotificationAudience.User).ToListAsync(ct);
        var global = await db.NotificationPreferences.Where(p => p.UserId == userId && p.LocationId == null && !p.LockedByAdmin).ToListAsync(ct);
        foreach (var pref in global.Where(p => p.TypeKey is null))
        {
            pref.Channels = null;
        }

        foreach (var type in types)
        {
            var pref = global.FirstOrDefault(p => p.TypeKey == type.Key);
            if (pref is null)
            {
                pref = new NotificationPreference { UserId = userId, TypeKey = type.Key };
                db.NotificationPreferences.Add(pref);
            }

            (pref.Channels, pref.UpdatedAt) = (preset.Types.Contains(type.Key) ? null : [], time.GetUtcNow());
        }

        var s = (await Notifier.SettingsAsync(db, [userId], ct))[userId];
        (s.AppliedPresetId, s.PresetModified) = (preset.Id, false);
        await db.SaveChangesAsync(ct);
        return Results.NoContent();
    }

    private static async Task<DeviceProfileResponse> DeviceProfile(string session, ModeSyncDbContext db, CurrentUser me, CancellationToken ct)
    {
        var s = await SessionAsync(db, me, session, ct);
        var types = await db.NotificationTypes.AsNoTracking().Where(t => t.Audience == NotificationAudience.User).ToListAsync(ct);
        bool On(NotificationType t) => t.Policy == NotificationPolicy.Mandatory || s.NotifyTypes is null || s.NotifyTypes.Contains(t.Key);
        return new(s.Id, [.. types.Where(On).Select(t => t.Key)], s.NotifyPresetId, s.NotifyPresetModified, s.PauseUntil, s.PauseAllowAlerts, Groups(types, On, []));
    }

    private static async Task<DeviceProfileResponse> UpdateDeviceProfile(string session, DeviceProfileRequest r, ModeSyncDbContext db, CurrentUser me, CancellationToken ct)
    {
        var s = await SessionAsync(db, me, session, ct);
        var types = await db.NotificationTypes.AsNoTracking().Where(t => t.Audience == NotificationAudience.User).ToListAsync(ct);
        var all = types.Select(t => t.Key).ToList();
        foreach (var (group, on) in r.Groups ?? new Dictionary<NotificationGroup, bool>())
        {
            foreach (var type in types.Where(t => t.Group == group))
            {
                s.Set(all, type.Key, on);
            }
        }

        foreach (var (key, on) in r.Types ?? new Dictionary<string, bool>())
        {
            s.Set(all, all.Contains(key) ? key : throw LocationAccess.Invalid("types", "unknown_type"), on);
        }

        await db.SaveChangesAsync(ct);
        return await DeviceProfile(s.Id.ToString(), db, me, ct);
    }

    private static async Task<UserSession> SessionAsync(ModeSyncDbContext db, CurrentUser me, string? session, CancellationToken ct)
    {
        var id = session is null or "current" ? me.SessionId : Guid.TryParse(session, out var g) ? g : null;
        return await db.UserSessions.SingleOrDefaultAsync(s => s.Id == id && s.UserId == me.UserId && s.RevokedAt == null, ct)
            ?? throw new AppException(ErrorKind.NotFound, "session_not_found");
    }

    private static async Task<NotificationType> UpdateType(string key, NotificationTypeRequest r, ModeSyncDbContext db, IAuditLog audit, CancellationToken ct)
    {
        var type = await db.NotificationTypes.SingleOrDefaultAsync(t => t.Key == key, ct) ?? throw new AppException(ErrorKind.NotFound, "notification_type_not_found");
        var before = new { type.Policy, type.DefaultChannels, type.DefaultDelivery, type.AllowedInQuietHours };
        type.Policy = r.Policy ?? type.Policy;
        type.DefaultChannels = r.DefaultChannels is null ? type.DefaultChannels : Channels(r.DefaultChannels);
        type.DefaultDelivery = r.DefaultDelivery ?? type.DefaultDelivery;
        type.AllowedInQuietHours = r.AllowedInQuietHours ?? type.AllowedInQuietHours;
        audit.Record("notification_type.update", before, new { type.Policy, type.DefaultChannels, type.DefaultDelivery, type.AllowedInQuietHours }, r.Reason, targetRef: key);
        await db.SaveChangesAsync(ct);
        return type;
    }

    private static async Task<PresetResponse> UpdateSystemPreset(Guid id, PresetRequest r, ModeSyncDbContext db, IAuditLog audit, CancellationToken ct)
    {
        var preset = await db.NotificationPresets.SingleOrDefaultAsync(p => p.Id == id && p.OwnerUserId == null, ct) ?? throw new AppException(ErrorKind.NotFound, "preset_not_found");
        var before = new { preset.Name, preset.NameEn, preset.Types };
        preset.Name = r.Name is null ? preset.Name : LocationAccess.Name(r.Name, 60);
        preset.NameEn = r.NameEn ?? preset.NameEn;
        preset.Types = r.Types is null ? preset.Types : await KnownTypesAsync(db, r.Types, ct);
        audit.Record("notification_preset.update", before, new { preset.Name, preset.NameEn, preset.Types }, r.Reason, targetRef: id.ToString());
        await db.SaveChangesAsync(ct);
        return new(preset.Id, preset.Name, preset.NameEn, true, preset.Types);
    }

    private static async Task<(List<NotificationType> Types, List<NotificationPreference> Prefs)> MatrixAsync(ModeSyncDbContext db, Guid userId, CancellationToken ct) =>
        (await db.NotificationTypes.AsNoTracking().Where(t => t.Audience == NotificationAudience.User).ToListAsync(ct),
         await db.NotificationPreferences.AsNoTracking().Where(p => p.UserId == userId && p.LocationId == null).ToListAsync(ct));

    private static bool Enabled(List<NotificationPreference> prefs, NotificationType t) =>
        t.Policy != NotificationPolicy.Disabled && NotificationChannels.All.Any(c => Notifier.Resolve(prefs, t, c, []).Enabled);

    private static List<GroupState> Groups(List<NotificationType> types, Func<NotificationType, bool> enabled, List<NotificationPreference> prefs) =>
        [.. types.GroupBy(t => t.Group).OrderBy(g => g.Key).Select(g =>
        {
            var states = g.Select(t => new TypeState(
                t.Key, [.. NotificationChannels.All.Where(c => Notifier.Resolve(prefs, t, c, []).Enabled)], Notifier.Resolve(prefs, t, NotificationChannels.Push, []).Delivery,
                t.Policy, prefs.Any(p => p.TypeKey == t.Key && p.LockedByAdmin), enabled(t), prefs.Any(p => p.TypeKey == t.Key && p.SetByAdmin),
                NotificationThresholds.Types.ContainsKey(t.Key) ? NotificationThresholds.For(prefs, t.Key) : null)).ToList();
            var on = states.Count(s => s.Enabled);
            return new GroupState(g.Key, on == states.Count ? "ON" : on == 0 ? "OFF" : "PARTIAL", states);
        })];

    private static async Task<List<string>> KnownTypesAsync(ModeSyncDbContext db, IReadOnlyList<string> keys, CancellationToken ct)
    {
        var known = await db.NotificationTypes.Where(t => keys.Contains(t.Key)).Select(t => t.Key).ToListAsync(ct);
        return known.Count == keys.Distinct().Count() ? known : throw LocationAccess.Invalid("types", "unknown_type");
    }

    private static List<string> Channels(IReadOnlyList<string> values)
    {
        var channels = values.Select(v => v.ToUpperInvariant()).Distinct().ToList();
        return channels.All(NotificationChannels.All.Contains) ? channels : throw LocationAccess.Invalid("channels", "unknown_value");
    }

    private static TimeOnly? Time(string value, string field) =>
        value.Length == 0 ? null
        : TimeOnly.TryParseExact(value, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var t) ? t : throw LocationAccess.Invalid(field, "format:HH:mm");

    private static DateTimeOffset NextLocal(TimeOnly time, TimeZoneInfo zone, DateTimeOffset after)
    {
        var date = LocalTime.DateOf(after, zone);
        var at = LocalTime.ToUtc(date, time, zone);
        return at > after ? at : LocalTime.ToUtc(date.AddDays(1), time, zone);
    }
}
