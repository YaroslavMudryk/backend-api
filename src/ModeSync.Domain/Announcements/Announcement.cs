namespace ModeSync.Domain.Announcements;

/// <summary>Коротке повідомлення для всіх учасників локації.</summary>
public class Announcement : Entity, ILocationScoped
{
    public const int TitleMaxLength = 120;

    public const int BodyMaxLength = 4000;

    public Guid LocationId { get; set; }

    public Guid AuthorId { get; set; }

    public string? Title { get; set; }

    public required string Body { get; set; }

    public bool IsPinned { get; set; }

    /// <summary>Важливе: push навіть тим, хто вимкнув звичайні сповіщення.</summary>
    public bool IsImportant { get; set; }

    /// <summary>Після цього оголошення в архіві.</summary>
    public DateTimeOffset? ExpiresAt { get; set; }

    public List<AnnouncementRead> Reads { get; } = [];
}

/// <summary>Хто й коли прочитав; один запис на людину.</summary>
public class AnnouncementRead
{
    public Guid AnnouncementId { get; set; }

    public Guid UserId { get; set; }

    public DateTimeOffset ReadAt { get; set; }
}

public enum PollResultsVisibility
{
    Always,
    AfterVote,
    AfterClose,
}

public enum PollStatus
{
    Open,
    Closed,
}

public class Poll : Entity, ILocationScoped
{
    public const int QuestionMaxLength = 200;

    public const int OptionMaxLength = 120;

    public const int MaxOptions = 20;

    public Guid LocationId { get; set; }

    public Guid AuthorId { get; set; }

    public required string Question { get; set; }

    public string? Description { get; set; }

    public bool MultipleChoice { get; set; }

    public bool IsAnonymous { get; set; }

    public bool AllowMemberOptions { get; set; }

    public PollResultsVisibility ResultsVisibility { get; set; } = PollResultsVisibility.AfterVote;

    public DateTimeOffset? ClosesAt { get; set; }

    public PollStatus Status { get; set; }

    public DateTimeOffset? ClosedAt { get; set; }

    public Guid? WinningOptionId { get; set; }

    public List<PollOption> Options { get; } = [];

    public List<PollVote> Votes { get; } = [];

    /// <summary>Закрити й визначити переможця: варіант з найбільшою кількістю голосів, якщо він один такий.</summary>
    public void Close(DateTimeOffset now)
    {
        (Status, ClosedAt) = (PollStatus.Closed, now);
        var counts = Options.Select(o => (o.Id, Count: Votes.Count(v => v.OptionId == o.Id))).OrderByDescending(x => x.Count).ToList();
        WinningOptionId = counts is [var top, ..] && top.Count > 0 && (counts.Count == 1 || counts[1].Count < top.Count) ? top.Id : null;
    }
}

public class PollOption
{
    public Guid Id { get; set; } = Guid.CreateVersion7();

    public Guid PollId { get; set; }

    public required string Text { get; set; }

    public Guid AddedBy { get; set; }

    public int SortOrder { get; set; }
}

/// <summary>Голос; <see cref="UserId"/> зберігається завжди (унікальність), але для анонімних не віддається в API.</summary>
public class PollVote
{
    public Guid PollId { get; set; }

    public Guid OptionId { get; set; }

    public Guid UserId { get; set; }

    public DateTimeOffset VotedAt { get; set; }
}
