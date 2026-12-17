using Microsoft.EntityFrameworkCore;
using ModeSync.Api.Locations;
using ModeSync.Api.Shopping;
using ModeSync.Application;
using ModeSync.Domain.Locations;
using ModeSync.Domain.Money;
using ModeSync.Infrastructure.Persistence;

namespace ModeSync.Api.Money;

public sealed record ContactRequest(string? Name, string? Phone = null, string? Email = null, string? Note = null, Guid? LinkedUserId = null);

public sealed record CurrencyBalance(string Currency, decimal OwedToMe, decimal IOwe, decimal Net);

public sealed record ContactResponse(Guid Id, Guid? LinkedUserId, string Name, string? Phone, string? Email, string? Note, IReadOnlyList<CurrencyBalance> Balance);

public sealed record DebtRequest(
    Guid? ContactId = null,
    DebtDirection? Direction = null,
    decimal? Amount = null,
    string? Currency = null,
    string? Description = null,
    DateTimeOffset? BorrowedAt = null,
    DateTimeOffset? DueAt = null,
    DebtStatus? Status = null);

public sealed record PaymentRequest(decimal? Amount, string? Note = null, DateTimeOffset? PaidAt = null);

/// <param name="Currency">Валюта моїх боргів (і їхніх, якщо <paramref name="TheirCurrency"/> не задано).</param>
/// <param name="TheirCurrency">Валюта боргів контакту переді мною, якщо інша.</param>
/// <param name="Rate">Скільки <paramref name="Currency"/> за 1 <paramref name="TheirCurrency"/>; людина підтверджує його в клієнті.</param>
public sealed record NetRequest(Guid? ContactId, string? Currency, string? TheirCurrency = null, decimal? Rate = null);

public sealed record PaymentResponse(Guid Id, decimal Amount, DateTimeOffset PaidAt, string? Note, Guid RecordedBy, PaymentConfirmation ConfirmationStatus, DateTimeOffset? ConfirmedAt);

public sealed record DebtEventResponse(DebtEventKind Kind, decimal? Amount, Guid UserId, DateTimeOffset At, string? Note);

/// <summary>Борг з мого погляду: напрямок, інша сторона (мій контакт або власник боргу) і чи я його вносив.</summary>
public sealed record DebtResponse(
    Guid Id, DebtDirection Direction, bool IsOwner, Guid? ContactId, Guid? CounterpartyUserId, string CounterpartyName, decimal Amount, string Currency,
    decimal RemainingAmount, string? Description, DebtStatus Status, bool AwaitingConfirmation, DateTimeOffset BorrowedAt, DateTimeOffset? DueAt,
    DateTimeOffset? SettledAt, Guid? ExpenseId, Guid? LocationId, IReadOnlyList<PaymentResponse>? Payments, IReadOnlyList<DebtEventResponse>? History, long Version);

public sealed record LocationBalance(Guid DebtorId, Guid CreditorId, string Currency, decimal Amount);

/// <summary>
/// Контакти й борги. Борг створюється без підтвердження іншої сторони; зареєстрований контакт бачить той самий борг з
/// протилежним напрямком. Погашення боржника чекає підтвердження, якщо кредитор його не вимкнув
/// (<c>require_repayment_confirmation</c>): сума вже зарахована, але борг закривається лише після підтвердження.
/// </summary>
public static class DebtEndpoints
{
    public static void MapDebtEndpoints(this RouteGroupBuilder api)
    {
        var group = api.MapGroup("").WithTags("Debts");
        group.MapGet("/contacts", Contacts);
        group.MapPost("/contacts", CreateContact);
        group.MapGet("/contacts/{id:guid}/debts", ContactDebts);
        group.MapGet("/debts", List);
        group.MapGet("/debts/summary", Summary);
        group.MapPost("/debts", Create);
        group.MapPost("/debts/net", Net);
        group.MapGet("/debts/{id:guid}", Get);
        group.MapPatch("/debts/{id:guid}", Update);
        group.MapPost("/debts/{id:guid}/payments", Pay);
        group.MapPost("/debt-payments/{id:guid}/confirm", (Guid id, ModeSyncDbContext db, CurrentUser me, TimeProvider time, CancellationToken ct) =>
            Decide(id, confirm: true, db, me, time, ct));
        group.MapPost("/debt-payments/{id:guid}/dispute", (Guid id, ModeSyncDbContext db, CurrentUser me, TimeProvider time, CancellationToken ct) =>
            Decide(id, confirm: false, db, me, time, ct));
        group.MapGet("/locations/{id:guid}/balances", Balances);
    }

