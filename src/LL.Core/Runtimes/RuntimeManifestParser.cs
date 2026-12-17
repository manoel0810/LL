using System.Text.Json;
using System.Text.RegularExpressions;
using LL.Core.Common;
using LL.Core.Hardware;

namespace LL.Core.Runtimes;

/// <summary>
/// Parses and validates <c>runtimes-catalog/&lt;id&gt;.json</c> text (no file I/O). Catalog files may be written by
/// users, so every problem is reported at once and nothing invalid reaches the launcher.
/// </summary>
public static partial class RuntimeManifestParser
{
    public const int SupportedSchemaVersion = 1;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    public static Result<RuntimeManifest> Parse(string json, bool isBuiltIn = false)
    {
        ArgumentNullException.ThrowIfNull(json);

        ManifestDto? dto;
        try
        {
            dto = JsonSerializer.Deserialize<ManifestDto>(json, JsonOptions);
        }
        catch (JsonException ex)
        {
            return Invalid([$"invalid JSON: {ex.Message}"]);
        }

        if (dto is null)
        {
            return Invalid(["the file is empty"]);
        }

        List<string> errors = [];
        RuntimeManifest manifest = Map(dto, isBuiltIn, errors);
        return errors.Count == 0 ? Result<RuntimeManifest>.Success(manifest) : Invalid(errors, dto.Id);
    }

    private static RuntimeManifest Map(ManifestDto dto, bool isBuiltIn, List<string> errors)
    {
        if (dto.SchemaVersion != SupportedSchemaVersion)
        {
            errors.Add($"schemaVersion must be {SupportedSchemaVersion} (found {dto.SchemaVersion})");
        }

        string id = dto.Id?.Trim() ?? string.Empty;
        if (!IdRegex().IsMatch(id))
        {
            errors.Add("id must be 1-40 lowercase letters, digits or '-', starting with a letter or digit");
        }
        else if (string.Equals(id, ManagedInstallationIds.LegacyFolder, StringComparison.Ordinal))
        {
            errors.Add($"id '{id}' is reserved (runtimes/{id}/ holds legacy installations)");
        }

        string displayName = dto.DisplayName?.Trim() ?? string.Empty;
        if (displayName.Length == 0)
        {
            errors.Add("displayName is required");
        }

        string badge = string.IsNullOrWhiteSpace(dto.BadgeShort) ? displayName : dto.BadgeShort.Trim();

        RuntimeAdapterFamily family = RuntimeAdapterFamily.GenericLarp;
        if (!string.IsNullOrWhiteSpace(dto.AdapterFamily) && !TryParseFamily(dto.AdapterFamily, out family))
        {
            errors.Add($"adapterFamily '{dto.AdapterFamily}' is unknown (use larp-amd, larpcity or generic-larp)");
        }

        if (dto.AccentToken is { } accent && !TokenRegex().IsMatch(accent))
        {
            errors.Add("accentToken must be a design token name starting with 'Ll'");
        }

        RuntimeSource source = MapSource(dto.Source, errors);
        List<RuntimeChannelSpec> channels = MapChannels(dto.Channels, errors);
        RuntimePackageLayout layout = MapLayout(dto.PackageLayout, errors);
        RuntimeDetectionSignatures detection = MapDetection(dto.DetectionSignatures, errors);
        RuntimeChangelogRules rules = MapChangelogRules(dto.ChangelogRules, errors);
        List<RuntimeExtraOption> extraOptions = MapExtraOptions(dto.ExtraOptions, errors);
        List<string> unread = [];
        foreach (string? variable in dto.UnreadEnvironment ?? [])
        {
            if (variable is null || !LarpVariableRegex().IsMatch(variable) || variable is "LARP_DATA_DIR" or "LARP_CACHE_DIR")
            {
                errors.Add($"unreadEnvironment '{variable}' is not a LARP_* variable of LL's settings");
            }
            else if (!unread.Contains(variable, StringComparer.Ordinal))
            {
                unread.Add(variable);
            }
        }

        if (unread.Count > 64)
        {
            errors.Add("unreadEnvironment lists at most 64 variables");
        }

        return new RuntimeManifest(
            dto.SchemaVersion,
            id,
            displayName,
            badge,
            family,
            source,
            channels,
            layout,
            detection,
            rules,
            dto.Capabilities ?? RuntimeCapabilities.None,
            extraOptions,
            dto.AccentToken,
            isBuiltIn,
            dto.Experimental ?? false,
            unread.Count == 0 ? null : unread,
            dto.Down ?? false);
    }

