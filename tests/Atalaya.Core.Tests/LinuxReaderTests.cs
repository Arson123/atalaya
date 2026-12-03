using Atalaya.Core;
using Atalaya.Linux;

namespace Atalaya.Tests;

/// <summary>Prueba que solo se puede ejecutar en Linux; en Windows aparece como omitida.</summary>
public sealed class LinuxFactAttribute : FactAttribute
{
    public LinuxFactAttribute()
    {
        if (!OperatingSystem.IsLinux())
            Skip = "Solo se puede ejecutar en Linux.";
    }
}

/// <summary>Usa carpetas simuladas con la estructura de /sys y /proc.</summary>
public sealed class LinuxReaderTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"atalaya-{Guid.NewGuid():N}");

    public LinuxReaderTests() => Directory.CreateDirectory(_root);

    private string Sys => Path.Combine(_root, "sys");

    private string Proc => Path.Combine(_root, "proc");

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string Write(string path, string content)
    {
        var file = Path.Combine(_root, path);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        // El kernel termina cada valor con un salto de línea.
        File.WriteAllText(file, content + "\n");
        return file;
    }

    private void WriteChip(string folder, string name, params (string File, string Content)[] files)
    {
        Write($"{folder}/name", name);
        foreach (var (file, content) in files)
            Write($"{folder}/{file}", content);
    }

    private void WriteCpu(int cpu, string? core, string? package)
    {
        Directory.CreateDirectory(Path.Combine(Sys, "devices", "system", "cpu", $"cpu{cpu}"));
        if (core is not null)
            Write($"sys/devices/system/cpu/cpu{cpu}/thermal_throttle/core_throttle_count", core);
        if (package is not null)
            Write($"sys/devices/system/cpu/cpu{cpu}/thermal_throttle/package_throttle_count", package);
    }

    private void WriteOnline(string online)
    {
        Write("sys/devices/system/cpu/online", online);
        Write("proc/sys/kernel/random/boot_id", "arranque-1");
    }

    private ThrottleInput? ReadThrottling() => LinuxThrottling.Read(Sys, Proc);

    [Fact]
    public void CpuChips_IncludeTheProcessorModel()
    {
        WriteChip("sys/class/hwmon/hwmon1", "k10temp", ("temp3_input", "38000"), ("temp3_label", "Tccd1"));
        WriteChip("sys/class/hwmon/hwmon2", "nct6775", ("temp1_input", "30000"));
        Write(
            "proc/cpuinfo",
            "processor\t: 0\nvendor_id\t: AuthenticAMD\nmodel name\t: AMD Ryzen 7 3700X 8-Core Processor  \n"
            + "flags\t\t: fpu\n\nprocessor\t: 1\nmodel name\t: AMD Ryzen 7 3700X 8-Core Processor");

        Assert.Equal(
            ["AMD Ryzen 7 3700X 8-Core Processor", null], LinuxSensors.Read(Sys, Proc)!.Select(c => c.CpuModel));
    }

    [Fact]
    public void CpuModel_IsNullWhenItCannotBeRead()
    {
        WriteChip("sys/class/hwmon/hwmon1", "coretemp", ("temp1_input", "38000"));

        Assert.Null(Assert.Single(LinuxSensors.Read(Sys, Proc)!).CpuModel);
    }

    [Fact]
    public void Sensors_AreReadWithTheirUnits()
    {
        WriteChip(
            "sys/class/hwmon/hwmon3", "nct6775",
            ("temp1_input", "45500"), ("temp1_label", "SYSTIN"), ("temp1_max", "-5000"), ("temp1_max_alarm", "1"),
            ("fan2_input", "1200"), ("fan2_min", "500"), ("fan2_fault", "0"),
            ("in0_input", "1016"), ("in0_lcrit", "900"), ("in0_alarm", "0"));

        var chip = Assert.Single(LinuxSensors.Read(Sys)!);

        Assert.Equal("nct6775", chip.Name);
        var sensors = chip.Sensors!.ToDictionary(s => s.Kind);
        Assert.Equal(3, sensors.Count);

        var temperature = sensors[SensorKind.Temperature];
        Assert.Equal((1, "SYSTIN"), (temperature.Channel, temperature.Label));
        Assert.Equal(
            new Dictionary<string, SourceValue> { ["input"] = 45.5m, ["max"] = -5, ["max_alarm"] = 1 },
            temperature.Values);

        var fan = sensors[SensorKind.Fan];
        Assert.Equal((2, null), (fan.Channel, fan.Label));
        Assert.Equal(
            new Dictionary<string, SourceValue> { ["input"] = 1200, ["min"] = 500, ["fault"] = 0 }, fan.Values);

        var voltage = sensors[SensorKind.Voltage];
        Assert.Equal((0, null), (voltage.Channel, voltage.Label));
        Assert.Equal(
            new Dictionary<string, SourceValue> { ["input"] = 1.016m, ["lcrit"] = 0.9m, ["alarm"] = 0 },
            voltage.Values);
    }

    [Fact]
    public void OtherFiles_AreIgnored()
    {
        WriteChip(
            "sys/class/hwmon/hwmon0", "chip",
            ("temp1_crit_hyst", "1"), ("temp1_type", "4"), ("in0_beep", "1"), ("fan1_target", "900"),
            ("pwm1", "255"), ("power1_input", "5"), ("intrusion0_alarm", "1"), ("xtemp1_input", "1"));

        Assert.Empty(Assert.Single(LinuxSensors.Read(Sys)!).Sensors!);
    }

    [Theory]
    [InlineData("")]
    [InlineData("abc")]
    [InlineData("1.5")]
    [InlineData("1 2")]
    [InlineData("99999999999999999999")]
    public void InvalidContent_IsFailureNotZero(string content)
    {
        WriteChip("sys/class/hwmon/hwmon0", "chip", ("temp1_input", content));

        var sensor = Assert.Single(Assert.Single(LinuxSensors.Read(Sys)!).Sensors!);
        Assert.Equal(SourceValue.Failed, sensor.Values["input"]);
    }

    [Fact]
    public void OversizedContent_IsFailure()
    {
        WriteChip(
            "sys/class/hwmon/hwmon0", new string('a', 5000),
            ("temp1_input", new string(' ', 5000) + "1"), ("temp1_label", new string('a', 5000)));

        var chip = Assert.Single(LinuxSensors.Read(Sys)!);
        Assert.Null(chip.Name);
        Assert.Null(Assert.Single(chip.Sensors!).Label);
        Assert.Equal(SourceValue.Failed, chip.Sensors![0].Values["input"]);
    }

    [Fact]
    public void OlderDrivers_KeepTheirFilesInTheDeviceFolder()
    {
        WriteChip("sys/class/hwmon/hwmon0/device", "chip", ("temp1_input", "40000"));

        var chip = Assert.Single(LinuxSensors.Read(Sys)!);
        Assert.Equal("chip", chip.Name);
        Assert.Equal(40, Assert.Single(chip.Sensors!).Values["input"].Value);
    }

    [Fact]
    public void CA01_MissingFolder_IsDifferentFromEmptyFolder()
    {
        Assert.Null(LinuxSensors.Read(Sys));

        Directory.CreateDirectory(Path.Combine(Sys, "class", "hwmon"));
        Assert.Empty(LinuxSensors.Read(Sys)!);

        // Un chip sin nombre no se puede identificar y no debe desaparecer de la lista.
        Directory.CreateDirectory(Path.Combine(Sys, "class", "hwmon", "hwmon0"));
        Assert.Null(Assert.Single(LinuxSensors.Read(Sys)!).Name);
    }

    [Theory]
    [InlineData("platform/coretemp.0/hwmon/hwmon4", "platform/coretemp.0")]
    [InlineData("platform/nct6775.656/hwmon/hwmon12", "platform/nct6775.656")]
    [InlineData("pci0000:00/0000:00:18.3/hwmon/hwmon1", "pci0000:00/0000:00:18.3")]
    [InlineData(
        "pci0000:00/0000:00:01.1/0000:0a:00.0/hwmon/hwmon1", "pci0000:00/0000:00:01.1/0000:0a:00.0")]
    [InlineData("platform/sensor.1.auto/hwmon/hwmon1", null)]
    [InlineData("virtual/thermal/thermal_zone0/hwmon0", null)]
    [InlineData("virtual/hwmon/hwmon0", null)]
    [InlineData("pci0000:00/0000:00:14.0/usb1/1-2/1-2:1.0/hwmon/hwmon5", null)]
    [InlineData("pci0000:00/0000:00:1f.4/i2c-0/0-0050/hwmon/hwmon5", null)]
    [InlineData("platform/coretemp.0/hwmon/otro", null)]
    [InlineData("../otro/platform/coretemp.0/hwmon/hwmon4", null)]
    public void Address_IsReliableOnlyIfItDoesNotChange(string path, string? expected) =>
        Assert.Equal(expected, LinuxSensors.ReliableAddress(path));

    [LinuxFact]
    public void Links_AreFollowed_AndTheAddressDoesNotDependOnTheHwmonNumber()
    {
        var address = "";
        foreach (var number in new[] { 1, 7 })
        {
            var device = $"devices/platform/coretemp.0/hwmon/hwmon{number}";
            WriteChip($"sys/{device}", "coretemp", ("temp2_input", "50000"), ("temp2_label", "Core 0"));
            var classFolder = Directory.CreateDirectory(Path.Combine(Sys, "class", "hwmon")).FullName;
            var link = Path.Combine(classFolder, $"hwmon{number}");
            Directory.CreateSymbolicLink(link, $"../../{device}");

            var chip = Assert.Single(LinuxSensors.Read(Sys)!);
            Assert.Equal("coretemp", chip.Name);
            Assert.Equal(50, Assert.Single(chip.Sensors!).Values["input"].Value);
            Assert.True(address is "" || address == chip.Address);
            address = chip.Address;

            File.Delete(link);
        }

        Assert.Equal("platform/coretemp.0", address);
    }

    [LinuxFact]
    public void BrokenLink_IsFailureNotMissing()
    {
        var classFolder = Directory.CreateDirectory(Path.Combine(Sys, "class", "hwmon")).FullName;
        File.CreateSymbolicLink(Path.Combine(classFolder, "hwmon0"), "../../devices/no-existe");

        Assert.Equal(new SensorChipInput(null, null, null), Assert.Single(LinuxSensors.Read(Sys)!));
    }

    [LinuxFact]
    public void FilesAndFoldersWithoutPermission_AreFailures()
    {
        // El atributo CA1416 no reconoce LinuxFact.
        if (!OperatingSystem.IsLinux())
            return;

        WriteChip("sys/class/hwmon/hwmon0", "chip", ("temp1_input", "40000"), ("temp1_label", "X"));
        var chipFolder = Path.Combine(Sys, "class", "hwmon", "hwmon0");
        var parent = Path.Combine(Sys, "class", "hwmon");
        WriteOnline("0");
        WriteCpu(0, "1", "2");
        var throttleFolder = Path.Combine(Sys, "devices", "system", "cpu", "cpu0", "thermal_throttle");
        const UnixFileMode all = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;

        File.SetUnixFileMode(Path.Combine(chipFolder, "temp1_input"), UnixFileMode.None);
        var sensor = Assert.Single(Assert.Single(LinuxSensors.Read(Sys)!).Sensors!);
        Assert.Equal((SourceValue.Failed, "X"), (sensor.Values["input"], sensor.Label));

        File.SetUnixFileMode(throttleFolder, UnixFileMode.None);
        var cpu = Assert.Single(ReadThrottling()!.Cpus);
        Assert.Equal((SourceValue.Failed, SourceValue.Failed), (cpu.Core, cpu.Package));
        File.SetUnixFileMode(throttleFolder, all);

        File.SetUnixFileMode(chipFolder, UnixFileMode.None);
        Assert.Null(Assert.Single(LinuxSensors.Read(Sys)!).Sensors);
        File.SetUnixFileMode(chipFolder, all);

        File.SetUnixFileMode(parent, UnixFileMode.None);
        Assert.Null(LinuxSensors.Read(Sys));
        File.SetUnixFileMode(parent, all);
    }

    [LinuxFact]
    public void RealSystem_CanBeReadWithoutErrors()
    {
        // El Ubuntu de GitHub es una máquina virtual: aquí solo se comprueba que los lectores no fallan.
        _ = LinuxSensors.Read();
        var throttling = LinuxThrottling.Read();

        Assert.NotNull(throttling);
        Assert.NotEmpty(throttling.Cpus);
        Assert.NotNull(throttling.BootId);
    }

    [Fact]
    public void Throttling_ReadsOnlyActiveCpus()
    {
        WriteOnline("0-1,3");
        for (var cpu = 0; cpu < 4; cpu++)
            WriteCpu(cpu, $"{cpu}", $"{cpu * 10}");

        var input = ReadThrottling()!;

        Assert.Equal("arranque-1", input.BootId);
        Assert.Equal([new(0, 0, 0), new(1, 1, 10), new(3, 3, 30)], input.Cpus);
    }

    [Fact]
    public void Throttling_DistinguishesMissingCountersFromFailures()
    {
        WriteOnline("0-3");
        WriteCpu(0, null, null);
        WriteCpu(1, "5", null);
        WriteCpu(2, "abc", "6");

        Assert.Equal(
            [
                new(0, SourceValue.NotSupported, SourceValue.NotSupported),
                new(1, 5, SourceValue.NotSupported),
                new(2, SourceValue.Failed, 6),
                // Linux dice que la CPU 3 está activa, pero no existe su carpeta.
                new(3, SourceValue.Failed, SourceValue.Failed),
            ],
            ReadThrottling()!.Cpus);
    }

    [Theory]
    [InlineData("")]
    [InlineData("abc")]
    [InlineData("0-")]
    [InlineData("-1")]
    [InlineData("3-1")]
    [InlineData("0,,1")]
    [InlineData("0-999999999")]
    public void Throttling_InvalidCpuList_IsFailure(string online)
    {
        WriteCpu(0, "1", "1");
        WriteOnline(online);

        Assert.Null(ReadThrottling());
    }

    [Fact]
    public void Throttling_MissingFiles_AreFailures()
    {
        Assert.Null(ReadThrottling());

        WriteOnline("0");
        WriteCpu(0, "1", "1");
        File.Delete(Path.Combine(Proc, "sys", "kernel", "random", "boot_id"));

        Assert.Null(ReadThrottling()!.BootId);
    }
}

public class LinuxSmartctlTests
{
    // Prueba en este PC (02/12/2026): Linux muestra los SSD SATA como «scsi» y, forzando ese tipo, smartctl no lee SMART.
    [Theory]
    [InlineData("scsi", "sat,auto")]
    [InlineData("nvme", "nvme")]
    [InlineData("sat", "sat")]
    public void ReadArguments_OnLinux_DetectSataBehindScsi(string scanType, string readType) =>
        Assert.Equal(
            ["-j", "-a", "-n", "standby,3", "-d", readType, "/dev/sda"],
            SmartctlRunner.ReadArguments(new SmartctlDevice("/dev/sda", scanType), detectSata: true));

    [Fact]
    public void ReadArguments_OnWindows_KeepTheScanType() =>
        Assert.Equal("scsi", SmartctlRunner.ReadArguments(new SmartctlDevice("/dev/sda", "scsi"))[5]);
}