    /// <summary>Мій контакт для зареєстрованого користувача; створюється з його імені, якщо ще немає.</summary>
    internal static async Task<Contact> ContactForAsync(ModeSyncDbContext db, Guid owner, Guid linkedUser, CancellationToken ct)
    {
        var existing = db.Contacts.Local.FirstOrDefault(c => c.UserId == owner && c.LinkedUserId == linkedUser)
            ?? await db.Contacts.FirstOrDefaultAsync(c => c.UserId == owner && c.LinkedUserId == linkedUser, ct);
        if (existing is not null)
        {
            return existing;
        }

        var user = await db.Users.Where(u => u.Id == linkedUser).Select(u => new { u.DisplayName, u.Email }).SingleAsync(ct);
        var contact = new Contact { UserId = owner, LinkedUserId = linkedUser, Name = Truncate(user.DisplayName ?? user.Email.Split('@')[0], Contact.NameMaxLength) };
        db.Contacts.Add(contact);
        return contact;
    }

    /// <summary>Борг від спільної витрати: власник — платник, напрямок «мені винні».</summary>
    internal static async Task<Debt> OpenAsync(
        ModeSyncDbContext db, Guid creditor, Guid debtor, decimal amount, string currency, string? description, Guid? expenseId, Guid? locationId, DateTimeOffset now, CancellationToken ct)
    {
        var contact = await ContactForAsync(db, creditor, debtor, ct);
        var debt = new Debt
        {
            UserId = creditor,
            ContactId = contact.Id,
            Direction = DebtDirection.OwesMe,
            Amount = amount,
            RemainingAmount = amount,
            Currency = currency,
            Description = description,
            BorrowedAt = now,
            ExpenseId = expenseId,
            LocationId = locationId,
        };
        debt.Events.Add(new DebtEvent { DebtId = debt.Id, Kind = DebtEventKind.Created, Amount = amount, UserId = creditor, At = now });
        db.Debts.Add(debt);
        return debt;
    }

    private static async Task<List<ContactResponse>> Contacts(ModeSyncDbContext db, CurrentUser me, CancellationToken ct)
    {
        var userId = me.UserId!.Value;
        var contacts = await db.Contacts.AsNoTracking().Where(c => c.UserId == userId).OrderBy(c => c.Name).ToListAsync(ct);
        var debts = await VisibleAsync(db, userId, open: true, ct);
        return [.. contacts.Select(c => FromContact(c, debts.Where(d => Counterparty(d, userId).UserId == c.LinkedUserId && c.LinkedUserId is not null || d.Debt.ContactId == c.Id), userId))];
    }

    private static async Task<IResult> CreateContact(ContactRequest request, ModeSyncDbContext db, CurrentUser me, CancellationToken ct)
    {
        var contact = await ContactAsync(request, db, me, ct);
        db.Contacts.Add(contact);
        await db.SaveChangesAsync(ct);
        return Results.Created($"/contacts/{contact.Id}", FromContact(contact, [], contact.UserId));
    }

    /// <summary>Новий контакт із перевіреними полями (ще не доданий у контекст).</summary>
    internal static async Task<Contact> ContactAsync(ContactRequest request, ModeSyncDbContext db, CurrentUser me, CancellationToken ct)
    {
        var contact = new Contact
        {
            UserId = me.UserId!.Value,
            Name = LocationAccess.Name(request.Name, Contact.NameMaxLength),
            Phone = request.Phone is null ? null : LocationAccess.Optional(request.Phone, 40, "phone"),
            Email = request.Email is null ? null : LocationAccess.Optional(request.Email, 254, "email"),
            Note = request.Note is null ? null : LocationAccess.Optional(request.Note, 1000, "note"),
        };
        if (request.LinkedUserId is { } linked)
        {
            // Пов'язати можна лише з людиною, з якою є спільна локація.
            var shared = await db.LocationMembers.AnyAsync(m => m.UserId == linked && me.LocationIds.Contains(m.LocationId), ct);
            contact.LinkedUserId = shared && linked != me.UserId ? linked : throw LocationAccess.Invalid("linked_user_id", "not_a_member");
        }

        return contact;
    }

