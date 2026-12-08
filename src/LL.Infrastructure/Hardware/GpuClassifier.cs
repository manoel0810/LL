using System.Globalization;
using System.Text.RegularExpressions;
using LL.Core.Hardware;

namespace LL.Infrastructure.Hardware;

/// <summary>
/// Pure classifier translating GPU names and PCI device IDs into <see cref="GpuVendor"/>,
/// <see cref="GpuArchitecture"/>, and Mesh Shader capability flags.
/// </summary>
public static partial class GpuClassifier
{
    public static (GpuVendor Vendor, GpuArchitecture Architecture, bool SupportsMeshShaders) Classify(
        string? gpuName,
        string? pciDeviceId = null)
    {
        string name = gpuName ?? string.Empty;
        string normalizedPci = (pciDeviceId ?? string.Empty).Trim();

        if (ContainsAny(name, "Apple", "M1", "M2", "M3", "M4", "M5"))
        {
            return (GpuVendor.Apple, GpuArchitecture.AppleSilicon, true);
        }

        if (ContainsAny(name, "AMD", "Radeon"))
        {
            return ClassifyAmd(name, normalizedPci);
        }

        if (ContainsAny(name, "NVIDIA", "GeForce", "RTX", "GTX", "Quadro"))
        {
            return ClassifyNvidia(name);
        }

        if (ContainsAny(name, "Intel", "Arc"))
        {
            bool isArc = ContainsAny(name, "Arc", "A770", "A750", "A580", "A380", "B580", "B570");
            return (GpuVendor.Intel, isArc ? GpuArchitecture.IntelArc : GpuArchitecture.Unknown, isArc);
        }

        return (GpuVendor.Unknown, GpuArchitecture.Unknown, false);
    }

    private static (GpuVendor Vendor, GpuArchitecture Architecture, bool SupportsMeshShaders) ClassifyAmd(
        string name,
        string pciDeviceId)
    {
        // larp-amd explicitly identifies RX 9000 RDNA 4 GPUs via PCI device ID 0x75xx.
        if (pciDeviceId.StartsWith("0x75", StringComparison.OrdinalIgnoreCase) ||
            pciDeviceId.StartsWith("75", StringComparison.OrdinalIgnoreCase) && pciDeviceId.Length == 4 ||
            Rx9000Regex().IsMatch(name))
        {
            return (GpuVendor.Amd, GpuArchitecture.AmdRdna4, true);
        }

        if (Rx7000Regex().IsMatch(name))
        {
            return (GpuVendor.Amd, GpuArchitecture.AmdRdna3, true);
        }

        if (Rx6000Regex().IsMatch(name))
        {
            return (GpuVendor.Amd, GpuArchitecture.AmdRdna2, true);
        }

        if (ContainsAny(name, "RX 5", "Vega", "RX 580", "RX 590", "RX 480", "R9 ", "R7 "))
        {
            return (GpuVendor.Amd, GpuArchitecture.AmdRdna1OrOlder, false);
        }

        return (GpuVendor.Amd, GpuArchitecture.Unknown, false);
    }

    private static (GpuVendor Vendor, GpuArchitecture Architecture, bool SupportsMeshShaders) ClassifyNvidia(string name)
    {
        if (NvidiaRtxSeriesRegex().Match(name) is { Success: true } rtxMatch &&
            int.TryParse(rtxMatch.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int seriesDigit))
        {
            GpuArchitecture arch = seriesDigit switch
            {
                2 => GpuArchitecture.NvidiaRtx20,
                3 => GpuArchitecture.NvidiaRtx30,
                4 => GpuArchitecture.NvidiaRtx40,
                >= 5 => GpuArchitecture.NvidiaRtx50,
                _ => GpuArchitecture.Unknown
            };
            return (GpuVendor.Nvidia, arch, arch != GpuArchitecture.Unknown);
        }

        if (ContainsAny(name, "GTX 16"))
        {
            return (GpuVendor.Nvidia, GpuArchitecture.NvidiaRtx20, true);
        }

        if (ContainsAny(name, "GTX"))
        {
            return (GpuVendor.Nvidia, GpuArchitecture.NvidiaGtx10OrOlder, false);
        }

        return (GpuVendor.Nvidia, GpuArchitecture.Unknown, false);
    }

    private static bool ContainsAny(string text, params string[] tokens)
    {
        foreach (string token in tokens)
        {
            if (text.Contains(token, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    [GeneratedRegex(@"\bRX\s*9\d{3}\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Rx9000Regex();

    [GeneratedRegex(@"\bRX\s*7\d{3}\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Rx7000Regex();

    [GeneratedRegex(@"\bRX\s*6\d{3}\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Rx6000Regex();

    [GeneratedRegex(@"\bRTX\s*(\d)\d{3}\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex NvidiaRtxSeriesRegex();
}
