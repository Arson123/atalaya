using System.Runtime.InteropServices;
using System.Text;
using Atalaya.Core;

#if LINUX
namespace Atalaya.Linux;
#else
namespace Atalaya.Windows;
#endif

/// <summary>Acceso de solo lectura a NVML, incluida con el controlador de NVIDIA.</summary>
public static class Nvml
{
#if LINUX
    // Se carga desde las carpetas de bibliotecas del sistema, que solo root puede modificar.
    private const string Library = "libnvidia-ml.so.1";
#else
    private const string Library = "nvml.dll";
#endif
    private const int Success = 0;
    private const int NotSupported = 3;
    private const int InsufficientSize = 7;
    private const int FunctionNotFound = 13;
    private const int TextLength = 96;

    public delegate int Query<T>(out T value);

    /// <summary>Devuelve las GPU, o null si NVML no está disponible o falla.</summary>
    public static IReadOnlyList<GpuInput>? Read()
    {
        try
        {
            if (nvmlInit_v2() != Success)
                return null;
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            return null;
        }

        try
        {
            if (nvmlDeviceGetCount_v2(out var count) != Success)
                return null;

            var gpus = new List<GpuInput>();
            for (uint index = 0; index < count; index++)
                gpus.Add(nvmlDeviceGetHandleByIndex_v2(index, out var device) == Success ? Read(device) : Unreadable);
            return gpus;
        }
        finally
        {
            _ = nvmlShutdown();
        }
    }

    /// <summary>
    /// True si la GPU indicada (o todas) no tiene procesos de cálculo ni gráficos; null si no se puede comprobar
    /// (HU-040). Con infoCount = 0, NVML devuelve Success si no hay ninguno.
    /// </summary>
    public static bool? IsIdle(int? index)
    {
        try
        {
            if (nvmlInit_v2() != Success)
                return null;
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            return null;
        }

        try
        {
            if (nvmlDeviceGetCount_v2(out var count) != Success || count == 0 || index >= count)
                return null;

            var idle = true;
            for (uint i = 0; i < count; i++)
            {
                if (index is not null && i != index)
                    continue;
                if (nvmlDeviceGetHandleByIndex_v2(i, out var device) != Success)
                    return null;
                uint compute = 0, graphics = 0;
                switch (Idle(
                    nvmlDeviceGetComputeRunningProcesses_v3(device, ref compute, IntPtr.Zero),
                    nvmlDeviceGetGraphicsRunningProcesses_v3(device, ref graphics, IntPtr.Zero)))
                {
                    case false:
                        return false;
                    case null:
                        idle = false;
                        break;
                }
            }

            return idle ? true : null;
        }
        catch (EntryPointNotFoundException)
        {
            return null;
        }
        finally
        {
            _ = nvmlShutdown();
        }
    }

    /// <summary>Solo sin procesos si las dos consultas lo confirman; con procesos si alguna los encuentra.</summary>
    internal static bool? Idle(int compute, int graphics) =>
        compute == InsufficientSize || graphics == InsufficientSize ? false
        : compute == Success && graphics == Success ? true
        : null;

    /// <summary>GPU detectada cuyos datos no se pudieron leer.</summary>
    internal static GpuInput Unreadable { get; } = new(
        null, null, SourceValue.Failed, SourceValue.Failed, SourceValue.Failed, SourceValue.Failed, SourceValue.Failed,
        SourceValue.Failed, SourceValue.Failed, SourceValue.Failed, SourceValue.Failed, SourceValue.Failed, SourceValue.Failed);

    public static SourceValue ToValue(int code, decimal value) => code switch
    {
        Success => value,
        NotSupported or FunctionNotFound => SourceValue.NotSupported,
        _ => SourceValue.Failed,
    };

    /// <summary>Prueba las funciones en orden, porque algunos nombres cambian según la versión del controlador.</summary>
    public static SourceValue Call<T>(Func<T, decimal> convert, params Query<T>[] functions)
    {
        foreach (var function in functions)
        {
            try
            {
                var code = function(out var value);
                if (code != FunctionNotFound)
                    return ToValue(code, code == Success ? convert(value) : 0);
            }
            catch (EntryPointNotFoundException)
            {
                // El controlador no incluye este nombre; se prueba el siguiente.
            }
        }

        return SourceValue.NotSupported;
    }

