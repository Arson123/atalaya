using System.Globalization;

namespace Atalaya.Core;

/// <summary>Datos de un adaptador físico. Null significa que el dato no se pudo leer, salvo en CrcErrors.</summary>
/// <param name="CrcErrors">Null si la fuente no ofrece este contador.</param>
public sealed record NetworkAdapterInput(
    string? Id,
    bool IsEthernet,
    bool? Connected,
    decimal? LinkMbps,
    bool? FullDuplex,
    decimal? ReceiveErrors,
    decimal? SendErrors,
    decimal? ReceiveDiscards,
    decimal? SendDiscards,
    decimal? CrcErrors);

public sealed class NetworkEvaluator
{
    internal static readonly string[] RequiredMetrics = ["network.crc.growth", "network.speed_deficit_mbps"];

    private const string MaxSpeedMetric = "network.max_mbps";
    private const string CrcMetric = "network.crc";

    private readonly ReadingContext _context;
    private readonly AtalayaConfig _config;
    private readonly HistoryStore _history;
    private readonly List<Reading> _readings = [];

    private NetworkEvaluator(ReadingContext context, AtalayaConfig config, HistoryStore history)
    {
        _context = context;
        _config = config;
        _history = history;
    }

    /// <param name="adapters">Null si falló la lectura; vacío si no hay adaptadores físicos.</param>
    public static IReadOnlyList<Reading> Evaluate(
        IReadOnlyList<NetworkAdapterInput>? adapters,
        DateTimeOffset now,
        string collectorVersion,
        AtalayaConfig config,
        HistoryStore history,
        string source = "NetAdapter")
    {
        if (adapters is null)
            return [Reading.Unknown(Context(null), "network.read", UnknownReason.ReadFailed)];

        var readings = new List<Reading>();
        foreach (var adapter in adapters)
        {
            var evaluator = new NetworkEvaluator(Context(adapter.Id), config, history);
            evaluator.Evaluate(adapter);
            readings.AddRange(evaluator._readings);
        }

        return readings;

        ReadingContext Context(string? id) => new("network", id, null, source, now, collectorVersion);
    }

    private void Evaluate(NetworkAdapterInput adapter)
    {
        AddInformation("network.connected", ToNumber(adapter.Connected));
        // Un cable desconectado no es un fallo; si no se sabe, ya salió en Unknown.
        if (adapter.Connected != true)
            return;

        EvaluateSpeed(adapter);
        AddInformation("network.full_duplex", ToNumber(adapter.FullDuplex));
        AddInformation("network.receive_errors", adapter.ReceiveErrors);
        AddInformation("network.send_errors", adapter.SendErrors);
        AddInformation("network.receive_discards", adapter.ReceiveDiscards);
        AddInformation("network.send_discards", adapter.SendDiscards);
        EvaluateCrc(adapter.CrcErrors);
    }

    private void EvaluateSpeed(NetworkAdapterInput adapter)
    {
        const string linkMetric = "network.link_mbps";
        const string deficitMetric = "network.speed_deficit_mbps";

        if (adapter.LinkMbps is not { } speed || speed <= 0)
        {
            AddUnknown(adapter.IsEthernet ? deficitMetric : linkMetric);
            return;
        }

        _readings.Add(Reading.Information(_context, linkMetric, speed, "Mbps"));
        // La velocidad de la wifi cambia con la señal, así que solo es informativa.
        if (!adapter.IsEthernet)
            return;

        if (_context.StableId is not { } id)
        {
            AddUnknown(deficitMetric);
            return;
        }

        var expected = _config.ExpectedLinkMbps.TryGetValue(id, out var configured)
            ? configured
            : HighestSpeed(id, speed);
        var detail = string.Create(
            CultureInfo.InvariantCulture,
            $"esperada: {expected:G29} Mbps; negociada: {speed:G29} Mbps; revisa el cable, el transceptor o el puerto");
        _readings.Add(Reading.Measured(
            _context, deficitMetric, Math.Max(0, expected - speed), "Mbps", null, _config.ThresholdFor(deficitMetric), detail));
    }

    private decimal HighestSpeed(string id, decimal current)
    {
        // Solo se guardan los máximos: la limpieza conserva el último, así que la referencia no caduca.
        var samples = _history.Read(id, MaxSpeedMetric);
        if (samples.Count > 0 && samples[^1].Value >= current)
            return samples[^1].Value;

        _history.Add(id, MaxSpeedMetric, new CounterSample(_context.Timestamp, current));
        return current;
    }

    private void EvaluateCrc(decimal? value)
    {
        const string growthMetric = "network.crc.growth";
        if (value is not { } errors)
        {
            var wasSeen = _context.StableId is { } seenId && _history.Read(seenId, CrcMetric).Count > 0;
            AddUnknown(growthMetric, wasSeen ? UnknownReason.ReadFailed : UnknownReason.NotSupported);
            return;
        }

        if (errors < 0)
        {
            AddUnknown(growthMetric);
            return;
        }

        if (_context.StableId is { } id)
            _history.Add(id, CrcMetric, new CounterSample(_context.Timestamp, errors));
        _readings.Add(GrowthReading.Create(
            _context, CrcMetric, growthMetric, _config, _history,
            "posible problema en el cable, el transceptor o el puerto"));
    }

    private static decimal? ToNumber(bool? value) => value is { } known ? (known ? 1 : 0) : null;

    private void AddInformation(string metric, decimal? value)
    {
        if (value is { } known and >= 0)
            _readings.Add(Reading.Information(_context, metric, known, null));
        else
            AddUnknown(metric);
    }

    private void AddUnknown(string metric, UnknownReason reason = UnknownReason.ReadFailed) =>
        _readings.Add(Reading.Unknown(_context, metric, reason));
}
