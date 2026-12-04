using System.Windows;

namespace WherePath;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        var store = new PreferenceStore();
        var explorer = new Explorer(new Storage(), store.Load(), store);
        MainWindow = explorer;
        if (e.Args is ["--scan", string path])
        {
            explorer.Loaded += (_, _) => explorer.AuthorizeAndOpen(path);
        }
        MainWindow.Show();
    }
}