    private static RuntimeSource MapSource(SourceDto? dto, List<string> errors)
    {
        if (dto is null)
        {
            errors.Add("source is required");
            return new RuntimeSource(string.Empty, string.Empty);
        }

        RuntimeSourceKind kind = RuntimeSourceKind.GitHub;
        if (!string.IsNullOrWhiteSpace(dto.Kind))
        {
            switch (dto.Kind.Trim().ToLowerInvariant())
            {
                case "github":
                    break;
                case "forgejo" or "gitea":
                    kind = RuntimeSourceKind.Forgejo;
                    break;
                default:
                    errors.Add($"source.kind '{dto.Kind}' is not supported (github, forgejo or gitea)");
                    break;
            }
        }

        Uri? baseUrl = null;
        if (kind == RuntimeSourceKind.Forgejo)
        {
            // Only the server's origin: the API path is LL's to build.
            if (string.IsNullOrWhiteSpace(dto.BaseUrl)
                || !Uri.TryCreate(dto.BaseUrl.Trim(), UriKind.Absolute, out Uri? parsedBase)
                || parsedBase.Scheme != Uri.UriSchemeHttps
                || parsedBase.AbsolutePath != "/"
                || !string.IsNullOrEmpty(parsedBase.Query)
                || !string.IsNullOrEmpty(parsedBase.Fragment)
                || !string.IsNullOrEmpty(parsedBase.UserInfo))
            {
                errors.Add("source.baseUrl must be the https origin of the Forgejo/Gitea server (e.g. https://git.example.org)");
            }
            else
            {
                baseUrl = new Uri(parsedBase.GetLeftPart(UriPartial.Authority) + "/");
            }
        }
        else if (!string.IsNullOrWhiteSpace(dto.BaseUrl))
        {
            errors.Add("source.baseUrl is only used with kind 'forgejo' or 'gitea'");
        }

        string owner = dto.Owner?.Trim() ?? string.Empty;
        string repository = dto.Repository?.Trim() ?? string.Empty;
        if (!RepoNameRegex().IsMatch(owner) || !RepoNameRegex().IsMatch(repository) || owner is "." or ".." || repository is "." or "..")
        {
            errors.Add("source.owner and source.repository must be valid repository names");
        }

        if (dto.HomepageUrl is { } url
            && (!Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) || uri.Scheme != Uri.UriSchemeHttps))
        {
            errors.Add("source.homepageUrl must be an absolute https URL");
        }

