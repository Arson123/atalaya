using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Atalaya.Core;

namespace Atalaya.Linux;

/// <summary>Lee discos, baterías, red, GPU y tipo de equipo desde /sys y /run. Solo lee archivos.</summary>
public static partial class LinuxComponents
{
    /// <summary>
    /// Devuelve los discos físicos con el mismo ID que usa smartctl («modelo:serie»), según la base de datos de udev.
    /// Null si no se puede leer la lista.
    /// </summary>
    public static IReadOnlyList<WindowsDiskInput>? ReadDisks(string sysRoot = "/sys", string runRoot = "/run")
    {
        string[] names;
        try
        {
            names = [.. Directory.GetFileSystemEntries(Path.Combine(sysRoot, "block")).Select(Path.GetFileName).OfType<string>()];
        }
        catch (Exception e) when (KernelFile.IsReadFailure(e))
        {
            return null;
        }

        var disks = new List<WindowsDiskInput>();
        foreach (var name in names.Order(StringComparer.Ordinal))
        {
            var folder = Path.Combine(sysRoot, "block", name);
            // Los dispositivos virtuales no tienen «device»; las rutas ocultas de NVMe repiten el mismo disco.
            if (!Directory.Exists(Path.Combine(folder, "device")) || KernelFile.ReadText(Path.Combine(folder, "hidden")) == "1")
                continue;

            disks.Add(ReadDisk(folder, runRoot));
        }

        return disks;
    }

    private static WindowsDiskInput ReadDisk(string folder, string runRoot)
    {
        var udev = ReadBlockUdev(folder, runRoot);
        var model = udev?.GetValueOrDefault("ID_MODEL_ENC") is { } encoded ? Decode(encoded).Trim()
            : udev?.GetValueOrDefault("ID_MODEL")?.Replace('_', ' ').Trim();
        var serial = udev?.GetValueOrDefault("ID_SERIAL_SHORT")?.Trim();
        bool? external = udev?.GetValueOrDefault("ID_BUS") == "usb"
            || KernelFile.ReadText(Path.Combine(folder, "removable")) == "1"
                ? true
                : udev is null ? null : false;
        return new(
            string.IsNullOrEmpty(model) || string.IsNullOrEmpty(serial) ? null : $"{model}:{serial}",
            string.IsNullOrEmpty(model) ? null : model, null, external);
    }

    private static Dictionary<string, string>? ReadBlockUdev(string folder, string runRoot) =>
        KernelFile.ReadText(Path.Combine(folder, "dev")) is { } dev
            ? ReadUdev(Path.Combine(runRoot, "udev", "data", $"b{dev}"))
            : null;

    /// <summary>
    /// Devuelve los RAID por software (md), con el mismo ID de disco que smartctl. Null si no se puede leer la lista;
    /// vacía si no hay ninguno. Solo lee /sys y /run, que no acceden a los discos.
    /// </summary>
    public static IReadOnlyList<RaidVolumeInput>? ReadRaid(string sysRoot = "/sys", string runRoot = "/run")
    {
        var block = Path.Combine(sysRoot, "block");
        string[] devices;
        try
        {
            devices = [.. Directory.GetFileSystemEntries(block).Select(Path.GetFileName).OfType<string>().Order(StringComparer.Ordinal)];
        }
        catch (Exception e) when (KernelFile.IsReadFailure(e))
        {
            return null;
        }

        var volumes = new List<RaidVolumeInput>();
        foreach (var name in devices)
        {
            var md = Path.Combine(block, name, "md");
            var arrayState = KernelFile.ReadText(Path.Combine(md, "array_state"));
            // «clear»: el dispositivo md existe, pero no tiene ningún volumen configurado.
            if (!Directory.Exists(md) || arrayState == "clear")
                continue;

            var level = KernelFile.ReadText(Path.Combine(md, "level")) ?? "";
            var raidDisks = KernelFile.ReadNumber(Path.Combine(md, "raid_disks")).Value;
            var degraded = KernelFile.ReadNumber(Path.Combine(md, "degraded")).Value;
            var state = arrayState switch
            {
                "inactive" or "broken" => RaidState.Failed,
                "readonly" or "read-auto" or "clean" or "active" or "write-pending" or "active-idle"
                    => degraded is null ? RaidState.Unknown : degraded > 0 ? RaidState.Degraded : RaidState.Ok,
                _ => RaidState.Unknown,
            };
            var redundancy = level switch
            {
                "raid1" => raidDisks is { } disks and > 0 ? (int?)(disks - 1) : null,
                "raid4" or "raid5" => 1,
                "raid6" => 2,
                // Depende de qué discos fallen: se usa el caso más desfavorable.
                "raid10" => 1,
                "raid0" or "linear" => 0,
                _ => null,
            };
            volumes.Add(new(
                ReadBlockUdev(Path.Combine(block, name), runRoot)?.GetValueOrDefault("MD_UUID"),
                name, level, redundancy, degraded is null ? null : (int)degraded, state,
                ReadRaidMembers(md, block, devices, runRoot)));
        }

        return volumes;
    }

