namespace LL.Core.Hardware;

public enum HostOs
{
    Unknown = 0,
    Windows = 1,
    MacOs = 2,
    Linux = 3
}

public enum GpuVendor
{
    Unknown = 0,
    Amd = 1,
    Nvidia = 2,
    Intel = 3,
    Apple = 4
}

public enum GpuArchitecture
{
    Unknown = 0,
    AmdRdna1OrOlder = 1,
    AmdRdna2 = 2,
    AmdRdna3 = 3,
    AmdRdna4 = 4,
    NvidiaGtx10OrOlder = 5,
    NvidiaRtx20 = 6,
    NvidiaRtx30 = 7,
    NvidiaRtx40 = 8,
    NvidiaRtx50 = 9,
    IntelArc = 10,
    AppleSilicon = 11
}

/// <summary>
/// Snapshot of the host hardware capabilities probed by <c>IHardwareDetector</c>.
/// </summary>
public sealed record HardwareProfile(
    HostOs Os,
    string CpuName,
    int CpuLogicalCores,
    int SystemRamMb,
    int PageFileMb,
    string GpuName,
    GpuVendor GpuVendor,
    GpuArchitecture GpuArchitecture,
    int VramMb,
    string? DriverVersion,
    string? PciDeviceId,
    bool SupportsMeshShaders)
{
    public int TotalCommitHeadroomMb => Math.Max(0, SystemRamMb) + Math.Max(0, PageFileMb);

    public double VramGb => Math.Round(Math.Max(0, VramMb) / 1024.0, 1);

    public double TotalCommitHeadroomGb => Math.Round(TotalCommitHeadroomMb / 1024.0, 1);
}
