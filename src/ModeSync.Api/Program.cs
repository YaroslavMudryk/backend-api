using Microsoft.EntityFrameworkCore;
using ModeSync.Infrastructure;
using ModeSync.Infrastructure.Persistence;

namespace ModeSync.Api;

public class Program
{
    public static async Task Main(string[] args)
    {
        var builder = WebApplication.CreateBuilder(args);

        builder.Services.AddInfrastructure(builder.Configuration);
        builder.Services.AddAuthorization();
        builder.Services.AddOpenApi();

        var app = builder.Build();

        // ponytail: міграції при старті (EF бере блокування, тож кілька інстансів не заважають одне одному);
        // винести в окремий крок розгортання, якщо міграції стануть довгими.
        await using (var scope = app.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<ModeSyncDbContext>().Database.MigrateAsync();
        }

        if (app.Environment.IsDevelopment())
        {
            app.MapOpenApi();
            app.UseSwaggerUI(options => options.SwaggerEndpoint("/openapi/v1.json", "ModeSync API v1"));
        }

        app.UseAuthorization();

        await app.RunAsync();
    }
}