    private static async Task<List<DebtResponse>> ContactDebts(Guid id, ModeSyncDbContext db, CurrentUser me, CancellationToken ct)
    {
        var userId = me.UserId!.Value;
        var contact = await db.Contacts.AsNoTracking().SingleOrDefaultAsync(c => c.Id == id && c.UserId == userId, ct)
            ?? throw new AppException(ErrorKind.NotFound, "contact_not_found");
        var debts = await VisibleAsync(db, userId, open: false, ct);
        return [.. debts.Where(d => d.Debt.ContactId == id || (contact.LinkedUserId is { } l && Counterparty(d, userId).UserId == l))
            .OrderByDescending(d => d.Debt.BorrowedAt).Select(d => From(d, userId, full: true))];
    }

    private static async Task<List<DebtResponse>> List(string? status, string? direction, ModeSyncDbContext db, CurrentUser me, CancellationToken ct)
    {
        var userId = me.UserId!.Value;
        var state = LocationAccess.Code<DebtStatus>(status, "status");
        var dir = LocationAccess.Code<DebtDirection>(direction, "direction");
        var debts = await VisibleAsync(db, userId, open: false, ct);
        return [.. debts.Where(d => (state is null || d.Debt.Status == state) && (dir is null || DirectionFor(d.Debt, userId) == dir))
            .OrderByDescending(d => d.Debt.BorrowedAt).Select(d => From(d, userId, full: false))];
    }

    /// <summary>Загальний баланс відкритих боргів за валютами.</summary>
    private static async Task<List<CurrencyBalance>> Summary(ModeSyncDbContext db, CurrentUser me, CancellationToken ct)
    {
        var userId = me.UserId!.Value;
        return Balance(await VisibleAsync(db, userId, open: true, ct), userId);
    }

    private static async Task<IResult> Create(DebtRequest request, ModeSyncDbContext db, CurrentUser me, TimeProvider time, CancellationToken ct)
    {
        var userId = me.UserId!.Value;
        var contactId = request.ContactId ?? throw LocationAccess.Invalid("contact_id", "required");
        if (!await db.Contacts.AnyAsync(c => c.Id == contactId && c.UserId == userId, ct))
        {
            throw LocationAccess.Invalid("contact_id", "not_found");
        }

        var amount = Money(request.Amount, "amount");
        var now = time.GetUtcNow();
        var debt = new Debt
        {
            UserId = userId,
            ContactId = contactId,
            Direction = request.Direction ?? throw LocationAccess.Invalid("direction", "required"),
            Amount = amount,
            RemainingAmount = amount,
            Currency = ShoppingEndpoints.Currency(request.Currency ?? await db.Users.Where(u => u.Id == userId).Select(u => u.DefaultCurrency).SingleAsync(ct)),
            Description = request.Description is null ? null : LocationAccess.Optional(request.Description, Expense.DescriptionMaxLength, "description"),
            BorrowedAt = request.BorrowedAt ?? now,
            DueAt = request.DueAt,
        };
        debt.Events.Add(new DebtEvent { DebtId = debt.Id, Kind = DebtEventKind.Created, Amount = amount, UserId = userId, At = now });
        db.Debts.Add(debt);
        await db.SaveChangesAsync(ct);
        await ExpenseEndpoints.DebtsCreatedAsync(db, [debt], userId, now, ct);
        return Results.Created($"/debts/{debt.Id}", await ResponseAsync(db, debt.Id, userId, ct));
    }

    private static async Task<DebtResponse> Get(Guid id, ModeSyncDbContext db, CurrentUser me, CancellationToken ct) =>
        await ResponseAsync(db, id, me.UserId!.Value, ct);

