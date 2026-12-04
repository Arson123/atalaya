using Atalaya.Core;
using Atalaya.Linux;

namespace Atalaya.Tests;

/// <summary>Usa carpetas simuladas con la estructura de /sys y /run.</summary>
public sealed class LinuxComponentTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"atalaya-{Guid.NewGuid():N}");

    public LinuxComponentTests() => Directory.CreateDirectory(_root);

    private string Sys => Path.Combine(_root, "sys");

    private string Run => Path.Combine(_root, "run");

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private void Write(string path, string content)
    {
        var file = Path.Combine(_root, path);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, content + "\n");
    }

    private void Disk(string name, string dev, string? udev, string removable = "0")
    {
        Directory.CreateDirectory(Path.Combine(Sys, "block", name, "device"));
        Write($"sys/block/{name}/dev", dev);
        Write($"sys/block/{name}/removable", removable);
        if (udev is not null)
            Write($"run/udev/data/b{dev}", udev);
    }

    [Fact]
    public void Disks_UseTheSameIdAsSmartctl_AndSkipVirtualDevices()
    {
        Disk("sda", "8:0", "S:disk/by-id/x\nE:ID_BUS=ata\nE:ID_MODEL=ADATA_SU800\nE:ID_MODEL_ENC=ADATA\\x20SU800\\x20\\x20\\x20\nE:ID_SERIAL_SHORT=ABC123");
        Disk("sdb", "8:16", "E:ID_BUS=usb\nE:ID_MODEL=Disco_USB\nE:ID_SERIAL_SHORT=U1");
        Disk("nvme0n1", "259:0", "E:ID_MODEL=Samsung SSD 980\nE:ID_SERIAL_SHORT=N1");
        Disk("sdc", "8:32", null, removable: "1");
        Directory.CreateDirectory(Path.Combine(Sys, "block", "loop0"));
        Directory.CreateDirectory(Path.Combine(Sys, "block", "dm-0"));
        Disk("nvme0c0n1", "259:1", null);
        Write("sys/block/nvme0c0n1/hidden", "1");

        var disks = LinuxComponents.ReadDisks(Sys, Run)!;

        Assert.Equal(
            [
                new WindowsDiskInput("Samsung SSD 980:N1", "Samsung SSD 980", null, false),
                new WindowsDiskInput("ADATA SU800:ABC123", "ADATA SU800", null, false),
                new WindowsDiskInput("Disco USB:U1", "Disco USB", null, true),
                new WindowsDiskInput(null, null, null, true),
            ],
            disks);
    }

    // Un RAID por software de Linux, como lo publica el kernel en /sys/block/md*/md.
    private void Raid(string md, string dev, string level, string state, string raidDisks, string degraded, params (string Member, string State)[] members)
    {
        Write($"sys/block/{md}/dev", dev);
        Write($"sys/block/{md}/md/level", level);
        Write($"sys/block/{md}/md/array_state", state);
        Write($"sys/block/{md}/md/raid_disks", raidDisks);
        Write($"sys/block/{md}/md/degraded", degraded);
        foreach (var (member, memberState) in members)
            Write($"sys/block/{md}/md/dev-{member}/state", memberState);
    }

    private void Partition(string disk, string partition) =>
        Directory.CreateDirectory(Path.Combine(Sys, "block", disk, partition));

    [Fact]
    public void Raid_UsesTheDiskIds_AndSeparatesSpares()
    {
        Disk("sda", "8:0", "E:ID_MODEL=DISCO\nE:ID_SERIAL_SHORT=A");
        Disk("sdb", "8:16", "E:ID_MODEL=DISCO\nE:ID_SERIAL_SHORT=B");
        Disk("sdc", "8:32", "E:ID_MODEL=DISCO\nE:ID_SERIAL_SHORT=C");
        Partition("sda", "sda1");
        Partition("sdb", "sdb1");
        Raid("md0", "9:0", "raid1", "clean", "2", "0", ("sda1", "in_sync"), ("sdb1", "in_sync,writemostly"), ("sdc", "spare"));
        Write("run/udev/data/b9:0", "E:MD_UUID=1111:2222");

        Assert.Equal(
            new RaidVolumeInput("1111:2222", "md0", "raid1", 1, 0, RaidState.Ok,
                [new("DISCO:A", true), new("DISCO:B", true), new("DISCO:C", false)]),
            Assert.Single(LinuxComponents.ReadRaid(Sys, Run)!),
            new RaidComparer());
    }

    [Theory]
    [InlineData("raid1", "3", "0", "clean", 2, RaidState.Ok)]
    [InlineData("raid5", "4", "1", "active", 1, RaidState.Degraded)]
    [InlineData("raid6", "4", "0", "active-idle", 2, RaidState.Ok)]
    [InlineData("raid10", "4", "0", "read-auto", 1, RaidState.Ok)]
    [InlineData("raid0", "2", "0", "clean", 0, RaidState.Ok)]
    [InlineData("linear", "2", "0", "clean", 0, RaidState.Ok)]
    [InlineData("multipath", "2", "0", "clean", null, RaidState.Ok)]
    [InlineData("raid1", "2", "0", "inactive", 1, RaidState.Failed)]
    [InlineData("raid1", "2", "0", "broken", 1, RaidState.Failed)]
    [InlineData("raid1", "2", "0", "desconocido", 1, RaidState.Unknown)]
    [InlineData("raid1", "?", "?", "clean", null, RaidState.Unknown)]
    public void Raid_LevelAndState(
        string level, string raidDisks, string degraded, string state, int? redundancy, RaidState expected)
    {
        Raid("md0", "9:0", level, state, raidDisks, degraded);

        var volume = Assert.Single(LinuxComponents.ReadRaid(Sys, Run)!);

        Assert.Equal((redundancy, expected), (volume.Redundancy, volume.State));
        Assert.Null(volume.Id);
    }

    [Fact]
    public void Raid_FaultyAndUnknownMembers()
    {
        Disk("sda", "8:0", "E:ID_MODEL=DISCO\nE:ID_SERIAL_SHORT=A");
        Raid("md0", "9:0", "raid1", "clean", "2", "1", ("sda", "faulty"), ("sdz1", "in_sync"));

        Assert.Equal(
            [new RaidMemberInput("DISCO:A", false), new RaidMemberInput(null, true)],
            Assert.Single(LinuxComponents.ReadRaid(Sys, Run)!).Members!);
    }

    [Fact]
    public void Raid_WithoutArrays_IsEmpty_AndAMissingFolderIsFailure()
    {
        Assert.Null(LinuxComponents.ReadRaid(Sys, Run));

        Disk("sda", "8:0", null);
        // Un md sin configurar («clear») no es un volumen.
        Raid("md127", "9:127", "", "clear", "0", "0");
        Assert.Empty(LinuxComponents.ReadRaid(Sys, Run)!);
    }

    private sealed class RaidComparer : IEqualityComparer<RaidVolumeInput>
    {
        public bool Equals(RaidVolumeInput? x, RaidVolumeInput? y) =>
            x! with { Members = null } == y! with { Members = null } && x.Members!.SequenceEqual(y.Members!);

        public int GetHashCode(RaidVolumeInput obj) => 0;
    }

    [Fact]
    public void Disks_MissingFolder_IsFailure()
    {
        Assert.Null(LinuxComponents.ReadDisks(Sys, Run));

        Directory.CreateDirectory(Path.Combine(Sys, "block"));
        Assert.Empty(LinuxComponents.ReadDisks(Sys, Run)!);
    }

    [Fact]
    public void Batteries_UseEnergyOrCharge_AndIgnoreOtherSupplies()
    {
        Write("sys/class/power_supply/BAT0/type", "Battery");
        Write("sys/class/power_supply/BAT0/energy_full_design", "57000000");
        Write("sys/class/power_supply/BAT0/energy_full", "45600000");
        Write("sys/class/power_supply/BAT0/cycle_count", "120");
        Write("sys/class/power_supply/BAT1/type", "Battery");
        Write("sys/class/power_supply/BAT1/charge_full_design", "5000000");
        Write("sys/class/power_supply/BAT1/charge_full", "abc");
        Write("sys/class/power_supply/BAT1/cycle_count", "0");
        Write("sys/class/power_supply/AC/type", "Mains");
        Write("sys/class/power_supply/hidpp_battery_0/type", "Battery");
        Write("sys/class/power_supply/hidpp_battery_0/scope", "Device");
        Write("sys/class/power_supply/BAT2/type", "Battery");
        Write("sys/class/power_supply/BAT2/present", "0");

        Assert.Equal(
            [new BatteryInput("BAT0", 57000000, 45600000, 120), new BatteryInput("BAT1", 5000000, null, 0)],
            LinuxComponents.ReadBatteries(Sys)!);
    }

    [Fact]
    public void Batteries_WithoutFolder_MeansNoBattery()
    {
        Assert.Empty(LinuxComponents.ReadBatteries(Sys)!);
    }

    [Fact]
    public void AcPower_IsFalseOnlyWithABatteryAndNoChargerOnline()
    {
        // Sin batería (un PC de escritorio), aunque haya un puerto USB-C sin cargador: no se sabe.
        Write("sys/class/power_supply/ucsi-source-psy/type", "USB");
        Write("sys/class/power_supply/ucsi-source-psy/online", "0");
        Assert.Null(LinuxComponents.ReadAcPower(Sys));

        Write("sys/class/power_supply/BAT0/type", "Battery");
        Write("sys/class/power_supply/AC/type", "Mains");
        Write("sys/class/power_supply/AC/online", "0");
        Assert.False(LinuxComponents.ReadAcPower(Sys));

        Write("sys/class/power_supply/AC/online", "1");
        Assert.True(LinuxComponents.ReadAcPower(Sys));
    }

    private void Adapter(string name, string type = "1", string? carrier = "1", string? speed = "1000", string? duplex = "full")
    {
        Directory.CreateDirectory(Path.Combine(Sys, "class", "net", name, "device"));
        Write($"sys/class/net/{name}/type", type);
        if (carrier is not null)
            Write($"sys/class/net/{name}/carrier", carrier);
        if (speed is not null)
            Write($"sys/class/net/{name}/speed", speed);
        if (duplex is not null)
            Write($"sys/class/net/{name}/duplex", duplex);
        foreach (var (counter, value) in new[] { ("rx_errors", "1"), ("tx_errors", "2"), ("rx_dropped", "3"), ("tx_dropped", "4"), ("rx_crc_errors", "5") })
            Write($"sys/class/net/{name}/statistics/{counter}", value);
    }

    [Fact]
    public void Network_ReadsOnlyPhysicalAdapters()
    {
        Adapter("enp5s0");
        Adapter("wlp4s0", speed: null, duplex: null);
        Directory.CreateDirectory(Path.Combine(Sys, "class", "net", "wlp4s0", "wireless"));
        Adapter("enp6s0", carrier: "0", speed: "-1", duplex: "unknown");
        File.Delete(Path.Combine(Sys, "class", "net", "enp6s0", "statistics", "rx_crc_errors"));
        Directory.CreateDirectory(Path.Combine(Sys, "class", "net", "lo"));
        Write("sys/class/net/lo/type", "772");
        Directory.CreateDirectory(Path.Combine(Sys, "class", "net", "docker0"));
        Write("sys/class/net/docker0/type", "1");

        Assert.Equal(
            [
                new NetworkAdapterInput(null, true, true, 1000, true, 1, 2, 3, 4, 5),
                new NetworkAdapterInput(null, true, false, null, null, 1, 2, 3, 4, null),
                new NetworkAdapterInput(null, false, true, null, null, 1, 2, 3, 4, 5),
            ],
            LinuxComponents.ReadNetwork(Sys)!);
    }

    [Fact]
    public void Network_UnreadableStateIsUnknownNotDisconnected()
    {
        Adapter("enp5s0", carrier: null, speed: "abc", duplex: "x");
        File.Delete(Path.Combine(Sys, "class", "net", "enp5s0", "statistics", "rx_errors"));

        var adapter = Assert.Single(LinuxComponents.ReadNetwork(Sys)!);

        Assert.Equal((null, null, null, null), (adapter.Connected, adapter.LinkMbps, adapter.FullDuplex, adapter.ReceiveErrors));
        Assert.Null(LinuxComponents.ReadNetwork(Path.Combine(_root, "no-existe")));
    }

    [Theory]
    [InlineData("QEMU", "Standard PC (Q35 + ICH9, 2009)", true)]
    [InlineData("ASUSTeK COMPUTER INC.", "PRIME X570-P", false)]
    public void Machine_UsesManufacturerAndModel(string vendor, string product, bool expected)
    {
        Write("sys/class/dmi/id/sys_vendor", vendor);
        Write("sys/class/dmi/id/product_name", product);

        Assert.Equal(expected, LinuxComponents.IsVirtual(Sys));
    }

    [Fact]
    public void Machine_WithoutData_IsUnknown() => Assert.Null(LinuxComponents.IsVirtual(Sys));

    [Fact]
    public void Gpus_AreCountedByVendor()
    {
        Write("sys/class/drm/card0/device/vendor", "0x10de");
        Write("sys/class/drm/card1/device/vendor", "0x1002");
        Write("sys/class/drm/card1-HDMI-A-1/status", "connected");
        Write("sys/class/drm/renderD128/device/vendor", "0x1002");

        Assert.Equal((1, 1), LinuxComponents.CountGpus(Sys));
        Assert.Equal((0, 0), LinuxComponents.CountGpus(Path.Combine(_root, "no-existe")));
    }
}
