using System.Drawing;
using StashLens.Models;

namespace StashLens.Recognition;

/// <summary>Identify loose rounds when a trader price has replaced the inventory title.</summary>
internal sealed class PricedAmmoMatcher
{
    private const int Size = MaskedIconMatcher.TileDimension;
    private const int MinimumPixels = 64;
    private const double MinimumTexture = .977, MinimumColour = .94, MinimumMargin = .042;
    private const double TextureConflict = .006, ColourConflict = .015;
    private readonly Profile[] _profiles;
    private readonly bool _complete;
    private readonly HashSet<string> _unpicturedCalibres;
    private readonly VerifiedAmmoItem[] _unpictured;

    private sealed record Profile(VerifiedAmmoItem Item, MaskedIconReference Image, int[] BodyPixels);
    private sealed record Match(Profile Profile, double Texture, double Colour)
    {
        public double Score => Math.Min(Texture, Colour);
    }
    private sealed record Observation(Rectangle Bounds, Match[] Ranked, byte[] Pixels, bool[] Visible);
    private sealed record PricedObservation(Observation Image, SlotResult Body, TraderPriceLabel Label, TraderStackPrice? Stack);

    public PricedAmmoMatcher(IReadOnlyList<MaskedIconReference> references, IEnumerable<VerifiedAmmoItem> trustedItems)
    {
        var items = trustedItems.Where(item => !item.IsPack && item.Width == 1 && item.Height == 1)
            .Distinct().ToArray();
        var byId = references.GroupBy(image => image.ItemId).Where(group => group.Count() == 1)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);
        var profiles = new List<Profile>();
        var missing = new List<VerifiedAmmoItem>();
        foreach (var item in items)
        {
            if (byId.TryGetValue(item.ItemId, out var image) && image.Calibre == item.Calibre
                && AmmoCatalog.Normalize(image.Code) == AmmoCatalog.Normalize(item.Code))
            {
                int[] pixels = Enumerable.Range(0, Size * Size)
                    .Where(index => IsBodyPixel(index) && image.OpaqueMask[index] == 1).ToArray();
                if (pixels.Length >= MinimumPixels)
                {
                    profiles.Add(new(item, image, pixels));
                    continue;
                }
            }
            missing.Add(item);
        }

