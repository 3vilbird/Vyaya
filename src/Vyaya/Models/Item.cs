using SQLite;

namespace Vyaya.Models;

[Table("Items")]
public class Item
{
    [PrimaryKey, AutoIncrement]
    public int Id { get; set; }

    [NotNull, MaxLength(160)]
    public string Name { get; set; } = string.Empty;

    [Indexed(Unique = true), NotNull, MaxLength(160)]
    public string NormalizedName { get; set; } = string.Empty;

    [NotNull, MaxLength(16)]
    public string DefaultUnit { get; set; } = ItemPriceUnits.Gram;

    [MaxLength(100)]
    public string? Category { get; set; }

    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;

    public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;
}
