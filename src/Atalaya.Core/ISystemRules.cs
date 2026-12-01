namespace Atalaya.Core;

/// <summary>Lecturas propias de cada sistema. Los sensores se muestran después de los componentes comunes.</summary>
public sealed record SystemReadings(IReadOnlyList<Reading> MemoryAndCpu, IReadOnlyList<Reading> Sensors);

/// <summary>Lectores y reglas de RAM, CPU y sensores, que son distintos en cada sistema.</summary>
public interface ISystemRules
{
    /// <summary>
    /// Inicia todos sus lectores a la vez y, cuando terminan, devuelve la función que aplica las reglas. Solo esa
    /// función puede usar el historial, porque los lectores se ejecutan a la vez que los comunes.
    /// </summary>
    Task<Func<DateTimeOffset, SystemReadings>> ReadAsync(PluginReader plugins, CancellationToken cancellationToken);
}
