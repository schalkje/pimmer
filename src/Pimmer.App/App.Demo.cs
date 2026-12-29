#if DEBUG
using System.IO;
using System.Windows;
using Pimmer.Core.Demo;
using Pimmer.Core.Services;
using Pimmer.Core.Storage;

namespace Pimmer.App;

// Demo mode: --demo starts the app with made-up roles, and --demo --screenshots <folder> also saves images of an
// activation there and closes the app. Only in debug builds; docs/design.md, section 11, says why.
public partial class App
{
    private string? _demoDir;

    private bool StartDemo(string[] args)
    {
        if (!args.Contains("--demo", StringComparer.OrdinalIgnoreCase)) return false;

        // A new folder for every run, so that a run never sees the user's own data or that of an earlier run.
        _demoDir = Directory.CreateTempSubdirectory("pimmer-demo-").FullName;
        var tenant = new DemoTenant();
        var store = new LocalStore(_demoDir);
        store.Update(d => d.Accounts.AddRange(tenant.Accounts));

        var window = ShowWindow(store, new PimService(tenant, store, tenant.Providers), "Pimmer — DEMO", "DEMO");
        // Otherwise WebView2 holds on to its files until the process ends, and OnExit can't delete them.
        window.Closed += (_, _) => window.WebView.WebView?.Dispose();
        if (ValueAfter(args, "--screenshots") is { } folder) _ = SaveScreenshotsAsync(window, folder);
        return true;
    }

    private async Task SaveScreenshotsAsync(MainWindow window, string folder)
    {
        try
        {
            Directory.CreateDirectory(folder);
            await new DemoScreenshots(window.WebView, folder).RunAsync();
            Shutdown(0);
        }
        catch (Exception ex)
        {
            // A Windows app has no console, so the script reads the reason from this file.
            try { File.WriteAllText(Path.Combine(folder, "error.txt"), ex.Message); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            Shutdown(1);
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        base.OnExit(e);
        if (_demoDir is null) return;
        // WebView2 lets go of its files a moment after the window closes. What stays behind is only made-up data in %TEMP%.
        for (var i = 0; i < 20 && Directory.Exists(_demoDir); i++)
        {
            try { Directory.Delete(_demoDir, recursive: true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Thread.Sleep(250); }
        }
    }
}
#endif