    /// <summary>Опис, термін, «пробачено» чи «закрито вручну» — лише той, хто вніс борг.</summary>
    private static async Task<DebtResponse> Update(Guid id, DebtRequest request, ModeSyncDbContext db, CurrentUser me, TimeProvider time, CancellationToken ct)
    {
        var userId = me.UserId!.Value;
        var debt = await LoadAsync(db, id, userId, ct);
        if (debt.UserId != userId)
        {
            throw new AppException(ErrorKind.Forbidden, "debt_owner_only");
        }

        var now = time.GetUtcNow();
        debt.Description = request.Description is null ? debt.Description : LocationAccess.Optional(request.Description, Expense.DescriptionMaxLength, "description");
        debt.DueAt = request.DueAt ?? debt.DueAt;
        var kind = DebtEventKind.Edited;
        switch (request.Status)
        {
            case DebtStatus.Forgiven:
                (debt.Status, debt.SettledAt, kind) = (DebtStatus.Forgiven, now, DebtEventKind.Forgiven);
                break;
            case DebtStatus.Settled when debt.RemainingAmount > 0:
                // «Закрити» — це погашення залишку, яке вносить власник: підтвердження не потрібне.
                AddPayment(debt, debt.RemainingAmount, userId, PaymentConfirmation.NotRequired, "settled", now);
                kind = DebtEventKind.Settled;
                break;
            case null:
                break;
            default:
                throw LocationAccess.Invalid("status", "unknown_value");
        }

        debt.Events.Add(new DebtEvent { DebtId = debt.Id, Kind = kind, UserId = userId, At = now });
        debt.Recalculate(now);
        await db.SaveChangesAsync(ct);
        if (kind == DebtEventKind.Settled && debt.Status == DebtStatus.Settled)
        {
            var (creditor, debtor) = await PartiesAsync(db, debt, ct);
            await ExpenseEndpoints.DebtAsync(db, debt, "debt.repaid", userId == creditor ? debtor : creditor, userId, now, ct);
        }
        return await ResponseAsync(db, id, userId, ct);
    }

    /// <summary>Часткове або повне погашення будь-якою стороною; від боржника — з запитом на підтвердження, якщо кредитор його не вимкнув.</summary>
    private static async Task<DebtResponse> Pay(Guid id, PaymentRequest request, ModeSyncDbContext db, CurrentUser me, TimeProvider time, CancellationToken ct)
    {
        var userId = me.UserId!.Value;
        var debt = await LoadAsync(db, id, userId, ct);
        if (debt.Status is DebtStatus.Settled or DebtStatus.Forgiven)
        {
            throw new AppException(ErrorKind.Conflict, "debt_closed");
        }

        var amount = Money(request.Amount, "amount");
        if (amount > debt.RemainingAmount)
        {
            throw LocationAccess.Invalid("amount", "more_than_remaining");
        }

        var (creditor, debtor) = await PartiesAsync(db, debt, ct);
        var confirmation = userId == debtor && creditor is { } c && await db.Users.Where(u => u.Id == c).Select(u => u.RequireRepaymentConfirmation).SingleAsync(ct)
            ? PaymentConfirmation.Pending : PaymentConfirmation.NotRequired;
        var now = time.GetUtcNow();
        AddPayment(debt, amount, userId, confirmation, request.Note is null ? null : LocationAccess.Optional(request.Note, 300, "note"), request.PaidAt ?? now);
        debt.Recalculate(now);
        await db.SaveChangesAsync(ct);
        if (confirmation == PaymentConfirmation.Pending)
        {
            await ExpenseEndpoints.DebtAsync(db, debt, "debt.payment_pending", creditor, userId, now, ct);
        }
        else if (debt.Status == DebtStatus.Settled)
        {
            await ExpenseEndpoints.DebtAsync(db, debt, "debt.repaid", userId == creditor ? debtor : creditor, userId, now, ct);
        }
        return await ResponseAsync(db, id, userId, ct);
    }

    /// <summary>Кредитор підтверджує (борг може закритися) або каже «не отримував» — сума повертається в залишок.</summary>
    private static async Task<DebtResponse> Decide(Guid paymentId, bool confirm, ModeSyncDbContext db, CurrentUser me, TimeProvider time, CancellationToken ct)
    {
        var userId = me.UserId!.Value;
        var debtId = await db.DebtPayments.Where(p => p.Id == paymentId).Select(p => (Guid?)p.DebtId).SingleOrDefaultAsync(ct)
            ?? throw new AppException(ErrorKind.NotFound, "debt_payment_not_found");
        var debt = await LoadAsync(db, debtId, userId, ct);
        var (creditor, _) = await PartiesAsync(db, debt, ct);
        if (creditor != userId)
        {
            throw new AppException(ErrorKind.Forbidden, "creditor_only");
        }

        var payment = debt.Payments.Single(p => p.Id == paymentId);
        if (payment.ConfirmationStatus != PaymentConfirmation.Pending)
        {
            throw new AppException(ErrorKind.Conflict, "debt_closed");
        }

        var now = time.GetUtcNow();
        (payment.ConfirmationStatus, payment.ConfirmedAt) = (confirm ? PaymentConfirmation.Confirmed : PaymentConfirmation.Disputed, now);
        debt.Events.Add(new DebtEvent { DebtId = debt.Id, Kind = confirm ? DebtEventKind.Confirmed : DebtEventKind.Disputed, Amount = payment.Amount, UserId = userId, At = now });
        debt.Recalculate(now);
        await db.SaveChangesAsync(ct);
        if (debt.Status == DebtStatus.Settled)
        {
            await ExpenseEndpoints.DebtAsync(db, debt, "debt.repaid", (await PartiesAsync(db, debt, ct)).Debtor, userId, now, ct);
        }
        return await ResponseAsync(db, debtId, userId, ct);
    }

