namespace Atalaya.Core.Active;

/// <summary>
/// Comandos --run-test y --cancel-test, iguales en Windows y Linux. La prueba la ejecuta el propio comando, con los
/// permisos del administrador: ningún servicio recibe órdenes y el canal de la app sigue siendo de solo lectura.
/// </summary>
public static class ActiveTestCommand
{
    /// <param name="arguments">Lo que sigue a --run-test: prueba, destino opcional y --scheduled opcional.</param>
    /// <param name="account">Cuenta del administrador que lo lanza.</param>
    public static async Task<int> RunAsync(
        string[] arguments, IReadOnlyList<ActiveTestDefinition> catalog, ActiveTestSettings? settings, string account,
        string logPath, string lockPath, Action<string>? onLogWritten = null)
    {
        var scheduled = arguments.Contains("--scheduled");
        var rest = arguments.Where(a => a != "--scheduled").ToArray();
        if (rest.Length is < 1 or > 2)
            return Usage();

        using var cancel = new CancellationTokenSource();
        ConsoleCancelEventHandler onCtrlC = (_, e) =>
        {
            // Se cancela la prueba y se detiene también en el hardware, en lugar de cerrar el programa.
            e.Cancel = true;
            cancel.Cancel();
        };
        Console.CancelKeyPress += onCtrlC;
        try
        {
            var record = await ActiveTestRunner.RunAsync(
                new ActiveTestRequest(rest[0], rest.ElementAtOrDefault(1), scheduled ? "programada" : account, scheduled),
                catalog, settings, () => DateTimeOffset.Now, TimeZoneInfo.Local, new TerminalConsole(),
                lockPath, cancel.Token);
            ActiveTestLog.Append(logPath, record);
            onLogWritten?.Invoke(logPath);
            Console.WriteLine($"Resultado: {Text(record.Outcome)}. {record.Detail}");
            return record.Outcome is ActiveTestOutcome.Passed or ActiveTestOutcome.Skipped or ActiveTestOutcome.StartedOffline ? 0 : 1;
        }
        finally
        {
            Console.CancelKeyPress -= onCtrlC;
        }
    }

    /// <summary>Detiene una prueba que sigue en el hardware, por ejemplo un autotest SMART, y lo registra.</summary>
    public static async Task<int> CancelAsync(
        string[] arguments, IReadOnlyList<ActiveTestDefinition> catalog, string account, string logPath,
        Action<string>? onLogWritten = null)
    {
        if (arguments.Length is < 1 or > 2)
            return Usage();
        if (catalog.FirstOrDefault(t => t.Id == arguments[0]) is not { } test)
        {
            Console.Error.WriteLine("La prueba no existe.");
            return 1;
        }

        var now = DateTimeOffset.Now;
        await test.Cancel(arguments.ElementAtOrDefault(1), CancellationToken.None);
        ActiveTestLog.Append(logPath, new(
            test.Id, arguments.ElementAtOrDefault(1), account, false, now, null, null, null, ActiveTestOutcome.Cancelled,
            "cancelada con --cancel-test"));
        onLogWritten?.Invoke(logPath);
        Console.WriteLine("Prueba cancelada.");
        return 0;
    }

