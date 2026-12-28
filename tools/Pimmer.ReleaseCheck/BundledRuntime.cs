using System.Text.Json;
using NuGet.Versioning;

namespace Pimmer.ReleaseCheck;

/// <param name="Libraries">The names of the managed libraries in the package, without ".dll".</param>
public sealed record RuntimePackage(string Id, NuGetVersion Version, IReadOnlyList<string> Libraries);

/// <summary>The check cannot give an answer, which must never count as "not vulnerable".</summary>
public sealed class CheckFailedException(string message) : Exception(message);

public static class BundledRuntime
{
    /// <summary>The runtime packages a self-contained publish bundled, from its runtimeconfig.json and deps.json.</summary>
    public static IReadOnlyList<RuntimePackage> Read(string runtimeConfigJson, string depsJson, string rid)
    {
        try
        {
            using var deps = JsonDocument.Parse(depsJson);
            var bundled = deps.RootElement.GetProperty("targets").EnumerateObject()
                .SelectMany(target => target.Value.EnumerateObject())
                .ToLookup(library => library.Name, library => library.Value, StringComparer.OrdinalIgnoreCase);

            using var doc = JsonDocument.Parse(runtimeConfigJson);
            if (!doc.RootElement.GetProperty("runtimeOptions").TryGetProperty("includedFrameworks", out var frameworks)
                || frameworks.GetArrayLength() == 0)
                throw new CheckFailedException("the runtime config lists no bundled frameworks, so this is not a self-contained build.");

            return [.. frameworks.EnumerateArray().Select(f =>
            {
                var id = $"{f.GetProperty("name").GetString()}.Runtime.{rid}";
                var version = f.GetProperty("version").GetString()!;
                var libraries = bundled[$"runtimepack.{id}/{version}"]
                    .SelectMany(pack => pack.GetProperty("runtime").EnumerateObject())
                    .Select(file => Path.GetFileNameWithoutExtension(file.Name)).ToList();
                if (libraries.Count == 0)
                    throw new CheckFailedException($"the deps file lists no libraries for {id} {version}.");
                return new RuntimePackage(id, NuGetVersion.Parse(version), libraries);
            })];
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException or ArgumentException)
        {
            throw new CheckFailedException($"the runtime config or deps file is not readable: {e.Message}");
        }
    }
}