    /// <summary>
    /// Згортання взаємних боргів з однією людиною в одній валюті (лише на прохання користувача): менша сторона гаситься
    /// повністю, більша — на ту саму суму. Погашення не потребують підтвердження: обидві сторони зменшуються однаково.
    /// </summary>
    private static async Task<List<DebtResponse>> Net(NetRequest request, ModeSyncDbContext db, CurrentUser me, TimeProvider time, CancellationToken ct)
    {
        var userId = me.UserId!.Value;
        var contact = await db.Contacts.AsNoTracking().SingleOrDefaultAsync(c => c.Id == request.ContactId && c.UserId == userId, ct)
            ?? throw new AppException(ErrorKind.NotFound, "contact_not_found");
        var currency = ShoppingEndpoints.Currency(request.Currency ?? "UAH");
        var theirCurrency = request.TheirCurrency is null ? currency : ShoppingEndpoints.Currency(request.TheirCurrency);
        var rate = theirCurrency == currency ? 1m : request.Rate is > 0 and var r ? r : throw LocationAccess.Invalid("rate", "required_for_two_currencies");
        var views = (await VisibleAsync(db, userId, open: true, ct, tracked: true))
            .Where(d => (d.Debt.Currency == currency || d.Debt.Currency == theirCurrency)
                && (d.Debt.ContactId == contact.Id || (contact.LinkedUserId is { } l && Counterparty(d, userId).UserId == l)))
            .OrderBy(d => d.Debt.BorrowedAt).ToList();
        var mine = views.Where(d => d.Debt.Currency == currency && DirectionFor(d.Debt, userId) == DebtDirection.IOwe).Select(d => d.Debt).ToList();
        var theirs = views.Where(d => d.Debt.Currency == theirCurrency && DirectionFor(d.Debt, userId) == DebtDirection.OwesMe).Select(d => d.Debt).ToList();
        // Сума в моїй валюті й та сама сума в їхній за курсом, до копійки й не більше залишку з кожного боку.
        var amount = Math.Min(mine.Sum(d => d.RemainingAmount), decimal.Round(theirs.Sum(d => d.RemainingAmount) * rate, 2));
        var theirAmount = Math.Min(theirs.Sum(d => d.RemainingAmount), decimal.Round(amount / rate, 2));
        if (amount <= 0 || theirAmount <= 0)
        {
            throw new AppException(ErrorKind.Conflict, "nothing_to_net");
        }

        var now = time.GetUtcNow();
        var note = rate == 1m ? null : $"1 {theirCurrency} = {rate.ToString(System.Globalization.CultureInfo.InvariantCulture)} {currency}";
        foreach (var (side, total) in (ValueTuple<List<Debt>, decimal>[])[(mine, amount), (theirs, theirAmount)])
        {
            var left = total;
            foreach (var debt in side.Where(d => d.RemainingAmount > 0))
            {
                var part = Math.Min(left, debt.RemainingAmount);
                AddPayment(debt, part, userId, PaymentConfirmation.NotRequired, "netting", now);
                debt.Events.Add(new DebtEvent { DebtId = debt.Id, Kind = DebtEventKind.Netted, Amount = part, UserId = userId, At = now, Note = note });
                debt.Recalculate(now);
                left -= part;
                if (left == 0)
                {
                    break;
                }
            }
        }

        await db.SaveChangesAsync(ct);
        return [.. views.Select(d => From(d, userId, full: false))];
    }

