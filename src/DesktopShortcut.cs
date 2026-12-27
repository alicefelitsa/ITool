using System.IO;
using System.Runtime.InteropServices;

namespace ITool;

internal static class DesktopShortcut
{
    const string Description="ITool · 离线图片处理工具";

    internal static void Ensure(string desktop,string? executable,string local)
    {
        if(string.IsNullOrEmpty(local)||string.IsNullOrEmpty(desktop)||!File.Exists(executable)||
           !string.Equals(Path.GetFileName(executable),"ITool.exe",StringComparison.OrdinalIgnoreCase))return;
        object? shell=null,link=null;
        try
        {
            string path=Path.Combine(desktop,"ITool.lnk");
            string settings=Path.Combine(local,"ITool");
            string marker=Path.Combine(settings,"desktop-shortcut.initialized");
            bool firstRun=false;
            if(!File.Exists(marker))
            {
                Directory.CreateDirectory(settings);
                // Older builds saved window settings but had no shortcut marker.
                firstRun=!File.Exists(Path.Combine(settings,"window.json")) &&
                         !File.Exists(Path.Combine(local,"ImageTool","window.json"));
                using var claim=File.Open(marker,FileMode.CreateNew,FileAccess.Write,FileShare.None);
            }
            if(!firstRun&&!File.Exists(path))return;
            var type=Type.GetTypeFromProgID("WScript.Shell");
            if(type==null)return;
            shell=Activator.CreateInstance(type)!;
            link=((dynamic)shell).CreateShortcut(path);
            dynamic shortcut=link;
            if(File.Exists(path))
            {
                if(shortcut.Description!=Description || shortcut.Arguments!="" ||
                   string.Equals((string)shortcut.TargetPath,executable,StringComparison.OrdinalIgnoreCase))return;
            }
            else if(!firstRun)return;
            shortcut.TargetPath=executable;
            shortcut.WorkingDirectory=Path.GetDirectoryName(executable);
            shortcut.IconLocation=executable+",0";
            shortcut.Description=Description;
            shortcut.Save();
        }
        catch(Exception ex) { System.Diagnostics.Debug.WriteLine(ex.Message); }
        finally
        {
            if(link!=null&&Marshal.IsComObject(link))Marshal.ReleaseComObject(link);
            if(shell!=null&&Marshal.IsComObject(shell))Marshal.ReleaseComObject(shell);
        }
    }
}
