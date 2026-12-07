using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace WherePath;

public sealed partial class Explorer
{
    internal async Task OpenStartup(string path,
        Func<string, Action<StartupScanProgress>, CancellationToken, Snapshot> scanDisk, string[] args)
    {
        bool needsPermission = !preferences.Configured;
        startupTheme = needsPermission ? "Sistema" : preferences.Theme;
        ApplyPalette();
        UiMotion.AnimateWindow(this, () => CanMove);

        if (!needsPermission && (path.Length == 0 || !Storage.Allowed(path, preferences.Drives)))
        {
            startupTheme = null;
            Render();
            Show();
            FinishStartup(args);
            return;
        }

        var loading = new StartupView(this, path, scanDisk,
            needsPermission ? () => AuthorizeStartupDisk(path) : null, () => CanMove);
        var shell = new DockPanel();
        var titlebar = WindowFrame.Bar(this, background, topBarInk ?? foreground, resizable: true);
        DockPanel.SetDock(titlebar, Dock.Top);
        shell.Children.Add(titlebar);
        shell.Children.Add(loading);
        explorerSurface.Child = shell;
        Show();

        var result = await loading.Completion.ConfigureAwait(false);
        if (result is null || Dispatcher.HasShutdownStarted) return;

        await Dispatcher.InvokeAsync(() => ShowStartupResult(result, loading, shell, args));
    }

    private void ShowStartupResult(StartupScanResult result, StartupView loading, DockPanel shell, string[] args)
    {
        if (windowClosed) return;
        bool animate = CanMove;
        if (animate)
        {
            foreach (var key in new[] { "WpBackground", "WpPanel", "WpText", "WpMuted", "WpAccent",
                "WpStartupInk", "WpStartupGraphicAccent", "WpStartupTrack" })
                loading.Resources[key] = Resources[key];
        }
        startupTheme = null;
        SetStartupResult(result);
        shell.Children.Remove(loading);
        Render();
        if (animate && workspace is Grid home)
        {
            loading.IsEnabled = false;
            loading.IsHitTestVisible = false;
            KeyboardNavigation.SetTabNavigation(loading, KeyboardNavigationMode.None);
            home.Children.Add(loading);
            UiMotion.Fade(loading, 1, 0, UiMotion.SurfaceDuration, () =>
            {
                home.Children.Remove(loading);
                FinishStartup(args);
            });
        }
        else FinishStartup(args);
    }

    private void AuthorizeStartupDisk(string path)
    {
        preferences.Drives = Path.IsPathFullyQualified(path) ? [path] : [];
        preferences.Configured = true;
        Save();
    }

    private void SetStartupResult(StartupScanResult result)
    {
        startupPath = current = result.Path;
        if (!RemoteSources.IsVirtual(result.Path) && Path.GetPathRoot(result.Path) == result.Path)
            navigatorRoot = result.Path;
        snapshot = result.Snapshot;
    }

    private void FinishStartup(string[] args)
    {
        if (windowClosed) return;
        if (discoverVolumes) _ = RefreshVolumes();
        if (args is ["--scan", string path])
            Dispatcher.InvokeAsync(() => { if (!windowClosed) AuthorizeAndOpen(path); }, DispatcherPriority.Loaded);
    }
}
