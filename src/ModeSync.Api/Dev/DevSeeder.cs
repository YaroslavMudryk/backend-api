using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using ModeSync.Domain.Locations;
using ModeSync.Domain.Tasks;
using ModeSync.Domain.Users;
using ModeSync.Infrastructure.Persistence;

namespace ModeSync.Api.Dev;

/// <summary>
/// Дані з макетів для розробки: 4 локації, 6 людей, 20+ справ. Лише в <c>Development</c> і з <c>Seed:Enabled</c>;
/// повторний запуск нічого не дублює (усе має сталі id). Власник «Я» — <c>Seed:OwnerEmail</c>
/// (або <c>Bootstrap:AdminEmail</c>): після першого входу через Google з цією поштою дані одразу його.
/// </summary>
public static class DevSeeder
{
    public const string DefaultOwnerEmail = "me@modesync.dev";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };

    /// <returns><c>true</c>, якщо дані додано.</returns>
    public static async Task<bool> SeedAsync(ModeSyncDbContext db, IHostEnvironment env, IConfiguration config, TimeProvider time, CancellationToken ct)
    {
        if (!env.IsDevelopment() || !config.GetValue<bool>("Seed:Enabled") || await db.Locations.AnyAsync(l => l.Id == Id("location:Квартира"), ct))
        {
            return false;
        }

        var now = time.GetUtcNow();
        var ownerEmail = (config["Seed:OwnerEmail"] is { Length: > 0 } e ? e : config["Bootstrap:AdminEmail"] is { Length: > 0 } a ? a : DefaultOwnerEmail).Trim().ToLowerInvariant();
        var me = await db.Users.SingleOrDefaultAsync(u => u.Email == ownerEmail, ct)
            ?? db.Users.Add(new User { Email = ownerEmail, DisplayName = "Я", Username = "me" }).Entity;
        var olya = Person("olya@modesync.dev", "Оля", "olya");
        var tato = Person("tato@modesync.dev", "Тато", "tato");
        var mama = Person("mama@modesync.dev", "Мама", "mama");
        var ihor = Person("ihor.k@modesync.dev", "Ihor K.", "ihor.k");
        var nina = Person("nina@modesync.dev", "Бабуся Ніна", null);
        foreach (var person in (User[])[olya, tato, mama, ihor, nina])
        {
            if (!await db.Users.AnyAsync(u => u.Email == person.Email, ct))
            {
                db.Users.Add(person);
            }
        }

        var flat = AddLocation(db, "Квартира", "#2563eb", LocationTemplate.Apartment, now, (me, LocationRole.Owner), (olya, LocationRole.Editor), (ihor, LocationRole.Member), (nina, LocationRole.Viewer));
        var dacha = AddLocation(db, "Дача", "#c2410c", LocationTemplate.CountryHouse, now, (me, LocationRole.Owner), (tato, LocationRole.Editor), (olya, LocationRole.Member));
        var parents = AddLocation(db, "Батьки", "#7c3aed", LocationTemplate.House, now, (mama, LocationRole.Owner), (tato, LocationRole.Editor), (me, LocationRole.Member));
        var office = AddLocation(db, "Офіс", "#64748b", LocationTemplate.Office, now, (me, LocationRole.Owner));
        me.ActiveLocationId ??= flat.Id;
        db.MemberAliases.Add(new MemberAlias { OwnerUserId = me.Id, TargetUserId = ihor.Id, LocationId = flat.Id, Alias = "Ігор (сусід)" });

        var today = LocalTime.Today(now, LocalTime.Zone(flat.TimeZone));
        var seed = new Seeder(db, me.Id, today, now);

        seed.Task(flat, "Винести сміття", ["Коридор"], Daily()).Assign(AssigneeOrder.Rotate, me, olya);
        seed.Task(flat, "Помити посуд", ["Кухня"], Daily()).Drum(me, olya, ihor);
        seed.Task(flat, "Полити квіти", ["Вітальня", "Балкон"], Daily(3), steps: ["Вітальня", "Балкон"]);
        seed.Task(flat, "Запустити пральку", ["Ванна"], due: 0, time: new TimeOnly(18, 40), requiresPower: true).Assign(AssigneeOrder.Fixed, olya);
        seed.Task(flat, "Прибирання", ["Кухня", "Вітальня", "Спальня"], Weekly("SA"), perZone: true);
        seed.Task(flat, "Помити вікна", group: "Всюди", schedule: Monthly(day: 1));
        seed.Task(flat, "Купити лампочку", ["Коридор"]);
        seed.Task(flat, "Перевірити павербанк", due: -1, emergency: true);
        seed.Task(flat, "Зарядити ліхтарики", schedule: Weekly("SU"), requiresPower: true, emergency: true);
        seed.Task(flat, "Сюрприз для Олі", place: "Шафа в спальні", due: Weekend(today), visibility: TaskVisibility.Private);
        seed.Task(flat, "Оплатити комуналку", schedule: Monthly(day: 20)).Assign(AssigneeOrder.Fixed, me);
        seed.Task(flat, "Перевірити котел", place: "Біля котла в підвалі", schedule: Monthly(nth: "-1FR"));
        seed.Task(flat, "Купити батарейки", ["Коридор"], due: -1).Done(olya, now.AddHours(-20));

        seed.Task(dacha, "Полити розсаду", ["Город"], Daily()).Assign(AssigneeOrder.Fixed, tato);
        seed.Task(dacha, "Закрити воду на зиму", ["Подвір'я"], due: Weekend(today) + 7, steps: ["Перекрити кран", "Злити воду з труб"]);
        seed.Task(dacha, "Прибрати сніг", ["Подвір'я"], due: 0).AssignAll();
        seed.Task(dacha, "Перевірити генератор", ["Веранда"], Weekly("SA", 2), emergency: true);
        seed.Task(dacha, "Ключ у сусіда", place: "У сусіда");

        seed.Task(parents, "Привезти ліки мамі", due: 1).Assign(AssigneeOrder.Fixed, me);
        seed.Task(parents, "Замінити фільтр води", ["Кухня"], new Recurrence("YEARLY"));
        seed.Task(parents, "Подзвонити сантехніку", ["Ванна"], due: 0, visibility: TaskVisibility.Assignees, author: mama).Assign(AssigneeOrder.Fixed, mama, tato);

        seed.Task(office, "Полити фікус", ["Робоча зона"], Weekly("MO,TH"));
        seed.Task(office, "Замовити воду", ["Кухня"], Weekly("TU", 2));

        await db.SaveChangesAsync(ct);
        return true;

        static User Person(string email, string name, string? username) =>
            new() { Id = Id("user:" + email), Email = email, DisplayName = name, Username = username };
    }

    /// <summary>Сталий id з назви: повторний запуск знаходить ті самі записи.</summary>
    private static Guid Id(string key) => new(SHA256.HashData(Encoding.UTF8.GetBytes("modesync-seed:" + key))[..16]);

    private static Recurrence Daily(int interval = 1) => new("DAILY", interval);

    private static Recurrence Weekly(string days, int interval = 1) =>
        Recurrence.Parse($"FREQ=WEEKLY;INTERVAL={interval};BYDAY={days}", out _)!;

    private static Recurrence Monthly(int? day = null, string? nth = null) =>
        Recurrence.Parse("FREQ=MONTHLY" + (day is { } d ? $";BYMONTHDAY={d}" : "") + (nth is null ? "" : $";BYDAY={nth}"), out _)!;

    /// <summary>Скільки днів до неділі найближчих вихідних.</summary>
    private static int Weekend(DateOnly today) => today.DayOfWeek == DayOfWeek.Sunday ? 0 : 7 - (int)today.DayOfWeek;

    private static Location AddLocation(ModeSyncDbContext db, string name, string color, LocationTemplate template, DateTimeOffset now, params (User User, LocationRole Role)[] members)
    {
        var location = db.Locations.Add(new Location { Id = Id("location:" + name), Name = name, Color = color }).Entity;
        foreach (var (room, i) in LocationTemplates.RoomNames(template, "uk").Select((r, i) => (r, i)))
        {
            location.Zones.Add(new Zone { Id = Id($"zone:{name}:{room}"), LocationId = location.Id, Name = room, SortOrder = i });
        }

        db.ZoneGroups.Add(new ZoneGroup
        {
            Id = Id($"group:{name}:Всюди"),
            LocationId = location.Id,
            Name = LocationTemplates.EverywhereGroupName("uk"),
            IncludesAll = true,
            CreatedBy = members[0].User.Id,
        });
        foreach (var ((user, role), i) in members.Select((m, i) => (m, i)))
        {
            db.LocationMembers.Add(new LocationMember { LocationId = location.Id, UserId = user.Id, Role = role, JoinedAt = now.AddDays(-30 + i), SortOrder = i });
        }

        return location;
    }

    private sealed class Seeder(ModeSyncDbContext db, Guid me, DateOnly today, DateTimeOffset now)
    {
        public SeededTask Task(
            Location location,
            string title,
            string[]? rooms = null,
            Recurrence? schedule = null,
            int? due = null,
            TimeOnly? time = null,
            string? group = null,
            string? place = null,
            string[]? steps = null,
            bool perZone = false,
            bool requiresPower = false,
            bool emergency = false,
            TaskVisibility visibility = TaskVisibility.Shared,
            User? author = null)
        {
            var zone = LocalTime.Zone(location.TimeZone);
            var task = new TaskItem
            {
                Id = Id($"task:{location.Name}:{title}"),
                LocationId = location.Id,
                Title = title,
                Visibility = visibility,
                CreatedBy = author?.Id ?? me,
                ZoneScope = place is not null ? ZoneScope.CustomPlace : group is not null ? ZoneScope.ZoneGroup : rooms is not null ? ZoneScope.Zones : ZoneScope.Location,
                ZoneGroupId = group is null ? null : Id($"group:{location.Name}:{group}"),
                PlaceText = place,
                PerZoneCompletion = perZone,
                RequiresPower = requiresPower,
                IsEmergencyAction = emergency,
                AllowedDuringAlert = !requiresPower,
            };
            task.Zones.AddRange((rooms ?? []).Select(r => new TaskZone { TaskId = task.Id, ZoneId = Id($"zone:{location.Name}:{r}") }));
            task.Steps.AddRange((steps ?? []).Select((s, i) => new TaskStep { TaskId = task.Id, Title = s, SortOrder = i }));

            DateOnly? date = due is { } days ? today.AddDays(days) : null;
            task.DuePreset = due switch { null => DuePreset.None, 0 => DuePreset.Today, 1 => DuePreset.Tomorrow, _ => DuePreset.Custom };
            if (schedule is not null)
            {
                var rule = schedule.ToRRule();
                var byDay = rule.Split(';').FirstOrDefault(p => p.StartsWith("BYDAY=", StringComparison.Ordinal))?[6..];
                (task.Type, task.ScheduleInterval, task.RecurrenceRule, task.ScheduleMonthDay) = (TaskType.Recurring, schedule.Interval, rule, schedule.MonthDay);
                task.ScheduleType = schedule.Freq switch
                {
                    "DAILY" => ScheduleType.Daily,
                    "WEEKLY" => schedule.Interval == 1 ? ScheduleType.Weekdays : ScheduleType.Weekly,
                    "MONTHLY" => ScheduleType.Monthly,
                    _ => ScheduleType.Yearly,
                };
                task.ScheduleWeekdays = schedule.MonthWeekday is null ? byDay?.Split(',').ToList() : null;
                task.ScheduleMonthWeekday = schedule.MonthWeekday is null ? null : byDay;
                task.ScheduleStart = date ?? today;
                date = schedule.Next(task.ScheduleStart.Value, task.ScheduleStart.Value.AddDays(-1));
                task.DuePreset = DuePreset.Custom;
            }

            task.DueAt = date is { } dd ? LocalTime.ToUtc(dd, time ?? new TimeOnly(23, 59, 59), zone) : null;
            task.DueHasTime = time is not null;
            db.Tasks.Add(task);
            db.TaskActivities.Add(new TaskActivity { TaskId = task.Id, UserId = task.CreatedBy, Action = TaskAction.Created, CreatedAt = now.AddDays(-7) });
            return new SeededTask(db, task, location, now);
        }
    }

    private sealed class SeededTask(ModeSyncDbContext db, TaskItem task, Location location, DateTimeOffset now)
    {
        public void Assign(AssigneeOrder order, params User[] people)
        {
            (task.AssigneeMode, task.AssigneeOrder, task.RotateAssignees) = (AssigneeMode.Users, order, order == AssigneeOrder.Rotate);
            task.Assignees.AddRange(people.Select((p, i) => new TaskAssignee { TaskId = task.Id, UserId = p.Id, RotationOrder = i }));
            task.CurrentAssigneeId = order == AssigneeOrder.Fixed ? null : people[0].Id;
        }

        public void AssignAll() => task.AssigneeMode = AssigneeMode.AllMembers;

        /// <summary>«Циганський барабан» з одним підтвердженим крутінням: випав другий.</summary>
        public void Drum(params User[] people)
        {
            Assign(AssigneeOrder.Random, people);
            task.CurrentAssigneeId = people[1].Id;
            var candidates = people.Select(p => new DrawCandidate(p.Id, Assignment.FairnessWindow + 1)).ToList();
            db.TaskDrawSpins.Add(new TaskDrawSpin
            {
                TaskId = task.Id,
                OccurrenceDate = LocalTime.DateOf(task.DueAt!.Value, LocalTime.Zone(location.TimeZone)),
                AttemptNo = 1,
                ResultUserId = people[1].Id,
                SpunBy = people[0].Id,
                SpunAt = now.AddHours(-2),
                Candidates = JsonSerializer.Serialize(candidates, Json),
                Status = DrawStatus.Confirmed,
                ConfirmedBy = people[0].Id,
                ConfirmedAt = now.AddHours(-2),
            });
        }

        public void Done(User by, DateTimeOffset at)
        {
            (task.Status, task.CompletedAt, task.CompletedBy) = (TaskState.Done, at, by.Id);
            db.TaskActivities.Add(new TaskActivity { TaskId = task.Id, UserId = by.Id, Action = TaskAction.Completed, CreatedAt = at });
        }
    }
}
