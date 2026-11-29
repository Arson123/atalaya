using Atalaya.Core;

namespace Atalaya.Windows;

public sealed record ModuleWidth(int Data, int Total);

public static class WindowsMemory
{
    private const decimal BytesPerGigabyte = 1024 * 1024 * 1024;

    /// <param name="baseline">Módulos de referencia, o null en la primera lectura.</param>
    public static MemoryInput Read(IReadOnlyList<MemoryModule>? baseline)
    {
        var modules = Wmi.Query(
            "SELECT BankLabel, DeviceLocator, Capacity, DataWidth, TotalWidth FROM Win32_PhysicalMemory",
            m => (
                // Algunas placas repiten DeviceLocator en varios bancos.
                Module: new MemoryModule(
                    $"{m["BankLabel"]}/{m["DeviceLocator"]}", Convert.ToUInt64(m["Capacity"]) / BytesPerGigabyte),
                Width: new ModuleWidth(Convert.ToInt32(m["DataWidth"]), Convert.ToInt32(m["TotalWidth"]))));

        // Use = 3 es la memoria del sistema.
        var correction = Wmi.Query(
            "SELECT MemoryErrorCorrection FROM Win32_PhysicalMemoryArray WHERE Use = 3",
            a => Convert.ToInt32(a["MemoryErrorCorrection"]));

        var tests = WindowsEventLog.Read(
            "Microsoft-Windows-MemoryDiagnostics-Results", [1101, 1102, 1103, 1104, 1201, 1202]);
        var crashes = WindowsEventLog.Read("Microsoft-Windows-WER-SystemErrorReporting", [1001]);

        return new MemoryInput(
            // Un módulo sin capacidad indica una lectura incompleta.
            modules is null || modules.Any(m => m.Module.Gigabytes == 0) ? null : [.. modules.Select(m => m.Module)],
            baseline,
            DetectEcc(correction, modules?.Select(m => m.Width).ToList()),
            tests?.Select(e => new MemoryTest(
                e.Time, MemoryTest.OutcomeFor(e.Id) ?? MemoryTestOutcome.Inconclusive)).ToList(),
            crashes?.Select(e => e.Time).ToList(),
            ReadWheaEvents());
    }

    // shortcut: IsMemory queda en false y el evento 18 se asigna a la CPU; interpretarlo con un evento real grabado.
    public static IReadOnlyList<WheaEvent>? ReadWheaEvents() =>
        WindowsEventLog.Read("Microsoft-Windows-WHEA-Logger", [17, 18, 19, 47])
            ?.Select(e => new WheaEvent(e.Time, e.Id)).ToList();

    /// <summary>Usa SMBIOS y, si no es concluyente, el ancho de los módulos. Null significa que no se sabe.</summary>
    public static bool? DetectEcc(IReadOnlyList<int>? correction, IReadOnlyList<ModuleWidth>? widths)
    {
        // Códigos de SMBIOS: 3 = sin corrección; 5 = ECC de un bit; 6 = ECC de varios bits.
        if (correction?.Any(c => c is 5 or 6) == true)
            return true;
        if (correction is { Count: > 0 } && correction.All(c => c == 3))
            return false;
        if (widths is not { Count: > 0 } || widths.Any(w => w.Data <= 0 || w.Total < w.Data))
            return null;
        if (widths.All(w => w.Total > w.Data))
            return true;
        return widths.All(w => w.Total == w.Data) ? false : null;
    }
}
