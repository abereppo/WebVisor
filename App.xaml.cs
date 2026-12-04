using System.IO;
using System.Windows;

namespace WherePath;

public partial class App : Application
{
    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        var storage = new Storage();
        var loading = new StartupWindow(SystemVolumePath(Environment.SystemDirectory), storage.WarmUp);
        MainWindow = loading;
        loading.Show();
        var startup = await loading.Completion;
        if (startup is null) return;

        var store = new PreferenceStore();
        var explorer = new Explorer(storage, store.Load(), store, startup, null);
        MainWindow = explorer;
        if (e.Args is ["--scan", string path])
        {
            explorer.Loaded += (_, _) => explorer.AuthorizeAndOpen(path);
        }
        explorer.Show();
        loading.Close();
    }

    internal static string SystemVolumePath(string systemDirectory) => Path.GetPathRoot(systemDirectory) ?? "";
}
