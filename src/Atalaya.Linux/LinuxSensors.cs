using System.Globalization;
using System.Text.RegularExpressions;
using Atalaya.Core;

namespace Atalaya.Linux;

/// <summary>Lee los sensores de <c>hwmon</c>.</summary>
// shortcut: si un chip usa mV en lugar de °C, su temperatura no es real (Linux no indica cuáles lo hacen); convertirla
// por modelo si aparece en equipos reales.
// shortcut: muestra el voltaje que mide el chip, que puede no ser el real; convertirlo si se conoce la placa.
public static partial class LinuxSensors
{
    /// <summary>Devuelve null si no se puede leer la lista y una lista vacía si Linux no ofrece ningún chip.</summary>
    public static IReadOnlyList<SensorChipInput>? Read(string sysRoot = "/sys", string procRoot = "/proc")
    {
        var cpuModel = ReadCpuModel(procRoot);
        try
        {
            // También incluye los enlaces rotos, para que un chip que falla no desaparezca de la lista.
            return
            [
                .. Directory.GetFileSystemEntries(Path.Combine(sysRoot, "class", "hwmon"), "hwmon*")
                    .Order(StringComparer.Ordinal)
                    .Select(chip => ReadChip(sysRoot, chip, cpuModel)),
            ];
        }
        catch (Exception e) when (KernelFile.IsReadFailure(e))
        {
            return null;
        }
    }

    private static SensorChipInput ReadChip(string sysRoot, string chip, string? cpuModel)
    {
        // Los controladores antiguos guardan sus datos en la carpeta del dispositivo.
        var folder = File.Exists(Path.Combine(chip, "name")) ? chip : Path.Combine(chip, "device");
        var name = KernelFile.ReadText(Path.Combine(folder, "name"));
        return new(
            string.IsNullOrEmpty(name) ? null : name, ReadAddress(sysRoot, chip), ReadSensors(folder),
            name is "coretemp" or "k10temp" ? cpuModel : null);
    }

    /// <summary>Nombre del procesador, para buscar sus límites de temperatura. Null si no se puede leer.</summary>
    // shortcut: usa el del primer procesador; en placas con varios modelos distintos, asociar cada chip a su CPU.
    private static string? ReadCpuModel(string procRoot)
    {
        try
        {
            var model = File.ReadLines(Path.Combine(procRoot, "cpuinfo"))
                .Select(line => line.Split(':', 2))
                .FirstOrDefault(parts => parts.Length == 2 && parts[0].Trim() == "model name")?[1].Trim();
            return string.IsNullOrEmpty(model) ? null : model;
        }
        catch (Exception e) when (KernelFile.IsReadFailure(e))
        {
            return null;
        }
    }

    private static List<SensorInput>? ReadSensors(string folder)
    {
        string[] files;
        try
        {
            files = Directory.GetFiles(folder);
        }
        catch (Exception e) when (KernelFile.IsReadFailure(e))
        {
            return null;
        }

        return
        [
            .. files.Select(file => SensorFile().Match(Path.GetFileName(file)))
                .Where(match => match.Success)
                .GroupBy(match => (
                    Type: match.Groups["type"].Value,
                    Channel: int.Parse(match.Groups["channel"].Value, CultureInfo.InvariantCulture)))
                .OrderBy(group => group.Key)
                .Select(group => ReadSensor(folder, group.Key.Type, group.Key.Channel, group)),
        ];
    }

    private static SensorInput ReadSensor(string folder, string type, int channel, IEnumerable<Match> files)
    {
        string? label = null;
        var values = new Dictionary<string, SourceValue>();
        foreach (var file in files)
        {
            var path = Path.Combine(folder, file.Value);
            var item = file.Groups["item"].Value;
            if (item == "label")
                label = KernelFile.ReadText(path);
            else
                values[item] = Convert(type, item, KernelFile.ReadNumber(path));
        }

        var kind = type switch
        {
            "temp" => SensorKind.Temperature,
            "fan" => SensorKind.Fan,
            _ => SensorKind.Voltage,
        };
        return new(kind, channel, label, values);
    }

    /// <summary>Linux usa milésimas de °C y de V. Las RPM, las alarmas y los fallos no se convierten.</summary>
    private static SourceValue Convert(string type, string item, SourceValue value) =>
        type != "fan" && item != "fault" && !item.EndsWith("alarm", StringComparison.Ordinal)
        && value.Value is { } thousandths
            ? thousandths / 1000
            : value;

    private static string? ReadAddress(string sysRoot, string chip)
    {
        try
        {
            return new DirectoryInfo(chip).ResolveLinkTarget(returnFinalTarget: true) is { } device
                ? ReliableAddress(Path.GetRelativePath(Path.Combine(sysRoot, "devices"), device.FullName))
                : null;
        }
        catch (Exception e) when (KernelFile.IsReadFailure(e))
        {
            return null;
        }
    }

    /// <summary>
    /// Solo acepta direcciones fijas de la placa o de PCI. Las de USB, I2C, los dispositivos virtuales y las que
    /// Linux numera automáticamente pueden cambiar.
    /// </summary>
    /// <param name="devicePath">Ruta dentro de /sys/devices de un chip de hwmon o de un adaptador de red.</param>
    internal static string? ReliableAddress(string devicePath)
    {
        var match = DevicePath().Match(devicePath);
        return match.Success && !match.Groups["address"].Value.EndsWith(".auto", StringComparison.Ordinal)
            ? match.Groups["address"].Value
            : null;
    }

    [GeneratedRegex(
        "^(?<type>temp|fan|in)(?<channel>[0-9]{1,4})_"
        + "(?<item>label|input|fault|min|max|lcrit|crit|emergency|((min|max|lcrit|crit|emergency)_)?alarm)$")]
    private static partial Regex SensorFile();

    [GeneratedRegex(
        "^(?<address>platform/[^/]+|pci[0-9a-f]{4}:[0-9a-f]{2}(/[0-9a-f]{4}:[0-9a-f]{2}:[0-9a-f]{2}\\.[0-7])+)"
        + "/(hwmon/hwmon[0-9]+|net/[^/]+)$")]
    private static partial Regex DevicePath();
}
