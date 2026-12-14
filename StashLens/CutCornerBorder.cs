using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace StashLens;

// Draws a fixed-DIP chamfer, so wide buttons keep the same corner as small ones.
public sealed class CutCornerBorder : Border
{
    protected override void OnRender(DrawingContext context)
    {
        double inset=BorderThickness.Left/2;
        double width=RenderSize.Width-inset*2,height=RenderSize.Height-inset*2;
        if(width<=0 || height<=0) return;
        double cut=Math.Min(8,Math.Min(width,height)/3);
        var geometry=new StreamGeometry();
        using(var path=geometry.Open())
        {
            path.BeginFigure(new Point(inset+cut,inset),true,true);
            path.LineTo(new Point(inset+width,inset),true,false);
            path.LineTo(new Point(inset+width,inset+height-cut),true,false);
            path.LineTo(new Point(inset+width-cut,inset+height),true,false);
            path.LineTo(new Point(inset,inset+height),true,false);
            path.LineTo(new Point(inset,inset+cut),true,false);
        }
        geometry.Freeze();
        context.DrawGeometry(Background,BorderBrush is null?null:new Pen(BorderBrush,BorderThickness.Left),geometry);
    }
}
