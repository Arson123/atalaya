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
        string[] arguments, ActiveTestSettings? settings, string account, string logPath, string lockPath,
        Action<string>? onLogWritten = null)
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
                ActiveTestCatalog.All, settings, () => DateTimeOffset.Now, TimeZoneInfo.Local, new TerminalConsole(),
                lockPath, cancel.Token);
            ActiveTestLog.Append(logPath, record);
            onLogWritten?.Invoke(logPath);
            Console.WriteLine($"Resultado: {Text(record.Outcome)}. {record.Detail}");
            return record.Outcome is ActiveTestOutcome.Passed or ActiveTestOutcome.Skipped ? 0 : 1;
        }
        finally
        {
            Console.CancelKeyPress -= onCtrlC;
        }
    }

    /// <summary>Detiene una prueba que sigue en el hardware, por ejemplo un autotest SMART, y lo registra.</summary>
    public static async Task<int> CancelAsync(string[] arguments, string account, string logPath, Action<string>? onLogWritten = null)
    {
        if (arguments.Length is < 1 or > 2)
            return Usage();
        if (ActiveTestCatalog.All.FirstOrDefault(t => t.Id == arguments[0]) is not { } test)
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

    private static string Text(ActiveTestOutcome outcome) => outcome switch
    {
        ActiveTestOutcome.Passed => "correcta",
        ActiveTestOutcome.Failed => "con fallos",
        ActiveTestOutcome.Cancelled => "cancelada",
        ActiveTestOutcome.Skipped => "omitida",
        ActiveTestOutcome.Rejected => "rechazada",
        _ => "error",
    };

    private static int Usage()
    {
        Console.Error.WriteLine("Usa: --run-test <prueba> [destino] [--scheduled] o --cancel-test <prueba> [destino]");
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
