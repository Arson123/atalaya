using Atalaya.Core;

namespace Atalaya.Tests;

public sealed class HistoryStoreTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 11, 29, 12, 0, 0, TimeSpan.Zero);
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"atalaya-{Guid.NewGuid():N}.db");

    public void Dispose() => File.Delete(_path);

    private static CounterSample Sample(int daysAgo, decimal value) => new(Now.AddDays(-daysAgo), value);

    [Fact]
    public void Samples_SurviveRestartInOrderAndKeepPrecision()
    {
        var older = Sample(1, 79_228_162_514_264_337_593_543_950_334m);
        var newer = Sample(0, decimal.MaxValue);

        using (var store = new HistoryStore(_path))
        {
            store.Add("disco-1", "ata.197.raw", newer);
            store.Add("disco-1", "ata.197.raw", older);
        }

        using var reopened = new HistoryStore(_path);
        Assert.Equal([older, newer], reopened.Read("disco-1", "ata.197.raw"));
    }

    [Fact]
    public void Samples_AreSeparatedByComponentAndMetric()
    {
        using var store = new HistoryStore(_path);
        store.Add("disco-1", "ata.197.raw", Sample(0, 1));
        store.Add("disco-2", "ata.197.raw", Sample(0, 2));
        store.Add("disco-1", "ata.198.raw", Sample(0, 3));

        Assert.Equal([Sample(0, 1)], store.Read("disco-1", "ata.197.raw"));
        Assert.Empty(store.Read("disco-3", "ata.197.raw"));
    }

    [Fact]
    public void SameInstant_ReplacesValue()
    {
        using var store = new HistoryStore(_path);
        store.Add("disco-1", "ata.197.raw", Sample(0, 1));
        store.Add("disco-1", "ata.197.raw", Sample(0, 2));

        Assert.Equal([Sample(0, 2)], store.Read("disco-1", "ata.197.raw"));
    }

    [Fact]
    public void Rotation_KeepsLatestReferenceOfEachCounter()
    {
        using var store = new HistoryStore(_path);
        store.Add("activo", "m", Sample(120, 1));
        store.Add("activo", "m", Sample(10, 2));
        store.Add("apagado", "m", Sample(150, 3));
        store.Add("apagado", "m", Sample(100, 4));

        Assert.Equal(2, store.DeleteBefore(Now.AddDays(-90)));
        Assert.Equal([Sample(10, 2)], store.Read("activo", "m"));
        Assert.Equal([Sample(100, 4)], store.Read("apagado", "m"));
    }

    [Theory]
    [InlineData("", "m")]
    [InlineData(" ", "m")]
    [InlineData("disco", "")]
    public void MissingIdentity_IsRejected(string componentId, string metric)
    {
        using var store = new HistoryStore(_path);
        Assert.Throws<ArgumentException>(() => store.Add(componentId, metric, Sample(0, 1)));
    }

    [Fact]
    public void Identifiers_AreNeverExecutedAsSql()
    {
        const string hostile = "x'); DROP TABLE counter_samples; --";
        using var store = new HistoryStore(_path);
        store.Add(hostile, "m", Sample(0, 1));

        Assert.Equal([Sample(0, 1)], store.Read(hostile, "m"));
    }
}
