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
        await OpenExplorer(this, loading, storage, new(), e.Args);
    }

    internal static async Task OpenExplorer(Application application, StartupWindow loading, Storage storage,
        PreferenceStore store, string[] args)
    {
        application.MainWindow = loading;
        loading.Show();
        var startup = await loading.Completion.ConfigureAwait(false);
        if (startup is null) return;

        await application.Dispatcher.InvokeAsync(() =>
        {
            if (!loading.IsVisible) return;
            var explorer = new Explorer(storage, store.Load(), store, startup, null);
            application.MainWindow = explorer;
            if (args is ["--scan", string path])
                explorer.Loaded += (_, _) => explorer.AuthorizeAndOpen(path);
            explorer.Show();
            loading.Close();
        });
    }

    internal static string SystemVolumePath(string systemDirectory) => Path.GetPathRoot(systemDirectory) ?? "";
}
