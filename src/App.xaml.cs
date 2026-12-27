namespace ITool;
public partial class App : System.Windows.Application
{
    protected override void OnStartup(System.Windows.StartupEventArgs e)
    {
        if(e.Args is ["--install-update", var pid, var digest] && int.TryParse(pid,out int owner))
        {
            Shutdown(PortableUpdate.Run(owner,digest));
            return;
        }
        PortableUpdate.ReadRestartInfo();
        // A host may have already supplied its own main window and model store.
        if(MainWindow is null)StartupUri=new Uri("MainWindow.xaml",UriKind.Relative);
        base.OnStartup(e);
    }
}
