using System.Text.Json;
using LL.Core.Common;
using LL.Core.Localization;
using LL.Infrastructure.System;

namespace LL.Infrastructure.Localization;

/// <summary>
/// Discovers external UTF-8 JSON language catalogs from bundled and user workspace <c>locales/</c> directories.
/// Malformed files are skipped gracefully so translators never break app startup.
/// </summary>
public sealed class JsonLocaleLoader : ILocaleLoader
{
    private readonly WorkspacePaths _paths;

    public JsonLocaleLoader(WorkspacePaths paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        _paths = paths;
    }

    public async Task<Result<IReadOnlyList<LocaleCatalog>>> LoadAllAsync(CancellationToken cancellationToken = default)
    {
        List<LocaleCatalog> catalogs = [];

        await LoadFromDirectoryAsync(_paths.BundledLocalesDirectory, catalogs, cancellationToken).ConfigureAwait(false);
        if (!string.Equals(_paths.BundledLocalesDirectory, _paths.UserLocalesDirectory, StringComparison.OrdinalIgnoreCase))
        {
            await LoadFromDirectoryAsync(_paths.UserLocalesDirectory, catalogs, cancellationToken).ConfigureAwait(false);
        }

        return Result<IReadOnlyList<LocaleCatalog>>.Success(catalogs);
    }

    private static async Task LoadFromDirectoryAsync(
        string directoryPath,
        List<LocaleCatalog> target,
        CancellationToken cancellationToken)
    {
        if (!Directory.Exists(directoryPath))
        {
            return;
        }

        string[] files = Directory.GetFiles(directoryPath, "*.json", SearchOption.TopDirectoryOnly);
        Array.Sort(files, StringComparer.OrdinalIgnoreCase);

        foreach (string filePath in files)
        {
            cancellationToken.ThrowIfCancellationRequested();

            LocaleCatalog? parsed = await TryParseFileAsync(filePath, cancellationToken).ConfigureAwait(false);
            if (parsed is not null)
            {
                target.Add(parsed);
            }
        }
    }

    private static async Task<LocaleCatalog?> TryParseFileAsync(string filePath, CancellationToken cancellationToken)
    {
        try
        {
            await using FileStream stream = File.OpenRead(filePath);
            using JsonDocument doc = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);

            if (doc.RootElement.ValueKind != JsonValueKind.Object ||
                !doc.RootElement.TryGetProperty("_meta", out JsonElement meta) ||
                meta.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            string? code = GetOptionalString(meta, "code");
            string? nativeName = GetOptionalString(meta, "nativeName");
            if (string.IsNullOrWhiteSpace(code) || string.IsNullOrWhiteSpace(nativeName))
            {
                return null;
            }

            string englishName = GetOptionalString(meta, "englishName") ?? nativeName;
            string direction = GetOptionalString(meta, "direction") ?? "ltr";
            string? author = GetOptionalString(meta, "author");

            Dictionary<string, string> entries = new(StringComparer.Ordinal);
            foreach (JsonProperty prop in doc.RootElement.EnumerateObject())
            {
                if (string.Equals(prop.Name, "_meta", StringComparison.Ordinal) ||
                    prop.Value.ValueKind != JsonValueKind.String)
                {
                    continue;
                }

                string? value = prop.Value.GetString();
                if (value is not null)
                {
                    entries[prop.Name] = value;
                }
            }

            LocaleDescriptor descriptor = new(code.Trim(), nativeName.Trim(), englishName.Trim(), direction.Trim(), author?.Trim());
            return new LocaleCatalog(descriptor, entries);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            // Ignore malformed JSON files gracefully so community translation WIPs never block startup.
            return null;
        }
    }

    private static string? GetOptionalString(JsonElement obj, string propertyName) =>
        obj.TryGetProperty(propertyName, out JsonElement value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
}
