using Microsoft.EntityFrameworkCore;
using ModeSync.Api.Calendar;
using ModeSync.Api.Locations;
using ModeSync.Api.Shopping;
using ModeSync.Api.Tasks;
using ModeSync.Application;
using ModeSync.Domain.Announcements;
using ModeSync.Domain.Locations;
using ModeSync.Domain.Shopping;
using ModeSync.Infrastructure.Notifications;
using ModeSync.Infrastructure.Persistence;

namespace ModeSync.Api.Announcements;

public sealed record PollRequest(
    string? Question = null,
    string? Description = null,
    IReadOnlyList<string>? Options = null,
    bool? MultipleChoice = null,
    bool? IsAnonymous = null,
    bool? AllowMemberOptions = null,
    PollResultsVisibility? ResultsVisibility = null,
    DateTimeOffset? ClosesAt = null);

public sealed record PollOptionRequest(string? Text);

public sealed record VoteRequest(IReadOnlyList<Guid>? OptionIds);

/// <summary>
/// Куди перетворити переможний варіант: <c>TASK</c> (типово), <c>EVENT</c> (потрібен <c>starts_at</c>),
/// <c>SHOPPING</c> (у <c>list_id</c> або новий список з назвою питання), <c>RECIPE</c> (<c>recipe_id</c> і <c>starts_at</c> — подія з рецептом).
/// </summary>
public sealed record PollApplyRequest(string? Target = null, DateTimeOffset? StartsAt = null, Guid? ListId = null, Guid? RecipeId = null);

public sealed record PollOptionResponse(Guid Id, string Text, Guid AddedBy, int SortOrder, int? Votes, IReadOnlyList<Guid>? Voters);

public sealed record PollResponse(
    Guid Id, Guid LocationId, Guid AuthorId, string Question, string? Description, bool MultipleChoice, bool IsAnonymous, bool AllowMemberOptions,
    PollResultsVisibility ResultsVisibility, DateTimeOffset? ClosesAt, PollStatus Status, DateTimeOffset? ClosedAt, Guid? WinningOptionId,
    IReadOnlyList<Guid> MyVotes, int VotersCount, bool ResultsVisible, IReadOnlyList<PollOptionResponse> Options, DateTimeOffset CreatedAt, long Version);

/// <summary>
/// Голосування локації: голосує й створює Учасник і вище, закриває чуже Редактор. Голос — заміна набору варіантів,
/// тож двічі за той самий варіант не проголосувати; для одного варіанта — лише один.
/// </summary>
public static class PollEndpoints
{
    public static void MapPollEndpoints(this RouteGroupBuilder api)
    {
        var group = api.MapGroup("").WithTags("Polls");
        group.MapGet("/locations/{id:guid}/polls", List);
        group.MapPost("/locations/{id:guid}/polls", Create);
        group.MapGet("/polls/{id:guid}", Get);
        group.MapGet("/polls/{id:guid}/results", Get);
        group.MapPost("/polls/{id:guid}/options", AddOption);
        group.MapPut("/polls/{id:guid}/vote", Vote);
        group.MapDelete("/polls/{id:guid}/vote", Unvote);
        group.MapPost("/polls/{id:guid}/close", Close);
        group.MapPost("/polls/{id:guid}/apply", ApplyResult);
        group.MapDelete("/polls/{id:guid}", Delete);
    }

    private static async Task<List<PollResponse>> List(Guid id, string? status, ModeSyncDbContext db, CurrentUser me, CancellationToken ct)
    {
        await LocationAccess.RequireAsync(db, me, id, LocationRole.Viewer, ct);
        var query = db.Polls.Include(p => p.Options).Include(p => p.Votes).Where(p => p.LocationId == id);
        if (LocationAccess.Code<PollStatus>(status, "status") is { } s)
        {
            query = query.Where(p => p.Status == s);
        }

        return [.. (await query.OrderByDescending(p => p.CreatedAt).ToListAsync(ct)).Select(p => From(p, me.UserId!.Value))];
    }

    private static async Task<IResult> Create(Guid id, PollRequest request, ModeSyncDbContext db, CurrentUser me, TimeProvider time, CancellationToken ct)
    {
        await LocationAccess.RequireAsync(db, me, id, LocationRole.Member, ct);
        var texts = (request.Options ?? []).Select(o => LocationAccess.Name(o, Poll.OptionMaxLength, "options")).ToList();
        if (texts.Count is < 2 or > Poll.MaxOptions)
        {
            throw LocationAccess.Invalid("options", $"count_2_to_{Poll.MaxOptions}");
        }

        if (request.ClosesAt is { } closes && closes <= time.GetUtcNow())
        {
            throw LocationAccess.Invalid("closes_at", "must_be_in_future");
        }

        var poll = new Poll
        {
            LocationId = id,
            AuthorId = me.UserId!.Value,
            Question = LocationAccess.Name(request.Question, Poll.QuestionMaxLength, "question"),
            Description = request.Description is null ? null : LocationAccess.Optional(request.Description, Announcement.BodyMaxLength, "description"),
            MultipleChoice = request.MultipleChoice ?? false,
            IsAnonymous = request.IsAnonymous ?? false,
            AllowMemberOptions = request.AllowMemberOptions ?? false,
            ResultsVisibility = request.ResultsVisibility ?? PollResultsVisibility.AfterVote,
            ClosesAt = request.ClosesAt,
        };
        poll.Options.AddRange(texts.Select((t, i) => new PollOption { PollId = poll.Id, Text = t, AddedBy = me.UserId!.Value, SortOrder = i }));
        db.Polls.Add(poll);
        await db.SaveChangesAsync(ct);
        await SocialNotifications.PollCreatedAsync(db, poll, time.GetUtcNow(), ct);
        return Results.Created($"/polls/{poll.Id}", From(poll, me.UserId!.Value));
    }

