using Microsoft.EntityFrameworkCore;
using ModeSync.Domain.History;
using ModeSync.Domain.Locations;
using ModeSync.Infrastructure.Persistence;

namespace ModeSync.Infrastructure.Power;

/// <summary>Історія світла: при зміні стану локації закрити відкритий період і відкрити новий (зберігається разом з локацією).</summary>
public static class PowerHistory
{
    public static async Task RecordAsync(ModeSyncDbContext db, Location location, PowerChangeSource source, DateTimeOffset now, CancellationToken ct)
    {
        foreach (var open in await db.PowerStateChanges.Where(c => c.LocationId == location.Id && c.EndedAt == null).ToListAsync(ct))
        {
            open.EndedAt = now;
        }

        db.PowerStateChanges.Add(new PowerStateChange { LocationId = location.Id, State = location.CurrentPowerState, Source = source, StartedAt = now });
    }
}
