using ImageMagick;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;

namespace ITool;

public enum RepairPrecision { INT8, FP16, FP32 }

public sealed record Repair : Edit
{
    public int Width { get; }
    public int Height { get; }
    public bool Ai { get; }
    public RepairPrecision Precision { get; }
    internal ModelPackage? Package=>Ai?ModelStore.Current.ForRepair(Precision):null;
    readonly byte[] compressed;
    public Repair(int width,int height,byte[] mask,bool ai,RepairPrecision precision=RepairPrecision.INT8)
    {
        if(mask.Length!=(long)width*height)throw new ArgumentException("标记尺寸不匹配。");
        Width=width;Height=height;Ai=ai;Precision=precision;
        using var buffer=new MemoryStream();
        using(var stream=new DeflateStream(buffer,CompressionLevel.Fastest,true))stream.Write(mask);
        compressed=buffer.ToArray();
    }
    internal byte[] Unpack()
    {
        using var buffer=new MemoryStream(compressed);
        using var stream=new DeflateStream(buffer,CompressionMode.Decompress);
        var data=new byte[Width*Height];
        stream.ReadExactly(data);
        return data;
    }
    internal byte[][]? Patches;
}

public static class Inpaint
{
    const int N=512, Area=N*N;
    const string Filename="lama_512_int8.onnx";
    const string Digest="CAB19978ADC306622FE37EF60D4A52103B99C98141D499C2A2366A7ED1255DBE";
    public static string ModelPath {get;set;}=Path.Combine(AppContext.BaseDirectory,"Models",Filename);

    public static void Run(MagickImage image,Repair edit,CancellationToken token,Action<int,string>? report)
    {
        int w=edit.Width,h=edit.Height;
        if(w!=image.Width||h!=image.Height)
            throw new ArgumentException("图片尺寸已改变，请重新标记水印。");
        var mask=edit.Unpack();
        int left=w,top=h,right=-1,bottom=-1,count=0;
        for(int i=0;i<mask.Length;i++)
        {
            if(mask[i]==0)continue;
            int x=i%w,y=i/w;
            left=Math.Min(left,x);right=Math.Max(right,x);
            top=Math.Min(top,y);bottom=Math.Max(bottom,y);count++;
        }
        if(count==0||count==w*h)throw new ArgumentException("请标记水印，并保留周围的参考区域。");
        token.ThrowIfCancellationRequested();
        byte[] pixels;
        using(var source=image.GetPixels())pixels=source.ToByteArray(PixelMapping.BGRA)!;
        if(edit.Ai)
        {
            var bounds=new Region(left,top,right,bottom);
            var regions=new List<Region>();
            if(edit.Precision==RepairPrecision.FP32)Split(mask,w,bounds,regions,3,token);
            else regions.Add(bounds);
            var cached=edit.Patches;
            var patches=cached??new byte[regions.Count][];
            if(cached==null)report?.Invoke(2,"准备修复区域");
            using var session=cached==null?OpenModel(edit,token):null;
            for(int index=0;index<regions.Count;index++)
            {
                token.ThrowIfCancellationRequested();
                ApplyRegion(regions[index],index,patches,session,pixels,mask,edit,token,report);
            }
            edit.Patches=patches;
            report?.Invoke(4,"合成修复区域");
        }
        else Fill(pixels,mask,w,h,token);
        token.ThrowIfCancellationRequested();
        image.ReadPixels(pixels,new PixelReadSettings(image.Width,image.Height,StorageType.Char,"BGRA"));
    }

    internal readonly record struct Region(int Left,int Top,int Right,int Bottom);

    // Split only across unmarked gaps. Three levels cap inference at eight passes.
    internal static void Split(byte[] mask,int w,Region box,List<Region> result,int depth,CancellationToken token)
    {
        var (l,t,r,b)=box;
        int x0=r,y0=b,x1=l,y1=t;
        var cols=new bool[r-l+1];
        var rows=new bool[b-t+1];
        for(int y=t;y<=b;y++)
        {
            token.ThrowIfCancellationRequested();
            for(int x=l;x<=r;x++)
            {
                if(mask[y*w+x]==0)continue;
                cols[x-l]=rows[y-t]=true;
                x0=Math.Min(x0,x);x1=Math.Max(x1,x);
                y0=Math.Min(y0,y);y1=Math.Max(y1,y);
            }
        }
        var tight=new Region(x0,y0,x1,y1);
        if(depth==0||Math.Max(x1-x0+1,y1-y0+1)*3/2<=N){result.Add(tight);return;}
        static (int gap,int start) Gap(bool[] occupied,int offset)
        {
            int last=-1,gap=0,start=0;
            for(int i=0;i<occupied.Length;i++)
            {
                if(!occupied[i])continue;
                if(last>=0&&i-last-1>gap){gap=i-last-1;start=offset+i;}
                last=i;
            }
            return (gap,start);
        }
        var (dx,cx)=Gap(cols,l);
        var (dy,cy)=Gap(rows,t);
        if(Math.Max(dx,dy)<48){result.Add(tight);return;}
        Split(mask,w,dx>=dy?tight with {Right=cx-dx-1}:tight with {Bottom=cy-dy-1},result,depth-1,token);
        Split(mask,w,dx>=dy?tight with {Left=cx}:tight with {Top=cy},result,depth-1,token);
    }

