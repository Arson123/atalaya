using System.Globalization;
using System.Text.Json;

namespace Atalaya.Core.Active;

/// <summary>Ejecuta un programa con ruta absoluta y argumentos fijos. Null si no se pudo ejecutar o agotó su tiempo.</summary>
public delegate Task<ProcessResult?> ProgramCall(
    string path, IReadOnlyList<string> arguments, TimeSpan timeout, CancellationToken cancellationToken);

/// <summary>
/// Diagnóstico de GPU NVIDIA con DCGM (HU-040, RF-ACT-06), solo en Linux y solo a mano. Los niveles 2 y 3 cargan la GPU
/// por completo: solo se ejecutan si NVML confirma que no tiene trabajos. Formato JSON y cancelación comprobados en el
/// código de dcgmi (dcgmi/Diag.cpp y nvvs/include/NvvsJsonStrings.h).
/// </summary>
public sealed class GpuDiagnostic
{
    public const string IdPrefix = "gpu.dcgm.";

    // dcgmi detiene el diagnóstico en nv-hostengine si recibe esta variable (DCGMI_STOP_DIAG_HOSTNAME en dcgmi/Diag.h).
    private const string Env = "/usr/bin/env";
    private const string StopVariable = "DCGMI_STOP_DIAG_HOSTNAME=localhost";

    private readonly string _dcgmi;
    private readonly Func<int?, bool?> _isIdle;
    private readonly ProgramCall _run;

    /// <param name="isIdle">True si la GPU indicada (o todas) no tiene procesos; null si no se puede comprobar.</param>
    public GpuDiagnostic(string dcgmiPath, Func<int?, bool?> isIdle, ProgramCall? run = null)
    {
        _dcgmi = dcgmiPath;
        _isIdle = isIdle;
        _run = run ?? ((path, arguments, timeout, ct) => ProcessRunner.RunAsync(path, arguments, timeout, cancellationToken: ct));
        // Duraciones de la documentación de DCGM: el nivel 1 tarda segundos; el 2, unos 2 minutos; el 3, unos 15.
        Definitions =
        [
            Definition(1, "Diagnóstico rápido de la GPU con DCGM: comprueba el software, el controlador y la configuración.",
                TimeSpan.FromMinutes(1), "Usa la GPU unos segundos."),
            Definition(2, "Diagnóstico medio de la GPU con DCGM: añade pruebas cortas de PCIe, memoria y cálculo.",
                TimeSpan.FromMinutes(2), "Ocupa la GPU por completo mientras dura: no puede tener trabajos."),
            Definition(3, "Diagnóstico largo de la GPU con DCGM: añade pruebas de esfuerzo de memoria, cálculo y energía.",
                TimeSpan.FromMinutes(15), "Ocupa la GPU por completo y la calienta como un trabajo intenso: no puede tener trabajos."),
        ];
    }

    public IReadOnlyList<ActiveTestDefinition> Definitions { get; }

    private ActiveTestDefinition Definition(int level, string description, TimeSpan estimate, string impact) =>
        new(
            IdPrefix + level.ToString(CultureInfo.InvariantCulture), description, estimate, impact,
            "Bajo: no cambia datos. Se puede detener en cualquier momento.",
            ModifiesData: false,
            (target, ct) => RunAsync(level, target, estimate, ct),
            (_, ct) => StopAsync(ct),
            ManualOnly: true);

