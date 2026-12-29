using System.IO;
using System.Net.Http;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using Microsoft.Extensions.DependencyInjection;
using Pimmer.Core.Auth;
using Pimmer.Core.Http;
using Pimmer.Core.Providers;
using Pimmer.Core.Services;
using Pimmer.Core.Storage;

namespace Pimmer.App;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += (_, args) =>
        {
            MessageBox.Show(args.Exception.Message, "Pimmer – unexpected error", MessageBoxButton.OK, MessageBoxImage.Error);
            args.Handled = true;
        };

#if DEBUG
        if (StartDemo(e.Args)) return;
#endif

        var profile = ParseProfile(e.Args);
        var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Pimmer");
        var dataDir = profile is null ? root : Path.Combine(root, "profiles", profile);

        var store = new LocalStore(dataDir, Path.Combine(AppContext.BaseDirectory, "defaults.json"));
        MainWindow? window = null;
        var tokens = new MsalTokenService(
            store.Data.Settings,
            dataDir,
            () => window is null ? IntPtr.Zero : new WindowInteropHelper(window).Handle,
            new WpfDispatcher(Dispatcher));
        var api = new PimApi(new HttpClient { Timeout = TimeSpan.FromSeconds(60) }, tokens);
        var pim = new PimService(tokens, store, [new EntraRoleProvider(api), new GroupPimProvider(api), new AzureResourceProvider(api)]);

        window = ShowWindow(store, pim, profile is null ? "Pimmer" : $"Pimmer — {profile}");
    }

    /// <param name="marker">Text shown beside the brand in the page, if any.</param>
    private MainWindow ShowWindow(LocalStore store, PimService pim, string title, string? marker = null)
    {
        var services = new ServiceCollection();
        services.AddWpfBlazorWebView();
#if DEBUG
        services.AddBlazorWebViewDeveloperTools();
#endif
        services.AddSingleton(store);
        services.AddSingleton(pim);

        var window = new MainWindow(services.BuildServiceProvider(), pim, store.DataDirectory, title, marker);
        MainWindow = window;
        window.Show();
        return window;
    }

    private static string? ParseProfile(string[] args)
    {
        if (ValueAfter(args, "--profile") is not { } value) return null;
        var name = string.Concat(value.Where(c => char.IsLetterOrDigit(c) || c is '-' or '_'));
        return name.Length == 0 ? null : name;
    }

    private static string? ValueAfter(string[] args, string option)
    {
        var i = Array.FindIndex(args, a => a.Equals(option, StringComparison.OrdinalIgnoreCase));
        return i < 0 || i + 1 >= args.Length ? null : args[i + 1];
    }

    private sealed class WpfDispatcher(Dispatcher dispatcher) : IUiDispatcher
    {
        public Task<T> InvokeAsync<T>(Func<Task<T>> action) => dispatcher.InvokeAsync(action).Task.Unwrap();
    }
}
