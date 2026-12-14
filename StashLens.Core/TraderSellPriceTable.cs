using System.Text.Json;
using StashLens.Models;

namespace StashLens.Recognition;

internal readonly record struct TraderStackPrice(int Rubles, int Quantity);

/// <summary>Item-bound handbook prices and rouble sell rates from the verified library.</summary>
internal sealed class TraderSellPriceTable
{
    private sealed record RoundPrice(int BasePrice, int StackLimit);
    private readonly Dictionary<string, RoundPrice> _rounds = new(StringComparer.Ordinal);
    public IReadOnlyList<int> Rates { get; }

    public TraderSellPriceTable(AmmoLibrary library, IReadOnlyList<VerifiedAmmoItem> trustedItems)
    {
        var rounds = library.Rounds.ToDictionary(row => row.ItemId, StringComparer.Ordinal);
        var quotes = new List<(string Trader, int BasePrice, int Price)>();
        var loose = trustedItems.Where(item => !item.IsPack && item.Width == 1 && item.Height == 1).Distinct().ToArray();
        Rates = [];
        foreach (var item in loose)
        {
            if (!rounds.TryGetValue(item.ItemId, out var row) || row.Calibre != item.Calibre
                || AmmoCatalog.Normalize(row.Code) != AmmoCatalog.Normalize(item.Code)
                || !ReadInt(row.Market, "basePrice", out int basePrice) || basePrice <= 0
                || !ReadInt(row.Stats, "stackMaxSize", out int stackLimit) || stackLimit is < 1 or > 1000
                || !_rounds.TryAdd(item.ItemId, new(basePrice, stackLimit))
                || !row.Market.TryGetProperty("sellToTrader", out var offers) || offers.ValueKind != JsonValueKind.Array)
                return;

            var traders = new HashSet<string>(StringComparer.Ordinal);
            foreach (var offer in offers.EnumerateArray())
            {
                if (offer.ValueKind != JsonValueKind.Object
                    || !offer.TryGetProperty("currency", out var currency) || currency.ValueKind != JsonValueKind.String
                    || currency.GetString() != "RUB") continue;
                if (!offer.TryGetProperty("trader", out var seller) || seller.ValueKind != JsonValueKind.String
                    || seller.GetString() is not { Length: 24 } trader || !traders.Add(trader)
                    || !ReadInt(offer, "price", out int price) || price < 0) return;
                quotes.Add((trader, basePrice, price));
            }
        }

        // Require the vendor's per-round quotes to be consistent across the
        // whole trusted registry. Vendors with the same rate are equivalent.
        Rates = quotes.GroupBy(quote => quote.Trader, StringComparer.Ordinal)
            .Where(group => group.Count() == loose.Length && group.Select(quote => quote.BasePrice).Distinct().Count() >= 8)
            .SelectMany(group => Enumerable.Range(1, 100).Where(rate =>
                group.All(quote => (long)quote.BasePrice * rate / 100 == quote.Price)))
            .Distinct().Order().ToArray();
    }

    public bool Matches(string itemId, TraderStackPrice stack, int rate)
        => _rounds.TryGetValue(itemId, out var round) && stack.Quantity <= round.StackLimit
            && (long)round.BasePrice * rate * stack.Quantity / 100 == stack.Rubles;

    private static bool ReadInt(JsonElement node, string property, out int number)
    {
        number = 0;
        return node.ValueKind == JsonValueKind.Object && node.TryGetProperty(property, out var value)
            && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out number);
    }
}
