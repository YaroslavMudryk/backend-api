namespace ModeSync.Domain.Recipes;

/// <summary>Рецепт локації: інгредієнти, кроки, теги й прапорець «потрібна електрика».</summary>
public class Recipe : Entity, ILocationScoped
{
    public const int TitleMaxLength = 160;

    public Guid LocationId { get; set; }

    public Guid? ZoneId { get; set; }

    public Guid CreatedBy { get; set; }

    public required string Title { get; set; }

    public string? Description { get; set; }

    public List<string> Steps { get; set; } = [];

    public int Servings { get; set; } = 1;

    public int? PrepMinutes { get; set; }

    public int? CookMinutes { get; set; }

    public bool RequiresPower { get; set; }

    public List<string> Equipment { get; set; } = [];

    public List<string> Tags { get; set; } = [];

    public string? PhotoUrl { get; set; }

    public List<RecipeIngredient> Ingredients { get; } = [];
}

public class RecipeIngredient
{
    public Guid Id { get; set; } = Guid.CreateVersion7();

    public Guid RecipeId { get; set; }

    public required string Name { get; set; }

    public decimal? Quantity { get; set; }

    public string? Unit { get; set; }

    public string? StoreSection { get; set; }

    public bool IsOptional { get; set; }

    public int SortOrder { get; set; }
}
