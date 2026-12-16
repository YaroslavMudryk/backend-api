using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using ModeSync.Domain.Locations;
using ModeSync.Domain.Money;
using ModeSync.Domain.Shopping;
using ModeSync.Domain.Users;

namespace ModeSync.Infrastructure.Persistence.Configurations;

internal sealed class ShoppingListConfiguration : IEntityTypeConfiguration<ShoppingList>
{
    public void Configure(EntityTypeBuilder<ShoppingList> builder)
    {
        builder.HasOne<Location>().WithMany().HasForeignKey(l => l.LocationId);
        builder.HasOne<User>().WithMany().HasForeignKey(l => l.CreatedBy).OnDelete(DeleteBehavior.Restrict);
        builder.HasMany(l => l.Items).WithOne().HasForeignKey(i => i.ListId);
        builder.HasOne<ExpenseCategory>().WithMany().HasForeignKey(l => l.DefaultCategoryId).OnDelete(DeleteBehavior.SetNull);
        builder.HasOne<Expense>().WithMany().HasForeignKey(l => l.ExpenseId).OnDelete(DeleteBehavior.SetNull);
        builder.Property(l => l.Title).HasMaxLength(ShoppingList.TitleMaxLength);
        builder.Property(l => l.Icon).HasMaxLength(40);
        builder.Property(l => l.Color).HasMaxLength(7);
        builder.Property(l => l.Currency).HasMaxLength(3);
        foreach (var e in (string[])[nameof(ShoppingList.DuePreset), nameof(ShoppingList.AssigneeMode), nameof(ShoppingList.Grouping),
            nameof(ShoppingList.DefaultSplitMode), nameof(ShoppingList.Visibility), nameof(ShoppingList.Status)])
        {
            builder.Property(e).HasMaxLength(20);
        }
    }
}

internal sealed class ShoppingItemConfiguration : IEntityTypeConfiguration<ShoppingItem>
{
    public void Configure(EntityTypeBuilder<ShoppingItem> builder)
    {
        builder.HasOne<User>().WithMany().HasForeignKey(i => i.AddedBy).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<User>().WithMany().HasForeignKey(i => i.BoughtBy).OnDelete(DeleteBehavior.SetNull);
        builder.HasOne<Expense>().WithMany().HasForeignKey(i => i.ExpenseId).OnDelete(DeleteBehavior.SetNull);
        builder.Property(i => i.Name).HasMaxLength(ShoppingItem.NameMaxLength);
        builder.Property(i => i.Quantity).HasPrecision(12, 3);
        builder.Property(i => i.Unit).HasMaxLength(20);
        builder.Property(i => i.StoreSection).HasMaxLength(60);
        builder.Property(i => i.Note).HasMaxLength(1000);
        builder.Property(i => i.Url).HasMaxLength(1000);
        builder.Property(i => i.Priority).HasMaxLength(20);
        builder.Property(i => i.SplitMode).HasMaxLength(20);
        builder.HasIndex(i => new { i.ListId, i.SortOrder });
    }
}
