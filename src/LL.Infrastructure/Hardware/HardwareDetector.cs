using System.Globalization;
using System.Runtime.Versioning;
using LL.Core.Abstractions;
using LL.Core.Common;
using LL.Core.Hardware;
using LL.Infrastructure.System;
using Microsoft.Win32;

namespace LL.Infrastructure.Hardware;

/// <summary>
/// Cross-platform hardware detector dispatching to Windows, macOS, or Linux probes
/// without throwing <see cref="PlatformNotSupportedException"/> on any host OS.
/// </summary>
public sealed class HardwareDetector : IHardwareDetector
{
    private readonly IProcessExecutor _processExecutor;

    public HardwareDetector(IProcessExecutor processExecutor)
    {
        ArgumentNullException.ThrowIfNull(processExecutor);
        _processExecutor = processExecutor;
    }

    public async Task<Result<HardwareProfile>> DetectAsync(CancellationToken cancellationToken = default)
    {
        int cores = Environment.ProcessorCount;

        if (OperatingSystem.IsWindows())
        {
            HardwareProfile win = await DetectWindowsAsync(cores, cancellationToken).ConfigureAwait(false);
            return Result<HardwareProfile>.Success(win);
        }

        if (OperatingSystem.IsMacOS())
        {
            HardwareProfile mac = await DetectMacOsAsync(cores, cancellationToken).ConfigureAwait(false);
            return Result<HardwareProfile>.Success(mac);
        }

        if (OperatingSystem.IsLinux())
        {
            HardwareProfile linux = await DetectLinuxAsync(cores, cancellationToken).ConfigureAwait(false);
            return Result<HardwareProfile>.Success(linux);
        }

        return Result<HardwareProfile>.Success(new HardwareProfile(
            HostOs.Unknown,
            "Unknown CPU",
            cores,
            0,
            0,
            "Unknown GPU",
            GpuVendor.Unknown,
            GpuArchitecture.Unknown,
            0,
            null,
            null,
            false));
    }

    [SupportedOSPlatform("windows")]
    private async Task<HardwareProfile> DetectWindowsAsync(int cores, CancellationToken cancellationToken)
    {
        const string script = """
            $cpu = Get-CimInstance Win32_Processor | Select-Object -First 1 Name
            $os = Get-CimInstance Win32_OperatingSystem | Select-Object -First 1 TotalVisibleMemorySize
            $pf = (Get-CimInstance Win32_PageFileUsage | Measure-Object -Property AllocatedBaseSize -Sum).Sum
            $gpu = Get-CimInstance Win32_VideoController | Sort-Object AdapterRAM -Descending | Select-Object -First 1 Name, DriverVersion, AdapterRAM, PNPDeviceID
            [PSCustomObject]@{
              CpuName = $cpu.Name
              TotalVisibleMemoryKb = [int64]$os.TotalVisibleMemorySize
              PageFileMb = [int]($pf)
              GpuName = $gpu.Name
              DriverVersion = $gpu.DriverVersion
              AdapterRamBytes = [int64]$gpu.AdapterRAM
              PnpDeviceId = $gpu.PNPDeviceID
            } | ConvertTo-Json -Compress
            """;

        Result<ProcessExecutionResult> cimResult = await _processExecutor.RunAsync(
            new ProcessStartSpec(
                "powershell.exe",
                ["-NoProfile", "-NonInteractive", "-Command", script],
                Timeout: TimeSpan.FromSeconds(10)),
            cancellationToken: cancellationToken).ConfigureAwait(false);

        long? registryVramBytes = TryReadWindowsRegistryVramBytes();
        string json = cimResult.IsSuccess ? cimResult.Value.StandardOutput : "{}";

        return HardwareOutputParsers.ParseWindowsCimJson(json, cores, registryVramBytes);
    }

