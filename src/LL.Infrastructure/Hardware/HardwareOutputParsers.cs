using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using LL.Core.Hardware;

namespace LL.Infrastructure.Hardware;

/// <summary>
/// Pure parsers for OS hardware probe outputs across Windows, macOS, and Linux.
/// </summary>
public static partial class HardwareOutputParsers
{
    public static HardwareProfile ParseWindowsCimJson(string json, int logicalCores, long? registryVramBytes = null)
    {
        string cpuName = "Unknown CPU";
        int ramMb = 0;
        int pageFileMb = 0;
        string gpuName = "Unknown GPU";
        int cimVramMb = 0;
        string? driverVersion = null;
        string? pciId = null;

        try
        {
            using JsonDocument doc = JsonDocument.Parse(json);
            JsonElement root = doc.RootElement;

            if (root.TryGetProperty("CpuName", out JsonElement cpuEl) && cpuEl.ValueKind == JsonValueKind.String)
            {
                cpuName = cpuEl.GetString()?.Trim() ?? cpuName;
            }

            if (root.TryGetProperty("TotalVisibleMemoryKb", out JsonElement ramEl) && ramEl.TryGetInt64(out long ramKb))
            {
                ramMb = (int)(ramKb / 1024);
            }

            if (root.TryGetProperty("PageFileMb", out JsonElement pfEl) && pfEl.TryGetInt32(out int pf))
            {
                pageFileMb = Math.Max(0, pf);
            }

            if (root.TryGetProperty("GpuName", out JsonElement gpuEl) && gpuEl.ValueKind == JsonValueKind.String)
            {
                gpuName = gpuEl.GetString()?.Trim() ?? gpuName;
            }

            if (root.TryGetProperty("DriverVersion", out JsonElement drvEl) && drvEl.ValueKind == JsonValueKind.String)
            {
                driverVersion = drvEl.GetString()?.Trim();
            }

            if (root.TryGetProperty("AdapterRamBytes", out JsonElement vramEl) && vramEl.TryGetInt64(out long bytes))
            {
                cimVramMb = (int)(bytes / (1024 * 1024));
            }

            if (root.TryGetProperty("PnpDeviceId", out JsonElement pnpEl) && pnpEl.ValueKind == JsonValueKind.String)
            {
                pciId = ExtractPciDeviceId(pnpEl.GetString());
            }
        }
        catch
        {
            // Return safe fallback profile when probe JSON is unavailable.
        }

        int finalVramMb = registryVramBytes is > 0
            ? (int)(registryVramBytes.Value / (1024 * 1024))
            : cimVramMb;

        (GpuVendor vendor, GpuArchitecture arch, bool meshShaders) = GpuClassifier.Classify(gpuName, pciId);

        return new HardwareProfile(
            HostOs.Windows,
            cpuName,
            logicalCores,
            ramMb,
            pageFileMb,
            gpuName,
            vendor,
            arch,
            finalVramMb,
            driverVersion,
            pciId,
            meshShaders);
    }

    public static HardwareProfile ParseMacOsSystemProfilerJson(
        string json,
        int logicalCores,
        long hwMemBytes,
        int swapMb = 0)
    {
        string cpuName = "Apple Silicon / x64";
        string gpuName = "Unknown GPU";
        int vramMb = 0;

        try
        {
            using JsonDocument doc = JsonDocument.Parse(json);
            JsonElement root = doc.RootElement;

            if (root.TryGetProperty("SPHardwareDataType", out JsonElement hwArr) &&
                hwArr.ValueKind == JsonValueKind.Array &&
                hwArr.GetArrayLength() > 0)
            {
                JsonElement hw = hwArr[0];
                cpuName = GetString(hw, "chip_type")
                    ?? GetString(hw, "cpu_type")
                    ?? cpuName;
            }

            if (root.TryGetProperty("SPDisplaysDataType", out JsonElement gpuArr) &&
                gpuArr.ValueKind == JsonValueKind.Array &&
                gpuArr.GetArrayLength() > 0)
            {
                JsonElement gpu = gpuArr[0];
                gpuName = GetString(gpu, "sppci_model")
                    ?? GetString(gpu, "_name")
                    ?? gpuName;

                string? vramText = GetString(gpu, "spdisplays_vram") ?? GetString(gpu, "spdisplays_vram_shared");
                vramMb = ParseCapacityMb(vramText);
            }
        }
        catch
        {
            // Return safe fallback profile.
        }

        int ramMb = hwMemBytes > 0 ? (int)(hwMemBytes / (1024 * 1024)) : 0;
        if (vramMb == 0 && gpuName.Contains("Apple", StringComparison.OrdinalIgnoreCase))
        {
            // Unified memory on Apple Silicon shares system RAM.
            vramMb = ramMb;
        }

        (GpuVendor vendor, GpuArchitecture arch, bool meshShaders) = GpuClassifier.Classify(gpuName);

        return new HardwareProfile(
            HostOs.MacOs,
            cpuName,
            logicalCores,
            ramMb,
            Math.Max(0, swapMb),
            gpuName,
            vendor,
            arch,
            vramMb,
            null,
            null,
            meshShaders);
    }

