using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using ModeSync.Domain.Announcements;
using ModeSync.Domain.Locations;
using ModeSync.Domain.Users;

namespace ModeSync.Infrastructure.Persistence.Configurations;

internal sealed class AnnouncementConfiguration : IEntityTypeConfiguration<Announcement>
{
    public void Configure(EntityTypeBuilder<Announcement> builder)
    {
        builder.HasOne<Location>().WithMany().HasForeignKey(a => a.LocationId);
        builder.HasOne<User>().WithMany().HasForeignKey(a => a.AuthorId).OnDelete(DeleteBehavior.Restrict);
        builder.Property(a => a.Title).HasMaxLength(Announcement.TitleMaxLength);
        builder.Property(a => a.Body).HasMaxLength(Announcement.BodyMaxLength);
        builder.HasMany(a => a.Reads).WithOne().HasForeignKey(r => r.AnnouncementId);
        builder.HasIndex(a => new { a.LocationId, a.CreatedAt });
    }
}

internal sealed class AnnouncementReadConfiguration : IEntityTypeConfiguration<AnnouncementRead>
{
    public void Configure(EntityTypeBuilder<AnnouncementRead> builder)
    {
        builder.HasKey(r => new { r.AnnouncementId, r.UserId });
        builder.HasOne<User>().WithMany().HasForeignKey(r => r.UserId);
    }
}

internal sealed class PollConfiguration : IEntityTypeConfiguration<Poll>
{
    public void Configure(EntityTypeBuilder<Poll> builder)
    {
        builder.HasOne<Location>().WithMany().HasForeignKey(p => p.LocationId);
        builder.HasOne<User>().WithMany().HasForeignKey(p => p.AuthorId).OnDelete(DeleteBehavior.Restrict);
        builder.Property(p => p.Question).HasMaxLength(Poll.QuestionMaxLength);
        builder.Property(p => p.Description).HasMaxLength(Announcement.BodyMaxLength);
        builder.Property(p => p.ResultsVisibility).HasMaxLength(20);
        builder.Property(p => p.Status).HasMaxLength(20);
        builder.HasMany(p => p.Options).WithOne().HasForeignKey(o => o.PollId);
        builder.HasMany(p => p.Votes).WithOne().HasForeignKey(v => v.PollId);
        builder.HasIndex(p => new { p.Status, p.ClosesAt });
    }
}

internal sealed class PollOptionConfiguration : IEntityTypeConfiguration<PollOption>
{
    public void Configure(EntityTypeBuilder<PollOption> builder)
    {
        builder.Property(o => o.Text).HasMaxLength(Poll.OptionMaxLength);
        builder.HasOne<User>().WithMany().HasForeignKey(o => o.AddedBy).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class PollVoteConfiguration : IEntityTypeConfiguration<PollVote>
{
    public void Configure(EntityTypeBuilder<PollVote> builder)
    {
        builder.HasKey(v => new { v.PollId, v.OptionId, v.UserId });
        builder.HasOne<PollOption>().WithMany().HasForeignKey(v => v.OptionId);
        builder.HasOne<User>().WithMany().HasForeignKey(v => v.UserId);
    }
}
