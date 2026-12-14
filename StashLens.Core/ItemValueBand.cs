namespace StashLens.Recognition;

public enum ItemValueBand { Unavailable, Low, Medium, High, VeryHigh, Neutral }

public sealed record ItemValueThresholds(int RedPerSlot, int OrangePerSlot, int GreenPerSlot, int PurpleTotal)
{
    public static ItemValueThresholds Default { get; } = new(0, 5_000, 15_000, 100_000);

    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsValid => RedPerSlot >= 0 && OrangePerSlot > RedPerSlot && GreenPerSlot > OrangePerSlot && PurpleTotal > 0;
}

public static class ItemValueBands
{
    public static int? DisplayedPrice(ItemQuote item) => item.Market24h ?? item.TraderRubles;

    public static int? PricePerSlot(ItemQuote item) => DisplayedPrice(item) / Math.Max(1, item.Width * item.Height);

    public static ItemValueBand Classify(ItemQuote item, ItemValueThresholds? thresholds = null)
    {
        var limits = thresholds is { IsValid: true } ? thresholds : ItemValueThresholds.Default;
        if (DisplayedPrice(item) >= limits.PurpleTotal) return ItemValueBand.VeryHigh;
        return PricePerSlot(item) switch
        {
            null => ItemValueBand.Unavailable,
            int value when value >= limits.GreenPerSlot => ItemValueBand.High,
            int value when value >= limits.OrangePerSlot => ItemValueBand.Medium,
            int value when value >= limits.RedPerSlot => ItemValueBand.Low,
            _ => ItemValueBand.Neutral
        };
    }
}
