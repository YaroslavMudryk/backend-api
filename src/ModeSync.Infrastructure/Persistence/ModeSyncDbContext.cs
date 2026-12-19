using System.Reflection;
using Microsoft.EntityFrameworkCore;
using ModeSync.Application;
using ModeSync.Domain;
using ModeSync.Domain.Calendar;
using ModeSync.Domain.Notifications;
using ModeSync.Domain.Admin;
using ModeSync.Domain.Announcements;
using ModeSync.Domain.Comments;
using ModeSync.Domain.Money;
using ModeSync.Domain.Recipes;
using ModeSync.Domain.Shopping;
using ModeSync.Domain.Alerts;
using ModeSync.Domain.Integrations;
using ModeSync.Domain.Jobs;
using ModeSync.Domain.Locations;
using ModeSync.Domain.Power;
using ModeSync.Domain.Rates;
using ModeSync.Domain.History;
using ModeSync.Domain.Sync;
using ModeSync.Domain.Tasks;
using ModeSync.Domain.Users;
using ModeSync.Domain.Weather;
using Quartz;

namespace ModeSync.Infrastructure.Persistence;

public class ModeSyncDbContext(DbContextOptions options, CurrentUser currentUser) : DbContext(options)
{
    /// <summary>Назва фільтра м'якого видалення для <c>IgnoreQueryFilters([...])</c>.</summary>
    public const string SoftDeleteFilter = "soft_delete";

    /// <summary>Назва фільтра ізоляції локацій. Обходити лише в адмінських і фонових задачах.</summary>
    public const string LocationFilter = "location";

    public const string QuartzSchema = "quartz";

    // Фільтри посилаються на властивість контексту, тож EF підставляє значення поточного scope в кожен запит.
    private IReadOnlyCollection<Guid> CurrentLocationIds => currentUser.LocationIds;

    public DbSet<JobRun> JobRuns => Set<JobRun>();

    public DbSet<JobRunLogEntry> JobRunLogEntries => Set<JobRunLogEntry>();

    public DbSet<JobDailyStat> JobDailyStats => Set<JobDailyStat>();

    public DbSet<AdminAuditLog> AdminAuditLogs => Set<AdminAuditLog>();

    public DbSet<AdminImpersonation> AdminImpersonations => Set<AdminImpersonation>();

    public DbSet<User> Users => Set<User>();

    public DbSet<UserIdentity> UserIdentities => Set<UserIdentity>();

    public DbSet<UserSession> UserSessions => Set<UserSession>();

    public DbSet<RefreshToken> RefreshTokens => Set<RefreshToken>();

    public DbSet<SecurityEvent> SecurityEvents => Set<SecurityEvent>();

    public DbSet<AccountRecoveryLink> AccountRecoveryLinks => Set<AccountRecoveryLink>();

    public DbSet<DataExport> DataExports => Set<DataExport>();

    public DbSet<Location> Locations => Set<Location>();

    public DbSet<Zone> Zones => Set<Zone>();

    public DbSet<ZoneGroup> ZoneGroups => Set<ZoneGroup>();

    public DbSet<LocationMember> LocationMembers => Set<LocationMember>();

    public DbSet<LocationInvite> LocationInvites => Set<LocationInvite>();

    public DbSet<LocationInviteLink> LocationInviteLinks => Set<LocationInviteLink>();

    public DbSet<LocationInviteLinkUse> LocationInviteLinkUses => Set<LocationInviteLinkUse>();

    public DbSet<MemberAlias> MemberAliases => Set<MemberAlias>();

    public DbSet<TaskItem> Tasks => Set<TaskItem>();

    public DbSet<TaskZone> TaskZones => Set<TaskZone>();

    public DbSet<TaskStep> TaskSteps => Set<TaskStep>();

    public DbSet<TaskActivity> TaskActivities => Set<TaskActivity>();

    public DbSet<TaskAssignee> TaskAssignees => Set<TaskAssignee>();

    public DbSet<TaskDrawSpin> TaskDrawSpins => Set<TaskDrawSpin>();

    public DbSet<PowerSource> PowerSources => Set<PowerSource>();

    public DbSet<PowerScheduleDay> PowerScheduleDays => Set<PowerScheduleDay>();

    public DbSet<PowerScheduleChange> PowerScheduleChanges => Set<PowerScheduleChange>();

    public DbSet<PowerSettlement> PowerSettlements => Set<PowerSettlement>();

    public DbSet<PowerSettlementSearch> PowerSettlementSearches => Set<PowerSettlementSearch>();

    public DbSet<Integration> Integrations => Set<Integration>();

    public DbSet<EntityChange> EntityChanges => Set<EntityChange>();

    public DbSet<SeenMarker> SeenMarkers => Set<SeenMarker>();

    public DbSet<Announcement> Announcements => Set<Announcement>();

    public DbSet<Comment> Comments => Set<Comment>();

    public DbSet<ShoppingList> ShoppingLists => Set<ShoppingList>();

    public DbSet<Recipe> Recipes => Set<Recipe>();

    public DbSet<Expense> Expenses => Set<Expense>();

    public DbSet<ExpenseCategory> ExpenseCategories => Set<ExpenseCategory>();

    public DbSet<Tag> Tags => Set<Tag>();

    public DbSet<ExpenseTag> ExpenseTags => Set<ExpenseTag>();

    public DbSet<ExpenseBudget> ExpenseBudgets => Set<ExpenseBudget>();

    public DbSet<ExpenseShare> ExpenseShares => Set<ExpenseShare>();

    public DbSet<Contact> Contacts => Set<Contact>();

