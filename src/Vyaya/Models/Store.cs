using SQLite;

namespace Vyaya.Models;

[Table("Stores")]
public class Store
{
    [PrimaryKey, AutoIncrement]
    public int Id { get; set; }

    [NotNull, MaxLength(120)]
    public string Name { get; set; } = string.Empty;

    [Indexed(Unique = true), NotNull, MaxLength(120)]
    public string NormalizedName { get; set; } = string.Empty;

    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;

    public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;
}
