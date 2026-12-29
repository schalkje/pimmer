#if DEBUG
using System.IO;
using System.Text.Json;
using Microsoft.AspNetCore.Components.WebView.Wpf;
using Microsoft.Web.WebView2.Core;
using Pimmer.Core.Demo;

namespace Pimmer.App;

/// <summary>Clicks through activations in demo mode, as a user would, and saves an image of every state.</summary>
internal sealed class DemoScreenshots(BlazorWebView view, string folder)
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    // Finds the row of an item by its name; the other scripts start with this.
    private const string RowFunction = "const row = n => [...document.querySelectorAll('.row')].find(r => r.querySelector('.target')?.textContent === n);";

    private const string FirstMessage = "Demo activation";
    private const string ChangedMessage = "Demo activation, second try";

    public async Task RunAsync()
    {
        await WaitAsync("the page to load", () => Task.FromResult(view.WebView?.CoreWebView2 is not null));
        // The same colours on every machine.
        Core.Profile.PreferredColorScheme = CoreWebView2PreferredColorScheme.Light;

        await ShowViewAsync("All");
        await CaptureAsync("1-all-roles",
            $"['.badge.active', '.badge.pending', '.marker'].every(s => document.querySelector(s)) && {HasButton(DemoTenant.ActivatedItem)}");

        await ActivateAsync(DemoTenant.ActivatedItem);
        await ShowViewAsync("Active");
        await CaptureAsync("2-activating", InRow(DemoTenant.ActivatedItem, ".op-running", "Activating"));
        await CaptureAsync("3-waiting", InRow(DemoTenant.ActivatedItem, ".op-succeeded", "waiting for it to take effect"));
        await CaptureAsync("4-active", InRow(DemoTenant.ActivatedItem, ".badge.active", "ACTIVE"));

        await ShowViewAsync("All");
        // Another role has a message by now, and this one has none.
        await OpenDialogAsync(DemoTenant.FailingItem);
        await CaptureAsync("6-new-role", DialogShows("", []));
        await SubmitAsync(FirstMessage);
        await CaptureAsync("5-failed", InRow(DemoTenant.FailingItem, ".op-failed", DemoTenant.FailureMessage));

        await OpenDialogAsync(DemoTenant.FailingItem);
        await CaptureAsync("7-used-role", DialogShows(FirstMessage, [FirstMessage]));
        await RunScriptAsync("document.querySelector('.msg-clear').click()");
        await WaitForAsync(DialogShows("", [FirstMessage]));
        await RunScriptAsync("document.querySelector('.msg-use').click()");
        await WaitForAsync(DialogShows(FirstMessage, [FirstMessage]));
        await SubmitAsync(ChangedMessage);
        await WaitForAsync(InRow(DemoTenant.FailingItem, ".op-failed", DemoTenant.FailureMessage));
        await OpenDialogAsync(DemoTenant.FailingItem);
        await CaptureAsync("8-changed-message", DialogShows(ChangedMessage, [ChangedMessage, FirstMessage]));
    }

    private CoreWebView2 Core => view.WebView.CoreWebView2;

    private static string HasButton(string item) => $"!!row({Js(item)})?.querySelector('button.play:enabled')";

    private static string InRow(string item, string selector, string text) =>
        $"!!row({Js(item)})?.querySelector({Js(selector)})?.textContent.includes({Js(text)})";

    private static string DialogShows(string justification, string[] saved) =>
        $"document.querySelector('.dialog textarea')?.value === {Js(justification)}"
        + $" && JSON.stringify([...document.querySelectorAll('.msg-use')].map(m => m.textContent)) === {Js(JsonSerializer.Serialize(saved))}"
        + $" && !!document.querySelector('.msg-toggle') === {(saved.Length > 0 ? "true" : "false")}";

    private async Task ShowViewAsync(string label)
    {
        var item = $"[...document.querySelectorAll('.nav-item')].find(n => n.querySelector('.label')?.textContent.endsWith({Js(label)}))";
        await WaitForAsync($"!!{item}");
        await RunScriptAsync($"{item}.click()");
        await WaitForAsync($"{item}.classList.contains('active')");
    }

    private const string SubmitButton = "document.querySelector('.dialog-buttons button.primary:enabled')";

    private async Task ActivateAsync(string item)
    {
        await OpenDialogAsync(item);
        await SubmitAsync(FirstMessage);
    }

    private async Task OpenDialogAsync(string item)
    {
        await WaitForAsync(HasButton(item));
        await RunScriptAsync($"row({Js(item)}).querySelector('button.play').click()");
        await WaitForAsync($"!!{SubmitButton}");
    }

    private async Task SubmitAsync(string justification)
    {
        await RunScriptAsync($"const t = document.querySelector('.dialog textarea'); t.value = {Js(justification)}; t.dispatchEvent(new Event('input', {{ bubbles: true }}))");
        await RunScriptAsync($"{SubmitButton}.click()");
        await WaitForAsync("!document.querySelector('.dialog')");
    }

    /// <summary>Saves an image once the condition holds, and checks that it still holds, so the image shows that state.</summary>
    private async Task CaptureAsync(string name, string condition)
    {
        await WaitForAsync(condition);
        await using (var file = File.Create(Path.Combine(folder, name + ".png")))
            await Core.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, file);
        if (!await IsTrueAsync(condition)) throw new InvalidOperationException($"The page changed while {name}.png was made.");
    }

    private Task WaitForAsync(string condition) => WaitAsync(condition, () => IsTrueAsync(condition));

    private static async Task WaitAsync(string what, Func<Task<bool>> isReady)
    {
        var deadline = DateTime.UtcNow + Timeout;
        while (!await isReady())
        {
            if (DateTime.UtcNow > deadline) throw new TimeoutException($"Waited {Timeout.TotalSeconds} seconds for: {what}");
            await Task.Delay(100);
        }
    }

    private async Task<bool> IsTrueAsync(string condition) => await RunScriptAsync($"return {condition}") == "true";

    private Task<string> RunScriptAsync(string script) => Core.ExecuteScriptAsync($"(() => {{ {RowFunction} {script} }})()");

    private static string Js(string text) => JsonSerializer.Serialize(text);
}
#endif
