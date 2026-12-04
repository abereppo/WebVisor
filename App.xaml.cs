using System.Windows;

namespace WherePath;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        var store = new PreferenceStore();
        MainWindow = new Explorer(new Storage(), store.Load(), store);
        MainWindow.Show();
    }
}
