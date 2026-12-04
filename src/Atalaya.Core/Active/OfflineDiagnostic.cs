namespace Atalaya.Core.Active;

/// <summary>
/// Diagnóstico de la memoria fuera del sistema operativo (HU-041, RF-ACT-07). Solo se inicia con síntomas o con un
/// caso de soporte abierto, con la autorización de las pruebas activas y siempre a mano. Atalaya no ve el final: el
/// resultado llega por el lector del diagnóstico de Windows o, en Linux, con --memory-test.
/// </summary>
public static class OfflineDiagnostic
{
    public const string MemoryId = "memory.offline";

    /// <summary>Datos más antiguos no confirman que los síntomas sigan ahí. Es el mismo límite que la app.</summary>
    public static readonly TimeSpan MaxAge = TimeSpan.FromMinutes(3);

    public const string LinuxInstructions =
        "Reinicia el equipo y elige Memtest86+ en el menú de arranque (paquete memtest86+; en Ubuntu, el menú aparece "
        + "si mantienes Mayús o pulsas Esc al arrancar). Al terminar, registra el resultado con: "
        + "sudo atalaya --memory-test passed|failed AAAA-MM-DD";

    private const int MaxCaseLength = 64;

    // Errores graves de la CPU que también pueden venir de la RAM.
    private static readonly string[] CpuSymptoms = ["whea.18.count", "cpu.mce.uncorrected"];

    /// <param name="start">Inicia el diagnóstico y devuelve qué hacer a continuación.</param>
    public static ActiveTestDefinition Memory(TimeSpan duration, Func<CancellationToken, Task<string>> start) =>
        new(
            MemoryId,
            "Diagnóstico de la RAM fuera del sistema operativo.",
            duration,
            "El equipo se reinicia y no se puede usar mientras dura.",
            "Bajo: solo prueba la RAM, no escribe en los discos. Guarda tu trabajo antes de reiniciar.",
            ModifiesData: false,
            async (_, ct) => new ActiveTestResult(true, await start(ct), StartedOffline: true),
            // Una vez iniciado fuera del sistema, Atalaya ya no puede detenerlo.
            (_, _) => Task.CompletedTask,
            ManualOnly: true);

    /// <summary>
    /// Datos de RAM en Warning o Critical, y errores graves de la CPU. Null si no hay datos recientes del servicio.
    /// </summary>
    public static IReadOnlyList<string>? FindSymptoms(MachineSnapshot? snapshot, DateTimeOffset now)
    {
        if (snapshot is null || now - snapshot.Timestamp > MaxAge)
            return null;

        return
        [
            .. snapshot.Components
                .SelectMany(c => c.Readings.Select(r => (Component: c.Name, Reading: r)))
                .Where(x => x.Reading.Status is HealthStatus.Warning or HealthStatus.Critical
                    && (x.Component == "memory" || (x.Component == "cpu" && CpuSymptoms.Contains(x.Reading.Metric))))
                .Select(x => $"{x.Reading.Metric} ({x.Reading.Status})")
                .Distinct(),
        ];
    }

    /// <summary>El caso de soporte: texto corto e imprimible, porque se guarda en el registro.</summary>
    public static bool IsValidCase(string text) =>
        text.Length <= MaxCaseLength && !string.IsNullOrWhiteSpace(text) && !text.Any(char.IsControl);

    public static async Task<ActiveTestRecord> RunAsync(
        string? supportCase,
        bool scheduled,
        MachineSnapshot? snapshot,
        ActiveTestDefinition memory,
        ActiveTestSettings? settings,
        string account,
        Func<DateTimeOffset> clock,
        TimeZoneInfo zone,
        IActiveTestConsole console,
        string lockPath,
        CancellationToken cancellationToken)
    {
        var request = new ActiveTestRequest(MemoryId, null, scheduled ? "programada" : account, scheduled);
        var symptoms = FindSymptoms(snapshot, clock());
        string? missing = (supportCase, symptoms) switch
        {
            (null, null) => "no se pudieron confirmar los síntomas porque el servicio no responde; si hay un caso de "
                + "soporte abierto, indícalo con --case",
            (null, { Count: 0 }) => "no hay síntomas de RAM ni de CPU y no se indicó un caso de soporte (--case)",
            _ => null,
        };
        if (missing is not null)
        {
            var now = clock();
            return new(MemoryId, null, request.RequestedBy, scheduled, now, null, null, null, ActiveTestOutcome.Rejected, missing);
        }

        var reasons = new List<string>();
        if (symptoms is { Count: > 0 })
            reasons.Add($"síntomas: {string.Join(", ", symptoms)}");
        if (supportCase is not null)
            reasons.Add($"caso de soporte: {supportCase}");
        var record = await ActiveTestRunner.RunAsync(
            request, [memory], settings, clock, zone, console, lockPath, cancellationToken);
        return record with { Detail = $"{record.Detail} ({string.Join("; ", reasons)})" };
    }
}