    /// <summary>Хто кому скільки винен у локації: відкриті борги від спільних витрат, згорнуті попарно за валютою.</summary>
    private static async Task<List<LocationBalance>> Balances(Guid id, ModeSyncDbContext db, CurrentUser me, CancellationToken ct)
    {
        await LocationAccess.RequireAsync(db, me, id, LocationRole.Viewer, ct);
        var debts = await db.Debts.AsNoTracking().Where(d => d.LocationId == id && d.RemainingAmount > 0 && d.Status != DebtStatus.Forgiven)
            .Join(db.Contacts, d => d.ContactId, c => c.Id, (d, c) => new { d.UserId, c.LinkedUserId, d.Direction, d.Currency, d.RemainingAmount })
            .Where(x => x.LinkedUserId != null).ToListAsync(ct);
        var pairs = debts.Select(x => x.Direction == DebtDirection.OwesMe
            ? (Debtor: x.LinkedUserId!.Value, Creditor: x.UserId, x.Currency, x.RemainingAmount)
            : (Debtor: x.UserId, Creditor: x.LinkedUserId!.Value, x.Currency, x.RemainingAmount));
        return [.. pairs
            .GroupBy(p => (A: p.Debtor.CompareTo(p.Creditor) < 0 ? p.Debtor : p.Creditor, B: p.Debtor.CompareTo(p.Creditor) < 0 ? p.Creditor : p.Debtor, p.Currency))
            .Select(g => (g.Key, Net: g.Sum(p => p.Debtor == g.Key.A ? p.RemainingAmount : -p.RemainingAmount)))
            .Where(x => x.Net != 0)
            .Select(x => x.Net > 0 ? new LocationBalance(x.Key.A, x.Key.B, x.Key.Currency, x.Net) : new LocationBalance(x.Key.B, x.Key.A, x.Key.Currency, -x.Net))];
    }

    private sealed record DebtView(Debt Debt, Contact Contact, string OwnerName);

    /// <summary>Мої борги й ті, де я — зареєстрований контакт іншої людини.</summary>
    /// <summary>Відкриті борги, де я одна зі сторін, з контактом (для «Потребує уваги»).</summary>
    internal static async Task<List<(Debt Debt, Contact Contact)>> OpenFor(ModeSyncDbContext db, Guid userId, CancellationToken ct) =>
        [.. (await VisibleAsync(db, userId, open: true, ct)).Select(d => (d.Debt, d.Contact))];

    private static async Task<List<DebtView>> VisibleAsync(ModeSyncDbContext db, Guid userId, bool open, CancellationToken ct, bool tracked = false)
    {
        var debts = tracked ? db.Debts : db.Debts.AsNoTracking();
        var rows = await debts.Include(d => d.Payments)
            .Join(db.Contacts, d => d.ContactId, c => c.Id, (d, c) => new { Debt = d, Contact = c })
            .Where(x => x.Debt.UserId == userId || x.Contact.LinkedUserId == userId)
            .Where(x => !open || x.Debt.Status == DebtStatus.Open || x.Debt.Status == DebtStatus.PartiallyPaid)
            .Join(db.Users, x => x.Debt.UserId, u => u.Id, (x, u) => new { x.Debt, x.Contact, u.DisplayName, u.Email })
            .ToListAsync(ct);
        return [.. rows.Select(r => new DebtView(r.Debt, r.Contact, r.DisplayName ?? r.Email.Split('@')[0]))];
    }

    private static async Task<Debt> LoadAsync(ModeSyncDbContext db, Guid id, Guid userId, CancellationToken ct)
    {
        var debt = await db.Debts.Include(d => d.Payments).Include(d => d.Events).SingleOrDefaultAsync(d => d.Id == id, ct)
            ?? throw new AppException(ErrorKind.NotFound, "debt_not_found");
        var visible = debt.UserId == userId || await db.Contacts.AnyAsync(c => c.Id == debt.ContactId && c.LinkedUserId == userId, ct);
        return visible ? debt : throw new AppException(ErrorKind.NotFound, "debt_not_found");
    }

