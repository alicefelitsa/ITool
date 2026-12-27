using System.IO;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using ImageMagick;

namespace ITool;

internal static class AiMask
{
    public const int Size=320;
    static readonly string ModelPath=Path.Combine(AppContext.BaseDirectory,"Models","u2netp.onnx");
    internal static BalancedModel Standard {get;set;}=new(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"ITool","Models"));
    static bool sessionBalanced;
    static readonly object Gate=new();
    static InferenceSession? session;
    // 256 masks at 320 x 320 bytes use 25 MiB, independent of source resolution.
    const int MaskLimit=256;
    static readonly Dictionary<string,byte[]> masks=new();
    static readonly Queue<string> order=new();

    public static byte[] Predict(IMagickImage<byte> image,bool balanced,CancellationToken token,Action<int,string>? report)
    {
        token.ThrowIfCancellationRequested();
        if(balanced&&!Standard.Valid())throw new FileNotFoundException("均衡模型缺失或损坏，请重新应用均衡模式。");
        if(!balanced&&!File.Exists(ModelPath))throw new FileNotFoundException("缺少 Models/u2netp.onnx，请重新完整解压 ITool。");
        string name=balanced?"U²-Net":"U²-Net P";
        report?.Invoke(1,balanced?"准备图片 · 均衡模式":"准备图片 · 极速模式");
        int n=Size,count=n*n;
        using var small=image.Clone();
        small.Resize(new MagickGeometry((uint)n,(uint)n){IgnoreAspectRatio=true});
        using var pixels=small.GetPixels();
        var rgb=pixels.ToByteArray(PixelMapping.RGB)!;
        // Key by the actual model input so edits and changed source files cannot reuse stale masks.
        string digest=name+Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(rgb));
        lock(Gate)
            if(masks.TryGetValue(digest,out var cached))return cached;
        var input=new DenseTensor<float>(new[]{1,3,n,n});
        float[] mean=[.485f,.456f,.406f], std=[.229f,.224f,.225f];
        float scale=Math.Max(1,(int)rgb.Max());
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
                if(session==null||sessionBalanced!=balanced)
                {
                    session?.Dispose();
                    session=null;
                    using var options=new SessionOptions {IntraOpNumThreads=Math.Clamp(Environment.ProcessorCount/2,1,8)};
                    report?.Invoke(2,$"加载模型 · {name}");
                    using var loading=token.Register(()=>options.SetLoadCancellationFlag(true));
                    token.ThrowIfCancellationRequested();
                    session=new InferenceSession(balanced?Standard.FilePath:ModelPath,options);
                    sessionBalanced=balanced;
                }
                token.ThrowIfCancellationRequested();
                string key=session.InputMetadata.Keys.First();
                using var run=new RunOptions();
                using var stopping=token.Register(()=>run.Terminate=true);
                report?.Invoke(3,$"识别主体 · {name}");
                token.ThrowIfCancellationRequested();
                using var result=session.Run([NamedOnnxValue.CreateFromTensor(key,input)],[session.OutputMetadata.Keys.First()],run);
                token.ThrowIfCancellationRequested();
                report?.Invoke(4,"计算透明度");
                var values=result.First().AsTensor<float>().ToArray();
                if(values.Length!=count)throw new InvalidDataException("模型输出尺寸不匹配，请重新解压软件包。");
                var gray=new byte[count];
                float low=values.Min(),range=values.Max()-low;
                if(range<0.00001f)throw new ArgumentException("未能识别主体，请尝试取色去底。");
                for(int i=0;i<count;i++)gray[i]=(byte)Math.Clamp((values[i]-low)*255/range,0,255);
                token.ThrowIfCancellationRequested();
                if(order.Count>=MaskLimit)masks.Remove(order.Dequeue());
                masks.Add(digest,gray);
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
