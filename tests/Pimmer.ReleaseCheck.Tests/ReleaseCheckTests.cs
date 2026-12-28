using System.Net;

namespace Pimmer.ReleaseCheck.Tests;

public sealed class ReleaseCheckTests : IDisposable
{
    private const string Index = "https://example.test/index.json";
    private const string Base = "https://example.test/base.json";
    private const string Update = "https://example.test/update.json";
    private const string Core = "microsoft.netcore.app.runtime.win-x64";
    private const string Desktop = "microsoft.windowsdesktop.app.runtime.win-x64";
    private const string TwoPages = $$"""[{"@name":"base","@id":"{{Base}}"},{"@name":"update","@id":"{{Update}}"}]""";

    private readonly DirectoryInfo _dir = Directory.CreateTempSubdirectory("pimmer-release-check");

    private string ConfigPath => Path.Combine(_dir.FullName, "app.runtimeconfig.json");

    public void Dispose() => _dir.Delete(recursive: true);

    private sealed class FakeNuGet(Dictionary<string, string> pages) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(pages.TryGetValue(request.RequestUri!.ToString(), out var body)
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) }
                : new HttpResponseMessage(HttpStatusCode.NotFound));
    }

    private static string Advisory(string id, int severity, string versions) =>
        $$"""{"url":"https://github.com/advisories/{{id}}","severity":{{severity}},"versions":"{{versions}}"}""";

    private static string Page(string coreAdvisories, string desktopAdvisories = "") =>
        $$"""{"{{Core}}":[{{coreAdvisories}}],"{{Desktop}}":[{{desktopAdvisories}}]}""";

    private static string Config(string version) => $$$"""
        {"runtimeOptions":{"tfm":"net10.0","includedFrameworks":[
          {"name":"Microsoft.NETCore.App","version":"{{{version}}}"},
          {"name":"Microsoft.WindowsDesktop.App","version":"{{{version}}}"}]}}
        """;

    private static string Deps(string version) => """
        {"targets":{".NETCoreApp,Version=v10.0":{},".NETCoreApp,Version=v10.0/win-x64":{
          "Other/1.0.0":{"runtime":{"Other.dll":{}}},
          "runtimepack.Microsoft.NETCore.App.Runtime.win-x64/VERSION":{"runtime":{"System.Text.Json.dll":{}}},
          "runtimepack.Microsoft.WindowsDesktop.App.Runtime.win-x64/VERSION":{"runtime":{"System.Security.Cryptography.Xml.dll":{}}}
        }}}
        """.Replace("VERSION", version);

    private async Task<(int Exit, string Output)> Run(
        string config, Dictionary<string, string> pages, string[]? extra = null, string? deps = null)
    {
        await File.WriteAllTextAsync(ConfigPath, config);
        await File.WriteAllTextAsync(Path.Combine(_dir.FullName, "app.deps.json"), deps ?? Deps("10.0.16"));
        var output = new StringWriter();
        using var http = new HttpClient(new FakeNuGet(pages));
        var exit = await ReleaseCheckCommand.RunAsync([ConfigPath, "--rid", "win-x64", "--source", Index, .. extra ?? []], http, output);
        return (exit, output.ToString());
    }

    private Task<(int Exit, string Output)> RunPage(string version, string page, params string[] extra) =>
        Run(Config(version), new() { [Index] = TwoPages, [Base] = page, [Update] = "{}" }, extra, Deps(version));

    [Theory]
    [InlineData("10.0.15", "[10.0.0, 10.0.16)", 1)]
    [InlineData("10.0.16", "[10.0.0, 10.0.16)", 0)]
    [InlineData("10.0.15", "[10.0.0, 10.0.15]", 1)]
    [InlineData("10.0.16", "[10.0.0, 10.0.15]", 0)]
    [InlineData("10.0.9", "[10.0.0, 10.0.16)", 1)]
    [InlineData("9.0.20", "[10.0.0, 10.0.16)", 0)]
    [InlineData("10.0.3", "(, 10.0.3]", 1)]
    public async Task Version_range_decides(string version, string range, int expected) =>
        Assert.Equal(expected, (await RunPage(version, Page(Advisory("GHSA-1", 2, range)))).Exit);

    [Fact]
    public async Task Preview_runtime_fails_the_check()
    {
        var (exit, output) = await RunPage("10.0.0-rc.2.25502.107", Page(Advisory("GHSA-1", 2, "[10.0.0, 10.0.16)")));
        Assert.Equal(2, exit);
        Assert.Contains("is a preview", output);
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(1, 0)]
    [InlineData(2, 1)]
    [InlineData(3, 1)]
    public async Task Only_high_and_critical_fail(int severity, int expected) =>
        Assert.Equal(expected, (await RunPage("10.0.1", Page(Advisory("GHSA-1", severity, "[10.0.0, 10.0.2)")))).Exit);

    [Fact]
    public async Task Failure_names_package_version_severity_and_advisory()
    {
        var (exit, output) = await RunPage("10.0.1", Page("", Advisory("GHSA-1", 3, "[10.0.0, 10.0.2)")));
        Assert.Equal(1, exit);
        Assert.Contains("Microsoft.WindowsDesktop.App.Runtime.win-x64 10.0.1 has a known critical vulnerability, https://github.com/advisories/GHSA-1", output);
        Assert.Contains("OK: Microsoft.NETCore.App.Runtime.win-x64 10.0.1", output);
    }

    [Fact]
    public async Task Advisory_on_the_update_page_counts()
    {
        var pages = new Dictionary<string, string>
        {
            [Index] = TwoPages, [Base] = Page(""), [Update] = $$"""{"{{Core}}":[{{Advisory("GHSA-new", 2, "[10.0.0, 10.0.2)")}}]}"""
        };
        Assert.Equal(1, (await Run(Config("10.0.1"), pages, deps: Deps("10.0.1"))).Exit);
    }

    [Theory]
    [InlineData("System.Security.Cryptography.Xml", 1)]
    [InlineData("Other", 0)]
    public async Task Advisory_on_a_library_inside_the_runtime_counts(string library, int expected)
    {
        var page = $$"""{"{{Core}}":[],"{{Desktop}}":[],"{{library.ToLowerInvariant()}}":[{{Advisory("GHSA-1", 2, "[10.0.0, 10.0.2)")}}]}""";
        var (exit, output) = await RunPage("10.0.1", page);
        Assert.Equal(expected, exit);
        if (expected == 1)
            Assert.Contains("system.security.cryptography.xml in Microsoft.WindowsDesktop.App.Runtime.win-x64 10.0.1", output);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("not json")]
    [InlineData("""{"targets":{"t":{}}}""")]
    public async Task Unusable_deps_file_fails_the_check(string deps) =>
        Assert.Equal(2, (await Run(Config("10.0.16"), new() { [Index] = TwoPages, [Base] = Page(""), [Update] = "{}" }, deps: deps)).Exit);

    [Fact]
    public async Task Accepted_advisory_passes_and_is_reported()
    {
        var (exit, output) = await RunPage("10.0.1", Page(Advisory("GHSA-1", 2, "[10.0.0, 10.0.2)")),
            "--accept", "https://github.com/advisories/GHSA-1");
        Assert.Equal(0, exit);
        Assert.Contains("Accepted: Microsoft.NETCore.App.Runtime.win-x64 10.0.1", output);
    }

    [Fact]
    public async Task Other_advisory_still_fails_beside_an_accepted_one()
    {
        var (exit, output) = await RunPage("10.0.1",
            Page(Advisory("GHSA-1", 2, "[10.0.0, 10.0.2)") + "," + Advisory("GHSA-2", 2, "[10.0.0, 10.0.2)")),
            "--accept", "https://github.com/advisories/GHSA-1");
        Assert.Equal(1, exit);
        Assert.Contains("Vulnerable: Microsoft.NETCore.App.Runtime.win-x64 10.0.1 has a known high vulnerability, https://github.com/advisories/GHSA-2", output);
    }

    public static TheoryData<string, string?, string?> UnreadableData => new()
    {
        { "index missing", null, null },
        { "index not JSON", "<html>", null },
        { "index empty", "[]", null },
        { "page missing", TwoPages, null },
        { "page not JSON", TwoPages, "<html>" },
        { "no packages", TwoPages, "{}" },
        { "runtime not mentioned", TwoPages, """{"other":[]}""" },
        { "unknown severity", TwoPages, Page(Advisory("GHSA-1", 9, "[10.0.0, 10.0.2)")) },
        { "bad range", TwoPages, Page(Advisory("GHSA-1", 2, "nonsense")) },
    };

    [Theory]
    [MemberData(nameof(UnreadableData))]
    public async Task Unreadable_data_fails_the_check(string why, string? index, string? page)
    {
        var pages = new Dictionary<string, string> { [Update] = "{}" };
        if (index is not null) pages[Index] = index;
        if (page is not null) pages[Base] = page;
        var (exit, output) = await Run(Config("10.0.16"), pages);
        Assert.True(exit == 2, $"{why}: exit {exit}, {output}");
        Assert.Contains("Could not check the bundled .NET runtime", output);
    }

    [Theory]
    [InlineData("""{"runtimeOptions":{"framework":{"name":"Microsoft.NETCore.App","version":"10.0.0"}}}""")]
    [InlineData("""{"runtimeOptions":{"includedFrameworks":[]}}""")]
    [InlineData("""{"runtimeOptions":{"includedFrameworks":[{"name":"Microsoft.NETCore.App"}]}}""")]
    [InlineData("{}")]
    [InlineData("not json")]
    public async Task Unusable_runtime_config_fails_the_check(string config) =>
        Assert.Equal(2, (await Run(config, new() { [Index] = TwoPages, [Base] = Page(""), [Update] = "{}" })).Exit);

    [Fact]
    public async Task Bad_arguments_fail_the_check()
    {
        using var http = new HttpClient(new FakeNuGet([]));
        Assert.Equal(2, await ReleaseCheckCommand.RunAsync([], http, TextWriter.Null));
        Assert.Equal(2, await ReleaseCheckCommand.RunAsync(["config.json", "--rid"], http, TextWriter.Null));
        Assert.Equal(2, await ReleaseCheckCommand.RunAsync(["missing.json", "--rid", "win-x64"], http, TextWriter.Null));
    }
}