    public static HardwareProfile ParseLinuxHardware(
        string procMemInfo,
        string procCpuInfo,
        string? lspciOutput,
        long? sysfsVramBytes = null,
        int logicalCores = 1)
    {
        int ramMb = ExtractProcMemMb(procMemInfo, "MemTotal");
        int swapMb = ExtractProcMemMb(procMemInfo, "SwapTotal");
        string cpuName = ExtractLinuxCpuName(procCpuInfo);
        (string gpuName, string? pciId) = ExtractLinuxGpuFromLspci(lspciOutput);

        int vramMb = sysfsVramBytes is > 0
            ? (int)(sysfsVramBytes.Value / (1024 * 1024))
            : 0;

        (GpuVendor vendor, GpuArchitecture arch, bool meshShaders) = GpuClassifier.Classify(gpuName, pciId);

        return new HardwareProfile(
            HostOs.Linux,
            cpuName,
            logicalCores,
            ramMb,
            swapMb,
            gpuName,
            vendor,
            arch,
            vramMb,
            null,
            pciId,
            meshShaders);
    }

    internal static string? ExtractPciDeviceId(string? pnpDeviceId)
    {
        if (string.IsNullOrWhiteSpace(pnpDeviceId))
        {
            return null;
        }

        Match match = PciDevRegex().Match(pnpDeviceId);
        return match.Success ? $"0x{match.Groups[1].Value.ToUpperInvariant()}" : null;
    }

    private static int ExtractProcMemMb(string content, string fieldName)
    {
        if (string.IsNullOrWhiteSpace(content))
        {
            return 0;
        }

        foreach (string line in content.Split('\n'))
        {
            if (!line.StartsWith(fieldName + ":", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            Match match = DigitsRegex().Match(line);
            if (match.Success && long.TryParse(match.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out long kb))
            {
                return (int)(kb / 1024);
            }
        }

        return 0;
    }

    private static string ExtractLinuxCpuName(string procCpuInfo)
    {
        if (string.IsNullOrWhiteSpace(procCpuInfo))
        {
            return "Unknown CPU";
        }

        foreach (string line in procCpuInfo.Split('\n'))
        {
            if (line.StartsWith("model name", StringComparison.OrdinalIgnoreCase))
            {
                int colon = line.IndexOf(':');
                if (colon >= 0)
                {
                    return line[(colon + 1)..].Trim();
                }
            }
        }

        return "Unknown CPU";
    }

    private static (string GpuName, string? PciId) ExtractLinuxGpuFromLspci(string? lspciOutput)
    {
        if (string.IsNullOrWhiteSpace(lspciOutput))
        {
            return ("Unknown GPU", null);
        }

        foreach (string line in lspciOutput.Split('\n'))
        {
            if (!line.Contains("VGA compatible controller", StringComparison.OrdinalIgnoreCase) &&
                !line.Contains("3D controller", StringComparison.OrdinalIgnoreCase) &&
                !line.Contains("Display controller", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            string? pciId = null;
            Match pciMatch = LspciPciRegex().Match(line);
            if (pciMatch.Success)
            {
                pciId = $"0x{pciMatch.Groups[2].Value.ToUpperInvariant()}";
            }

            int colonIndex = line.IndexOf(": ", StringComparison.Ordinal);
            string gpuName = colonIndex >= 0 ? line[(colonIndex + 2)..].Trim() : line.Trim();
            return (gpuName, pciId);
        }

        return ("Unknown GPU", null);
    }

    private static int ParseCapacityMb(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return 0;
        }

        Match match = DigitsRegex().Match(text);
        if (!match.Success || !int.TryParse(match.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int number))
        {
            return 0;
        }

        return text.Contains("GB", StringComparison.OrdinalIgnoreCase) ? number * 1024 : number;
    }

    private static string? GetString(JsonElement obj, string property) =>
        obj.TryGetProperty(property, out JsonElement el) && el.ValueKind == JsonValueKind.String
            ? el.GetString()?.Trim()
            : null;

    [GeneratedRegex(@"DEV_([0-9A-Fa-f]{4})", RegexOptions.CultureInvariant)]
    private static partial Regex PciDevRegex();

    [GeneratedRegex(@"\[([0-9A-Fa-f]{4}):([0-9A-Fa-f]{4})\]", RegexOptions.CultureInvariant)]
    private static partial Regex LspciPciRegex();

    [GeneratedRegex(@"\d+", RegexOptions.CultureInvariant)]
    private static partial Regex DigitsRegex();
}
