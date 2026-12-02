namespace Atalaya.Core;

/// <summary>Resultado de una prueba de memoria que un administrador registra a mano, por ejemplo en Linux.</summary>
public static class ManualMemoryTest
{
    public const string Source = "registro manual";

    /// <summary>Devuelve false y no guarda nada si la fecha es futura o el resultado no es limpio ni con errores.</summary>
    public static bool Register(
        HistoryStore history, DateTimeOffset time, MemoryTestOutcome outcome, DateTimeOffset now)
    {
        if (time > now || outcome is not (MemoryTestOutcome.Passed or MemoryTestOutcome.Failed))
            return false;

        // Se guarda igual que las pruebas de Windows, para aplicar las mismas reglas.
        history.SaveEvents(HistoryStore.MemoryTestSource, [new(time, (int)outcome)]);
        return true;
    }
}
