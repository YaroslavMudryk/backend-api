using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using ModeSync.Domain.Locations;
using ModeSync.Domain.Money;
using ModeSync.Domain.Shopping;
using ModeSync.Domain.Users;

namespace ModeSync.Infrastructure.Persistence.Configurations;

internal sealed class ExpenseConfiguration : IEntityTypeConfiguration<Expense>
{
    public void Configure(EntityTypeBuilder<Expense> builder)
    {
        builder.HasOne<User>().WithMany().HasForeignKey(e => e.UserId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<User>().WithMany().HasForeignKey(e => e.PaidBy).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Location>().WithMany().HasForeignKey(e => e.LocationId).OnDelete(DeleteBehavior.SetNull);
        builder.HasOne<ExpenseCategory>().WithMany().HasForeignKey(e => e.CategoryId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<ShoppingList>().WithMany().HasForeignKey(e => e.ShoppingListId).OnDelete(DeleteBehavior.SetNull);
        builder.HasMany(e => e.Tags).WithOne().HasForeignKey(t => t.ExpenseId);
        builder.HasMany(e => e.Shares).WithOne().HasForeignKey(s => s.ExpenseId);
        builder.Property(e => e.Currency).HasMaxLength(3);
        builder.Property(e => e.Description).HasMaxLength(Expense.DescriptionMaxLength);
        builder.Property(e => e.RecurrenceRule).HasMaxLength(200);
        builder.Property(e => e.SplitMode).HasMaxLength(20);
        builder.Ignore(e => e.Payer);
        builder.HasIndex(e => new { e.UserId, e.SpentAt });
        builder.HasIndex(e => new { e.LocationId, e.SpentAt });
        builder.HasOne<Expense>().WithMany().HasForeignKey(e => e.TemplateId).OnDelete(DeleteBehavior.SetNull);
        builder.HasIndex(e => new { e.TemplateId, e.SpentAt }).IsUnique().HasFilter("template_id IS NOT NULL");
    }
}

internal sealed class ExpenseCategoryConfiguration : IEntityTypeConfiguration<ExpenseCategory>
{
    /// <summary>Системні категорії: стабільні id, щоб клієнти й міграції могли на них посилатися.</summary>
    private static readonly (string Id, string? Parent, string Code, string Name, string Icon)[] System =
    [
        ("0195a000-0000-7000-8000-000000000001", null, "groceries", "Продукти", "cart"),
        ("0195a000-0000-7000-8000-000000000002", null, "utilities", "Комуналка", "home"),
        ("0195a000-0000-7000-8000-000000000003", "0195a000-0000-7000-8000-000000000002", "electricity", "Світло", "bolt"),
        ("0195a000-0000-7000-8000-000000000004", "0195a000-0000-7000-8000-000000000002", "water", "Вода", "droplet"),
        ("0195a000-0000-7000-8000-000000000005", "0195a000-0000-7000-8000-000000000002", "gas", "Газ", "flame"),
        ("0195a000-0000-7000-8000-000000000006", null, "transport", "Транспорт", "car"),
        ("0195a000-0000-7000-8000-000000000007", "0195a000-0000-7000-8000-000000000006", "fuel", "Паливо", "fuel"),
        ("0195a000-0000-7000-8000-000000000008", "0195a000-0000-7000-8000-000000000006", "car_service", "Обслуговування", "wrench"),
        ("0195a000-0000-7000-8000-000000000009", null, "household", "Дім", "sofa"),
        ("0195a000-0000-7000-8000-00000000000a", null, "health", "Здоров'я", "heart"),
        ("0195a000-0000-7000-8000-00000000000b", null, "leisure", "Розваги", "ticket"),
        ("0195a000-0000-7000-8000-00000000000c", null, "gifts", "Подарунки", "gift"),
        ("0195a000-0000-7000-8000-00000000000d", null, "other", "Інше", "dots"),
    ];

    public static readonly Guid Other = Guid.Parse("0195a000-0000-7000-8000-00000000000d");

    public void Configure(EntityTypeBuilder<ExpenseCategory> builder)
    {
        builder.ToTable("expense_categories");
        builder.HasOne<User>().WithMany().HasForeignKey(c => c.UserId);
        builder.HasOne<Location>().WithMany().HasForeignKey(c => c.LocationId);
        builder.HasOne<ExpenseCategory>().WithMany().HasForeignKey(c => c.ParentId).OnDelete(DeleteBehavior.Restrict);
        builder.Property(c => c.Code).HasMaxLength(40);
        builder.Property(c => c.Name).HasMaxLength(80);
        builder.Property(c => c.Icon).HasMaxLength(40);
        builder.Property(c => c.Color).HasMaxLength(7);
        builder.HasData(System.Select(c => new ExpenseCategory
        {
            Id = Guid.Parse(c.Id), ParentId = c.Parent is null ? null : Guid.Parse(c.Parent), Code = c.Code, Name = c.Name, Icon = c.Icon,
        }));
    }
}

internal sealed class TagConfiguration : IEntityTypeConfiguration<Tag>
{
    public void Configure(EntityTypeBuilder<Tag> builder)
    {
        builder.HasOne<User>().WithMany().HasForeignKey(t => t.UserId);
        builder.HasOne<Location>().WithMany().HasForeignKey(t => t.LocationId);
        builder.Property(t => t.Name).HasMaxLength(60);
        builder.HasIndex(t => new { t.UserId, t.LocationId, t.Name }).IsUnique().AreNullsDistinct(false);
    }
}

internal sealed class ExpenseTagConfiguration : IEntityTypeConfiguration<ExpenseTag>
{
    public void Configure(EntityTypeBuilder<ExpenseTag> builder)
    {
        builder.HasKey(t => new { t.ExpenseId, t.TagId });
        builder.HasOne<Tag>().WithMany().HasForeignKey(t => t.TagId);
    }
}

internal sealed class ExpenseBudgetConfiguration : IEntityTypeConfiguration<ExpenseBudget>
{
    public void Configure(EntityTypeBuilder<ExpenseBudget> builder)
    {
        builder.HasOne<User>().WithMany().HasForeignKey(b => b.UserId);
        builder.HasOne<Location>().WithMany().HasForeignKey(b => b.LocationId);
        builder.HasOne<ExpenseCategory>().WithMany().HasForeignKey(b => b.CategoryId);
        builder.Property(b => b.Currency).HasMaxLength(3);
        builder.Property(b => b.Period).HasMaxLength(10);
    }
}

internal sealed class ExpenseShareConfiguration : IEntityTypeConfiguration<ExpenseShare>
{
    public void Configure(EntityTypeBuilder<ExpenseShare> builder)
    {
        builder.HasOne<User>().WithMany().HasForeignKey(s => s.UserId).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(s => new { s.ExpenseId, s.UserId }).IsUnique();
        builder.HasOne<Debt>().WithMany().HasForeignKey(s => s.DebtId).OnDelete(DeleteBehavior.SetNull);
    }
}

internal sealed class ContactConfiguration : IEntityTypeConfiguration<Contact>
{
    public void Configure(EntityTypeBuilder<Contact> builder)
    {
        builder.HasOne<User>().WithMany().HasForeignKey(c => c.UserId);
        builder.HasOne<User>().WithMany().HasForeignKey(c => c.LinkedUserId).OnDelete(DeleteBehavior.SetNull);
        builder.Property(c => c.Name).HasMaxLength(Contact.NameMaxLength);
        builder.Property(c => c.Phone).HasMaxLength(40);
        builder.Property(c => c.Email).HasMaxLength(254);
        builder.Property(c => c.Note).HasMaxLength(1000);
        builder.HasIndex(c => new { c.UserId, c.LinkedUserId });
    }
}

internal sealed class DebtConfiguration : IEntityTypeConfiguration<Debt>
{
    public void Configure(EntityTypeBuilder<Debt> builder)
    {
        builder.HasOne<User>().WithMany().HasForeignKey(d => d.UserId);
        builder.HasOne<Contact>().WithMany().HasForeignKey(d => d.ContactId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Expense>().WithMany().HasForeignKey(d => d.ExpenseId).OnDelete(DeleteBehavior.SetNull);
        builder.HasOne<Location>().WithMany().HasForeignKey(d => d.LocationId).OnDelete(DeleteBehavior.SetNull);
        builder.HasMany(d => d.Payments).WithOne().HasForeignKey(p => p.DebtId);
        builder.HasMany(d => d.Events).WithOne().HasForeignKey(e => e.DebtId);
        builder.Property(d => d.Currency).HasMaxLength(3);
        builder.Property(d => d.Description).HasMaxLength(Expense.DescriptionMaxLength);
        builder.Property(d => d.Direction).HasMaxLength(10);
        builder.Property(d => d.Status).HasMaxLength(20);
        builder.Ignore(d => d.AwaitingConfirmation);
        builder.HasIndex(d => new { d.UserId, d.Status });
        builder.HasIndex(d => new { d.LocationId, d.Status });
    }
}

internal sealed class DebtPaymentConfiguration : IEntityTypeConfiguration<DebtPayment>
{
    public void Configure(EntityTypeBuilder<DebtPayment> builder)
    {
        builder.HasOne<User>().WithMany().HasForeignKey(p => p.RecordedBy).OnDelete(DeleteBehavior.Restrict);
        builder.Property(p => p.Note).HasMaxLength(300);
        builder.Property(p => p.ConfirmationStatus).HasMaxLength(20);
    }
}

internal sealed class DebtEventConfiguration : IEntityTypeConfiguration<DebtEvent>
{
    public void Configure(EntityTypeBuilder<DebtEvent> builder)
    {
        builder.HasOne<User>().WithMany().HasForeignKey(e => e.UserId).OnDelete(DeleteBehavior.Restrict);
        builder.Property(e => e.Kind).HasMaxLength(20);
        builder.Property(e => e.Note).HasMaxLength(300);
    }
}
