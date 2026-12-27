using System.Numerics;

namespace ITool;

internal static class MatteEdges
{
    // Stream both box filters. Only the last 2r+1 rows of each are needed.
    sealed class Box(int width,int height,int r)
    {
        readonly Vector4[] rows=new Vector4[width*(2*r+1)], sums=new Vector4[width];

        // Consume row y and replace it with the mean for y-r. Feed r extra
        // rows at the bottom to drain the filter without padding the image.
        public void Push(Vector4[] row,int y)
        {
            int slot=y%(2*r+1)*width;
            Vector4 sum=default;
            int count=Math.Min(height,y+1)-Math.Max(0,y-2*r);
            for(int x=-r;x<width;x++)
            {
                if(x+r<width)sum+=row[x+r];
                if(x>r)sum-=row[x-r-1];
                if(x<0)continue;
                var next=y<height?sum/(1+Math.Min(x,r)+Math.Min(width-1-x,r)):default;
                sums[x]+=next;
                sums[x]-=rows[slot+x];
                rows[slot+x]=next;
            }
            if(y>=r)
                for(int x=0;x<width;x++)row[x]=sums[x]/count;
        }
    }

    internal static void Refine(byte[] bgra,byte[] alpha,int width,int height,CutoutQuality quality,CancellationToken token)
    {
        if(quality==CutoutQuality.Legacy)return;
        int r=Math.Clamp(Math.Max(width,height)/320,2,7);
        var moments=new Box(width,height,r);
        var coefficients=new Box(width,height,r);
        var row=new Vector4[width];
        float Light(int i)=>.25f*(bgra[4*i]+2*bgra[4*i+1]+bgra[4*i+2]);
        for(int y=0;y<height+2*r;y++)
        {
            token.ThrowIfCancellationRequested();
            if(y<height)
                for(int x=0;x<width;x++)
                {
                    int i=y*width+x;
                    float l=Light(i),a=alpha[i];
                    row[x]=new(l,a,l*l,l*a);
                }
            if(y<height+r)moments.Push(row,y);
            if(y<r)continue;
            // Fit alpha = slope * light + intercept using local covariance.
            if(y<height+r)
                for(int x=0;x<width;x++)
                {
                    var m=row[x];
                    float slope=(m.W-m.X*m.Y)/(Math.Max(0,m.Z-m.X*m.X)+64);
                    row[x]=new(slope,m.Y-slope*m.X,0,0);
                }
            coefficients.Push(row,y-r);
            if(y<2*r)continue;
            for(int x=0;x<width;x++)
            {
                int i=(y-2*r)*width+x;
                int original=alpha[i],distance=Math.Min(original,255-original);
                if(distance==0)continue;
                int guided=Math.Clamp((int)MathF.Round(row[x].X*Light(i)+row[x].Y),0,255);
                int weight=Math.Min(32,distance);
                int value=(original*(32-weight)+guided*weight+16)/32;
                // Keep BiRefNet's soft edges. Clean only near-opaque or
                // near-transparent residuals on the two lighter models.
                if(quality!=CutoutQuality.Precise&&distance<24)
                {
                    int delta=Math.Min(6,Math.Min(distance,24-distance));
                    value=Math.Clamp(value+(original<128?-delta:delta),0,255);
                }
                alpha[i]=(byte)value;
            }
        }
    }
}
