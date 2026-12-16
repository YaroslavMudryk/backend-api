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

            configure?.Invoke(q);
        });
        services.AddHttpClient(GeoIpUpdateJob.HttpClientName, client => client.Timeout = TimeSpan.FromMinutes(20));
        services.AddQuartzHostedService(options => options.WaitForJobsToComplete = true);

        return services;
    }

    private static void Schedule<T>(IQuartzBuilder q, string cron)
        where T : TrackedJob
    {
        var name = typeof(T).Name;
        q.ScheduleJob<T>(
            trigger => trigger.WithIdentity(name).WithCronSchedule(cron, c => c.WithMisfireInstruction(CronTriggerMisfireInstruction.DoNothing)),
            job => job.WithIdentity(name));
    }
}
