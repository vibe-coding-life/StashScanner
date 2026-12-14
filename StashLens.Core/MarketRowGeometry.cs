namespace StashLens.Recognition;

/// <summary>Refine OCR-estimated rows against full-width dark separators, in physical pixels.</summary>
public static class MarketRowGeometry
{
    public static double EstimateStep(IEnumerable<System.Drawing.Rectangle> titles,
        IEnumerable<System.Drawing.Rectangle> controls,double glyphHeight)
    {
        double? Spacing(IEnumerable<double> centres)
        {
            var rows=new List<double>();
            foreach(double centre in centres.Order())
                if(rows.Count==0 || centre-rows[^1]>glyphHeight*.75) rows.Add(centre);
            var gaps=rows.Zip(rows.Skip(1),(a,b)=>b-a).Where(d=>d>=glyphHeight*2 && d<=glyphHeight*10).Order().ToArray();
            return gaps.Length==0?null:gaps[(gaps.Length-1)/2];
        }
        return Spacing(controls.Select(b=>b.Top+b.Height/2d))
            ??Spacing(titles.Select(b=>b.Top+b.Height/2d))??glyphHeight*5;
    }

    public static int FindDivider(PixelImage image,int left,int right,int estimate,int radius)
    {
        int start=Math.Max(2,estimate-radius),end=Math.Min(image.Height-3,estimate+radius);
        if(start>end || right-left<40) return Math.Clamp(estimate,0,image.Height);
        double Mean(int y)
        {
            double total=0;int count=0;
            for(int x=Math.Max(0,left+2);x<Math.Min(image.Width,right-2);x+=Math.Max(1,(right-left)/96))
            {total+=image.Luma(x,y);count++;}
            return count==0?255:total/count;
        }
        int best=Math.Clamp(estimate,0,image.Height);double score=double.MaxValue;
        for(int y=start;y<=end;y++)
        {
            double mean=Mean(y);
            if(mean+6>=Math.Min(Mean(y-2),Mean(y+2))) continue;
            double value=mean+Math.Abs(y-estimate)*.4;
            if(value<score) {score=value;best=y;}
        }
        return best;
    }
}
