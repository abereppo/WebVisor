using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace WherePath;

public partial class App : Application
{
    public static FontFamily InterfaceFont { get; } =
        new(new Uri("pack://application:,,,/"), "/WebVisor;component/Fonts/#Cascadia Code");

    internal static ImageSource WindowIcon { get; } =
        BitmapFrame.Create(new Uri("pack://application:,,,/WebVisor;component/Assets/WebVisor.ico"));

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        var storage = new Storage();
        var store = new PreferenceStore();
        var preferences = store.Load();
        var explorer = new Explorer(storage, preferences, store, null, null, deferStartup: true);
        MainWindow = explorer;
        await explorer.OpenStartup(SystemVolumePath(Environment.SystemDirectory), storage.WarmUp, e.Args);
    }

    internal static string SystemVolumePath(string systemDirectory) => Path.GetPathRoot(systemDirectory) ?? "";
}