        return new RuntimeSource(owner, repository, dto.HomepageUrl, kind, baseUrl);
    }

    private static List<RuntimeChannelSpec> MapChannels(List<ChannelDto>? dtos, List<string> errors)
    {
        List<RuntimeChannelSpec> channels = [];
        if (dtos is not { Count: > 0 })
        {
            errors.Add("channels must declare at least one channel");
            return channels;
        }

        HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < dtos.Count; i++)
        {
            ChannelDto c = dtos[i];
            string where = $"channels[{i}]";
            string channelId = c.Id?.Trim() ?? string.Empty;
            if (!IdRegex().IsMatch(channelId))
            {
                errors.Add($"{where}.id must be 1-40 lowercase letters, digits or '-'");
            }
            else if (!seen.Add(channelId))
            {
                errors.Add($"{where}.id '{channelId}' is declared twice");
            }

            if (string.IsNullOrWhiteSpace(c.LabelKey))
            {
                errors.Add($"{where}.labelKey is required");
            }

            List<HostOs> os = ParseEnumList<HostOs>(c.Os, $"{where}.os", errors, required: true);
            List<GpuVendor> vendors = ParseEnumList<GpuVendor>(c.GpuVendors, $"{where}.gpuVendors", errors, required: true);

            if (string.IsNullOrWhiteSpace(c.FullAssetPattern))
            {
                errors.Add($"{where}.fullAssetPattern is required");
            }

            ValidatePattern(c.FullAssetPattern, $"{where}.fullAssetPattern", errors);
            ValidatePattern(c.UpdateAssetPattern, $"{where}.updateAssetPattern", errors);
            ValidatePattern(c.TagIncludeRegex, $"{where}.tagIncludeRegex", errors);
            ValidatePattern(c.TagExcludeRegex, $"{where}.tagExcludeRegex", errors);

            List<string> checksumNames = c.ChecksumAssetNames ?? [];
            if (checksumNames.Any(static n => string.IsNullOrWhiteSpace(n) || n.IndexOfAny(['/', '\\']) >= 0))
            {
                errors.Add($"{where}.checksumAssetNames must be plain file names");
            }

            channels.Add(new RuntimeChannelSpec(
                channelId,
                c.LabelKey?.Trim() ?? string.Empty,
                os,
                vendors,
                c.FullAssetPattern ?? string.Empty,
                NullIfBlank(c.UpdateAssetPattern),
                checksumNames,
                NullIfBlank(c.TagIncludeRegex),
                NullIfBlank(c.TagExcludeRegex)));
        }

        return channels;
    }

    private static RuntimePackageLayout MapLayout(PackageLayoutDto? dto, List<string> errors)
    {
        if (dto is null)
        {
            errors.Add("packageLayout is required");
            return new RuntimePackageLayout([], [], []);
        }

        List<string> executables = dto.ExecutableRelativePaths ?? [];
        if (executables.Count == 0)
        {
            errors.Add("packageLayout.executableRelativePaths must list at least one path");
        }

        ValidateRelativePaths(executables, "packageLayout.executableRelativePaths", errors);
        ValidateRelativePaths(dto.RequiredDirectories ?? [], "packageLayout.requiredDirectories", errors);
        ValidateRelativePaths(dto.MetadataFilesAny ?? [], "packageLayout.metadataFilesAny", errors);
        if (dto.UserOverrideFile is { } overrideFile)
        {
            ValidateRelativePaths([overrideFile], "packageLayout.userOverrideFile", errors);
        }

        return new RuntimePackageLayout(
            executables,
            dto.RequiredDirectories ?? [],
            dto.MetadataFilesAny ?? [],
            NullIfBlank(dto.UserOverrideFile),
            dto.IsolatesCachePerRuntime ?? true,
            MapSetup(dto.Setup, executables, errors),
            MapLaunch(dto.Launch, errors));
    }

    private static RuntimeLaunchScript? MapLaunch(LaunchDto? dto, List<string> errors)
    {
        if (dto is null)
        {
            return null;
        }

        string script = dto.Script ?? string.Empty;
        ValidateRelativePaths([script], "packageLayout.launch.script", errors);
        if (!script.EndsWith(".ps1", StringComparison.OrdinalIgnoreCase))
        {
            errors.Add("packageLayout.launch.script must be a PowerShell script (.ps1) inside the package");
        }

        RuntimeScriptShell shell = RuntimeScriptShell.PowerShell7;
        switch (dto.Shell?.Trim().ToLowerInvariant())
        {
            case null or "" or "pwsh":
                break;
            case "powershell":
                shell = RuntimeScriptShell.WindowsPowerShell;
                break;
            default:
                errors.Add($"packageLayout.launch.shell '{dto.Shell}' must be pwsh or powershell");
                break;
        }

        // Plain switches and values, or a folder token: nothing a shell could read as code.
        List<string> arguments = dto.Arguments ?? [];
        foreach (string argument in arguments)
        {
            if (!RuntimeLaunchScript.Tokens.Contains(argument, StringComparer.Ordinal) && !SetupArgumentRegex().IsMatch(argument))
            {
                errors.Add($"packageLayout.launch.arguments entry '{argument}' may only hold letters, digits and - _ . , or be one of {string.Join(", ", RuntimeLaunchScript.Tokens)}");
            }
        }

        return new RuntimeLaunchScript(script, arguments, shell);
    }

    private static RuntimeSetupStep? MapSetup(SetupDto? dto, IReadOnlyList<string> executables, List<string> errors)
    {
        if (dto is null)
        {
            return null;
        }

        string script = dto.Script ?? string.Empty;
        ValidateRelativePaths([script], "packageLayout.setup.script", errors);
        // A program step may only be the runtime itself: LL already trusts and runs that file.
        bool isRuntimeProgram = executables.Any(e => string.Equals(NormalizeSlashes(e), NormalizeSlashes(script), StringComparison.OrdinalIgnoreCase));
        if (!script.EndsWith(".ps1", StringComparison.OrdinalIgnoreCase) && !isRuntimeProgram)
        {
            errors.Add("packageLayout.setup.script must be a PowerShell script (.ps1) inside the package or one of packageLayout.executableRelativePaths");
        }

        // Arguments go to the script or program as-is: plain switches and values only, nothing a shell could read as code.
        List<string> arguments = dto.Arguments ?? [];
        foreach (string argument in arguments)
        {
            if (argument != RuntimeSetupStep.InstallDirectoryToken && !SetupArgumentRegex().IsMatch(argument))
            {
                errors.Add($"packageLayout.setup.arguments entry '{argument}' may only hold letters, digits and - _ . , or be {RuntimeSetupStep.InstallDirectoryToken}");
            }
        }

        List<string> completedWhen = dto.CompletedWhenFilesExist ?? [];
        if (completedWhen.Count == 0)
        {
            errors.Add("packageLayout.setup.completedWhenFilesExist must list at least one file the script creates");
        }

        ValidateRelativePaths(completedWhen, "packageLayout.setup.completedWhenFilesExist", errors);
        return new RuntimeSetupStep(script, arguments, completedWhen);
    }

    private static string NormalizeSlashes(string path) => path.Replace('\\', '/').Trim('/');

    private static RuntimeDetectionSignatures MapDetection(DetectionDto? dto, List<string> errors)
    {
        if (dto is null)
        {
            return new RuntimeDetectionSignatures(0, []);
        }

        ValidateRelativePaths(dto.MarkerFilesAny ?? [], "detectionSignatures.markerFilesAny", errors);
        ValidatePattern(dto.BuildTextRegex, "detectionSignatures.buildTextRegex", errors);
        ValidatePattern(dto.TagRegexFromFolder, "detectionSignatures.tagRegexFromFolder", errors);

        return new RuntimeDetectionSignatures(
            dto.Priority ?? 0,
            dto.MarkerFilesAny ?? [],
            NullIfBlank(dto.BuildTextRegex),
            NullIfBlank(dto.TagRegexFromFolder));
    }

    private static RuntimeChangelogRules MapChangelogRules(ChangelogRulesDto? dto, List<string> errors)
    {
        if (dto is null)
        {
            return new RuntimeChangelogRules();
        }

        ValidatePattern(dto.ImpactScopeRegex, "changelogRules.impactScopeRegex", errors);
        ValidatePattern(dto.ImpactSectionHeadingRegex, "changelogRules.impactSectionHeadingRegex", errors);
        ValidatePattern(dto.FullRegex, "changelogRules.fullRegex", errors);
        ValidatePattern(dto.PartialRegex, "changelogRules.partialRegex", errors);
        ValidatePattern(dto.NoneRegex, "changelogRules.noneRegex", errors);
        ValidatePattern(dto.WaveLanesResetRegex, "changelogRules.waveLanesResetRegex", errors);

        return new RuntimeChangelogRules(
            NullIfBlank(dto.ImpactScopeRegex),
            NullIfBlank(dto.ImpactSectionHeadingRegex),
            NullIfBlank(dto.FullRegex),
            NullIfBlank(dto.PartialRegex),
            NullIfBlank(dto.NoneRegex),
            NullIfBlank(dto.WaveLanesResetRegex));
    }

    private static List<RuntimeExtraOption> MapExtraOptions(List<ExtraOptionDto>? dtos, List<string> errors)
    {
        List<RuntimeExtraOption> options = [];
        if (dtos is null)
        {
            return options;
        }

        HashSet<string> seen = new(StringComparer.Ordinal);
        for (int i = 0; i < dtos.Count; i++)
        {
            ExtraOptionDto o = dtos[i];
            string where = $"extraOptions[{i}]";
            string key = o.Key?.Trim() ?? string.Empty;

            // Only LARP_* variables: a catalog file must never be able to set PATH or other process variables.
            if (!LarpVariableRegex().IsMatch(key))
            {
                errors.Add($"{where}.key must be a LARP_* variable name");
            }
            else if (!seen.Add(key))
            {
                errors.Add($"{where}.key '{key}' is declared twice");
            }

            if (!Enum.TryParse(o.Type, ignoreCase: true, out RuntimeOptionType type))
            {
                errors.Add($"{where}.type must be bool, enum, int or string");
            }

            if (!Enum.TryParse(o.Section, ignoreCase: true, out RuntimeOptionSection section))
            {
                errors.Add($"{where}.section must be graphics, controls or advanced");
            }

            if (string.IsNullOrWhiteSpace(o.LabelKey))
            {
                errors.Add($"{where}.labelKey is required");
            }

            string defaultValue = o.Default ?? string.Empty;
            if (type == RuntimeOptionType.Enum)
            {
                if (o.Values is not { Count: > 0 })
                {
                    errors.Add($"{where}.values is required for enum options");
                }
                else if (!o.Values.Contains(defaultValue, StringComparer.Ordinal))
                {
                    errors.Add($"{where}.default must be one of its values");
                }
            }
            else if (type == RuntimeOptionType.Bool && defaultValue is not ("0" or "1"))
            {
                errors.Add($"{where}.default must be \"0\" or \"1\" for bool options");
            }
            else if (type == RuntimeOptionType.Int && !int.TryParse(defaultValue, out _))
            {
                errors.Add($"{where}.default must be an integer for int options");
            }

            List<GpuVendor>? vendors = o.GpuVendors is null
                ? null
                : ParseEnumList<GpuVendor>(o.GpuVendors, $"{where}.gpuVendors", errors, required: false);
            List<HostOs>? os = o.Os is null
                ? null
                : ParseEnumList<HostOs>(o.Os, $"{where}.os", errors, required: false);

            options.Add(new RuntimeExtraOption(key, type, section, defaultValue, o.LabelKey?.Trim() ?? string.Empty, o.Values, vendors, os));
        }

        return options;
    }

    private static List<T> ParseEnumList<T>(List<string>? values, string where, List<string> errors, bool required)
        where T : struct, Enum
    {
        List<T> parsed = [];
        if (values is not { Count: > 0 })
        {
            if (required)
            {
                errors.Add($"{where} must list at least one value");
            }

            return parsed;
        }

        foreach (string value in values)
        {
            if (Enum.TryParse(value, ignoreCase: true, out T item) && !item.Equals(default(T)))
            {
                parsed.Add(item);
            }
            else
            {
                errors.Add($"{where} has unknown value '{value}' (allowed: {string.Join(", ", Enum.GetNames<T>().Skip(1))})");
            }
        }

        return parsed;
    }

    private static void ValidatePattern(string? pattern, string where, List<string> errors)
    {
        if (!string.IsNullOrWhiteSpace(pattern) && RuntimePatterns.Validate(pattern) is { } problem)
        {
            errors.Add($"{where} is not a valid regex: {problem}");
        }
    }

    private static void ValidateRelativePaths(IEnumerable<string> paths, string where, List<string> errors)
    {
        foreach (string path in paths)
        {
            string normalized = path.Replace('\\', '/');
            if (string.IsNullOrWhiteSpace(path)
                || Path.IsPathRooted(path)
                || (path.Length >= 2 && char.IsAsciiLetter(path[0]) && path[1] == ':')
                || normalized.StartsWith('/')
                || normalized.Split('/').Any(static segment => segment == ".."))
            {
                errors.Add($"{where} entry '{path}' must be a relative path inside the package");
            }
        }
    }

    private static bool TryParseFamily(string raw, out RuntimeAdapterFamily family)
    {
        switch (raw.Trim().ToLowerInvariant())
        {
            case "larp-amd":
                family = RuntimeAdapterFamily.LarpAmd;
                return true;
            case "larpcity":
                family = RuntimeAdapterFamily.LarpCity;
                return true;
            case "generic-larp":
                family = RuntimeAdapterFamily.GenericLarp;
                return true;
            default:
                family = RuntimeAdapterFamily.GenericLarp;
                return false;
        }
    }

    private static string? NullIfBlank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;

    private static Result<RuntimeManifest> Invalid(IReadOnlyList<string> problems, string? id = null) =>
        Result<RuntimeManifest>.Failure(
            "runtime_catalog.invalid_manifest",
            $"Runtime catalog file{(string.IsNullOrWhiteSpace(id) ? string.Empty : $" '{id}'")} is invalid: {string.Join("; ", problems)}.");

    [GeneratedRegex("^[a-z0-9][a-z0-9-]{0,39}$", RegexOptions.CultureInvariant)]
    private static partial Regex IdRegex();

    [GeneratedRegex("^[A-Za-z0-9_.-]{1,100}$", RegexOptions.CultureInvariant)]
    private static partial Regex RepoNameRegex();

    [GeneratedRegex("^-?[A-Za-z0-9_.,-]{1,200}$", RegexOptions.CultureInvariant)]
    private static partial Regex SetupArgumentRegex();

    [GeneratedRegex("^Ll[A-Za-z0-9]{1,60}$", RegexOptions.CultureInvariant)]
    private static partial Regex TokenRegex();

    [GeneratedRegex("^LARP_[A-Z0-9_]{1,60}$", RegexOptions.CultureInvariant)]
    private static partial Regex LarpVariableRegex();

    private sealed class ManifestDto
    {
        public int SchemaVersion { get; set; }
        public string? Id { get; set; }
        public string? DisplayName { get; set; }
        public string? BadgeShort { get; set; }
        public string? AccentToken { get; set; }
        public string? AdapterFamily { get; set; }
        public SourceDto? Source { get; set; }
        public List<ChannelDto>? Channels { get; set; }
        public PackageLayoutDto? PackageLayout { get; set; }
        public DetectionDto? DetectionSignatures { get; set; }
        public ChangelogRulesDto? ChangelogRules { get; set; }
        public RuntimeCapabilities? Capabilities { get; set; }
        public List<ExtraOptionDto>? ExtraOptions { get; set; }
        public List<string>? UnreadEnvironment { get; set; }
        public bool? Experimental { get; set; }
        public bool? Down { get; set; }
    }

    private sealed class SourceDto
    {
        public string? Kind { get; set; }
        public string? Owner { get; set; }
        public string? Repository { get; set; }
        public string? HomepageUrl { get; set; }
        public string? BaseUrl { get; set; }
    }

    private sealed class ChannelDto
    {
        public string? Id { get; set; }
        public string? LabelKey { get; set; }
        public List<string>? Os { get; set; }
        public List<string>? GpuVendors { get; set; }
        public string? FullAssetPattern { get; set; }
        public string? UpdateAssetPattern { get; set; }
        public List<string>? ChecksumAssetNames { get; set; }
        public string? TagIncludeRegex { get; set; }
        public string? TagExcludeRegex { get; set; }
    }

    private sealed class PackageLayoutDto
    {
        public List<string>? ExecutableRelativePaths { get; set; }
        public List<string>? RequiredDirectories { get; set; }
        public List<string>? MetadataFilesAny { get; set; }
        public string? UserOverrideFile { get; set; }
        public bool? IsolatesCachePerRuntime { get; set; }
        public SetupDto? Setup { get; set; }
        public LaunchDto? Launch { get; set; }
    }

    private sealed class LaunchDto
    {
        public string? Script { get; set; }
        public string? Shell { get; set; }
        public List<string>? Arguments { get; set; }
    }

    private sealed class SetupDto
    {
        public string? Script { get; set; }
        public List<string>? Arguments { get; set; }
        public List<string>? CompletedWhenFilesExist { get; set; }
    }

    private sealed class DetectionDto
    {
        public int? Priority { get; set; }
        public List<string>? MarkerFilesAny { get; set; }
        public string? BuildTextRegex { get; set; }
        public string? TagRegexFromFolder { get; set; }
    }

    private sealed class ChangelogRulesDto
    {
        public string? ImpactScopeRegex { get; set; }
        public string? ImpactSectionHeadingRegex { get; set; }
        public string? FullRegex { get; set; }
        public string? PartialRegex { get; set; }
        public string? NoneRegex { get; set; }
        public string? WaveLanesResetRegex { get; set; }
    }

    private sealed class ExtraOptionDto
    {
        public string? Key { get; set; }
        public string? Type { get; set; }
        public string? Section { get; set; }
        public string? Default { get; set; }
        public string? LabelKey { get; set; }
        public List<string>? Values { get; set; }
        public List<string>? GpuVendors { get; set; }
        public List<string>? Os { get; set; }
    }
}
