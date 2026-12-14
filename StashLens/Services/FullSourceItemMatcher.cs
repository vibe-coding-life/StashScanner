using System.Collections.Concurrent;
using System.Drawing;
using OpenCvSharp;
using OpenCvSharp.Extensions;
using StashLens.Recognition;

namespace StashLens.Services;

internal sealed record ImageCandidate(string ItemId, float Score);

internal sealed record FullSourceItemMatch(string Id,double Score,Rectangle Bounds,IReadOnlyList<ImageCandidate> Candidates,IReadOnlyList<ImageCandidate> NameCandidates,bool CompleteNameAlternatives);

/// <summary>Compares full-resolution item pixels while masking transparent areas and UI badges.</summary>
internal sealed class FullSourceItemMatcher(IReadOnlyDictionary<string, ItemImageReference> files, IReadOnlyList<ItemQuote> items) : IDisposable
{
    private sealed record Reference(Mat Pixels,Mat Mask);
    private readonly ConcurrentDictionary<string,Reference> _loaded=new();
    internal FullSourceItemMatch? Match(Bitmap image,Rectangle geometry,System.Drawing.Point cursor,float scale,bool rotated,CancellationToken token,
        IReadOnlyList<ItemQuote>? shortlist=null, bool exactFootprint=false)
    {
        int pad=Math.Max(3,(int)(8*scale));var area=Rectangle.Intersect(Rectangle.Inflate(geometry,pad,pad),new(0,0,image.Width,image.Height));
        if(area.IsEmpty)return null;
        using var crop=image.Clone(area,System.Drawing.Imaging.PixelFormat.Format24bppRgb);
        using var original=crop.ToMat();using var source=new Mat();
        using var bgr=original.Channels()==4?original.CvtColor(ColorConversionCodes.BGRA2BGR):null;
        Cv2.Resize(bgr??original,source,new OpenCvSharp.Size((int)Math.Round(area.Width/scale),(int)Math.Round(area.Height/scale)),0,0,InterpolationFlags.Linear);
        var focus=new OpenCvSharp.Point((int)Math.Round((cursor.X-area.Left)/scale),(int)Math.Round((cursor.Y-area.Top)/scale));
        var priceOrigin = BitmapPixels.FindTraderPriceOrigin(image, geometry.Location, scale);
        int obscuredCandidates = 0;
        var results=new ConcurrentBag<(string Id,double Score,Rectangle Bounds)>();
        var temporary=new ConcurrentBag<Reference>();
        bool Fits(int width, int height) => exactFootprint
            ? Math.Abs(width * 63 - geometry.Width / scale) <= 7 && Math.Abs(height * 63 - geometry.Height / scale) <= 7
            : width * 63 <= geometry.Width / scale + 3 && height * 63 <= geometry.Height / scale + 3;
        var possible = (shortlist ?? items).Where(item => files.TryGetValue(item.Id, out var reference)
            && (Fits(reference.Width, reference.Height) || rotated && Fits(reference.Height, reference.Width))).ToArray();
        try {Parallel.ForEach(possible,new ParallelOptions {MaxDegreeOfParallelism=4,CancellationToken=token},item=>
        {
            token.ThrowIfCancellationRequested();var reference=Load(item,temporary);if(reference is null)return;
            Compare(reference.Pixels,reference.Mask);
            if(rotated&&reference.Pixels.Width!=reference.Pixels.Height)
            {using var pixels=new Mat();using var mask=new Mat();Cv2.Rotate(reference.Pixels,pixels,RotateFlags.Rotate90Clockwise);Cv2.Rotate(reference.Mask,mask,RotateFlags.Rotate90Clockwise);Compare(pixels,mask);}
            void Compare(Mat template,Mat mask)
            {
                if(template.Width>source.Width||template.Height>source.Height)return;
                if(exactFootprint && (Math.Abs(template.Width-1-geometry.Width/scale)>7 || Math.Abs(template.Height-1-geometry.Height/scale)>7))return;
                using var effectiveMask=mask.Clone();
                var badge=ItemBadgeRegion.BottomLeft(template.Width,template.Height);
                Cv2.Rectangle(effectiveMask,new Rect(badge.X,badge.Y,badge.Width,badge.Height),Scalar.All(0),-1);
                // Search only placements whose actual item footprint covers the cursor.
                int left=Math.Max(0,focus.X-template.Width+1),top=Math.Max(0,focus.Y-template.Height+1);
                int right=Math.Min(source.Width-template.Width+1,focus.X+1);
                int bottom=Math.Min(source.Height-template.Height+1,focus.Y+1);
                if (priceOrigin is { } pricedCorner)
                {
                    // The badge locates this tile. The mask follows its top edge,
                    // so displaced or neighbouring templates cannot hide other pixels.
                    const int alignmentTolerance = 2;
                    int x = (int)Math.Round((pricedCorner.X - area.Left) / scale);
                    int y = (int)Math.Round((pricedCorner.Y - area.Top) / scale);
                    left = Math.Max(left, x - alignmentTolerance);
                    top = Math.Max(top, y - alignmentTolerance);
                    right = Math.Min(right, x + alignmentTolerance + 1);
                    bottom = Math.Min(bottom, y + alignmentTolerance + 1);
                    if (right <= left || bottom <= top) return;

                    int visibleBefore = Cv2.CountNonZero(effectiveMask);
                    Cv2.Rectangle(effectiveMask, new Rect(0, 0, template.Width, Math.Min(15, template.Height)), Scalar.All(0), -1);
                    Cv2.Rectangle(effectiveMask, new Rect(0, 0, Math.Min(17, template.Width), Math.Min(19, template.Height)), Scalar.All(0), -1);
                    if (Cv2.CountNonZero(effectiveMask) < Math.Max(64, visibleBefore / 2))
                    {
                        Interlocked.Increment(ref obscuredCandidates);
                        return;
                    }
                }
                if(right<=left||bottom<=top)return;
                using var scores=new Mat();Cv2.MatchTemplate(source,template,scores,TemplateMatchModes.SqDiffNormed,effectiveMask);
                using var constrained=new Mat(scores,new Rect(left,top,right-left,bottom-top));
                Cv2.MinMaxLoc(constrained,out double minimum,out _,out var position,out _);
                if(!double.IsFinite(minimum))return;
                double score=Math.Clamp(1-minimum,0,1);
                var bounds=new Rectangle(area.Left+(int)Math.Round((left+position.X)*scale),area.Top+(int)Math.Round((top+position.Y)*scale),
                    (int)Math.Round(template.Width*scale),(int)Math.Round(template.Height*scale));
                if(bounds.Contains(cursor))results.Add((item.Id,score,bounds));
            }
        });}
        finally {foreach(var reference in temporary){reference.Pixels.Dispose();reference.Mask.Dispose();}}
        var ranked=results.GroupBy(r=>r.Id).Select(g=>g.MaxBy(r=>r.Score)).OrderByDescending(r=>r.Score).ThenBy(r=>r.Id,StringComparer.Ordinal).ToArray();
        if(ranked.Length==0 || obscuredCandidates>0)return null;
        var leaders=ranked.Take(3).Select(r=>new ImageCandidate(r.Id,(float)r.Score)).ToArray();
        if (shortlist is not null) return new(ranked[0].Id,ranked[0].Score,ranked[0].Bounds,leaders,[],false);
        string label=ItemRecognition.Normalize(items.First(i=>i.Id==ranked[0].Id).ShortName);
        var peers=items.Where(i=>ItemRecognition.Normalize(i.ShortName)==label||ItemRecognition.Normalize(i.Name)==label).Select(i=>i.Id).ToHashSet();
        var named=ranked.Where(r=>peers.Contains(r.Id)).Select(r=>new ImageCandidate(r.Id,(float)r.Score)).ToArray();
        bool complete=label.Length>=3&&peers.Count>1&&peers.All(id=>named.Any(n=>n.ItemId==id));
        return new(ranked[0].Id,ranked[0].Score,ranked[0].Bounds,leaders,named,complete);
    }
    private Reference? Load(ItemQuote item,ConcurrentBag<Reference> temporary)
    {
        if(_loaded.TryGetValue(item.Id,out var cached))return cached;
        if (!files.TryGetValue(item.Id, out var entry) || !File.Exists(entry.Path)) return null;
        using var alpha = Cv2.ImDecode(File.ReadAllBytes(entry.Path), ImreadModes.Unchanged);
        if (alpha.Channels() != 4 || alpha.Width != entry.Width * ItemGridGeometry.SlotPixels + 1
            || alpha.Height != entry.Height * ItemGridGeometry.SlotPixels + 1) return null;
        using var channel=new Mat();Cv2.ExtractChannel(alpha,channel,3);var mask=new Mat();Cv2.Threshold(channel,mask,230,255,ThresholdTypes.Binary);
        if(Cv2.CountNonZero(mask)<64){mask.Dispose();return null;}
        var pixels=new Mat();Cv2.CvtColor(alpha,pixels,ColorConversionCodes.BGRA2BGR);
        var result=new Reference(pixels,mask);
        if(_loaded.Count<768)_loaded[item.Id]=result;else temporary.Add(result);
        return result;
    }
    public void Dispose()
    {
        foreach (var reference in _loaded.Values)
        {
            reference.Pixels.Dispose();
            reference.Mask.Dispose();
        }
        _loaded.Clear();
    }
}
