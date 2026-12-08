namespace LL.Core.Common;

/// <summary>
/// Represents a structured domain or operational error without throwing exceptions.
/// </summary>
public sealed record Error(string Code, string Message);
