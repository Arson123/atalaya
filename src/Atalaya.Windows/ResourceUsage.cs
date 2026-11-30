using System.Diagnostics;
using System.Runtime.InteropServices;
using Atalaya.Core;

namespace Atalaya.Windows;

/// <summary>
/// Mide el consumo del proceso actual y de los que abra después, aunque ya se hayan cerrado. Usa un Job Object sin
/// límites, así que no puede detener ningún proceso. No incluye el trabajo que WMI hace en sus propios procesos.
/// </summary>
public sealed class ResourceUsage : IDisposable
{
    private const int BasicAccounting = 1;
    private const int ExtendedLimit = 9;
    private const decimal TicksPerSecond = TimeSpan.TicksPerSecond;

    private readonly IntPtr _job;
    private readonly DateTimeOffset _runStart = DateTimeOffset.UtcNow;
    private readonly ulong _activeStart;
    private readonly long _initialCpuTicks;

    private ResourceUsage(IntPtr job, ulong activeStart, long initialCpuTicks)
    {
        _job = job;
        _activeStart = activeStart;
        _initialCpuTicks = initialCpuTicks;
    }

    /// <summary>
    /// Debe llamarse antes de abrir otros procesos. Devuelve null si no se puede medir; eso no debe detener la
    /// vigilancia.
    /// </summary>
    public static ResourceUsage? TryStart()
    {
        using var process = Process.GetCurrentProcess();
        // Se suma la CPU usada al arrancar, aunque el Job Object también pudiera incluirla, para no quedarse corto.
        var initialCpu = process.TotalProcessorTime.Ticks;
        if (!QueryUnbiasedInterruptTime(out var activeStart))
            return null;

        var job = CreateJobObject(IntPtr.Zero, null);
        if (job == IntPtr.Zero)
            return null;

        if (AssignProcessToJobObject(job, process.Handle))
            return new ResourceUsage(job, activeStart, initialCpu);

        CloseHandle(job);
        return null;
    }

    /// <summary>Devuelve null si Windows no puede dar los datos.</summary>
    public UsageSample? Read(string version)
    {
        // Este reloj se detiene mientras el equipo está suspendido.
        if (!QueryUnbiasedInterruptTime(out var active)
            || !QueryAccounting(_job, BasicAccounting, out var cpu, Marshal.SizeOf<AccountingInfo>(), IntPtr.Zero)
            || !QueryLimits(_job, ExtendedLimit, out var memory, Marshal.SizeOf<LimitInfo>(), IntPtr.Zero))
        {
            return null;
        }

        return new UsageSample(
            version,
            _runStart,
            (active - _activeStart) / TicksPerSecond,
            (_initialCpuTicks + cpu.TotalUserTime + cpu.TotalKernelTime) / TicksPerSecond,
            memory.PeakJobMemoryUsed,
            Environment.ProcessorCount);
    }

    // Al cerrar el identificador, los procesos siguen funcionando.
    public void Dispose() => CloseHandle(_job);

    [DllImport("kernel32.dll", EntryPoint = "CreateJobObjectW", CharSet = CharSet.Unicode)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern IntPtr CreateJobObject(IntPtr attributes, string? name);

    [DllImport("kernel32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);

    [DllImport("kernel32.dll", EntryPoint = "QueryInformationJobObject")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryAccounting(
        IntPtr job, int type, out AccountingInfo info, int length, IntPtr returnedLength);

    [DllImport("kernel32.dll", EntryPoint = "QueryInformationJobObject")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryLimits(
        IntPtr job, int type, out LimitInfo info, int length, IntPtr returnedLength);

    [DllImport("kernel32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryUnbiasedInterruptTime(out ulong time);

    [DllImport("kernel32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr handle);

    // Las estructuras deben tener exactamente los campos y el orden que define Windows.
    [StructLayout(LayoutKind.Sequential)]
    private struct AccountingInfo
    {
        public long TotalUserTime;
        public long TotalKernelTime;
        public long ThisPeriodTotalUserTime;
        public long ThisPeriodTotalKernelTime;
        public uint TotalPageFaultCount;
        public uint TotalProcesses;
        public uint ActiveProcesses;
        public uint TotalTerminatedProcesses;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LimitInfo
    {
        public long PerProcessUserTimeLimit;
        public long PerJobUserTimeLimit;
        public uint LimitFlags;
        public nuint MinimumWorkingSetSize;
        public nuint MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public nuint Affinity;
        public uint PriorityClass;
        public uint SchedulingClass;
        public ulong ReadOperationCount;
        public ulong WriteOperationCount;
        public ulong OtherOperationCount;
        public ulong ReadTransferCount;
        public ulong WriteTransferCount;
        public ulong OtherTransferCount;
        public nuint ProcessMemoryLimit;
        public nuint JobMemoryLimit;
        public nuint PeakProcessMemoryUsed;
        public nuint PeakJobMemoryUsed;
    }
}
