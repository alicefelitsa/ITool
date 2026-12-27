using System.IO;
using System.Runtime.InteropServices;

namespace ITool;

internal static class DesktopShortcut
{
    const string Description="ITool · 离线图片处理工具";

    internal static void Ensure(string desktop,string? executable)
    {
        if(string.IsNullOrEmpty(desktop)||!File.Exists(executable)||
           !string.Equals(Path.GetFileName(executable),"ITool.exe",StringComparison.OrdinalIgnoreCase))return;
        object? shell=null,link=null;
        try
        {
            string path=Path.Combine(desktop,"ITool.lnk");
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
