using SQLite;

namespace Vyaya.Models;

[Table("ItemPrices")]
public class ItemPrice
{
    [PrimaryKey, AutoIncrement]
    public int Id { get; set; }

    [Indexed, NotNull]
    public int ItemId { get; set; }

    [Indexed, NotNull]
    public int StoreId { get; set; }

    [NotNull]
    public decimal Quantity { get; set; }

    [NotNull, MaxLength(16)]
    public string Unit { get; set; } = ItemPriceUnits.Gram;

    [NotNull]
    public decimal Price { get; set; }

    public Guid? LastSourceExpenseId { get; set; }

    [Indexed, NotNull]
    public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;
}