    private async Task<ActiveTestResult> RunAsync(int level, string? target, TimeSpan estimate, CancellationToken cancellationToken)
    {
        int? gpu = target is null ? null
            : int.TryParse(target, NumberStyles.None, CultureInfo.InvariantCulture, out var index) && index < 1000 ? index
            : throw new ArgumentException("el destino debe ser el número de una GPU, por ejemplo 0");

        if (level >= 2)
        {
            switch (_isIdle(gpu))
            {
                case false:
                    throw new ActiveTestRejectedException("la GPU tiene trabajos en curso; los niveles 2 y 3 solo se ejecutan sin trabajos");
                case null:
                    throw new ActiveTestRejectedException("no se pudo comprobar con NVML que la GPU no tenga trabajos");
            }
        }

        List<string> arguments = ["diag", "-r", level.ToString(CultureInfo.InvariantCulture), "-j"];
        if (gpu is not null)
            arguments.AddRange(["-i", gpu.Value.ToString(CultureInfo.InvariantCulture)]);
        var result = await _run(_dcgmi, arguments, 4 * estimate + TimeSpan.FromMinutes(10), cancellationToken);
        if (result is null)
        {
            // Cerrar dcgmi a la fuerza no detiene el diagnóstico en nv-hostengine.
            await StopAsync(cancellationToken);
            throw new IOException("no se pudo ejecutar dcgmi o superó el tiempo previsto; comprueba que DCGM está instalado y nv-hostengine en marcha");
        }

        var where = gpu is null ? "todas las GPU" : $"GPU {gpu}";
        var summary = Parse(result);
        if (summary.Failed.Count > 0)
            return new(false, $"{where}: fallos en: {string.Join(", ", summary.Failed)}{summary.Extra}");
        // Sin ninguna prueba hecha no hay nada que dé la GPU por buena.
        if (summary.Passed == 0 && summary.Warned.Count == 0)
            throw new IOException($"dcgmi no ejecutó ninguna prueba{summary.Extra}");
        return new(true, $"{where}: correcto ({summary.Passed} pruebas){summary.Extra}");
    }

    private Task StopAsync(CancellationToken cancellationToken) =>
        _run(Env, [StopVariable, _dcgmi, "diag"], TimeSpan.FromMinutes(1), cancellationToken);

    private sealed class Summary
    {
        public int Passed { get; set; }

        public List<string> Failed { get; } = [];

        public List<string> Warned { get; } = [];

        public List<string> Skipped { get; } = [];

        public string Extra =>
            (Warned.Count > 0 ? $"; avisos en: {string.Join(", ", Warned)}" : "")
            + (Skipped.Count > 0 ? $"; omitidas: {string.Join(", ", Skipped)}" : "");
    }

    /// <summary>Solo nombres de prueba y su resultado: los avisos de DCGM pueden incluir números de serie.</summary>
    private static Summary Parse(ProcessResult result)
    {
        JsonElement diag;
        try
        {
            using var document = JsonDocument.Parse(result.Output);
            diag = document.RootElement.Clone();
        }
        catch (JsonException)
        {
            throw Invalid(result);
        }

        if (diag.ValueKind != JsonValueKind.Object || !diag.TryGetProperty("DCGM Diagnostic", out diag) || diag.ValueKind != JsonValueKind.Object)
            throw Invalid(result);
        if (diag.TryGetProperty("runtime_error", out var error) && error.ValueKind == JsonValueKind.String)
            throw new IOException($"dcgmi: {Shorten(error.GetString()!)}");
        if (!diag.TryGetProperty("test_categories", out var categories) || categories.ValueKind != JsonValueKind.Array)
            throw Invalid(result);

        var summary = new Summary();
        foreach (var test in categories.EnumerateArray()
                     .Where(c => c.ValueKind == JsonValueKind.Object && c.TryGetProperty("tests", out var t) && t.ValueKind == JsonValueKind.Array)
                     .SelectMany(c => c.GetProperty("tests").EnumerateArray())
                     .Where(t => t.ValueKind == JsonValueKind.Object))
        {
            var name = Shorten(test.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString()! : "sin nombre");
            switch (Status(test))
            {
                case "Fail": summary.Failed.Add(name); break;
                case "Warn": summary.Warned.Add(name); break;
                case "Skip": summary.Skipped.Add(name); break;
                case "Pass": summary.Passed++; break;
            }
        }

        return summary;
    }

    /// <summary>El resumen de la prueba; si no lo hay, el peor resultado de sus GPU.</summary>
    private static string? Status(JsonElement test)
    {
        if (test.TryGetProperty("test_summary", out var summary) && Text(summary, "status") is { } overall)
            return overall;
        if (!test.TryGetProperty("results", out var results) || results.ValueKind != JsonValueKind.Array)
            return null;
        var statuses = results.EnumerateArray().Select(r => Text(r, "status")).ToList();
        return new[] { "Fail", "Warn", "Pass", "Skip" }.FirstOrDefault(statuses.Contains);
    }

    private static string? Text(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static IOException Invalid(ProcessResult result) =>
        new($"dcgmi no devolvió un resultado válido (código {result.ExitCode})");

    private static string Shorten(string text) => text.Length <= 200 ? text : text[..200] + "…";
}