    /// <summary>
    /// --run-scheduled-tests: lo lanza el sistema cada hora (temporizador de systemd o Programador de tareas). Solo
    /// escribe en el registro si inicia, omite o termina una prueba.
    /// </summary>
    /// <param name="onAcPower">False solo si el equipo funciona con batería; null si no se sabe.</param>
    public static async Task<int> RunScheduledAsync(
        IReadOnlyList<ActiveTestDefinition> catalog, ActiveTestSettings? settings, bool? onAcPower, string logPath,
        string lockPath, Action<string>? onLogWritten = null)
    {
        if (settings is not { Enabled: true })
            return 0;

        using var stop = new CancellationTokenSource();
        // Al detener el programa (systemd, un apagado o Ctrl+C) se detiene también el autotest en el disco.
        void OnStop(System.Runtime.InteropServices.PosixSignalContext context)
        {
            context.Cancel = true;
            stop.Cancel();
        }

        using var onTerm = System.Runtime.InteropServices.PosixSignalRegistration.Create(
            System.Runtime.InteropServices.PosixSignal.SIGTERM, OnStop);
        using var onInt = System.Runtime.InteropServices.PosixSignalRegistration.Create(
            System.Runtime.InteropServices.PosixSignal.SIGINT, OnStop);
        var record = await ScheduledTests.RunAsync(
            catalog, settings, ActiveTestLog.Read(logPath), onAcPower, () => DateTimeOffset.Now, TimeZoneInfo.Local,
            lockPath, stop.Token);
        if (record is null)
            return 0;

        ActiveTestLog.Append(logPath, record);
        onLogWritten?.Invoke(logPath);
        Console.WriteLine($"{record.Test}: {Text(record.Outcome)}. {record.Detail}");
        return record.Outcome is ActiveTestOutcome.Error ? 1 : 0;
    }

    /// <summary>--offline-diagnostic memory [--case texto]: solo con síntomas o un caso de soporte (HU-041).</summary>
    /// <param name="memory">El diagnóstico de cada sistema; no está en el catálogo de --run-test.</param>
    public static async Task<int> OfflineDiagnosticAsync(
        string[] arguments, ActiveTestDefinition memory, ActiveTestSettings? settings,
        Func<Task<MachineSnapshot?>> readSnapshot, string account, string logPath, string lockPath,
        Action<string>? onLogWritten = null)
    {
        var scheduled = arguments.Contains("--scheduled");
        var rest = arguments.Where(a => a != "--scheduled").ToArray();
        if (rest is not (["memory"] or ["memory", "--case", _]))
            return Usage();
        var supportCase = rest.ElementAtOrDefault(2);
        if (supportCase is not null && !OfflineDiagnostic.IsValidCase(supportCase))
        {
            Console.Error.WriteLine("El caso de soporte debe tener entre 1 y 64 caracteres, sin saltos de línea ni otros controles.");
            return 2;
        }

        var record = await OfflineDiagnostic.RunAsync(
            supportCase, scheduled, await readSnapshot(), memory, settings, account, () => DateTimeOffset.Now,
            TimeZoneInfo.Local, new TerminalConsole(), lockPath, CancellationToken.None);
        ActiveTestLog.Append(logPath, record);
        onLogWritten?.Invoke(logPath);
        Console.WriteLine($"Resultado: {Text(record.Outcome)}. {record.Detail}");
        return record.Outcome == ActiveTestOutcome.StartedOffline ? 0 : 1;
    }

    private static string Text(ActiveTestOutcome outcome) => outcome switch
    {
        ActiveTestOutcome.Passed => "correcta",
        ActiveTestOutcome.Failed => "con fallos",
        ActiveTestOutcome.Cancelled => "cancelada",
        ActiveTestOutcome.Skipped => "omitida",
        ActiveTestOutcome.Rejected => "rechazada",
        ActiveTestOutcome.StartedOffline => "iniciada fuera del sistema",
        _ => "error",
    };

    private static int Usage()
    {
        Console.Error.WriteLine(
            "Usa: --run-test <prueba> [destino] [--scheduled], --cancel-test <prueba> [destino] "
            + "o --offline-diagnostic memory [--case <texto>]");
        return 2;
    }

    private sealed class TerminalConsole : IActiveTestConsole
    {
        public bool IsInteractive => !Console.IsInputRedirected;

        public void Show(string text) => Console.WriteLine(text);

        public bool Confirm(string question)
        {
            Console.Write($"{question}: ");
            return Console.ReadLine()?.Trim().ToLowerInvariant() is "sí" or "si";
        }
    }
}
