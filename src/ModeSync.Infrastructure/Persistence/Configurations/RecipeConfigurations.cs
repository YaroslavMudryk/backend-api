using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using ModeSync.Domain.Locations;
using ModeSync.Domain.Recipes;
using ModeSync.Domain.Users;

namespace ModeSync.Infrastructure.Persistence.Configurations;

internal sealed class RecipeConfiguration : IEntityTypeConfiguration<Recipe>
{
    public void Configure(EntityTypeBuilder<Recipe> builder)
    {
        builder.HasOne<Location>().WithMany().HasForeignKey(r => r.LocationId);
        builder.HasOne<Zone>().WithMany().HasForeignKey(r => r.ZoneId).OnDelete(DeleteBehavior.SetNull);
        builder.HasOne<User>().WithMany().HasForeignKey(r => r.CreatedBy).OnDelete(DeleteBehavior.Restrict);
        builder.HasMany(r => r.Ingredients).WithOne().HasForeignKey(i => i.RecipeId);
        builder.Property(r => r.Title).HasMaxLength(Recipe.TitleMaxLength);
        builder.Property(r => r.Description).HasMaxLength(4000);
        builder.Property(r => r.PhotoUrl).HasMaxLength(1000);
    }
}

internal sealed class RecipeIngredientConfiguration : IEntityTypeConfiguration<RecipeIngredient>
{
    public void Configure(EntityTypeBuilder<RecipeIngredient> builder)
    {
        builder.ToTable("recipe_ingredients");
        builder.Property(i => i.Name).HasMaxLength(200);
        builder.Property(i => i.Quantity).HasPrecision(12, 3);
        builder.Property(i => i.Unit).HasMaxLength(20);
        builder.Property(i => i.StoreSection).HasMaxLength(60);
    }
}
