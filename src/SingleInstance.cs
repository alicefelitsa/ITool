using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text.Json;

namespace ITool;

internal sealed class SingleInstance : IDisposable
{
    readonly string name;
    readonly Mutex gate;
    readonly CancellationTokenSource stop=new();
    internal bool IsPrimary { get; }

    internal SingleInstance(string application="ITool")
    {
        using var user=WindowsIdentity.GetCurrent();
        using var process=Process.GetCurrentProcess();
        name=$"{application}.{user.User}.{process.SessionId}";
        gate=new Mutex(false,@"Local\"+name);
        try { IsPrimary=gate.WaitOne(0); }
        catch(AbandonedMutexException) { IsPrimary=true; }
    }

    [DllImport("kernel32.dll")]
    static extern bool GetNamedPipeServerProcessId(Microsoft.Win32.SafeHandles.SafePipeHandle pipe,out uint pid);
    [DllImport("user32.dll")]
    static extern bool AllowSetForegroundWindow(uint pid);

    internal void Forward(string[] args)
    {
        try
        {
            using var client=new NamedPipeClientStream(".",name,PipeDirection.Out,PipeOptions.CurrentUserOnly);
            client.Connect(5000);
            if(GetNamedPipeServerProcessId(client.SafePipeHandle,out var pid))AllowSetForegroundWindow(pid);
            // Relative paths belong to the launching process's working directory.
            var paths=args.Where(File.Exists).Select(Path.GetFullPath).ToArray();
            using var writer=new StreamWriter(client);
            writer.WriteLine(JsonSerializer.Serialize(paths));
        }
        catch(Exception ex) when(ex is IOException or TimeoutException or UnauthorizedAccessException)
        {
            Debug.WriteLine(ex);
        }
    }

    internal async Task ListenAsync(Action<string[]> reopen)
    {
        var token=stop.Token;
        using var pipe=new NamedPipeServerStream(name,PipeDirection.In,1,
            PipeTransmissionMode.Byte,PipeOptions.Asynchronous|PipeOptions.CurrentUserOnly);
        while(!token.IsCancellationRequested)
        {
            try
            {
                await pipe.WaitForConnectionAsync(token);
                using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);
                timeout.CancelAfter(3000);
                using var reader=new StreamReader(pipe,leaveOpen:true);
                var line=await reader.ReadLineAsync(timeout.Token);
                if(line!=null&&JsonSerializer.Deserialize<string[]>(line) is {} paths)reopen(paths);
            }
            catch(Exception ex) when(ex is IOException or JsonException or OperationCanceledException)
            {
                Debug.WriteLine(ex);
            }
            finally { if(pipe.IsConnected)pipe.Disconnect(); }
        }
    }

    public void Dispose()
    {
        stop.Cancel();
        stop.Dispose();
        if(IsPrimary)gate.ReleaseMutex();
        gate.Dispose();
    }
}
