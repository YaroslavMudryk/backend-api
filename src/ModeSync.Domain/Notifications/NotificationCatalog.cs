namespace ModeSync.Domain.Notifications;

/// <summary>Каталог типів сповіщень із типовими каналами груп; адмін потім змінює їх у базі.</summary>
public static class NotificationCatalog
{
    public const string AlertStarted = "alert.started";
    public const string AlertEnded = "alert.ended";
    public const string PauseSummary = "system.pause_summary";
    public const string NewSignIn = "security.new_sign_in";
    public const string AccountBlocked = "security.account_blocked";
    public const string AdminAction = "security.admin_action";
    public const string SystemAnnouncement = "system.announcement";
    public const string TestPush = "system.test_push";
    public const string IntegrationFailing = "system.integration_failing";
    public const string AdminAlert = "system.admin_alert";
    public const string ExportReady = "system.export_ready";
    public const string OwnershipReceived = "sharing.ownership_received";

    private static readonly string[] PushInApp = [NotificationChannels.Push, NotificationChannels.InApp];
    private static readonly string[] InAppOnly = [NotificationChannels.InApp];
    private static readonly string[] PushOnly = [NotificationChannels.Push];
    private static readonly string[] Everything = [NotificationChannels.Push, NotificationChannels.InApp, NotificationChannels.Email];

    public static IReadOnlyList<NotificationType> Types { get; } =
    [
        T("task.reminder", NotificationGroup.Tasks, PushInApp),
        T("task.assigned", NotificationGroup.Tasks, PushInApp),
        T("task.completed_by_other", NotificationGroup.Tasks, PushInApp),
        T("task.overdue", NotificationGroup.Tasks, PushInApp),
        T("task.my_turn", NotificationGroup.Tasks, PushInApp),
        T("event.reminder", NotificationGroup.Events, PushInApp),
        T("event.changed", NotificationGroup.Events, PushInApp),
        T("reminder.custom", NotificationGroup.Events, PushInApp),
        T("debt.due_soon", NotificationGroup.Debts, PushInApp),
        T("debt.created", NotificationGroup.Debts, PushInApp),
        T("debt.payment_pending", NotificationGroup.Debts, PushInApp),
        T("debt.repaid", NotificationGroup.Debts, PushInApp),
        T("shopping.assigned", NotificationGroup.Shopping, InAppOnly),
        T("shopping.item_bought", NotificationGroup.Shopping, InAppOnly),
        T("budget.exceeded", NotificationGroup.Shopping, InAppOnly),
        T("announcement.created", NotificationGroup.Social, PushInApp),
        T("announcement.important", NotificationGroup.Social, PushInApp, quiet: true),
        T("poll.created", NotificationGroup.Social, PushInApp),
        T("poll.result", NotificationGroup.Social, PushInApp),
        T("comment.created", NotificationGroup.Social, PushInApp),
        T("power.off_soon", NotificationGroup.Environment, PushOnly),
        T("power.state_changed", NotificationGroup.Environment, PushOnly),
        T("power.schedule_changed", NotificationGroup.Environment, PushOnly),
        T(AlertStarted, NotificationGroup.Environment, PushOnly, quiet: true, alert: true),
        T(AlertEnded, NotificationGroup.Environment, PushOnly, quiet: true, alert: true),
        T("weather.danger", NotificationGroup.Info, InAppOnly),
        T("fx.changed", NotificationGroup.Info, InAppOnly),
        T("sharing.invited", NotificationGroup.Sharing, Everything),
        T("sharing.role_changed", NotificationGroup.Sharing, Everything),
        T("sharing.member_joined", NotificationGroup.Sharing, Everything),
        T(OwnershipReceived, NotificationGroup.Sharing, Everything),
        T(SystemAnnouncement, NotificationGroup.System, Everything),
        T(PauseSummary, NotificationGroup.System, PushInApp, mandatory: true),
        T(TestPush, NotificationGroup.System, PushInApp, mandatory: true),
        T(NewSignIn, NotificationGroup.System, Everything, mandatory: true),
        T(AccountBlocked, NotificationGroup.System, [NotificationChannels.Email], mandatory: true),
        T(AdminAction, NotificationGroup.System, [NotificationChannels.InApp, NotificationChannels.Email], mandatory: true),
        T(IntegrationFailing, NotificationGroup.System, [NotificationChannels.Push, NotificationChannels.Email], audience: NotificationAudience.Admin),
        T(AdminAlert, NotificationGroup.System, Everything, audience: NotificationAudience.Admin),
        T(ExportReady, NotificationGroup.System, [NotificationChannels.InApp, NotificationChannels.Email], mandatory: true),
    ];

    /// <summary>Системні профілі; склад адмін змінює в базі.</summary>
    public static IReadOnlyList<NotificationPreset> Presets { get; } =
    [
        new() { Id = Guid.Parse("0195b000-0000-7000-8000-000000000001"), Name = "Усе", NameEn = "Everything", SortOrder = 1, Types = [.. Types.Select(t => t.Key)] },
        new()
        {
            Id = Guid.Parse("0195b000-0000-7000-8000-000000000002"), Name = "Лише важливе", NameEn = "Important only", SortOrder = 2,
            Types = [AlertStarted, AlertEnded, "power.state_changed", "power.schedule_changed", "task.assigned", "task.my_turn", "debt.due_soon", "announcement.important"],
        },
        new() { Id = Guid.Parse("0195b000-0000-7000-8000-000000000003"), Name = "Тиша, крім тривог", NameEn = "Silent except alerts", SortOrder = 3, Types = [AlertStarted, AlertEnded] },
    ];

    private static NotificationType T(
        string key, NotificationGroup group, string[] channels, bool quiet = false, bool alert = false, bool mandatory = false, NotificationAudience audience = NotificationAudience.User) => new()
    {
        Key = key,
        Group = group,
        DefaultChannels = [.. channels],
        AllowedInQuietHours = quiet,
        IsAlert = alert,
        Policy = mandatory ? NotificationPolicy.Mandatory : NotificationPolicy.Optional,
        Audience = audience,
    };
}
