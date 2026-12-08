using LL.Core.Configuration;

namespace LL.Core.Configuration;

/// <summary>
/// User-configured local title entry displayed in the Home SPA hero carousel (100% BYOF).
/// </summary>
public sealed record GameLibraryEntry(
    string Id,
    string Title,
    string Subtitle,
    string ExecutablePath,
    string? CoverImagePath = null,
    ConsoleProfile PreferredConsole = ConsoleProfile.SeriesX);
