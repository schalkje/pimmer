using System.Text.Json;
using NuGet.Versioning;

namespace Pimmer.ReleaseCheck;

public sealed record RuntimePackage(string Id, NuGetVersion Version);

/// <summary>The check cannot give an answer, which must never count as "not vulnerable".</summary>
public sealed class CheckFailedException(string message) : Exception(message);

public static class BundledRuntime
{
    /// <summary>The runtime packages a self-contained publish bundled, from its runtimeconfig.json.</summary>
    public static IReadOnlyList<RuntimePackage> Read(string runtimeConfigJson, string rid)
    {
        try
        {
            using var doc = JsonDocument.Parse(runtimeConfigJson);
            if (!doc.RootElement.GetProperty("runtimeOptions").TryGetProperty("includedFrameworks", out var frameworks)
                || frameworks.GetArrayLength() == 0)
                throw new CheckFailedException("the runtime config lists no bundled frameworks, so this is not a self-contained build.");

            return [.. frameworks.EnumerateArray().Select(f => new RuntimePackage(
                $"{f.GetProperty("name").GetString()}.Runtime.{rid}",
                NuGetVersion.Parse(f.GetProperty("version").GetString()!)))];
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException or ArgumentException)
        {
            throw new CheckFailedException($"the runtime config is not readable: {e.Message}");
        }
    }
}