    /// <summary>Кредитор і боржник як користувачі; незареєстрована сторона — <c>null</c>.</summary>
    internal static async Task<(Guid? Creditor, Guid? Debtor)> PartiesAsync(ModeSyncDbContext db, Debt debt, CancellationToken ct)
    {
        var other = await db.Contacts.Where(c => c.Id == debt.ContactId).Select(c => c.LinkedUserId).SingleAsync(ct);
        return debt.Direction == DebtDirection.OwesMe ? (debt.UserId, other) : (other, debt.UserId);
    }

    private static void AddPayment(Debt debt, decimal amount, Guid userId, PaymentConfirmation confirmation, string? note, DateTimeOffset at)
    {
        debt.Payments.Add(new DebtPayment { DebtId = debt.Id, Amount = amount, PaidAt = at, Note = note, RecordedBy = userId, ConfirmationStatus = confirmation });
        debt.Events.Add(new DebtEvent { DebtId = debt.Id, Kind = DebtEventKind.Payment, Amount = amount, UserId = userId, At = at, Note = confirmation == PaymentConfirmation.Pending ? "pending_confirmation" : note });
    }

    private static DebtDirection DirectionFor(Debt debt, Guid userId) =>
        debt.UserId == userId ? debt.Direction : debt.Direction == DebtDirection.OwesMe ? DebtDirection.IOwe : DebtDirection.OwesMe;

    private static (Guid? UserId, string Name) Counterparty(DebtView d, Guid userId) =>
        d.Debt.UserId == userId ? (d.Contact.LinkedUserId, d.Contact.Name) : (d.Debt.UserId, d.OwnerName);

    private static List<CurrencyBalance> Balance(IEnumerable<DebtView> debts, Guid userId) =>
        [.. debts.GroupBy(d => d.Debt.Currency).OrderBy(g => g.Key).Select(g =>
        {
            var owed = g.Where(d => DirectionFor(d.Debt, userId) == DebtDirection.OwesMe).Sum(d => d.Debt.RemainingAmount);
            var owe = g.Where(d => DirectionFor(d.Debt, userId) == DebtDirection.IOwe).Sum(d => d.Debt.RemainingAmount);
            return new CurrencyBalance(g.Key, owed, owe, owed - owe);
        })];

    private static ContactResponse FromContact(Contact c, IEnumerable<DebtView> debts, Guid userId) =>
        new(c.Id, c.LinkedUserId, c.Name, c.Phone, c.Email, c.Note, Balance(debts, userId));

    private static async Task<DebtResponse> ResponseAsync(ModeSyncDbContext db, Guid id, Guid userId, CancellationToken ct)
    {
        var debt = await db.Debts.AsNoTracking().Include(d => d.Payments).Include(d => d.Events).SingleAsync(d => d.Id == id, ct);
        var contact = await db.Contacts.AsNoTracking().SingleAsync(c => c.Id == debt.ContactId, ct);
        var owner = await db.Users.AsNoTracking().Where(u => u.Id == debt.UserId).Select(u => u.DisplayName ?? u.Email).SingleAsync(ct);
        return From(new DebtView(debt, contact, owner.Split('@')[0]), userId, full: true);
    }

    private static DebtResponse From(DebtView d, Guid userId, bool full)
    {
        var debt = d.Debt;
        var (counterpartyId, name) = Counterparty(d, userId);
        return new(
            debt.Id, DirectionFor(debt, userId), debt.UserId == userId, debt.UserId == userId ? debt.ContactId : null, counterpartyId, name,
            debt.Amount, debt.Currency, debt.RemainingAmount, debt.Description, debt.Status, debt.AwaitingConfirmation, debt.BorrowedAt, debt.DueAt,
            debt.SettledAt, debt.ExpenseId, debt.LocationId,
            full ? [.. debt.Payments.OrderBy(p => p.PaidAt).Select(p => new PaymentResponse(p.Id, p.Amount, p.PaidAt, p.Note, p.RecordedBy, p.ConfirmationStatus, p.ConfirmedAt))] : null,
            full ? [.. debt.Events.OrderBy(e => e.At).Select(e => new DebtEventResponse(e.Kind, e.Amount, e.UserId, e.At, e.Note))] : null,
            debt.Version);
    }

    private static decimal Money(decimal? value, string field) =>
        value is > 0 and var v ? decimal.Round(v, 2) == v ? v : throw LocationAccess.Invalid(field, "max_2_decimals") : throw LocationAccess.Invalid(field, "must_be_positive");

    private static string Truncate(string value, int max) => value.Length <= max ? value : value[..max];
}
