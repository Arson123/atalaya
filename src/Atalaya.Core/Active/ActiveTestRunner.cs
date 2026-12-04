using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Atalaya.Core.Active;

/// <param name="Passed">False si la prueba encontró fallos.</param>
/// <param name="StartedOffline">La prueba sigue fuera del sistema, por ejemplo tras reiniciar: Atalaya no ve el final.</param>
public sealed record ActiveTestResult(bool Passed, string Detail, bool StartedOffline = false);

/// <summary>La prueba comprobó que no debe empezar, por ejemplo una GPU con trabajos: se registra como rechazada.</summary>
public sealed class ActiveTestRejectedException(string message) : Exception(message);

/// <summary>Prueba activa del catálogo. Nunca puede modificar datos (RF-ACT-05).</summary>
/// <param name="Cancel">Detiene la prueba también en el hardware, por ejemplo un autotest SMART.</param>
/// <param name="Estimate">Duración real según el equipo, si se puede saber; si no, se usa EstimatedDuration.</param>
/// <param name="ManualOnly">Nunca se ejecuta programada.</param>
public sealed record ActiveTestDefinition(
    string Id,
    string Description,
    TimeSpan EstimatedDuration,
    string Impact,
    string Risk,
    bool ModifiesData,
    Func<string?, CancellationToken, Task<ActiveTestResult>> Run,
    Func<string?, CancellationToken, Task> Cancel,
    Func<string?, CancellationToken, Task<TimeSpan?>>? Estimate = null,
    bool ManualOnly = false)
{
    public async Task<TimeSpan> EstimateAsync(string? target, CancellationToken cancellationToken) =>
        Estimate is null ? EstimatedDuration : await Estimate(target, cancellationToken) ?? EstimatedDuration;
}

/// <param name="RequestedBy">Cuenta del sistema que la pidió, o «programada».</param>
public sealed record ActiveTestRequest(string TestId, string? Target, string RequestedBy, bool Scheduled);

public enum ActiveTestOutcome
{
    Passed,
    Failed,
    Cancelled,
    Skipped,
    Rejected,
    Error,
    StartedOffline,
}

/// <summary>Registro de cada petición (RF-ACT-08). No guarda más datos personales que la cuenta.</summary>
public sealed record ActiveTestRecord(
    string Test,
    string? Target,
    string RequestedBy,
    bool Scheduled,
    DateTimeOffset Requested,
    DateTimeOffset? Started,
    DateTimeOffset? Finished,
    double? DurationSeconds,
    ActiveTestOutcome Outcome,
    string Detail);

/// <summary>Terminal del administrador: muestra la información y pide la confirmación.</summary>
public interface IActiveTestConsole
{
    bool IsInteractive { get; }

    void Show(string text);

    bool Confirm(string question);
}

/// <summary>Catálogo de pruebas activas común a Windows y Linux.</summary>
public static class ActiveTestCatalog
{
    /// <param name="detectSata">Solo en Linux: ver <see cref="SmartctlRunner.ReadArguments"/>.</param>
    public static IReadOnlyList<ActiveTestDefinition> Create(string smartctlPath, bool detectSata = false) =>
        new SmartSelfTest(SmartSelfTest.Runner(smartctlPath), detectSata).Definitions;
}