    private static async Task<PollResponse> Get(Guid id, ModeSyncDbContext db, CurrentUser me, CancellationToken ct) =>
        From((await LoadAsync(db, me, id, LocationRole.Viewer, ct)).Poll, me.UserId!.Value);

    private static async Task<PollResponse> AddOption(Guid id, PollOptionRequest request, ModeSyncDbContext db, CurrentUser me, CancellationToken ct)
    {
        var (poll, _) = await LoadAsync(db, me, id, LocationRole.Member, ct);
        EnsureOpen(poll);
        if (!poll.AllowMemberOptions && poll.AuthorId != me.UserId)
        {
            throw new AppException(ErrorKind.Forbidden, "poll_options_closed");
        }

        if (poll.Options.Count >= Poll.MaxOptions)
        {
            throw LocationAccess.Invalid("text", $"max_options:{Poll.MaxOptions}");
        }

        var text = LocationAccess.Name(request.Text, Poll.OptionMaxLength, "text");
        poll.Options.Add(new PollOption { PollId = id, Text = text, AddedBy = me.UserId!.Value, SortOrder = poll.Options.Max(o => o.SortOrder) + 1 });
        await db.SaveChangesAsync(ct);
        return From(poll, me.UserId!.Value);
    }

    /// <summary>Заміна мого голосу на вказані варіанти.</summary>
    private static async Task<PollResponse> Vote(Guid id, VoteRequest request, ModeSyncDbContext db, CurrentUser me, TimeProvider time, CancellationToken ct)
    {
        var (poll, _) = await LoadAsync(db, me, id, LocationRole.Member, ct);
        EnsureOpen(poll);
        var chosen = (request.OptionIds ?? []).Distinct().ToList();
        if (chosen.Count == 0 || chosen.Any(o => poll.Options.All(x => x.Id != o)))
        {
            throw LocationAccess.Invalid("option_ids", "unknown_option");
        }

        if (!poll.MultipleChoice && chosen.Count > 1)
        {
            throw LocationAccess.Invalid("option_ids", "single_choice");
        }

        var userId = me.UserId!.Value;
        poll.Votes.RemoveAll(v => v.UserId == userId && !chosen.Contains(v.OptionId));
        foreach (var option in chosen.Where(o => !poll.Votes.Any(v => v.UserId == userId && v.OptionId == o)))
        {
            poll.Votes.Add(new PollVote { PollId = id, OptionId = option, UserId = userId, VotedAt = time.GetUtcNow() });
        }

        await db.SaveChangesAsync(ct);
        return From(poll, userId);
    }

    private static async Task<PollResponse> Unvote(Guid id, ModeSyncDbContext db, CurrentUser me, CancellationToken ct)
    {
        var (poll, _) = await LoadAsync(db, me, id, LocationRole.Member, ct);
        EnsureOpen(poll);
        poll.Votes.RemoveAll(v => v.UserId == me.UserId);
        await db.SaveChangesAsync(ct);
        return From(poll, me.UserId!.Value);
    }

    private static async Task<PollResponse> Close(Guid id, ModeSyncDbContext db, CurrentUser me, TimeProvider time, CancellationToken ct)
    {
        var (poll, member) = await LoadAsync(db, me, id, LocationRole.Member, ct);
        if (poll.AuthorId != me.UserId && member.Role < LocationRole.Editor)
        {
            throw new AppException(ErrorKind.Forbidden, "location_role_required");
        }

        EnsureOpen(poll);
        poll.Close(time.GetUtcNow());
        await db.SaveChangesAsync(ct);
        await SocialNotifications.PollResultAsync(db, poll, me.UserId, time.GetUtcNow(), ct);
        return From(poll, me.UserId!.Value);
    }

