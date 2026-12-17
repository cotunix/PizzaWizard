namespace PizzaWizard.Models.Menu;

/// <summary>A pizza size on the menu. Adding a size is a new row, not a code change.</summary>
public class Size
{
    /// <summary>Stable slug used by clients and in seed data, e.g. "small".</summary>
    public required string Id { get; set; }

    public required string Name { get; set; }

    /// <summary>Base price in whole cents (Small = 500). Integer cents avoid floating-point drift and sort/sum correctly in SQLite.</summary>
    public long BasePriceCents { get; set; }

    public int SortOrder { get; set; }

    public bool IsActive { get; set; } = true;
}
