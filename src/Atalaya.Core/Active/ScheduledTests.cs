namespace Atalaya.Core.Active;

/// <summary>
/// Autotests SMART programados (HU-039): el largo cada 30 días y el corto cada 7, solo dentro de la ventana de
/// mantenimiento y con el equipo conectado a la corriente. El sistema lo lanza cada hora; casi siempre no hace nada.
/// </summary>
public static class ScheduledTests
{
    public static readonly TimeSpan ShortEvery = TimeSpan.FromDays(7);
    public static readonly TimeSpan LongEvery = TimeSpan.FromDays(30);

    /// <param name="history">Registro de pruebas; null si no se pudo leer, y entonces se considera que toca.</param>
    /// <param name="onAcPower">False solo si el equipo funciona con batería; null si no se sabe.</param>
    /// <returns>Null si no toca nada: no se escribe en el registro, que si no crecería cada hora.</returns>
    public static async Task<ActiveTestRecord?> RunAsync(
        IReadOnlyList<ActiveTestDefinition> catalog,
        ActiveTestSettings? settings,
        IReadOnlyList<ActiveTestRecord>? history,
        bool? onAcPower,
        Func<DateTimeOffset> clock,
        TimeZoneInfo zone,
        string lockPath,
        CancellationToken cancellationToken)
    {
        var now = clock();
        var local = TimeZoneInfo.ConvertTime(now, zone).DateTime;
        if (settings is not { Enabled: true, MaintenanceWindow: { } window } || window.EndOf(local) is not { } end
            || onAcPower == false || Due(catalog, settings, history, now) is not { } test)
        {
            return null;
        }

        var request = new ActiveTestRequest(test.Id, null, "programada", Scheduled: true);
        var estimate = await test.EstimateAsync(null, cancellationToken);
        var left = end - local;
        if (estimate > left)
        {
            return new(
                test.Id, null, request.RequestedBy, true, now, null, null, null, ActiveTestOutcome.Skipped,
                $"no cabe en la ventana: dura unos {Minutes(estimate)} minutos y quedan {Minutes(left)}");
        }

        // Al acabar la ventana, la prueba se cancela y se detiene también en el disco.
        using var windowEnd = new CancellationTokenSource(left);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, windowEnd.Token);
        var record = await ActiveTestRunner.RunAsync(
            request, catalog, settings, clock, zone, NoConsole.Instance, lockPath, linked.Token);
        return record.Outcome == ActiveTestOutcome.Cancelled && windowEnd.IsCancellationRequested
            ? record with { Detail = "cancelada: terminó la ventana de mantenimiento" }
            : record;
    }

    /// <summary>El largo tiene prioridad, e incluye al corto. Solo cuenta un intento que terminó con resultado.</summary>
    private static ActiveTestDefinition? Due(
        IReadOnlyList<ActiveTestDefinition> catalog, ActiveTestSettings settings, IReadOnlyList<ActiveTestRecord>? history,
        DateTimeOffset now)
    {
        bool IsDue(TimeSpan every, params string[] ids) =>
            history?
                .Where(r => ids.Contains(r.Test)
                    && r.Outcome is ActiveTestOutcome.Passed or ActiveTestOutcome.Failed or ActiveTestOutcome.Error)
                .Select(r => (DateTimeOffset?)(r.Started ?? r.Requested))
                .Max() is not { } last
            || now - last >= every;

        ActiveTestDefinition? Find(string id) => settings.Allows(id) ? catalog.FirstOrDefault(t => t.Id == id) : null;

        return (IsDue(LongEvery, SmartSelfTest.LongId) ? Find(SmartSelfTest.LongId) : null)
            ?? (IsDue(ShortEvery, SmartSelfTest.ShortId, SmartSelfTest.LongId) ? Find(SmartSelfTest.ShortId) : null);
    }

    private static int Minutes(TimeSpan time) => (int)Math.Ceiling(time.TotalMinutes);

    /// <summary>Las programadas nunca preguntan: el ejecutor no usa la terminal con --scheduled.</summary>
    private sealed class NoConsole : IActiveTestConsole
    {
        public static readonly NoConsole Instance = new();

        public bool IsInteractive => false;

        public void Show(string text)
        {
        }

        public bool Confirm(string question) => false;
    }
}
