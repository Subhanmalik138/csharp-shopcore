using System.Text.Json;
using System.Text.Json.Serialization;

namespace ShopCore.Core;

/// <summary>Everything the shop remembers between runs, in one JSON document.</summary>
public sealed class ShopState
{
    public List<Product> Products { get; set; } = new();
    public List<Promotion> Promotions { get; set; } = new();
    public List<Cart> Carts { get; set; } = new();
    public List<Order> Orders { get; set; } = new();
    public List<Reservation> Reservations { get; set; } = new();
}

/// <summary>
/// JSON persistence with atomic replace: write to a temp file in the same
/// directory, then rename over the target. A crash mid-save leaves either
/// the old file or the new one, never a torn half-document — the difference
/// between "restart the CLI" and "the shop lost its orders".
/// </summary>
public sealed class JsonShopStore(string path)
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public string Path { get; } = path;

    public ShopState Load()
    {
        if (!File.Exists(Path)) return new ShopState();
        var json = File.ReadAllText(Path);
        try
        {
            return JsonSerializer.Deserialize<ShopState>(json, Options)
                   ?? throw new ShopException($"data file {Path} is empty or corrupt");
        }
        catch (JsonException ex)
        {
            throw new ShopException($"data file {Path} is corrupt: {ex.Message}");
        }
    }

    public void Save(ShopState state)
    {
        var dir = System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(Path))!;
        Directory.CreateDirectory(dir);
        var tmp = System.IO.Path.Combine(dir, $".{System.IO.Path.GetFileName(Path)}.{Guid.NewGuid():N}.tmp");
        File.WriteAllText(tmp, JsonSerializer.Serialize(state, Options));
        File.Move(tmp, Path, overwrite: true);
    }
}
