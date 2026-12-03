using Atalaya.Core;

namespace Atalaya.Windows;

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
            MemoryEcc.Detect(correction, modules?.Select(m => m.Width).ToList()),
            tests?.Select(e => new MemoryTest(
                e.Time, MemoryTest.OutcomeFor(e.Id) ?? MemoryTestOutcome.Inconclusive)).ToList(),
            crashes?.Select(e => e.Time).ToList(),
            ReadWheaEvents(),
            // «El firmware del sistema limita la velocidad del procesador» (KB 4043839).
            WindowsEventLog.Read("Microsoft-Windows-Kernel-Processor-Power", [37])?.Select(e => e.Time).ToList());
    }

    public static IReadOnlyList<WheaEvent>? ReadWheaEvents() =>
        WindowsEventLog.Read("Microsoft-Windows-WHEA-Logger", [17, 18, 19, 47])
            ?.Select(e => new WheaEvent(e.Time, e.Id)).ToList();
}