    [SupportedOSPlatform("windows")]
    private static long? TryReadWindowsRegistryVramBytes()
    {
        const string displayClassPath = @"SYSTEM\ControlSet001\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}";
        try
        {
            using RegistryKey? baseKey = Registry.LocalMachine.OpenSubKey(displayClassPath);
            if (baseKey is null)
            {
                return null;
            }

            long maxBytes = 0;
            foreach (string subKeyName in baseKey.GetSubKeyNames())
            {
                if (!subKeyName.StartsWith("00", StringComparison.Ordinal))
                {
                    continue;
                }

                using RegistryKey? adapterKey = baseKey.OpenSubKey(subKeyName);
                object? qwMemory = adapterKey?.GetValue("HardwareInformation.qwMemorySize");
                if (qwMemory is long qword && qword > maxBytes)
                {
                    maxBytes = qword;
                }
                else if (qwMemory is byte[] bytes && bytes.Length == 8)
                {
                    long decoded = BitConverter.ToInt64(bytes, 0);
                    if (decoded > maxBytes)
                    {
                        maxBytes = decoded;
                    }
                }
            }

            return maxBytes > 0 ? maxBytes : null;
        }
        catch
        {
            return null;
        }
    }

    private async Task<HardwareProfile> DetectMacOsAsync(int cores, CancellationToken cancellationToken)
    {
        Result<ProcessExecutionResult> profiler = await _processExecutor.RunAsync(
            new ProcessStartSpec("system_profiler", ["SPDisplaysDataType", "SPHardwareDataType", "-json"], Timeout: TimeSpan.FromSeconds(10)),
            cancellationToken: cancellationToken).ConfigureAwait(false);

        Result<ProcessExecutionResult> memResult = await _processExecutor.RunAsync(
            new ProcessStartSpec("sysctl", ["-n", "hw.memsize"], Timeout: TimeSpan.FromSeconds(5)),
            cancellationToken: cancellationToken).ConfigureAwait(false);

        long memBytes = 0;
        if (memResult.IsSuccess)
        {
            _ = long.TryParse(memResult.Value.StandardOutput.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out memBytes);
        }

        string json = profiler.IsSuccess ? profiler.Value.StandardOutput : "{}";
        return HardwareOutputParsers.ParseMacOsSystemProfilerJson(json, cores, memBytes);
    }

    private async Task<HardwareProfile> DetectLinuxAsync(int cores, CancellationToken cancellationToken)
    {
        string memInfo = await TryReadTextAsync("/proc/meminfo", cancellationToken).ConfigureAwait(false);
        string cpuInfo = await TryReadTextAsync("/proc/cpuinfo", cancellationToken).ConfigureAwait(false);
        long? sysfsVram = await TryReadLinuxSysfsVramAsync(cancellationToken).ConfigureAwait(false);

        Result<ProcessExecutionResult> lspci = await _processExecutor.RunAsync(
            new ProcessStartSpec("lspci", ["-nn"], Timeout: TimeSpan.FromSeconds(5)),
            cancellationToken: cancellationToken).ConfigureAwait(false);

        return HardwareOutputParsers.ParseLinuxHardware(
            memInfo,
            cpuInfo,
            lspci.IsSuccess ? lspci.Value.StandardOutput : null,
            sysfsVram,
            cores);
    }

    private static async Task<string> TryReadTextAsync(string path, CancellationToken cancellationToken)
    {
        try
        {
            return File.Exists(path)
                ? await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false)
                : string.Empty;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            return string.Empty;
        }
    }

    private static async Task<long?> TryReadLinuxSysfsVramAsync(CancellationToken cancellationToken)
    {
        const string drmRoot = "/sys/class/drm";
        if (!Directory.Exists(drmRoot))
        {
            return null;
        }

        try
        {
            long maxVram = 0;
            foreach (string cardDir in Directory.GetDirectories(drmRoot, "card*"))
            {
                string vramFile = Path.Combine(cardDir, "device", "mem_info_vram_total");
                if (!File.Exists(vramFile))
                {
                    continue;
                }

                string raw = await File.ReadAllTextAsync(vramFile, cancellationToken).ConfigureAwait(false);
                if (long.TryParse(raw.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out long bytes) && bytes > maxVram)
                {
                    maxVram = bytes;
                }
            }

            return maxVram > 0 ? maxVram : null;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            return null;
        }
    }
}
