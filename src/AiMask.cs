using System.IO;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using ImageMagick;

namespace ITool;

internal static class AiMask
{
    static readonly string ModelPath=Path.Combine(AppContext.BaseDirectory,"Models","u2netp.onnx");
    static CutoutQuality sessionQuality;
    static readonly object Gate=new();
    static InferenceSession? session;
    const int MaskBudget=25*1024*1024;
    static int cachedBytes;
    static readonly Dictionary<string,byte[]> masks=new();
    static readonly Queue<string> order=new();

    public static byte[] Predict(IMagickImage<byte> image,Cutout cut,CancellationToken token,Action<int,string>? report)
    {
        token.ThrowIfCancellationRequested();
        var package=cut.Package;
        if(package!=null&&!package.Valid())throw new FileNotFoundException($"{package.Name} 模型缺失或损坏，请重新应用抠图。");
        if(package==null&&!File.Exists(ModelPath))throw new FileNotFoundException("缺少 Models/u2netp.onnx，请重新完整解压 ITool。");
        string name=package?.Name??"U²-Net P";
        bool isnet=cut.Quality==CutoutQuality.Balanced;
        report?.Invoke(1,$"准备图片 · {name}");
        int n=cut.MaskSize,count=n*n;
        using var small=image.Clone();
        small.Resize(new MagickGeometry((uint)n,(uint)n){IgnoreAspectRatio=true});
        using var pixels=small.GetPixels();
        var rgb=pixels.ToByteArray(PixelMapping.RGB)!;
        // Key by the actual model input so edits and changed source files cannot reuse stale masks.
        string digest=name+Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(rgb));
        lock(Gate)
            if(masks.TryGetValue(digest,out var cached))return cached;
        var input=new DenseTensor<float>(new[]{1,3,n,n});
        float[] mean=isnet?[.5f,.5f,.5f]:[.485f,.456f,.406f];
        float[] std=isnet?[1,1,1]:[.229f,.224f,.225f];
        bool birefnet=cut.Quality==CutoutQuality.Precise;
        float scale=birefnet?255:Math.Max(1,(int)rgb.Max());
        var buffer=input.Buffer.Span;
        for(int ch=0;ch<3;ch++)
            for(int i=0;i<count;i++)
                buffer[ch*count+i]=(rgb[i*3+ch]/scale-mean[ch])/std[ch];
        lock(Gate)
        {
            try
            {
                token.ThrowIfCancellationRequested();
                if(masks.TryGetValue(digest,out var existing))return existing;
                if(session==null||sessionQuality!=cut.Quality)
                {
                    session?.Dispose();
                    session=null;
                    using var options=new SessionOptions {EnableCpuMemArena=!birefnet,EnableMemoryPattern=!birefnet,IntraOpNumThreads=Math.Clamp(Environment.ProcessorCount/2,1,8)};
                    report?.Invoke(2,$"加载模型 · {name}");
                    using var loading=token.Register(()=>options.SetLoadCancellationFlag(true));
                    token.ThrowIfCancellationRequested();
                    session=new InferenceSession(package?.FilePath??ModelPath,options);
                    sessionQuality=cut.Quality;
                }
                token.ThrowIfCancellationRequested();
                string key=session.InputMetadata.Keys.First();
                using var run=new RunOptions();
                using var stopping=token.Register(()=>run.Terminate=true);
                report?.Invoke(3,$"识别主体 · {name}");
                token.ThrowIfCancellationRequested();
                string output=isnet?"output_image":session.OutputMetadata.Keys.First();
                using var result=session.Run([NamedOnnxValue.CreateFromTensor(key,input)],[output],run);
                token.ThrowIfCancellationRequested();
                report?.Invoke(4,"计算透明度");
                var values=result.First().AsTensor<float>().ToArray();
                if(values.Length!=count)throw new InvalidDataException("模型输出尺寸不匹配，请重新解压软件包。");
                var gray=new byte[count];
                float low=values.Min(),range=values.Max()-low;
                if(range<0.00001f)throw new ArgumentException("未能识别主体，请尝试取色去底。");
                if(birefnet)
                    for(int i=0;i<count;i++)gray[i]=(byte)MathF.Round(255/(1+MathF.Exp(-values[i])));
                else
                    for(int i=0;i<count;i++)gray[i]=(byte)Math.Clamp((values[i]-low)*255/range,0,255);
                token.ThrowIfCancellationRequested();
                while(cachedBytes+gray.Length>MaskBudget)
                    if(masks.Remove(order.Dequeue(),out var evicted))cachedBytes-=evicted.Length;
                masks.Add(digest,gray);
                cachedBytes+=gray.Length;
                order.Enqueue(digest);
                return gray;
            }
            catch(OnnxRuntimeException ex)
            {
                token.ThrowIfCancellationRequested();
                throw new InvalidDataException($"{name} 运行失败，请检查模型文件和可用内存。{ex.Message}");
            }
        }
    }
}
