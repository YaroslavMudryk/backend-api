namespace ModeSync.Domain.Comments;

public enum CommentTarget
{
    Announcement,
    Poll,
    Task,
}

public enum ReactionTarget
{
    Announcement,
    Poll,
    Task,
    Comment,
}

/// <summary>Фіксований набір реакцій: 👍 ❤️ 😂 🙏 👀 🔥.</summary>
public enum ReactionEmoji
{
    ThumbsUp,
    Heart,
    Laugh,
    Pray,
    Eyes,
    Fire,
}

/// <summary>Плаский текстовий коментар; видимість наслідує об'єкт.</summary>
public class Comment : Entity, ILocationScoped
{
    public const int BodyMaxLength = 2000;

    public static readonly TimeSpan EditWindow = TimeSpan.FromMinutes(15);

    public Guid LocationId { get; set; }

    public CommentTarget TargetType { get; set; }

    public Guid TargetId { get; set; }

    public Guid AuthorId { get; set; }

    public required string Body { get; set; }

    public DateTimeOffset? EditedAt { get; set; }
}

/// <summary>Реакція; одна людина може поставити кілька різних на той самий об'єкт.</summary>
public class Reaction
{
    public ReactionTarget TargetType { get; set; }

    public Guid TargetId { get; set; }

    public Guid UserId { get; set; }

    public ReactionEmoji Emoji { get; set; }

    public Guid LocationId { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
}
