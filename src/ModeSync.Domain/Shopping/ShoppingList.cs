using ModeSync.Domain.Tasks;

namespace ModeSync.Domain.Shopping;

/// <summary>Як ділиться вартість між учасниками (спільне для покупок і витрат).</summary>
public enum SplitMode
{
    None,
    EqualAll,
    EqualSelected,
    CustomAmounts,
    Percent,
}

public enum ShoppingGrouping
{
    None,
    StoreSection,
    Priority,
}

public enum ShoppingListVisibility
{
    Shared,
    Private,
}

public enum ShoppingListStatus
{
    Active,
    Completed,
    Archived,
}

public enum ShoppingMoveMode
{
    Move,
    Copy,
}

public enum ShoppingPriority
{
    Urgent,
    Normal,
    Someday,
}

/// <summary>
/// Єдиний тип списку покупок: назва, позиції й необов'язкові налаштування (термін, відповідальні, бюджет, розподіл,
/// групування, видимість), які можна змінювати будь-коли. Окремих «видів списків» немає.
/// </summary>
public class ShoppingList : Entity, ILocationScoped
{
    public const int TitleMaxLength = 120;

    public Guid LocationId { get; set; }

    public Guid CreatedBy { get; set; }

    public required string Title { get; set; }

    public string? Icon { get; set; }

    public string? Color { get; set; }

    public DuePreset DuePreset { get; set; }

    public DateTimeOffset? DueAt { get; set; }

    public AssigneeMode AssigneeMode { get; set; }

    public List<Guid> AssigneeUserIds { get; set; } = [];

    public decimal? Budget { get; set; }

    public string? Currency { get; set; }

    public ShoppingGrouping Grouping { get; set; }

    public Guid? DefaultCategoryId { get; set; }

    public SplitMode DefaultSplitMode { get; set; }

    public List<Guid> DefaultSplitUserIds { get; set; } = [];

    public ShoppingListVisibility Visibility { get; set; }

    public ShoppingListStatus Status { get; set; }

    public Guid? ExpenseId { get; set; }

    public List<ShoppingItem> Items { get; } = [];
}

/// <summary>Позиція: обов'язкова лише назва.</summary>
public class ShoppingItem : Entity, ILocationScoped
{
    public const int NameMaxLength = 200;

    public Guid ListId { get; set; }

    /// <summary>Локація списку — для фільтра доступу й журналу змін.</summary>
    public Guid LocationId { get; set; }

    public Guid AddedBy { get; set; }

    public required string Name { get; set; }

    public decimal? Quantity { get; set; }

    public string? Unit { get; set; }

    public string? StoreSection { get; set; }

    public decimal? EstimatedPrice { get; set; }

    public decimal? ActualPrice { get; set; }

    public ShoppingPriority Priority { get; set; } = ShoppingPriority.Normal;

    public string? Note { get; set; }

    public string? Url { get; set; }

    public SplitMode? SplitMode { get; set; }

    public List<Guid>? SplitUserIds { get; set; }

    public Guid? ExpenseId { get; set; }

    public bool IsRecurring { get; set; }

    public Guid? SourceRecipeId { get; set; }

    /// <summary>Копія цієї позиції в іншому списку: «куплено» в одній ставить «куплено» й у другій.</summary>
    public Guid? LinkedItemId { get; set; }

    public bool IsBought { get; set; }

    public Guid? BoughtBy { get; set; }

    public DateTimeOffset? BoughtAt { get; set; }

    public int SortOrder { get; set; }
}