        _profiles = profiles.ToArray();
        _complete = items.Select(item => item.ItemId).Distinct(StringComparer.Ordinal).Count() == items.Length
            && missing.All(item => string.IsNullOrEmpty(item.BaseImageUrl) && string.IsNullOrEmpty(item.IconImageUrl)
                && string.IsNullOrEmpty(item.GridImageUrl));
        _unpicturedCalibres = missing.Select(item => item.Calibre).ToHashSet(StringComparer.Ordinal);
        _unpictured = missing.ToArray();
    }

    private static bool IsBodyPixel(int index)
    {
        int x = index % Size, y = index / Size;
        // Cover the price line and its shadow, the tall currency glyph and the stack count.
        return x is >= 2 and < 60 && y is >= 15 and < 60
            && (y < 49 || x < 41) && (y >= 19 || x >= 17);
    }

    public SlotResult Recognize(TraderPriceLabel price, Rectangle bounds, IReadOnlyList<AmmoEntry> catalog,
        int threshold, CancellationToken cancellation)
    {
        if (price.StockOffer) return Unknown(bounds, "Trader price: stock offer");
        return RecognizeBody(Observe(price, bounds, cancellation), catalog, threshold);
    }

    public Dictionary<Rectangle, SlotResult> RecognizeCells(PixelImage image, IReadOnlyList<Rectangle> cells,
        TraderPriceDigits digits, TraderSellPriceTable prices, IReadOnlyList<AmmoEntry> catalog,
        int threshold, CancellationToken cancellation, IEnumerable<AmmoPreference>? preferences, ILabelReader? priceRetry)
    {
        var results = new Dictionary<Rectangle, SlotResult>();
        var priced = new List<PricedObservation>();
        foreach (var bounds in cells)
        {
            cancellation.ThrowIfCancellationRequested();
            if (TraderPriceLabel.Find(image.Crop(bounds)) is not { } price) continue;
            if (price.StockOffer)
            {
                results[bounds] = Unknown(bounds, "Trader price: stock offer");
                continue;
            }

            var observation = Observe(price, bounds, cancellation);
            var body = RecognizeBody(observation, catalog, threshold);
            results[bounds] = body;
            // The verified price table and trader-rate inference use roubles.
            if (body.PlausibleAmmo && price.Currency == TraderCurrency.Roubles)
                priced.Add(new(observation, body, price, digits.Read(price)));
        }

        // The displayed vendor price must agree with several different
        // cartridges already recognised from their images on this frame.
        // Repeated stacks of a single round contribute only one identity.
        var anchors = priced.Where(slot => slot.Stack is not null && slot.Body.Decision != AmmoDecision.Unknown
                && slot.Image.Ranked[0].Texture >= .985 && slot.Image.Ranked[0].Colour >= .95)
            .GroupBy(slot => slot.Image.Ranked[0].Profile.Item.ItemId, StringComparer.Ordinal).ToArray();
        if (anchors.Length < 4) return results;
        var rates = prices.Rates.Select(rate => (Rate: rate, Matches: anchors.Count(group =>
            group.Any(slot => slot.Stack is { } stack && prices.Matches(group.Key, stack, rate)))))
            .OrderByDescending(rate => rate.Matches).ToArray();
        if (rates.Length == 0 || rates[0].Matches < 4 || rates[0].Matches * 4 < anchors.Length * 3
            || (rates.Length > 1 && rates[1].Matches >= 2)) return results;

        foreach (var slot in priced)
        {
            cancellation.ThrowIfCancellationRequested();
            var result = slot.Stack is { } stack
                ? Corroborate(slot, stack, prices, rates[0].Rate, catalog, threshold, preferences) : slot.Body;
            if (result.Decision == AmmoDecision.Unknown && priceRetry is not null
                && digits.Read(slot.Label, priceRetry, cancellation) is { } native && native != slot.Stack)
            {
                var retried = Corroborate(slot, native, prices, rates[0].Rate, catalog, threshold, preferences);
                if (!ReferenceEquals(retried, slot.Body)) result = retried;
            }
            results[slot.Image.Bounds] = result;
        }
        return results;
    }

    private Observation Observe(TraderPriceLabel price, Rectangle bounds, CancellationToken cancellation)
    {
        // Hold the price marker's alignment fixed for every candidate. Searching
        // for a different translation per sprite can align the wrong cartridge.
        var observed = new byte[Size * Size * 3];
        var visible = new bool[Size * Size];
        int left = Math.Max(0, -price.BodyOffset.X);
        int right = Math.Min(Size, price.Tile.Width - price.BodyOffset.X);
        for (int y = Math.Max(0, -price.BodyOffset.Y); y < Math.Min(Size, price.Tile.Height - price.BodyOffset.Y); y++)
        {
            int index = y * Size + left;
            int source = (y + price.BodyOffset.Y) * price.Tile.Width + left + price.BodyOffset.X;
            Array.Copy(price.Tile.Rgb, source * 3, observed, index * 3, (right - left) * 3);
            Array.Fill(visible, true, index, right - left);
        }

        var scores = new List<Match>(_profiles.Length);
        foreach (var profile in _profiles)
        {
            cancellation.ThrowIfCancellationRequested();
            scores.Add(Compare(profile, observed, visible));
        }
        return new(bounds, scores.OrderByDescending(match => match.Score).ToArray(), observed, visible);
    }

    private SlotResult RecognizeBody(Observation observation, IReadOnlyList<AmmoEntry> catalog, int threshold)
    {
        var ranked = observation.Ranked;
        var bounds = observation.Bounds;
        if (ranked.FirstOrDefault() is not { Score: >= .80 } best)
            return Unknown(bounds, "Trader price: no convincing loose-ammo image");

        var item = best.Profile.Item;
        var candidates = DescribeCandidates(ranked);
        string evidence = Describe(best);
        SlotResult Check(string reason) => Unknown(bounds, $"Trader price: {reason} ({evidence})", candidates);

        if (!_complete || _unpicturedCalibres.Contains(item.Calibre) || ranked.Any(match => match.Score < 0))
            return Check("image coverage incomplete");
        if (best.Texture < MinimumTexture || best.Colour < MinimumColour)
            return Check("weak body agreement");
        // Gold slot highlighting can shift raw colour without changing the
        // cartridge texture. A qualified rival that wins either comparison
        // by a meaningful amount prevents a colour-dependent identity swap.
        if (ranked.Any(match => match.Texture >= MinimumTexture && match.Colour >= MinimumColour
            && (match.Texture - best.Texture >= TextureConflict || match.Colour - best.Colour >= ColourConflict)))
            return Check("texture and colour disagree");
        foreach (var rival in ranked.Skip(1).TakeWhile(match => best.Score - match.Score < MinimumMargin))
        {
            if (!Separates(best.Profile, rival.Profile, observation.Pixels, observation.Visible))
                return Check($"ambiguous against {rival.Profile.Item.Code} ({rival.Profile.Item.Calibre})");
        }

        return Recommendation(best, bounds, catalog, threshold, $"verified cartridge image ({evidence})", candidates)
            ?? Check("missing verified statistics");
    }

    private SlotResult Corroborate(PricedObservation observation, TraderStackPrice stack, TraderSellPriceTable prices, int rate,
        IReadOnlyList<AmmoEntry> catalog, int threshold, IEnumerable<AmmoPreference>? preferences)
    {
        var ranked = observation.Image.Ranked;
        var body = observation.Body;
        if (!_complete || ranked.Any(match => match.Score < 0)) return body;

        var matchingPrices = ranked.Where(match => prices.Matches(match.Profile.Item.ItemId, stack, rate)).ToArray();
        var unpictured = _unpictured.Where(item => prices.Matches(item.ItemId, stack, rate)).ToArray();
        if (matchingPrices.Length == 0 && unpictured.Length == 0) return body;

        var plausible = matchingPrices.Where(match => match.Texture >= .92 && match.Colour >= .87
            && ranked[0].Score - match.Score <= .085).ToArray();
        var imageWinner = ranked[0].Profile.Item;
        string details = $"₽{stack.Rubles} for {stack.Quantity}, {rate}% sell rate";
        SlotResult Check(string reason) => Unknown(body.Bounds, $"Trader price: {reason} ({details})", body.Candidates);
        if (plausible.Length == 0) return Check("cartridge image conflicts with the stack price");

        // The original image-only proof still resolves equal prices. Otherwise
        // both sources must leave a single item identity among all alternatives.
        if (unpictured.Length == 0 && body.Decision != AmmoDecision.Unknown
            && plausible.Any(match => match.Profile.Item.ItemId == imageWinner.ItemId)) return body;
        if (plausible.Length != 1) return Check("stack price and artwork match multiple rounds");

        var matched = plausible[0];
        if (matched.Texture < .96 || matched.Colour < .91 || ranked[0].Score - matched.Score > .045)
            return Check("stack price has weak visual support");

        if (unpictured.Length > 0)
            return AgreedKeep(matched, unpictured, body.Bounds, catalog, threshold, preferences, details)
                ?? Check("same-price variants could require different decisions");

        return Recommendation(matched, body.Bounds, catalog, threshold,
            $"cartridge and stack price agree ({Describe(matched)}, {details})", DescribeCandidates(plausible))
            ?? Check("missing verified statistics");
    }

    private static Candidate[] DescribeCandidates(IEnumerable<Match> matches)
        => matches.Take(4).Select(match => new Candidate(match.Profile.Item.Code,
            match.Profile.Item.Calibre, 0, match.Texture, match.Score, false)).ToArray();

    private static string Describe(Match match)
        => $"{match.Profile.Item.Code} ({match.Profile.Item.Calibre}), texture {match.Texture:P1}, colour {match.Colour:P1}";

    private static SlotResult? AgreedKeep(Match match, IReadOnlyList<VerifiedAmmoItem> unpictured, Rectangle bounds,
        IReadOnlyList<AmmoEntry> catalog, int threshold, IEnumerable<AmmoPreference>? preferences, string details)
    {
        var item = match.Profile.Item;
        var alternatives = new[] { item }.Concat(unpictured).ToArray();
        // An unpictured same-price variant can support a green recommendation
        // only when each compatible identity clears the cutoff on its own.
        if (alternatives.Any(candidate => candidate.Calibre != item.Calibre
            || VerifiedEntry(candidate, catalog) is not { } entry || NonBallisticItems.IsExcluded(entry)
            || entry.Penetration < threshold
            || AmmoPreferenceRules.Resolve(entry.Code, entry.Calibre, preferences) == AmmoPreferenceMode.Blacklist))
            return null;
        var candidates = DescribeCandidates([match]).Concat(unpictured.Select(candidate =>
            new Candidate(candidate.Code, candidate.Calibre, 0, 0, 0, false))).ToArray();
        return new(bounds, AmmoDecision.Keep, null, item.Calibre, null, match.Score, false,
            $"Trader price: all compatible variants meet the cutoff ({details})", [], candidates);
    }

    private static AmmoEntry? VerifiedEntry(VerifiedAmmoItem item, IReadOnlyList<AmmoEntry> catalog)
    {
        var entries = catalog.Where(entry => entry.ItemId == item.ItemId && entry.Calibre == item.Calibre
            && AmmoCatalog.Normalize(entry.Code) == AmmoCatalog.Normalize(item.Code)).ToArray();
        return entries.Length == 1 && !entries[0].PenetrationDisputed && entries[0].Penetration == item.Penetration
            && entries[0].PenetrationApplicable == item.PenetrationApplicable ? entries[0] : null;
    }

    private static SlotResult? Recommendation(Match match, Rectangle bounds, IReadOnlyList<AmmoEntry> catalog,
        int threshold, string reason, IReadOnlyList<Candidate> candidates)
    {
        if (VerifiedEntry(match.Profile.Item, catalog) is not { } entry) return null;
        // Final recommendations pass through the same exclusions and saved
        // preferences as named inventory rounds.
        var decision = entry.Penetration >= threshold ? AmmoDecision.Keep : AmmoDecision.Sell;
        return new(bounds, decision, entry.Code, entry.Calibre, entry.Penetration, match.Score, false,
            $"Trader price: {reason}", [], candidates);
    }

    internal static SlotResult Unknown(Rectangle bounds, string reason, IReadOnlyList<Candidate>? candidates = null)
        => new(bounds, AmmoDecision.Unknown, null, null, null, 0, false, reason, [], candidates ?? [], candidates is not null);

    private static Match Compare(Profile profile, byte[] observed, bool[] visible)
    {
        Span<int> expectedSum = stackalloc int[3];
        Span<int> observedSum = stackalloc int[3];
        double expectedSquares = 0, observedSquares = 0, products = 0;
        int count = 0;
        byte[] source = profile.Image.BodyRgb;
        foreach (int pixel in profile.BodyPixels)
        {
            if (!visible[pixel]) continue;
            count++;
            int index = pixel * 3;
            for (int c = 0; c < 3; c++)
            {
                int a = source[index + c], b = observed[index + c];
                expectedSum[c] += a;
                observedSum[c] += b;
                expectedSquares += a * a;
                observedSquares += b * b;
                products += a * b;
            }
        }

        if (count < MinimumPixels || count < .95 * profile.BodyPixels.Length) return new(profile, -1, -1);
        double magnitude = Math.Sqrt(expectedSquares * observedSquares);
        double colour = magnitude == 0 ? 0 : 1 - (expectedSquares + observedSquares - 2 * products) / magnitude;
        for (int c = 0; c < 3; c++)
        {
            expectedSquares -= expectedSum[c] * (double)expectedSum[c] / count;
            observedSquares -= observedSum[c] * (double)observedSum[c] / count;
            products -= expectedSum[c] * (double)observedSum[c] / count;
        }
        double texture = expectedSquares < 4 * count || observedSquares < 4 * count
            ? 0 : products / Math.Sqrt(expectedSquares * observedSquares);
        return new(profile, Math.Clamp(texture, 0, 1), Math.Clamp(colour, 0, 1));
    }

    private static bool Separates(Profile best, Profile rival, byte[] observed, bool[] visible)
    {
        // Shared sprites can get equally high scores. The raw pixels where
        // the sprites differ must favour the leading identity, with no gain
        // adjustment and no contribution from the price or stack count.
        int differences = 0, separation = 0, bestError = 0, rivalError = 0;
        foreach (int pixel in best.BodyPixels)
        {
            if (!visible[pixel] || rival.Image.OpaqueMask[pixel] == 0) continue;
            int index = pixel * 3;
            int delta = ColourDistance(best.Image.BodyRgb, rival.Image.BodyRgb, index);
            if (delta < 3 * 18 * 18) continue;
            differences++;
            separation += delta;
            bestError += ColourDistance(best.Image.BodyRgb, observed, index);
            rivalError += ColourDistance(rival.Image.BodyRgb, observed, index);
        }
        return differences >= 12 && bestError <= .6 * separation && rivalError >= 1.7 * bestError;
    }

    private static int ColourDistance(byte[] first, byte[] second, int index)
    {
        int r = first[index] - second[index], g = first[index + 1] - second[index + 1];
        int b = first[index + 2] - second[index + 2];
        return r * r + g * g + b * b;
    }
}