    internal static int ContextSide(Region region,int w,int h,RepairPrecision precision,byte[] pixels,byte[] mask)
    {
        int width=region.Right-region.Left+1,height=region.Bottom-region.Top+1;
        int span=Math.Max(width,height);
        int side=Math.Max(128,span+span/2);
        if(precision is RepairPrecision.FP16 or RepairPrecision.FP32)
        {
            // Taper from 4x for compact marks to the original 1.5x at 3:1.
            // Extra context must not introduce downsampling on large selections.
            int shortSide=Math.Min(width,height);
            int context=Math.Min(4*span,6*shortSide-span/2);
            int expanded=Math.Min(Math.Min(w,h),Math.Min(N,context));
            if(expanded>side && !HighlyTextured(region,w,h,pixels,mask))
                side=expanded;
        }
        return Math.Min(Math.Max(w,h),side);
    }

    // Keep local detail when many neighbouring pixels vary, but allow isolated
    // contours to benefit from a wider view. Never sample marked pixels.
    static bool HighlyTextured(Region box,int w,int h,byte[] pixels,byte[] mask)
    {
        var (l,t,r,b)=box;
        int pad=Math.Clamp(Math.Min(r-l+1,b-t+1)/4,4,32);
        int samples=0,edges=0;
        void Compare(int i,int j)
        {
            if(mask[j]!=0)return;
            int a=i*4,c=j*4;
            int delta=Math.Abs(pixels[a]-pixels[c])+Math.Abs(pixels[a+1]-pixels[c+1])+Math.Abs(pixels[a+2]-pixels[c+2]);
            if(delta>=27)edges++;
            samples++;
        }
        for(int y=Math.Max(0,t-pad);y<=Math.Min(h-1,b+pad);y++)
        for(int x=Math.Max(0,l-pad);x<=Math.Min(w-1,r+pad);x++)
        {
            if(x>=l&&x<=r&&y>=t&&y<=b)continue;
            int i=y*w+x;
            if(mask[i]!=0)continue;
            if(x+1<w)Compare(i,i+1);
            if(y+1<h)Compare(i,i+w);
        }
        return samples==0||edges*10>=samples;
    }

    static void ApplyRegion(Region region,int index,byte[][] patches,InferenceSession? session,byte[] pixels,
        byte[] mask,Repair edit,CancellationToken token,Action<int,string>? report)
    {
        int w=edit.Width,h=edit.Height;
        var (left,top,right,bottom)=region;
        // Fit the selection plus context into a square. Replicate image edges when necessary.
        int side=ContextSide(region,w,h,edit.Precision,pixels,mask);
        int Origin(int mid,int length)=>length<side?(length-side)/2:Math.Clamp(mid-side/2,0,length-side);
        int ox=Origin((left+right)/2,w),oy=Origin((top+bottom)/2,h);
        int Map(int v,int origin,int length)=>Math.Clamp(origin+(int)((v+.5)*side/N),0,length-1);
        var patch=patches[index];
        if(patch==null)
        {
            var input=new DenseTensor<float>(new[]{1,4,N,N});
            var data=input.Buffer.Span;
            for(int y=0;y<N;y++)
            for(int x=0;x<N;x++)
            {
                int i=Map(y,oy,h)*w+Map(x,ox,w);
                if(mask[i]!=0){data[3*Area+y*N+x]=1;continue;}
                for(int c=0;c<3;c++)data[c*Area+y*N+x]=pixels[i*4+2-c]/255f;
            }
            // Project every marked pixel so even thin strokes survive downsampling.
            for(int y=top;y<=bottom;y++)
            for(int x=left;x<=right;x++)
            {
                if(mask[y*w+x]==0)continue;
                int x1=(x-ox)*N/side,x2=((x-ox+1)*N-1)/side;
                int y1=(y-oy)*N/side,y2=((y-oy+1)*N-1)/side;
                for(int v=y1;v<=y2;v++)
                for(int u=x1;u<=x2;u++)
                {
                    int k=v*N+u;
                    data[k]=data[Area+k]=data[2*Area+k]=0;
                    data[3*Area+k]=1;
                }
            }
            report?.Invoke(3,$"LaMa {edit.Precision} 正在修复 {index+1}/{patches.Length}");
            patch=patches[index]=Infer(session!,input,edit,token);
        }
        for(int y=top;y<=bottom;y++)
        {
            token.ThrowIfCancellationRequested();
            for(int x=left;x<=right;x++)
            {
                int i=y*w+x;
                if(mask[i]==0)continue;
                double u=Math.Clamp((x-ox+.5)*N/side-.5,0,N-1),v=Math.Clamp((y-oy+.5)*N/side-.5,0,N-1);
                int a=(int)u,b=(int)v;
                for(int c=0;c<3;c++)
                {
                    int p=c*Area+b*N+a,dx=a<N-1?1:0,dy=b<N-1?N:0;
                    double first=patch[p]+(patch[p+dx]-patch[p])*(u-a);
                    double last=patch[p+dy]+(patch[p+dy+dx]-patch[p+dy])*(u-a);
                    pixels[4*i+2-c]=(byte)Math.Round(first+(last-first)*(v-b));
                }
            }
        }
    }

