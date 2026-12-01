using System.Globalization;
using Atalaya.Core;

namespace Atalaya.Linux;

/// <summary>Lee cuántas veces se redujo la velocidad de cada CPU activa por la temperatura (solo Intel).</summary>
public static class LinuxThrottling
{
    // Es el máximo de CPU que admite Linux en x86. Evita crear una lista enorme si el dato no es válido.
    private const int MaxCpus = 8192;

    /// <summary>Devuelve null si no se puede saber qué CPU están activas.</summary>
    public static ThrottleInput? Read(string sysRoot = "/sys", string procRoot = "/proc")
    {
        var cpuRoot = Path.Combine(sysRoot, "devices", "system", "cpu");
        if (ParseCpus(KernelFile.ReadText(Path.Combine(cpuRoot, "online"))) is not { } cpus)
            return null;

        return new(
            KernelFile.ReadText(Path.Combine(procRoot, "sys", "kernel", "random", "boot_id")),
            [.. cpus.Select(cpu => ReadCpu(cpuRoot, cpu))]);
    }

    private static CpuThrottleInput ReadCpu(string cpuRoot, int cpu)
    {
        const string folderName = "thermal_throttle";
        var cpuFolder = Path.Combine(cpuRoot, string.Create(CultureInfo.InvariantCulture, $"cpu{cpu}"));
        try
        {
            // Solo se confirma que falta un contador si se puede leer la carpeta que debería contenerlo.
            if (Directory.GetFileSystemEntries(cpuFolder, folderName).Length == 0)
                return new(cpu, SourceValue.NotSupported, SourceValue.NotSupported);

            var folder = Path.Combine(cpuFolder, folderName);
            var files = Directory.GetFiles(folder);
            return new(cpu, ReadCounter("core_throttle_count"), ReadCounter("package_throttle_count"));

            SourceValue ReadCounter(string name)
            {
                var path = Path.Combine(folder, name);
                return files.Contains(path) ? KernelFile.ReadNumber(path) : SourceValue.NotSupported;
            }
        }
        catch (Exception e) when (KernelFile.IsReadFailure(e))
        {
            return new(cpu, SourceValue.Failed, SourceValue.Failed);
        }
    }

    /// <summary>Interpreta listas como «0-3,8». Devuelve null si no son válidas.</summary>
    private static List<int>? ParseCpus(string? text)
    {
        if (text is null)
            return null;

        var cpus = new List<int>();
        foreach (var range in text.Split(','))
        {
            var limits = range.Split('-');
            if (limits.Length > 2
                || !TryParse(limits[0], out var first)
                || !TryParse(limits[^1], out var last)
                || last < first
                || last >= MaxCpus)
            {
                return null;
            }

            cpus.AddRange(Enumerable.Range(first, last - first + 1));
        }

        return cpus;

        static bool TryParse(string value, out int number) =>
            int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out number);
    }
}
