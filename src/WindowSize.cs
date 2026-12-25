using System.IO;
using System.Text.Json;
using System.Windows;

namespace ITool;

public partial class MainWindow
{
    void MinimizeWindow(object sender,RoutedEventArgs e)=>SystemCommands.MinimizeWindow(this);
    void CloseWindow(object sender,RoutedEventArgs e)=>SystemCommands.CloseWindow(this);
    void ToggleMaximize(object sender,RoutedEventArgs e)
    {
        if(WindowState==WindowState.Maximized)SystemCommands.RestoreWindow(this);
        else SystemCommands.MaximizeWindow(this);
    }

    record WindowSize(double Width,double Height,bool Maximized,string? RepairModel=null);

    void RememberWindow(string file)
    {
        bool maximized=false;
        try
        {
            string source=file;
            string local=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if(file==Path.Combine(local,"ITool","window.json")&&!File.Exists(file))
                source=Path.Combine(local,"ImageTool","window.json");
            if(File.Exists(source)&&JsonSerializer.Deserialize<WindowSize>(File.ReadAllText(source)) is { Width: >0, Height: >0 } size)
            {
                if(File.Exists(size.RepairModel)&&!File.Exists(Inpaint.ModelPath))Inpaint.ModelPath=size.RepairModel;
                var area=SystemParameters.WorkArea;
                Width=Math.Min(size.Width,area.Width);
                Height=Math.Min(size.Height,area.Height);
                maximized=size.Maximized;
                if(maximized)WindowState=WindowState.Maximized;
            }
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or JsonException) {}

        StateChanged+=(_,_)=>{
            if(WindowState!=WindowState.Minimized)maximized=WindowState==WindowState.Maximized;
        };
        Closing+=(_,_)=>{
            var bounds=RestoreBounds;
            if(bounds.IsEmpty||bounds.Width<=0||bounds.Height<=0)return;
            var size=new WindowSize(bounds.Width,bounds.Height,maximized,File.Exists(Inpaint.ModelPath)?Inpaint.ModelPath:null);
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                File.WriteAllText(file+".tmp",JsonSerializer.Serialize(size));
                File.Move(file+".tmp",file,true);
            }
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException) {}
        };
    }
}
