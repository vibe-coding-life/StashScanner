using System.Drawing;

namespace StashLens.Recognition;

public sealed record IconAlignmentMatch(Rectangle Bounds, float[] Features, double Score, double NominalScore);

/// <summary>
/// Corrects at most one physical pixel on each crop edge after an exact item
/// label has been established. It neither selects an identity nor creates a
/// reference: callers must re-run full fusion against all competing identities.
/// </summary>
public static class IconAlignment
{
    public const double MinimumScore = .97;
    public const double MinimumImprovement = .035;

    public static IconAlignmentMatch Find(PixelImage image, Rectangle nominalBounds, float[] nominalFeatures,
        IReadOnlyList<IconReference> itemReferences, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        double Score(float[] features) => itemReferences
            .Select(reference => HybridRecognizer.IconSimilarity(features, reference.Features)).DefaultIfEmpty().Max();
        double nominalScore = Score(nominalFeatures);
        var best = new IconAlignmentMatch(nominalBounds, nominalFeatures, nominalScore, nominalScore);
        // Four independently bounded edges give at most 81 hypotheses. Keep
        // every crop within the captured image; do not extrapolate hidden pixels.
        for (int left = -1; left <= 1; left++)
            for (int top = -1; top <= 1; top++)
                for (int right = -1; right <= 1; right++)
                    for (int bottom = -1; bottom <= 1; bottom++)
                    {
                        cancellation.ThrowIfCancellationRequested();
                        if (left == 0 && top == 0 && right == 0 && bottom == 0) continue;
                        var crop = Rectangle.FromLTRB(nominalBounds.Left + left, nominalBounds.Top + top,
                            nominalBounds.Right + right, nominalBounds.Bottom + bottom);
                        if (crop.Width < 8 || crop.Height < 8 || crop.Left < 0 || crop.Top < 0
                            || crop.Right > image.Width || crop.Bottom > image.Height) continue;
                        var features = HybridRecognizer.IconFeatures(image.Crop(crop));
                        double score = Score(features);
                        if (score > best.Score) best = new(crop, features, score, nominalScore);
                        if (best.Score >= 1 - 1e-12) return best;
                    }
        return best;
    }
}