    public DbSet<CalendarEvent> Events => Set<CalendarEvent>();

    public DbSet<GoogleCalendarConnection> GoogleCalendarConnections => Set<GoogleCalendarConnection>();

    public DbSet<GoogleCalendarLink> GoogleCalendarLinks => Set<GoogleCalendarLink>();

    public DbSet<Reminder> Reminders => Set<Reminder>();

    public DbSet<Notification> Notifications => Set<Notification>();

    public DbSet<NotificationType> NotificationTypes => Set<NotificationType>();

    public DbSet<NotificationPreference> NotificationPreferences => Set<NotificationPreference>();

    public DbSet<UserNotificationSettings> UserNotificationSettings => Set<UserNotificationSettings>();

    public DbSet<NotificationPreset> NotificationPresets => Set<NotificationPreset>();

    public DbSet<NotificationDelivery> NotificationDeliveries => Set<NotificationDelivery>();

    public DbSet<DeviceToken> DeviceTokens => Set<DeviceToken>();

    public DbSet<SystemBanner> SystemBanners => Set<SystemBanner>();

    public DbSet<NotificationTemplate> NotificationTemplates => Set<NotificationTemplate>();

    public DbSet<NotificationGlobalSettings> NotificationGlobalSettings => Set<NotificationGlobalSettings>();

    public DbSet<SystemBannerDismissal> SystemBannerDismissals => Set<SystemBannerDismissal>();

    public DbSet<Debt> Debts => Set<Debt>();

    public DbSet<DebtPayment> DebtPayments => Set<DebtPayment>();

    public DbSet<DebtEvent> DebtEvents => Set<DebtEvent>();

    public DbSet<ShoppingItem> ShoppingItems => Set<ShoppingItem>();

    public DbSet<Reaction> Reactions => Set<Reaction>();

    public DbSet<AnnouncementRead> AnnouncementReads => Set<AnnouncementRead>();

    public DbSet<Poll> Polls => Set<Poll>();

    public DbSet<PollOption> PollOptions => Set<PollOption>();

    public DbSet<PollVote> PollVotes => Set<PollVote>();

    public DbSet<SyncConflict> SyncConflicts => Set<SyncConflict>();

    public DbSet<SyncOp> SyncOps => Set<SyncOp>();

    public DbSet<IntegrationIncident> IntegrationIncidents => Set<IntegrationIncident>();

    public DbSet<AirAlertRegion> AirAlertRegions => Set<AirAlertRegion>();

    public DbSet<ExchangeRate> ExchangeRates => Set<ExchangeRate>();

    public DbSet<WeatherSnapshot> WeatherSnapshots => Set<WeatherSnapshot>();

    public DbSet<AirAlertEvent> AirAlertEvents => Set<AirAlertEvent>();

    public DbSet<AirAlertPeriod> AirAlertPeriods => Set<AirAlertPeriod>();

    public DbSet<PowerStateChange> PowerStateChanges => Set<PowerStateChange>();

    public DbSet<IntegrationUsage> IntegrationUsages => Set<IntegrationUsage>();

    public DbSet<AdminAlertThrottle> AdminAlerts => Set<AdminAlertThrottle>();

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        // Гроші: numeric(18,2); валюта зберігається поруч окремим полем ISO 4217.
        configurationBuilder.Properties<decimal>().HavePrecision(18, 2);
        // Перелічення зберігаються назвами, а не числами: так безпечно додавати нові значення.
        configurationBuilder.Properties<Enum>().HaveConversion<string>();
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(ModeSyncDbContext).Assembly);
        // Таблиці Quartz AdoJobStore у схемі quartz: їх створюють і оновлюють наші міграції.
        modelBuilder.AddQuartzTables(Database.ProviderName, tables => tables.Schema = QuartzSchema);

        // Id (UUID v7) задає код, а не база. Без цього EF вважає новий дочірній запис з уже заданим id наявним
        // і робить UPDATE замість INSERT, коли його додають у колекцію відстежуваного батька.
        foreach (var key in modelBuilder.Model.GetEntityTypes().Select(t => t.FindPrimaryKey()).Where(k => k is { Properties: [{ ClrType: var t }] } && t == typeof(Guid)))
        {
            key!.Properties[0].ValueGenerated = Microsoft.EntityFrameworkCore.Metadata.ValueGenerated.Never;
        }

        foreach (var type in modelBuilder.Model.GetEntityTypes().Select(t => t.ClrType).ToList())
        {
            if (!type.IsAssignableTo(typeof(Entity)))
            {
                continue;
            }

            var method = type.IsAssignableTo(typeof(ILocationScoped)) ? nameof(ConfigureLocationEntity) : nameof(ConfigureEntity);
            typeof(ModeSyncDbContext).GetMethod(method, BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static)!
                .MakeGenericMethod(type)
                .Invoke(this, [modelBuilder]);
        }
    }

    private static void ConfigureEntity<T>(ModelBuilder modelBuilder)
        where T : Entity
    {
        var entity = modelBuilder.Entity<T>();
        entity.Property(e => e.Version).IsConcurrencyToken();
        entity.HasQueryFilter(SoftDeleteFilter, e => e.DeletedAt == null);
    }

    private void ConfigureLocationEntity<T>(ModelBuilder modelBuilder)
        where T : Entity, ILocationScoped
    {
        ConfigureEntity<T>(modelBuilder);
        modelBuilder.Entity<T>().HasIndex(e => e.LocationId);
        modelBuilder.Entity<T>().HasQueryFilter(LocationFilter, e => CurrentLocationIds.Contains(e.LocationId));
    }
}
