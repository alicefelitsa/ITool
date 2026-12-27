using System.Windows;
using System.Windows.Input;

namespace ITool;

public partial class MainWindow
{
    Point CropPoint(MouseEventArgs e)
    {
        var p=e.GetPosition(CanvasBox);
        return new Point(p.X/zoom,p.Y/zoom);
    }

    bool Inside(Point p)=>selection is Crop c && (c.Width<PW||c.Height<PH)
        && p.X>=c.X && p.X<c.X+c.Width && p.Y>=c.Y && p.Y<c.Y+c.Height;

    (int X,int Y) HitEdges(Point p)=>selection is Crop c?EdgesAt(c,p):default;
    (int X,int Y) EdgesAt(Crop c,Point p)
    {
        // Keep a usable center on small selections and a consistent hit area at any zoom.
        double tx=Math.Min(8/zoom,c.Width/3d),ty=Math.Min(8/zoom,c.Height/3d);
        double x=p.X-c.X,y=p.Y-c.Y;
        if(x < -tx || y < -ty || x>c.Width+tx || y>c.Height+ty)return default;
        return (x<=tx?-1:x>=c.Width-tx?1:0,y<=ty?-1:y>=c.Height-ty?1:0);
    }

    static Cursor ResizeCursor((int X,int Y) edge)=>edge switch
    {
        (0,_)=>Cursors.SizeNS,
        (_,0)=>Cursors.SizeWE,
        _ when edge.X==edge.Y=>Cursors.SizeNWSE,
        _=>Cursors.SizeNESW
    };

    void CropCursor(object sender,QueryCursorEventArgs e)
    {
        if(panStart!=null||Bitmap!=null&&!CanvasBox.IsMouseCaptured&&Keyboard.IsKeyDown(Key.Space))
        {
            e.Cursor=panStart!=null?grabbing:grab;
            e.Handled=true;
            return;
        }
        if(RectangleMode&&visibleLayer!=null)
        {
            var hit=MarkHit(CropPoint(e));
            e.Cursor=markStart!=null?CanvasBox.Cursor:
                hit.Edge!=default?ResizeCursor(hit.Edge):hit.Box!=null?grab:Cursors.Cross;
            e.Handled=true;
            return;
        }
        if(selection==null||start!=null)return;
        var p=CropPoint(e);
        var edge=HitEdges(p);
        e.Cursor=edge!=default?ResizeCursor(edge):Inside(p)?grab:Cursors.Cross;
        e.Handled=true;
    }

    Crop ResizeSelection(Crop c,Vector delta)=>ResizeBox(c,delta,resize,AspectValue);
    Crop ResizeBox(Crop c,Vector delta,(int X,int Y) edge,double ratio)
    {
        var (sx,sy)=edge;
        int right=c.X+c.Width,bottom=c.Y+c.Height;
        int maxW=sx<0?right:sx>0?PW-c.X:PW;
        int maxH=sy<0?bottom:sy>0?PH-c.Y:PH;
        double w=c.Width+sx*delta.X,h=c.Height+sy*delta.Y;

        if(ratio>0)
        {
            // Project corner motion onto the ratio diagonal. Side drags drive just one dimension.
            double height=sx==0?h:sy==0?w/ratio:(ratio*w+h)/(ratio*ratio+1);
            h=Math.Clamp(height,0,Math.Min(maxH,maxW/ratio));
            w=ratio*h;
        }
        int width=Math.Clamp(Round(w),1,maxW),heightPx=Math.Clamp(Round(h),1,maxH);
        int x=sx<0?right-width:sx>0?c.X:Math.Clamp(c.X+(c.Width-width)/2,0,PW-width);
        int y=sy<0?bottom-heightPx:sy>0?c.Y:Math.Clamp(c.Y+(c.Height-heightPx)/2,0,PH-heightPx);
        return new Crop(x,y,width,heightPx);
    }
}
