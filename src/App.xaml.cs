namespace ITool;
public partial class App : System.Windows.Application
{
    SingleInstance? instance;

    protected override void OnStartup(System.Windows.StartupEventArgs e)
    {
        if(e.Args is ["--install-update", var pid, var digest] && int.TryParse(pid,out int owner))
        {
            Shutdown(PortableUpdate.Run(owner,digest));
            return;
        }
        // The update helper must run alongside the app until the old window exits.
        if(MainWindow is null)
        {
            instance=new SingleInstance();
            if(!instance.IsPrimary)
            {
                instance.Forward(e.Args);
                Shutdown();
                return;
            }
            PortableUpdate.ReadRestartInfo();
            var window=new MainWindow();
            MainWindow=window;
            window.Show();
            _=instance.ListenAsync(window.Reopen);
        }
        base.OnStartup(e);
    }

    protected override void OnExit(System.Windows.ExitEventArgs e)
    {
        instance?.Dispose();
        base.OnExit(e);
    }
}