    // shortcut: en GPU Ada o posteriores, NVIDIA recomienda nvmlDeviceGetFieldValues para los límites; añadirlo al probar una.
    private static GpuInput Read(IntPtr device) => new(
        ReadText(device, nvmlDeviceGetUUID),
        ReadText(device, nvmlDeviceGetName),
        TemperatureC: Call<uint>(v => v, (out uint v) => nvmlDeviceGetTemperature(device, 0, out v)),
        SlowdownC: Call<uint>(v => v, (out uint v) => nvmlDeviceGetTemperatureThreshold(device, 1, out v)),
        ShutdownC: Call<uint>(v => v, (out uint v) => nvmlDeviceGetTemperatureThreshold(device, 0, out v)),
        PowerWatts: Call<uint>(v => v / 1000m, (out uint v) => nvmlDeviceGetPowerUsage(device, out v)),
        // Segundo argumento: 0 = corregidos, 1 = no corregidos. Tercero: 1 = acumulados.
        CorrectedEcc: Call<ulong>(v => v, (out ulong v) => nvmlDeviceGetTotalEccErrors(device, 0, 1, out v)),
        UncorrectedEcc: Call<ulong>(v => v, (out ulong v) => nvmlDeviceGetTotalEccErrors(device, 1, 1, out v)),
        RetiredPages: Call<ulong>(v => v, (out ulong v) => GetRetiredPages(device, out v)),
        RemappedRows: Call<ulong>(v => v, (out ulong v) => GetRemappedRows(device, out v)),
        RemapPending: Call<uint>(
            v => v, (out uint v) => nvmlDeviceGetRemappedRows(device, out _, out _, out v, out _)),
        RemapFailed: Call<uint>(
            v => v, (out uint v) => nvmlDeviceGetRemappedRows(device, out _, out _, out _, out v)),
        ClockReasons: Call<ulong>(
            v => v,
            (out ulong v) => nvmlDeviceGetCurrentClocksEventReasons(device, out v),
            (out ulong v) => nvmlDeviceGetCurrentClocksThrottleReasons(device, out v)));

    private static int GetRetiredPages(IntPtr device, out ulong total)
    {
        total = 0;
        // Causas: 0 = varios errores de un bit; 1 = error de dos bits.
        for (var cause = 0; cause <= 1; cause++)
        {
            uint count = 0;
            var code = nvmlDeviceGetRetiredPages(device, cause, ref count, IntPtr.Zero);
            // Sin espacio para las direcciones, NVML devuelve igualmente el número de páginas.
            if (code is not (Success or InsufficientSize))
                return code;
            total += count;
        }

        return Success;
    }

    private static int GetRemappedRows(IntPtr device, out ulong total)
    {
        var code = nvmlDeviceGetRemappedRows(device, out var corrected, out var uncorrected, out _, out _);
        total = (ulong)corrected + uncorrected;
        return code;
    }

    private static string? ReadText(IntPtr device, Func<IntPtr, byte[], uint, int> function)
    {
        var buffer = new byte[TextLength];
        if (function(device, buffer, TextLength) != Success)
            return null;

        var text = Encoding.UTF8.GetString(buffer).Split('\0')[0].Trim();
        return text.Length > 0 ? text : null;
    }

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int nvmlInit_v2();

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int nvmlShutdown();

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int nvmlDeviceGetCount_v2(out uint count);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int nvmlDeviceGetHandleByIndex_v2(uint index, out IntPtr device);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int nvmlDeviceGetUUID(IntPtr device, [Out] byte[] uuid, uint length);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int nvmlDeviceGetName(IntPtr device, [Out] byte[] name, uint length);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int nvmlDeviceGetTemperature(IntPtr device, int sensor, out uint degrees);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int nvmlDeviceGetTemperatureThreshold(IntPtr device, int type, out uint degrees);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int nvmlDeviceGetPowerUsage(IntPtr device, out uint milliwatts);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int nvmlDeviceGetTotalEccErrors(
        IntPtr device, int errorType, int counterType, out ulong count);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int nvmlDeviceGetRetiredPages(
        IntPtr device, int cause, ref uint count, IntPtr addresses);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int nvmlDeviceGetRemappedRows(
        IntPtr device, out uint corrected, out uint uncorrected, out uint pending, out uint failed);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int nvmlDeviceGetComputeRunningProcesses_v3(IntPtr device, ref uint infoCount, IntPtr infos);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int nvmlDeviceGetGraphicsRunningProcesses_v3(IntPtr device, ref uint infoCount, IntPtr infos);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int nvmlDeviceGetCurrentClocksEventReasons(IntPtr device, out ulong reasons);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int nvmlDeviceGetCurrentClocksThrottleReasons(IntPtr device, out ulong reasons);
}
