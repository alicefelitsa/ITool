using System.IO;
using System.Runtime.InteropServices;

namespace ITool;

internal static class DesktopShortcut
{
    const string Description="ITool · 离线图片处理工具";

    internal static void Ensure(string desktop,string? executable,string commonDesktop)
    {
        if(!Directory.Exists(desktop)||!File.Exists(executable)||
           !string.Equals(Path.GetFileName(executable),"ITool.exe",StringComparison.OrdinalIgnoreCase))return;
        object? shell=null;
        try
        {
            var type=Type.GetTypeFromProgID("WScript.Shell");
            if(type==null)return;
            shell=Activator.CreateInstance(type)!;
            string destination=Path.Combine(desktop,"ITool.lnk");
            for(int i=2;Path.Exists(destination)||(Directory.Exists(commonDesktop)&&
                Path.Exists(Path.Combine(commonDesktop,Path.GetFileName(destination))));i++)
                destination=Path.Combine(desktop,$"ITool ({i}).lnk");
            string? owned=null;
            // A renamed link or a shortcut shared by all users already counts.
            foreach(string folder in new[]{desktop,commonDesktop})
            {
                if(!Directory.Exists(folder))continue;
                foreach(string path in Directory.EnumerateFiles(folder,"*.lnk",new EnumerationOptions{AttributesToSkip=0}))
                {
                    object? link=null;
                    try
                    {
                        link=((dynamic)shell).CreateShortcut(path);
                        dynamic shortcut=link;
                        if(shortcut.Arguments!="")continue;
                        string target=shortcut.TargetPath;
                        if(string.Equals(target,executable,StringComparison.OrdinalIgnoreCase))return;
                        if(folder==desktop&&shortcut.Description==Description&&
                           !File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
                            owned??=path;
                    }
                    catch(Exception ex) { System.Diagnostics.Debug.WriteLine(ex.Message); }
                    finally { Release(link); }
                }
            }

            // Only retarget our own link. Never overwrite unrelated desktop items.
            if(owned!=null)destination=owned;
            else if(Path.Exists(destination))return;
            object? result=null;
            try
            {
                result=((dynamic)shell).CreateShortcut(destination);
                dynamic shortcut=result;
                shortcut.TargetPath=executable;
                shortcut.WorkingDirectory=Path.GetDirectoryName(executable);
                shortcut.IconLocation=executable+",0";
                shortcut.Description=Description;
                shortcut.Save();
            }
            finally { Release(result); }
        }
        catch(Exception ex) { System.Diagnostics.Debug.WriteLine(ex.Message); }
        finally { Release(shell); }
    }

    static void Release(object? obj)
    {
        if(obj!=null&&Marshal.IsComObject(obj))Marshal.ReleaseComObject(obj);
    }
}