    static InferenceSession OpenModel(Repair edit,CancellationToken token)
    {
        var package=edit.Package;
        var path=package?.FilePath??ModelPath;
        if(package!=null)
        {
            if(!package.Valid())throw new InvalidDataException($"{package.Name} 模型缺失或损坏，请重新应用修复。");
        }
        else
        {
            if(!File.Exists(path))throw new FileNotFoundException("请先选择 LaMa INT8 模型文件。");
            using var stream=File.OpenRead(path);
            if(Convert.ToHexString(SHA256.HashData(stream))!=Digest)throw new InvalidDataException("模型文件不匹配，请选择完整的 "+Filename);
        }
        token.ThrowIfCancellationRequested();
        try
        {
            using var options=new SessionOptions {IntraOpNumThreads=Math.Clamp(Environment.ProcessorCount/2,1,8)};
            using var loading=token.Register(()=>options.SetLoadCancellationFlag(true));
            return new InferenceSession(path,options);
        }
        catch(OnnxRuntimeException){token.ThrowIfCancellationRequested();throw;}
    }

    static byte[] Infer(InferenceSession session,DenseTensor<float> input,Repair edit,CancellationToken token)
    {
        try
        {
            using var run=new RunOptions();
            using var stop=token.Register(()=>run.Terminate=true);
            token.ThrowIfCancellationRequested();
            // The FP32 export takes separate RGB and mask planes and returns pixel values in [0,255].
            bool split=edit.Precision==RepairPrecision.FP32;
            NamedOnnxValue[] inputs=split?
                [NamedOnnxValue.CreateFromTensor("image",new DenseTensor<float>(input.Buffer[..(3*Area)],new[]{1,3,N,N})),
                 NamedOnnxValue.CreateFromTensor("mask",new DenseTensor<float>(input.Buffer[(3*Area)..],new[]{1,1,N,N}))]
                :[NamedOnnxValue.CreateFromTensor("input",input)];
            using var result=session.Run(inputs,["output"],run);
            token.ThrowIfCancellationRequested();
            var values=result.First().AsTensor<float>();
            if(values.Length!=Area*3)throw new InvalidDataException("修复模型输出尺寸不正确。");
            var patch=new byte[Area*3];
            int i=0;
            float scale=split?1f:255f;
            foreach(float value in values)patch[i++]=(byte)Math.Clamp(MathF.Round(value*scale),0,255);
            return patch;
        }
        catch(OnnxRuntimeException){token.ThrowIfCancellationRequested();throw;}
    }

    // Advance from the boundary in layers. Only completed layers contribute to the next one.
    static void Fill(byte[] pixels,byte[] state,int w,int h,CancellationToken token)
    {
        for(int i=0;i<state.Length;i++)if(state[i]!=0)state[i]=1;
        var layer=new List<int>();
        var next=new List<int>();
        for(int i=0;i<state.Length;i++)
            if(state[i]!=0&&((i>=w&&state[i-w]==0)||(i+w<state.Length&&state[i+w]==0)||
                (i%w>0&&state[i-1]==0)||(i%w<w-1&&state[i+1]==0)))
            {
                state[i]=2;layer.Add(i);
            }
        while(layer.Count>0)
        {
            token.ThrowIfCancellationRequested();
            foreach(int i in layer)
            {
                int x=i%w,y=i/w,r=0,g=0,b=0,total=0;
                for(int v=Math.Max(0,y-1);v<=Math.Min(h-1,y+1);v++)
                for(int u=Math.Max(0,x-1);u<=Math.Min(w-1,x+1);u++)
                {
                    int j=v*w+u;
                    if(state[j]!=0)
                    {
                        if(state[j]!=2){state[j]=2;next.Add(j);}
                        continue;
                    }
                    int weight=(u==x||v==y)?2:1;
                    b+=pixels[4*j]*weight;g+=pixels[4*j+1]*weight;r+=pixels[4*j+2]*weight;total+=weight;
                }
                pixels[4*i]=(byte)((b+total/2)/total);
                pixels[4*i+1]=(byte)((g+total/2)/total);
                pixels[4*i+2]=(byte)((r+total/2)/total);
            }
            foreach(int i in layer)state[i]=0;
            layer.Clear();
            (layer,next)=(next,layer);
        }
    }
}
