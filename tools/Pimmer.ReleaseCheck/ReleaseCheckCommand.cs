namespace Pimmer.ReleaseCheck;

public static class ReleaseCheckCommand
{
    public const string DefaultSource = "https://api.nuget.org/v3/vulnerabilities/index.json";

    private const string Usage =
        "Usage: Pimmer.ReleaseCheck <runtimeconfig.json> --rid <rid> [--accept <advisory url>]... [--source <vulnerability index url>]";

    public static async Task<int> RunAsync(string[] args, HttpClient http, TextWriter output)
    {
        string? config = null, rid = null, source = DefaultSource;
        var accepted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < args.Length; i++)
        {
            var hasValue = i + 1 < args.Length;
            switch (args[i])
            {
                case "--rid" when hasValue: rid = args[++i]; break;
                case "--accept" when hasValue: accepted.Add(args[++i]); break;
                case "--source" when hasValue: source = args[++i]; break;
                case var a when config is null && !a.StartsWith('-'): config = a; break;
                default:
                    output.WriteLine($"Unexpected argument '{args[i]}'. {Usage}");
                    return 2;
            }
        }
        if (config is null || rid is null)
        {
            output.WriteLine(Usage);
            return 2;
        }

        try
        {
            const string suffix = ".runtimeconfig.json";
            if (!config.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                throw new CheckFailedException($"{config} is not a {suffix} file.");
            var packages = BundledRuntime.Read(await File.ReadAllTextAsync(config),
                await File.ReadAllTextAsync(config[..^suffix.Length] + ".deps.json"), rid);
            var data = await VulnerabilityData.LoadAsync(http, source);
            var vulnerable = false;
            foreach (var package in packages)
            {
                var found = data.Find(package);
                foreach (var v in found.Where(v => accepted.Contains(v.Url)))
                    output.WriteLine($"Accepted: {Name(package, v)} has a known {v.SeverityName} vulnerability, {v.Url}");
                var blocking = found.Where(v => !accepted.Contains(v.Url)).ToList();
                foreach (var v in blocking)
                    output.WriteLine($"Vulnerable: {Name(package, v)} has a known {v.SeverityName} vulnerability, {v.Url}");
                if (blocking.Count == 0)
                    output.WriteLine($"OK: {package.Id} {package.Version}");
                vulnerable |= blocking.Count > 0;
            }
            return vulnerable ? 1 : 0;
        }
        catch (Exception e) when (e is CheckFailedException or IOException or UnauthorizedAccessException)
        {
            output.WriteLine($"Could not check the bundled .NET runtime: {e.Message}");
            return 2;
        }
    }

    private static string Name(RuntimePackage package, Vulnerability v) =>
        v.PackageId.Equals(package.Id, StringComparison.OrdinalIgnoreCase)
            ? $"{package.Id} {package.Version}"
            : $"{v.PackageId} in {package.Id} {package.Version}";
}