    private static List<RaidMemberInput>? ReadRaidMembers(string md, string block, string[] devices, string runRoot)
    {
        string[] members;
        try
        {
            members = [.. Directory.GetDirectories(md, "dev-*").Select(Path.GetFileName).OfType<string>().Order(StringComparer.Ordinal)];
        }
        catch (Exception e) when (KernelFile.IsReadFailure(e))
        {
            return null;
        }

        return
        [
            .. members.Select(member =>
            {
                var states = (KernelFile.ReadText(Path.Combine(md, member, "state")) ?? "").Split(',');
                var device = member["dev-".Length..];
                // Una partición está dentro de la carpeta de su disco: /sys/block/sda/sda1.
                var disk = Directory.Exists(Path.Combine(block, device, "device"))
                    ? device
                    : devices.FirstOrDefault(d => Directory.Exists(Path.Combine(block, d, device)));
                return new RaidMemberInput(
                    disk is null ? null : ReadDisk(Path.Combine(block, disk), runRoot).Id,
                    states.Contains("in_sync") && !states.Contains("faulty"));
            }),
        ];
    }

    private static Dictionary<string, string>? ReadUdev(string path) =>
        KernelFile.ReadText(path)?.Split('\n')
            .Where(line => line.StartsWith("E:", StringComparison.Ordinal) && line.Contains('='))
            .Select(line => line[2..].Split('=', 2))
            .GroupBy(parts => parts[0])
            .ToDictionary(g => g.Key, g => g.Last()[1]);

    /// <summary>udev codifica algunos caracteres como «\x20».</summary>
    private static string Decode(string text) => EncodedByte().Replace(
        text, m => ((char)byte.Parse(m.Groups[1].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture)).ToString());

    /// <summary>Lista vacía si Linux no ofrece ninguna batería del equipo; null si no se puede leer.</summary>
    public static IReadOnlyList<BatteryInput>? ReadBatteries(string sysRoot = "/sys")
    {
        var root = Path.Combine(sysRoot, "class", "power_supply");
        string[] supplies;
        try
        {
            supplies = Directory.Exists(root) ? Directory.GetFileSystemEntries(root) : [];
        }
        catch (Exception e) when (KernelFile.IsReadFailure(e))
        {
            return null;
        }

        return
        [
            .. supplies.Order(StringComparer.Ordinal)
                // «Device» son las baterías de otros aparatos, como un ratón inalámbrico.
                .Where(s => KernelFile.ReadText(Path.Combine(s, "type")) == "Battery"
                    && KernelFile.ReadText(Path.Combine(s, "scope")) != "Device"
                    && KernelFile.ReadText(Path.Combine(s, "present")) != "0")
                .Select(s =>
                {
                    // Capacidad en µWh («energy») o en µAh («charge»): la proporción es la misma.
                    var prefix = File.Exists(Path.Combine(s, "energy_full_design")) ? "energy" : "charge";
                    return new BatteryInput(
                        Path.GetFileName(s), Number(s, $"{prefix}_full_design"), Number(s, $"{prefix}_full"),
                        Number(s, "cycle_count"));
                }),
        ];
    }

    /// <summary>
    /// False solo si el equipo tiene batería y ningún cargador está conectado. Null si no tiene batería, como un PC de
    /// escritorio, aunque Linux muestre puertos USB-C sin cargador, o si no se puede leer.
    /// </summary>
    public static bool? ReadAcPower(string sysRoot = "/sys")
    {
        string[] supplies;
        try
        {
            var root = Path.Combine(sysRoot, "class", "power_supply");
            supplies = Directory.Exists(root) ? Directory.GetFileSystemEntries(root) : [];
        }
        catch (Exception e) when (KernelFile.IsReadFailure(e))
        {
            return null;
        }

        if (ReadBatteries(sysRoot) is not { Count: > 0 })
            return null;

        return supplies
            .Where(s => KernelFile.ReadText(Path.Combine(s, "type")) is "Mains" or "USB")
            .Any(s => KernelFile.ReadText(Path.Combine(s, "online")) == "1");
    }

