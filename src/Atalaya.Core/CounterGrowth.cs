namespace Atalaya.Core;

public sealed record CounterSample
{
    public CounterSample(DateTimeOffset time, decimal value)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(value);
        Time = time;
        Value = value;
    }

    public DateTimeOffset Time { get; }

    public decimal Value { get; }
}

public static class CounterGrowth
{
    /// <summary>Crecimiento detectado desde <paramref name="from"/>, o null si aún no se puede saber.</summary>
    public static decimal? Since(IEnumerable<CounterSample> samples, DateTimeOffset from)
    {
        var ordered = samples.OrderBy(s => s.Time).ToList();
        decimal growth = 0;
        var lastPairIsComparable = false;

        foreach (var (previous, current) in ordered.Zip(ordered.Skip(1)))
        {
            if (current.Time < from)
                continue;

            // Si el contador baja, se reinició: la lectura actual es la nueva referencia.
            lastPairIsComparable = current.Value >= previous.Value;
            if (lastPairIsComparable)
                growth += current.Value - previous.Value;
        }

        return growth > 0 || lastPairIsComparable ? growth : null;
    }
}
