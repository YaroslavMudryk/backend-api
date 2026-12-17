using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using ModeSync.Infrastructure.Persistence;
using Quartz;

namespace ModeSync.Jobs;

public static class DependencyInjection
{
    /// <summary>
    /// Quartz з AdoJobStore у PostgreSQL (схема <c>quartz</c>), кластерний режим, журнал запусків і системні задачі.
    /// </summary>
    public static IServiceCollection AddJobs(
        this IServiceCollection services,
        IConfiguration configuration,
        Action<IQuartzBuilder>? configure = null)
    {
        services.AddQuartz(configuration.GetSection("Quartz"), q =>
        {
            // У кластері InstanceId генерується для кожного вузла.
            q.ConfigureScheduler(options => options.InstanceName = "ModeSync");
            q.UsePersistentStore(store =>
            {
                store.UsePostgres(configuration.GetConnectionString("Postgres")!);
                store.UseSystemTextJsonSerializer();
                store.UseClustering();
                store.ConfigureStore(options =>
                {
                    options.TablePrefix = ModeSyncDbContext.QuartzSchema + ".qrtz_";
                    options.StoreJobDataAsStrings = true;
                });
            });

            q.AddJobListener<JobRunListener>();
            q.AddTriggerListener<JobRunListener>();

            Schedule<HeartbeatJob>(q, "0 0/5 * * * ?");
            Schedule<JobRunWatchdogJob>(q, "0 * * * * ?");
            Schedule<JobRetentionJob>(q, "0 30 3 * * ?");
            Schedule<AccountCleanupJob>(q, "0 45 3 * * ?");
            Schedule<GeoIpUpdateJob>(q, "0 0 4 * * ?");
            Schedule<UnblockAccountsJob>(q, "0 0/5 * * * ?");
            Schedule<TaskRecurrenceJob>(q, "0 0/5 * * * ?");
            Schedule<TaskOverdueJob>(q, "0 1/5 * * * ?");
            Schedule<PowerScheduleSyncJob>(q, "0 2/5 * * * ?");
            Schedule<PowerStateTickJob>(q, "0 * * * * ?");
            Schedule<PowerOffSoonJob>(q, "0 0/5 * * * ?");
            Schedule<CustomPowerSourceSyncJob>(q, "0 1/5 * * * ?");
            Schedule<AirAlertSyncJob>(q, "0 * * * * ?");
            Schedule<FxRatesSyncJob>(q, "0 3/15 * * * ?");
            Schedule<SyncCleanupJob>(q, "0 40 3 * * ?");
            Schedule<PollCloseJob>(q, "0 * * * * ?");
            Schedule<WeatherDangerJob>(q, "0 10 * * * ?");
            Schedule<ReminderDispatchJob>(q, "0 * * * * ?");
            Schedule<NotificationDigestJob>(q, "30 * * * * ?");
            Schedule<DeliverySendJob>(q, "0/10 * * * * ?");
            Schedule<SyncPushJob>(q, "5 * * * * ?");
            Schedule<GoogleCalendarSyncJob>(q, "20 * * * * ?");
            Schedule<AdminAlertsJob>(q, "40 * * * * ?");
            Schedule<DataExportJob>(q, "20 * * * * ?");
            // Перевірка змін alerts.energy за київським часом: 18–23 кожні 10 хв, 06–18 і 23–01 кожні 30, 01–06 раз на 1,5 год ≈ 62 запити на добу.
            Schedule<PowerChangeCheckJob>(q, Kyiv, "0 0/10 18-22 * * ?", "0 0/30 0,6-17,23 * * ?", "0 0 1,4 * * ?", "0 30 2,5 * * ?");

            configure?.Invoke(q);
        });
        services.AddHttpClient(GeoIpUpdateJob.HttpClientName, client => client.Timeout = TimeSpan.FromMinutes(20));
        services.AddQuartzHostedService(options => options.WaitForJobsToComplete = true);

        return services;
    }

    private static readonly TimeZoneInfo Kyiv = TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv");

    private static void Schedule<T>(IQuartzBuilder q, string cron)
        where T : TrackedJob => Schedule<T>(q, TimeZoneInfo.Utc, cron);

    /// <summary>Одна задача, кілька cron-тригерів у вказаному часовому поясі.</summary>
    private static void Schedule<T>(IQuartzBuilder q, TimeZoneInfo zone, params string[] crons)
        where T : TrackedJob
    {
        var name = typeof(T).Name;
        q.AddJob<T>(job => job.WithIdentity(name));
        for (var i = 0; i < crons.Length; i++)
        {
            var cron = crons[i];
            q.AddTrigger(trigger => trigger.ForJob(name).WithIdentity(i == 0 ? name : $"{name}-{i}")
                .WithCronSchedule(cron, c => c.InTimeZone(zone).WithMisfireInstruction(CronTriggerMisfireInstruction.DoNothing)));
        }
    }
}