    /// <summary>Lee los adaptadores físicos. Null si no se puede leer la lista.</summary>
    public static IReadOnlyList<NetworkAdapterInput>? ReadNetwork(string sysRoot = "/sys")
    {
        var root = Path.Combine(sysRoot, "class", "net");
        string[] adapters;
        try
        {
            adapters = Directory.GetFileSystemEntries(root);
        }
        catch (Exception e) when (KernelFile.IsReadFailure(e))
        {
            return null;
        }

        return
        [
            .. adapters.Order(StringComparer.Ordinal)
                // Los adaptadores virtuales, como lo o docker0, no tienen «device».
                .Where(a => Directory.Exists(Path.Combine(a, "device")))
                .Select(a =>
                {
                    // 1 = Ethernet; una red inalámbrica también usa ese tipo, pero tiene «wireless».
                    var isEthernet = KernelFile.ReadText(Path.Combine(a, "type")) == "1"
                        && !Directory.Exists(Path.Combine(a, "wireless"));
                    // Con el adaptador desactivado, Linux no deja leer «carrier».
                    bool? connected = KernelFile.ReadText(Path.Combine(a, "carrier")) switch
                    {
                        "1" => true,
                        "0" => false,
                        _ => KernelFile.ReadText(Path.Combine(a, "operstate")) == "down" ? false : null,
                    };
                    bool? fullDuplex = KernelFile.ReadText(Path.Combine(a, "duplex")) switch
                    {
                        "full" => true,
                        "half" => false,
                        _ => null,
                    };
                    var statistics = Path.Combine(a, "statistics");
                    return new NetworkAdapterInput(
                        ReadAddress(sysRoot, a) is { } address ? $"net:{address}" : null,
                        isEthernet, connected, Number(a, "speed") is > 0 and var speed ? speed : null, fullDuplex,
                        Number(statistics, "rx_errors"), Number(statistics, "tx_errors"),
                        Number(statistics, "rx_dropped"), Number(statistics, "tx_dropped"),
                        Number(statistics, "rx_crc_errors"));
                }),
        ];
    }

    /// <summary>Null si Linux no indica el fabricante ni el modelo.</summary>
    public static bool? IsVirtual(string sysRoot = "/sys")
    {
        var dmi = Path.Combine(sysRoot, "class", "dmi", "id");
        return VirtualMachine.Detect(
            KernelFile.ReadText(Path.Combine(dmi, "sys_vendor")), KernelFile.ReadText(Path.Combine(dmi, "product_name")));
    }

    /// <summary>NVML solo se usa si hay una GPU de NVIDIA. Las demás aún no tienen lector.</summary>
    public static GpuPluginResult ReadGpus(string sysRoot = "/sys")
    {
        var (nvidia, others) = CountGpus(sysRoot);
        return new(nvidia == 0 ? [] : Nvml.Read(), others);
    }

    internal static (int Nvidia, int Others) CountGpus(string sysRoot)
    {
        var root = Path.Combine(sysRoot, "class", "drm");
        try
        {
            var vendors = Directory.Exists(root)
                ? Directory.GetFileSystemEntries(root)
                    .Where(card => CardFolder().IsMatch(Path.GetFileName(card)))
                    .Select(card => KernelFile.ReadText(Path.Combine(card, "device", "vendor")))
                    .ToList()
                : [];
            const string nvidiaVendor = "0x10de";
            return (vendors.Count(v => v == nvidiaVendor), vendors.Count(v => v != nvidiaVendor));
        }
        catch (Exception e) when (KernelFile.IsReadFailure(e))
        {
            // Si no se puede contar, NVML decide: sin NVIDIA devuelve una lista vacía.
            return (1, 0);
        }
    }

    private static decimal? Number(string folder, string name) => KernelFile.ReadNumber(Path.Combine(folder, name)).Value;

    private static string? ReadAddress(string sysRoot, string path)
    {
        try
        {
            return new DirectoryInfo(path).ResolveLinkTarget(returnFinalTarget: true) is { } device
                ? LinuxSensors.ReliableAddress(Path.GetRelativePath(Path.Combine(sysRoot, "devices"), device.FullName))
                : null;
        }
        catch (Exception e) when (KernelFile.IsReadFailure(e))
        {
            return null;
        }
    }

    [GeneratedRegex(@"\\x([0-9A-Fa-f]{2})")]
    private static partial Regex EncodedByte();

    [GeneratedRegex("^card[0-9]+$")]
    private static partial Regex CardFolder();
}
