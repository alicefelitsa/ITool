using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Shell;

namespace ITool;

public partial class MainWindow
{
    [StructLayout(LayoutKind.Sequential)]
    struct Bounds { public int Left,Top,Right,Bottom; }
    [StructLayout(LayoutKind.Sequential)]
    struct MonitorInfo { public int Size; public Bounds Screen,Work; public uint Flags; }

    [DllImport("user32.dll")]
    static extern IntPtr MonitorFromWindow(IntPtr window,uint flags);
    [DllImport("user32.dll",EntryPoint="GetMonitorInfoW")]
    static extern bool GetMonitorInfo(IntPtr monitor,ref MonitorInfo info);
    [DllImport("user32.dll")]
    static extern bool GetWindowRect(IntPtr window,out Bounds rect);

    // A maximized Windows frame extends past the working area by the resize border.
    void FitChrome()
    {
        if(PresentationSource.FromVisual(this) is not HwndSource source)return;
        var inset=new Thickness();
        if(WindowState==WindowState.Maximized)
        {
            var info=new MonitorInfo{Size=Marshal.SizeOf<MonitorInfo>()};
            if(GetWindowRect(source.Handle,out var rect)&&GetMonitorInfo(MonitorFromWindow(source.Handle,2),ref info))
            {
                var scale=source.CompositionTarget.TransformFromDevice;
                inset=new Thickness(Math.Max(0,info.Work.Left-rect.Left)*scale.M11,
                    Math.Max(0,info.Work.Top-rect.Top)*scale.M22,
                    Math.Max(0,rect.Right-info.Work.Right)*scale.M11,
                    Math.Max(0,rect.Bottom-info.Work.Bottom)*scale.M22);
            }
        }
        WindowFrame.Margin=inset;
        var chrome=WindowChrome.GetWindowChrome(this);
        // With zero glass, WindowChrome shapes the native window region on Windows 10 and 11.
        bool maximized=WindowState==WindowState.Maximized;
        WindowOutline.Visibility=maximized?Visibility.Collapsed:Visibility.Visible;
        // The uniform non-glass WindowChrome region passes this value to GDI as
        // the ellipse diameter. The WPF border uses a radius in the same units.
        chrome.CornerRadius=new CornerRadius(maximized?0:2*WindowOutline.CornerRadius.TopLeft);
        chrome.CaptionHeight=TitleBar.Height+inset.Top-chrome.ResizeBorderThickness.Top;
    }
}
