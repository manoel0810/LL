using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using LL.Core.Runtimes;

namespace LL.Infrastructure.Updates;

/// <summary>Reads and writes <see cref="RuntimeInstallMarker"/> (<c>ll-runtime.json</c>) in an installation root.</summary>
internal static class RuntimeInstallMarkerFile
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
    };

    public static string PathIn(string root) => Path.Combine(root, RuntimeInstallMarker.FileName);

    /// <summary>The marker, or <see langword="null"/> when the file is missing, unreadable or incomplete.</summary>
    public static RuntimeInstallMarker? TryRead(string root)
    {
        string path = PathIn(root);
        try
        {
            if (!File.Exists(path) || new FileInfo(path).Length > 64 * 1024)
            {
                return null;
            }

            RuntimeInstallMarker? marker = JsonSerializer.Deserialize<RuntimeInstallMarker>(File.ReadAllText(path, Utf8NoBom), Options);
            return marker is { RuntimeId.Length: > 0, Tag.Length: > 0 } ? marker : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            return null;
        }
    }

    public static async Task WriteAsync(string root, RuntimeInstallMarker marker, CancellationToken cancellationToken)
    {
        string path = PathIn(root);
        string temp = $"{path}.{Guid.NewGuid():N}.tmp";
        await File.WriteAllTextAsync(temp, JsonSerializer.Serialize(marker, Options), Utf8NoBom, cancellationToken).ConfigureAwait(false);
        File.Move(temp, path, overwrite: true);
    }
}
