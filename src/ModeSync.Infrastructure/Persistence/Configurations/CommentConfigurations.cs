using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using ModeSync.Domain.Comments;
using ModeSync.Domain.Locations;
using ModeSync.Domain.Users;

namespace ModeSync.Infrastructure.Persistence.Configurations;

internal sealed class CommentConfiguration : IEntityTypeConfiguration<Comment>
{
    public void Configure(EntityTypeBuilder<Comment> builder)
    {
        builder.HasOne<Location>().WithMany().HasForeignKey(c => c.LocationId);
        builder.HasOne<User>().WithMany().HasForeignKey(c => c.AuthorId).OnDelete(DeleteBehavior.Restrict);
        builder.Property(c => c.TargetType).HasMaxLength(20);
        builder.Property(c => c.Body).HasMaxLength(Comment.BodyMaxLength);
        builder.HasIndex(c => new { c.TargetType, c.TargetId, c.CreatedAt });
    }
}

internal sealed class ReactionConfiguration : IEntityTypeConfiguration<Reaction>
{
    public void Configure(EntityTypeBuilder<Reaction> builder)
    {
        builder.HasKey(r => new { r.TargetType, r.TargetId, r.UserId, r.Emoji });
        builder.Property(r => r.TargetType).HasMaxLength(20);
        builder.Property(r => r.Emoji).HasMaxLength(20);
        builder.HasOne<User>().WithMany().HasForeignKey(r => r.UserId);
        builder.HasOne<Location>().WithMany().HasForeignKey(r => r.LocationId);
        builder.HasIndex(r => new { r.LocationId, r.CreatedAt });
    }
}
