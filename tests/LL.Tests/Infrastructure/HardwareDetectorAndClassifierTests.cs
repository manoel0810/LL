using LL.Core.Common;
using LL.Core.Hardware;
using LL.Infrastructure.Hardware;
using LL.Infrastructure.System;
using NSubstitute;
using Xunit;

namespace LL.Tests.Infrastructure;

public sealed class HardwareDetectorAndClassifierTests
{
    [Theory]
    [InlineData("AMD Radeon RX 9070 XT", "0x7550", GpuVendor.Amd, GpuArchitecture.AmdRdna4, true)]
    [InlineData("AMD Radeon RX 7800 XT", null, GpuVendor.Amd, GpuArchitecture.AmdRdna3, true)]
    [InlineData("AMD Radeon RX 6750 XT", null, GpuVendor.Amd, GpuArchitecture.AmdRdna2, true)]
    [InlineData("AMD Radeon RX 5700 XT", null, GpuVendor.Amd, GpuArchitecture.AmdRdna1OrOlder, false)]
    [InlineData("NVIDIA GeForce RTX 4080", null, GpuVendor.Nvidia, GpuArchitecture.NvidiaRtx40, true)]
    [InlineData("NVIDIA GeForce RTX 5090", null, GpuVendor.Nvidia, GpuArchitecture.NvidiaRtx50, true)]
    [InlineData("NVIDIA GeForce GTX 1080 Ti", null, GpuVendor.Nvidia, GpuArchitecture.NvidiaGtx10OrOlder, false)]
    [InlineData("Intel(R) Arc(TM) A770 Graphics", null, GpuVendor.Intel, GpuArchitecture.IntelArc, true)]
    [InlineData("Apple M3 Max", null, GpuVendor.Apple, GpuArchitecture.AppleSilicon, true)]
    public void Classify_KnownGpuStrings_DetectsVendorArchitectureAndMeshShaders(
        string gpuName,
        string? pciId,
        GpuVendor expectedVendor,
        GpuArchitecture expectedArch,
        bool expectedMeshShaders)
    {
        (GpuVendor vendor, GpuArchitecture arch, bool mesh) = GpuClassifier.Classify(gpuName, pciId);

        Assert.Equal(expectedVendor, vendor);
        Assert.Equal(expectedArch, arch);
        Assert.Equal(expectedMeshShaders, mesh);
    }

    [Fact]
    public void ParseWindowsCimJson_WithRegistryVramOverride_Bypasses4GbWmiCap()
    {
        const string json = """
            {
              "CpuName": "AMD Ryzen 7 5800X3D",
              "TotalVisibleMemoryKb": 33554432,
              "PageFileMb": 16384,
              "GpuName": "AMD Radeon RX 7800 XT",
              "DriverVersion": "32.0.12033.1030",
              "AdapterRamBytes": 4293967295,
              "PnpDeviceId": "PCI\\VEN_1002&DEV_747E&SUBSYS_00001002"
            }
            """;

        long sixteenGbBytes = 16L * 1024 * 1024 * 1024;
        HardwareProfile profile = HardwareOutputParsers.ParseWindowsCimJson(json, 16, sixteenGbBytes);

        Assert.Equal(HostOs.Windows, profile.Os);
        Assert.Equal("AMD Ryzen 7 5800X3D", profile.CpuName);
        Assert.Equal(32_768, profile.SystemRamMb);
        Assert.Equal(16_384, profile.PageFileMb);
        Assert.Equal(16_384, profile.VramMb);
        Assert.Equal("0x747E", profile.PciDeviceId);
        Assert.Equal(GpuArchitecture.AmdRdna3, profile.GpuArchitecture);
        Assert.True(profile.SupportsMeshShaders);
    }

    [Fact]
    public void ParseMacOsSystemProfilerJson_AppleSiliconUnifiedMemory_MapsVramAndArchitecture()
    {
        const string json = """
            {
              "SPHardwareDataType": [
                { "chip_type": "Apple M3 Pro" }
              ],
              "SPDisplaysDataType": [
                { "sppci_model": "Apple M3 Pro", "spdisplays_vram_shared": "18 GB" }
              ]
            }
            """;

        long eighteenGb = 18L * 1024 * 1024 * 1024;
        HardwareProfile profile = HardwareOutputParsers.ParseMacOsSystemProfilerJson(json, 12, eighteenGb, 2048);

        Assert.Equal(HostOs.MacOs, profile.Os);
        Assert.Equal("Apple M3 Pro", profile.CpuName);
        Assert.Equal(GpuVendor.Apple, profile.GpuVendor);
        Assert.Equal(GpuArchitecture.AppleSilicon, profile.GpuArchitecture);
        Assert.Equal(18_432, profile.VramMb);
        Assert.True(profile.SupportsMeshShaders);
    }

    [Fact]
    public void ParseLinuxHardware_ProcAndLspci_ExtractsRamSwapGpuAndVram()
    {
        const string memInfo = "MemTotal:       32768000 kB\nSwapTotal:       8388608 kB\n";
        const string cpuInfo = "processor\t: 0\nmodel name\t: AMD Ryzen 9 7950X\n";
        const string lspci = "03:00.0 VGA compatible controller [0300]: Advanced Micro Devices, Inc. [AMD/ATI] Navi 48 [Radeon RX 9070 XT] [1002:7550] (rev c0)\n";

        long sixteenGb = 16L * 1024 * 1024 * 1024;
        HardwareProfile profile = HardwareOutputParsers.ParseLinuxHardware(memInfo, cpuInfo, lspci, sixteenGb, 32);

        Assert.Equal(HostOs.Linux, profile.Os);
        Assert.Equal("AMD Ryzen 9 7950X", profile.CpuName);
        Assert.Equal(32_000, profile.SystemRamMb);
        Assert.Equal(8_192, profile.PageFileMb);
        Assert.Equal("0x7550", profile.PciDeviceId);
        Assert.Equal(GpuArchitecture.AmdRdna4, profile.GpuArchitecture);
        Assert.Equal(16_384, profile.VramMb);
    }

    [Fact]
    public async Task DetectAsync_WithMockedProcessExecutor_NeverThrowsOnAnyHostOs()
    {
        IProcessExecutor executor = Substitute.For<IProcessExecutor>();
        executor.RunAsync(Arg.Any<ProcessStartSpec>(), Arg.Any<IProgress<string>?>(), Arg.Any<CancellationToken>())
            .Returns(Result<ProcessExecutionResult>.Failure("mock.unavailable", "Mocked"));

        HardwareDetector detector = new(executor);
        Result<HardwareProfile> result = await detector.DetectAsync();

        Assert.True(result.IsSuccess);
        Assert.True(result.Value.CpuLogicalCores >= 1);
    }
}