    /// <summary>Переможний варіант стає справою, подією, покупкою або запланованим рецептом у локації голосування.</summary>
    private static async Task<IResult> ApplyResult(Guid id, PollApplyRequest request, ModeSyncDbContext db, CurrentUser me, TimeProvider time, CancellationToken ct)
    {
        var (poll, _) = await LoadAsync(db, me, id, LocationRole.Member, ct);
        if (poll.Status != PollStatus.Closed || poll.WinningOptionId is not { } winner)
        {
            throw new AppException(ErrorKind.Conflict, "poll_has_no_winner");
        }

        var text = poll.Options.Single(o => o.Id == winner).Text;
        switch (request.Target ?? "TASK")
        {
            case "TASK":
                var task = await TaskEndpoints.CreateAsync(new TaskRequest(LocationId: poll.LocationId, Title: text, Description: poll.Question), null, db, me, time, ct);
                return Results.Created($"/tasks/{task.Id}", TaskResponse.From(task, time.GetUtcNow()));
            case "EVENT" or "RECIPE":
                var startsAt = request.StartsAt ?? throw LocationAccess.Invalid("starts_at", "required");
                Guid? recipe = null;
                if (request.Target == "RECIPE")
                {
                    recipe = request.RecipeId is { } r && await db.Recipes.AnyAsync(x => x.Id == r && x.LocationId == poll.LocationId, ct)
                        ? r : throw LocationAccess.Invalid("recipe_id", request.RecipeId is null ? "required" : "not_found");
                }

                return await CalendarEndpoints.Create(new EventRequest(Title: text, Description: poll.Question, StartsAt: startsAt, LocationId: poll.LocationId, RecipeId: recipe), db, me, ct);
            case "SHOPPING":
                ShoppingList list;
                if (request.ListId is { } listId)
                {
                    (list, _) = await ShoppingEndpoints.LoadAsync(db, me, listId, LocationRole.Member, ct);
                    if (list.LocationId != poll.LocationId)
                    {
                        throw LocationAccess.Invalid("list_id", "other_location");
                    }
                }
                else
                {
                    await LocationAccess.RequireAsync(db, me, poll.LocationId, LocationRole.Editor, ct);
                    list = new ShoppingList { LocationId = poll.LocationId, CreatedBy = me.UserId!.Value, Title = poll.Question[..Math.Min(poll.Question.Length, ShoppingList.TitleMaxLength)] };
                    db.ShoppingLists.Add(list);
                }

                var item = ShoppingEndpoints.Add(db, list, [new ShoppingItemRequest(Name: text)], me.UserId!.Value, time.GetUtcNow()).Single();
                await db.SaveChangesAsync(ct);
                return Results.Created($"/shopping-lists/{list.Id}", ShoppingItemResponse.From(item));
            default:
                throw LocationAccess.Invalid("target", "unknown_value");
        }
    }

    private static async Task<IResult> Delete(Guid id, ModeSyncDbContext db, CurrentUser me, CancellationToken ct)
    {
        var (poll, member) = await LoadAsync(db, me, id, LocationRole.Member, ct);
        if (poll.AuthorId != me.UserId && member.Role < LocationRole.Editor)
        {
            throw new AppException(ErrorKind.Forbidden, "location_role_required");
        }

        db.Polls.Remove(poll);
        await db.SaveChangesAsync(ct);
        return Results.NoContent();
    }

    private static void EnsureOpen(Poll poll)
    {
        if (poll.Status == PollStatus.Closed)
        {
            throw new AppException(ErrorKind.Conflict, "poll_closed");
        }
    }

    private static async Task<(Poll Poll, LocationMember Member)> LoadAsync(ModeSyncDbContext db, CurrentUser me, Guid id, LocationRole atLeast, CancellationToken ct)
    {
        var poll = await db.Polls.Include(p => p.Options).Include(p => p.Votes).SingleOrDefaultAsync(p => p.Id == id, ct)
            ?? throw new AppException(ErrorKind.NotFound, "poll_not_found");
        return (poll, await LocationAccess.RequireAsync(db, me, poll.LocationId, atLeast, ct));
    }

    /// <summary>Підрахунок за налаштуванням видимості; хто за що голосував — лише для неанонімних.</summary>
    private static PollResponse From(Poll p, Guid me)
    {
        var mine = p.Votes.Where(v => v.UserId == me).Select(v => v.OptionId).ToList();
        var visible = p.Status == PollStatus.Closed || p.AuthorId == me || p.ResultsVisibility switch
        {
            PollResultsVisibility.Always => true,
            PollResultsVisibility.AfterVote => mine.Count > 0,
            _ => false,
        };
        return new(
            p.Id, p.LocationId, p.AuthorId, p.Question, p.Description, p.MultipleChoice, p.IsAnonymous, p.AllowMemberOptions, p.ResultsVisibility,
            p.ClosesAt, p.Status, p.ClosedAt, p.WinningOptionId, mine, p.Votes.Select(v => v.UserId).Distinct().Count(), visible,
            [.. p.Options.OrderBy(o => o.SortOrder).Select(o => new PollOptionResponse(
                o.Id, o.Text, o.AddedBy, o.SortOrder,
                visible ? p.Votes.Count(v => v.OptionId == o.Id) : null,
                visible && !p.IsAnonymous ? [.. p.Votes.Where(v => v.OptionId == o.Id).Select(v => v.UserId)] : null))],
            p.CreatedAt, p.Version);
    }
}
