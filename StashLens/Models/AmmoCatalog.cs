using System.Text.Json;
using System.Text.RegularExpressions;
using StashLens.Recognition;

namespace StashLens.Models;

public sealed record AmmoEntry(string Code, string Calibre, int Penetration, bool PenetrationDisputed = false,
    bool CanonicalCalibreVerified = false, string? ItemId = null, string? IdentitySource = null,
    bool RequiresCalibreVerification = false, bool PenetrationApplicable = true);
public enum AmmoDecision { Keep, Sell, Unknown }

public sealed class AmmoCatalog
{
    private readonly Dictionary<string, List<AmmoEntry>> _entries;
    public IReadOnlyList<AmmoEntry> Entries { get; }
    public int Count => _entries.Values.Sum(x => x.Count);

    public AmmoCatalog(string file, string? identityLedgerFile = null)
    {
        var entries = JsonSerializer.Deserialize<List<AmmoEntry>>(File.ReadAllText(file),
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? throw new InvalidDataException("Empty ammo catalog");
        // Bundled rules cannot declare themselves verified. Identity evidence is
        // loaded separately from the independent item-ID/full-name ledger.
        entries = entries.Select(e => e with { CanonicalCalibreVerified = false,
            ItemId = null, IdentitySource = null, RequiresCalibreVerification = false }).ToList();
        if (identityLedgerFile is not null && File.Exists(identityLedgerFile))
        {
            var ledger = JsonSerializer.Deserialize<IdentityLedger>(File.ReadAllText(identityLedgerFile),
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
            if (ledger is null || string.IsNullOrWhiteSpace(ledger.Source) || ledger.Records is null
                || ledger.Records.Any(r => !Regex.IsMatch(r.ItemId ?? "", "^[a-f0-9]{24}$")
                    || string.IsNullOrWhiteSpace(r.Code) || string.IsNullOrWhiteSpace(r.CalibreFromFullName)
                    || string.IsNullOrWhiteSpace(r.FullName)))
                throw new InvalidDataException("Invalid independent ammunition identity ledger");
            entries = entries.Select(e =>
            {
                var names = ledger.Records.Where(r => Normalize(r.Code) == Normalize(e.Code)).ToArray();
                var loose = names.Where(r => !r.NameMentionsAmmoPack && !r.FullName.Contains("pcs", StringComparison.OrdinalIgnoreCase))
                    .DistinctBy(r => r.ItemId).ToArray();
                bool reused = names.Select(r => r.CalibreFromFullName).Distinct(StringComparer.Ordinal).Count() > 1;
                bool unique = Normalize(e.Code).Length > 2 && !reused && loose.Length == 1
                    && loose[0].CalibreFromFullName == e.Calibre;
                return e with { CanonicalCalibreVerified = unique,
                    ItemId = unique ? loose[0].ItemId : null,
                    IdentitySource = unique ? ledger.Source : null,
                    RequiresCalibreVerification = reused };
            }).ToList();
        }
        Entries = entries.Distinct().ToArray();
        _entries = Entries.GroupBy(x => Normalize(x.Code)).ToDictionary(x => x.Key, x => x.ToList());
    }

    private AmmoCatalog(IEnumerable<AmmoEntry> entries)
    {
        Entries = entries.Distinct().ToArray();
        _entries = Entries.GroupBy(x => Normalize(x.Code)).ToDictionary(x => x.Key, x => x.ToList());
    }

    /// <summary>Apply a validated complete loose-ammunition registry atomically.</summary>
    public AmmoCatalog WithCurrentItems(IReadOnlyList<VerifiedAmmoItem> items)
    {
        if (items.Count == 0) return this;
        if (items.Any(i => !Regex.IsMatch(i.ItemId, "^[a-f0-9]{24}$") || string.IsNullOrWhiteSpace(i.Code)
            || string.IsNullOrWhiteSpace(i.Calibre) || string.IsNullOrWhiteSpace(i.FullName)
            || i.Penetration is < 0 or > 1000)
            || items.GroupBy(i => (Normalize(i.Code), i.Calibre)).Any(g => g.Select(i => i.Penetration).Distinct().Count() > 1))
            throw new InvalidDataException("Conflicting or invalid current ammunition registry");
        var byName = items.GroupBy(i => Normalize(i.Code)).ToDictionary(g => g.Key, g => g.ToArray());
        var replacements = items.GroupBy(i => (Normalize(i.Code), i.Calibre)).Select(g =>
        {
            var item = g.First();
            var alternatives = byName[Normalize(item.Code)];
            bool reused = alternatives.Select(i => i.Calibre).Distinct(StringComparer.Ordinal).Count() > 1;
            bool unique = Normalize(item.Code).Length > 2 && !reused
                && alternatives.Select(i => i.ItemId).Distinct(StringComparer.Ordinal).Count() == 1;
            return new AmmoEntry(item.Code, item.Calibre, item.Penetration, false, unique,
                g.Select(i => i.ItemId).Distinct().Count() == 1 ? item.ItemId : null,
                "https://json.tarkov.dev/regular/items + items_en", reused,item.PenetrationApplicable);
        }).ToArray();
        var keys = replacements.Select(e => (Normalize(e.Code), e.Calibre)).ToHashSet();
        return new AmmoCatalog(Entries.Where(e => !keys.Contains((Normalize(e.Code), e.Calibre)))
            .Select(e => byName.TryGetValue(Normalize(e.Code), out var alternatives)
                && alternatives.Any(i => i.Calibre != e.Calibre)
                ? e with { CanonicalCalibreVerified = false, RequiresCalibreVerification = true } : e)
            .Concat(replacements));
    }

    private sealed record IdentityLedger(string Source, IdentityRecord[] Records);
    private sealed record IdentityRecord(string ItemId, string Code, string FullName,
        string CalibreFromFullName, bool NameMentionsAmmoPack);

    public static string Normalize(string s) => AmmoNames.NormalizeAlias(s);

    // Conservative: if the same short label occurs in calibres on opposite sides of the
    // threshold (e.g. PP or PS), it MUST NOT be classified from OCR alone.
    public (AmmoDecision Decision, string Description) Classify(string ocr, int threshold)
    {
        string key = Normalize(ocr);
        if (key.Length <= 2 || key is "FMJ" or "PS" or "PP" or "SP")
            return (AmmoDecision.Unknown, "Generic label; calibre required");
        if (!_entries.TryGetValue(key, out var matches))
            return (AmmoDecision.Unknown, "Not in catalog");
        if (matches.Count != 1 || matches.Any(e => e.RequiresCalibreVerification))
            return (AmmoDecision.Unknown, "Ambiguous across calibres");
        if (!matches[0].PenetrationApplicable)
            return (AmmoDecision.Unknown, "Penetration does not apply to this support round");
        if (matches[0].PenetrationDisputed)
            return (AmmoDecision.Unknown, "Penetration value needs current-source verification");
        if (matches[0].Penetration < threshold)
            return (AmmoDecision.Unknown, "SELL requires visual identity/calibre verification");
        return (AmmoDecision.Keep,
            $"{matches[0].Calibre} · Pen {matches[0].Penetration}");
    }
}