/// <summary>
/// Ejecuta una prueba activa solo si está activada, permitida y autorizada (CA-11): a mano, con confirmación; o
/// programada, dentro de la ventana. Una sola a la vez, y se puede cancelar. Ningún servicio recibe órdenes.
/// </summary>
public static class ActiveTestRunner
{
    public static async Task<ActiveTestRecord> RunAsync(
        ActiveTestRequest request,
        IReadOnlyList<ActiveTestDefinition> catalog,
        ActiveTestSettings? settings,
        Func<DateTimeOffset> clock,
        TimeZoneInfo zone,
        IActiveTestConsole console,
        string lockPath,
        CancellationToken cancellationToken)
    {
        var requested = clock();
        ActiveTestRecord Finish(ActiveTestOutcome outcome, string detail, DateTimeOffset? started = null)
        {
            var finished = started is null ? (DateTimeOffset?)null : clock();
            return new(
                request.TestId, request.Target, request.RequestedBy, request.Scheduled, requested, started, finished,
                finished - started is { } duration ? Math.Round(duration.TotalSeconds, 1) : null, outcome, detail);
        }

        if (catalog.FirstOrDefault(t => t.Id == request.TestId) is not { } test)
            return Finish(ActiveTestOutcome.Rejected, "la prueba no existe");
        if (settings is not { Enabled: true })
            return Finish(ActiveTestOutcome.Rejected, "las pruebas activas están desactivadas (activeTests.enabled)");
        if (!settings.Allows(test.Id))
            return Finish(ActiveTestOutcome.Rejected, "la prueba no está permitida (activeTests.allowed)");
        if (test.ModifiesData)
            return Finish(ActiveTestOutcome.Rejected, "la prueba modificaría datos y nunca se ejecuta (RF-ACT-05)");
        if (request.Scheduled && test.ManualOnly)
            return Finish(ActiveTestOutcome.Rejected, "esta prueba solo se puede pedir a mano");

        var inWindow = settings.MaintenanceWindow?.Contains(TimeZoneInfo.ConvertTime(requested, zone).DateTime) == true;
        if (request.Scheduled)
        {
            if (!inWindow)
                return Finish(ActiveTestOutcome.Skipped, "programada fuera de la ventana de mantenimiento");
        }
        else
        {
            if (!console.IsInteractive)
                return Finish(ActiveTestOutcome.Rejected, "sin terminal para confirmar; usa --scheduled desde el programador");

            var estimate = await test.EstimateAsync(request.Target, cancellationToken);
            console.Show(
                $"{test.Description}\nDestino: {request.Target ?? "todo el equipo"}\nDuración estimada: {Duration(estimate)}\n"
                + $"Impacto: {test.Impact}\nRiesgo: {test.Risk}\nSe puede cancelar con Ctrl+C.");
            if (!inWindow)
                console.Show("Aviso: estás fuera de la ventana de mantenimiento.");
            if (!console.Confirm("¿Ejecutar la prueba? Escribe «sí» para continuar"))
                return Finish(ActiveTestOutcome.Rejected, "no se confirmó");
        }

        FileStream? exclusive;
        try
        {
            // El sistema libera el bloqueo aunque el proceso termine de golpe.
            exclusive = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException)
        {
            return Finish(ActiveTestOutcome.Rejected, "hay otra prueba en curso");
        }

        using (exclusive)
        {
            var started = clock();
            try
            {
                var result = await test.Run(request.Target, cancellationToken);
                var outcome = result.StartedOffline ? ActiveTestOutcome.StartedOffline
                    : result.Passed ? ActiveTestOutcome.Passed
                    : ActiveTestOutcome.Failed;
                return Finish(outcome, result.Detail, started);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                await test.Cancel(request.Target, CancellationToken.None);
                return Finish(ActiveTestOutcome.Cancelled, "cancelada por el administrador", started);
            }
            catch (ActiveTestRejectedException e)
            {
                return Finish(ActiveTestOutcome.Rejected, e.Message, started);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                return Finish(ActiveTestOutcome.Error, e.Message, started);
            }
        }
    }

    private static string Duration(TimeSpan duration) =>
        duration.TotalMinutes < 120
            ? $"{Math.Ceiling(duration.TotalMinutes).ToString(CultureInfo.InvariantCulture)} minutos"
            : $"{Math.Ceiling(duration.TotalHours).ToString(CultureInfo.InvariantCulture)} horas";
}

/// <summary>Registro de las pruebas activas en JSON Lines (RF-ACT-08).</summary>
public static class ActiveTestLog
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter() },
    };

    public static void Append(string path, ActiveTestRecord record) =>
        File.AppendAllText(path, JsonSerializer.Serialize(record, Options) + "\n");

    /// <summary>Lista vacía si el registro aún no existe; null si no se puede leer o tiene líneas dañadas.</summary>
    public static IReadOnlyList<ActiveTestRecord>? Read(string path)
    {
        try
        {
            return File.Exists(path)
                ?
                [
                    .. File.ReadLines(path).Where(l => l.Length > 0).Select(l =>
                        JsonSerializer.Deserialize<ActiveTestRecord>(l, Options) ?? throw new JsonException()),
                ]
                : [];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }
}
