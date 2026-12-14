using System.Drawing;
using StashLens.Recognition;

namespace StashLens.Services;

internal sealed record CollectorScan(int Cells, IReadOnlySet<string> ItemIds, IReadOnlySet<string> PossibleItemIds);

internal sealed partial class ItemVisionReader
{
    // Share the image index and OCR session with cursor lookups.
    internal CollectorScan ScanCollector(Bitmap image, Size monitor, IReadOnlySet<string> required,
        bool rotated, CancellationToken token, IProgress<ScanProgress>? progress = null)
    {
        token.ThrowIfCancellationRequested();
        var icons = _icons ?? throw new InvalidOperationException("Prepare the item images before scanning.");
        var targets = _items.Where(item => required.Contains(item.Id)).ToArray();
        var byId = targets.ToDictionary(item => item.Id, StringComparer.Ordinal);
        var found = new HashSet<string>(StringComparer.Ordinal);
        var toCheck = new HashSet<string>(StringComparer.Ordinal);

        float scale = ItemGridGeometry.ScreenScale(monitor);
        var frame = new Rectangle(0, 0, image.Width, image.Height);
        var cells = ItemGridGeometry.Cells(BitmapPixels.Read(image), scale, token);

        for (int index = 0; index < cells.Count; index++)
        {
            token.ThrowIfCancellationRequested();
            progress?.Report(new(index + 1, cells.Count));
            var cell = cells[index];
            var center = new Point(cell.Left + cell.Width / 2, cell.Top + cell.Height / 2);
            var possible = icons.Matcher.Match(image, cell, center, scale, rotated, token, targets, exactFootprint: true);
            if (possible is not { Score: >= .90 }) continue;

            // The shortlist is just a speed-up. Every plausible hit is compared
            // with the full set of indexed items that could occupy this cell.
            var match = icons.Matcher.Match(image, cell, center, scale, rotated, token, exactFootprint: true);
            if (match is not { Score: >= .90 } || !frame.Contains(match.Bounds)) continue;

            double lead = match.Candidates.Count > 1 ? match.Score - match.Candidates[1].Score : 0;
            if (lead < .02 || icons.Index.Duplicates.Contains(match.Id))
            {
                foreach (var candidate in match.Candidates)
                    if (candidate.Score >= .90f && match.Score - candidate.Score < .02 && required.Contains(candidate.ItemId))
                        toCheck.Add(candidate.ItemId);
                continue;
            }
            if (!byId.TryGetValue(match.Id, out var item) || found.Contains(match.Id)) continue;
            if (match.Score >= .97 && lead >= .04)
            {
                found.Add(match.Id);
                continue;
            }

            var caption = MarketScanner.ReadLocatedItemTitle(image, match.Bounds, scale, _items, token, _textSession);
            if (caption.Match.Item?.Id == match.Id
                || caption.Match.Item is null && ItemRecognition.MatchImageEvidence(caption.Words, _items, item, match.Score, lead).Item is not null)
                found.Add(match.Id);
            else if (caption.Match.Item is null)
                toCheck.Add(match.Id);
        }
        toCheck.ExceptWith(found);
        return new(cells.Count, found, toCheck);
    }
}
