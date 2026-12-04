using System.Text.Json.Nodes;
using Atalaya.Core;
using Atalaya.Windows;

namespace Atalaya.Tests;

public sealed class NetworkAndBatteryTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 6, 30, 12, 0, 0, TimeSpan.Zero);
    private static readonly string DefaultJson = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "atalaya.json"));
    private static readonly AtalayaConfig Config = AtalayaConfig.Parse(DefaultJson);

    private static readonly NetworkAdapterInput Ethernet = new(
        Id: "{ADAPTADOR-PRUEBA}", IsEthernet: true, Connected: true, LinkMbps: 1000, FullDuplex: true,
        ReceiveErrors: 1, SendErrors: 2, ReceiveDiscards: 3, SendDiscards: 4, CrcErrors: null);

    private readonly string _path = Path.Combine(Path.GetTempPath(), $"atalaya-{Guid.NewGuid():N}.db");
    private readonly HistoryStore _history;

    public NetworkAndBatteryTests() => _history = new HistoryStore(_path);

    public void Dispose()
    {
        _history.Dispose();
        File.Delete(_path);
    }

    private Dictionary<string, Reading> Network(NetworkAdapterInput adapter, double days = 0, AtalayaConfig? config = null) =>
        NetworkEvaluator.Evaluate([adapter], Now.AddDays(days), "0.1.0", config ?? Config, _history)
            .ToDictionary(r => r.Metric);

    private static Dictionary<string, Reading> Battery(decimal? design, decimal? full, decimal? cycles = 10) =>
        BatteryEvaluator.Evaluate([new("BATERIA-PRUEBA", design, full, cycles)], Now, "0.1.0", Config)
            .ToDictionary(r => r.Metric);

    private static void AssertUnknown(UnknownReason reason, Reading reading) =>
        Assert.Equal(new Indicator(HealthStatus.Unknown, reason), reading.Indicator);

    [Fact]
    public void CA01_UnreadableSources_AreUnknown_ButAbsentComponentsHaveNoReadings()
    {
        AssertUnknown(
            UnknownReason.ReadFailed, Assert.Single(NetworkEvaluator.Evaluate(null, Now, "0.1.0", Config, _history)));
        AssertUnknown(
            UnknownReason.ReadFailed, Assert.Single(BatteryEvaluator.Evaluate(null, Now, "0.1.0", Config)));
        Assert.Empty(NetworkEvaluator.Evaluate([], Now, "0.1.0", Config, _history));
        Assert.Empty(BatteryEvaluator.Evaluate([], Now, "0.1.0", Config));
    }

    [Fact]
    public void HealthyEthernet_IsOkAndShowsEveryValue()
    {
        var readings = Network(Ethernet);

        Assert.Equal(HealthStatus.Ok, readings["network.speed_deficit_mbps"].Indicator!.Status);
        AssertUnknown(UnknownReason.NotSupported, readings["network.crc.growth"]);
        Assert.Equal(1000, readings["network.link_mbps"].Value);
        Assert.Equal(1, readings["network.full_duplex"].Value);
        Assert.Equal(1, readings["network.receive_errors"].Value);
        Assert.Equal(2, readings["network.send_errors"].Value);
        Assert.Equal(3, readings["network.receive_discards"].Value);
        Assert.Equal(4, readings["network.send_discards"].Value);
    }

    [Fact]
    public void SlowerLink_IsWarningEvenAfterHistoryRotation()
    {
        Network(Ethernet);
        var slow = Ethernet with { LinkMbps = 100 };

        var first = Network(slow, days: 1)["network.speed_deficit_mbps"];
        Assert.Equal(HealthStatus.Warning, first.Indicator!.Status);
        Assert.Contains("esperada: 1000 Mbps", first.Explanation);
        Assert.Contains("cable", first.Explanation);

        for (var day = 2; day <= 200; day += 33)
        {
            Assert.Equal(
                HealthStatus.Warning, Network(slow, day)["network.speed_deficit_mbps"].Indicator!.Status);
            _history.DeleteBefore(Now.AddDays(day - Config.HistoryDays));
        }
    }

    [Fact]
    public void ConfiguredSpeed_TakesPrecedenceOverHistory()
    {
        AtalayaConfig Expect(int mbps)
        {
            var json = JsonNode.Parse(DefaultJson)!;
            json["expectedLinkMbps"] = new JsonObject { [Ethernet.Id!] = mbps };
            return AtalayaConfig.Parse(json.ToJsonString());
        }

        Assert.Equal(
            HealthStatus.Warning,
            Network(Ethernet, 0, Expect(2500))["network.speed_deficit_mbps"].Indicator!.Status);
        Assert.Equal(
            HealthStatus.Ok,
            Network(Ethernet with { LinkMbps = 100 }, 1, Expect(100))["network.speed_deficit_mbps"].Indicator!.Status);
    }

    [Fact]
    public void WifiSpeed_IsOnlyInformational()
    {
        var wifi = Ethernet with { IsEthernet = false };
        Network(wifi);

        var readings = Network(wifi with { LinkMbps = 50 }, 1);

        Assert.Equal(50, readings["network.link_mbps"].Value);
        Assert.False(readings.ContainsKey("network.speed_deficit_mbps"));
    }

    [Fact]
    public void DisconnectedCable_IsNotEvaluated_ButUnknownStateIsFailure()
    {
        var disconnected = Assert.Single(Network(Ethernet with { Connected = false, LinkMbps = 0 })).Value;
        Assert.Equal("network.connected", disconnected.Metric);
        Assert.Equal(0, disconnected.Value);
        Assert.Null(disconnected.Indicator);

        AssertUnknown(
            UnknownReason.ReadFailed, Network(Ethernet with { Connected = null })["network.connected"]);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(0)]
    [InlineData(-1)]
    public void ConnectedWithoutValidSpeed_IsUnknownAndNotStored(int? speed)
    {
        var readings = Network(Ethernet with { LinkMbps = speed });

        AssertUnknown(UnknownReason.ReadFailed, readings["network.speed_deficit_mbps"]);
        Assert.Empty(_history.Read(Ethernet.Id!, "network.max_mbps"));
    }

    [Fact]
    public void CrcGrowth_IsWarning_AndMissingOrInvalidValuesAreNeverZero()
    {
        AssertUnknown(
            UnknownReason.AwaitingSecondReading, Network(Ethernet with { CrcErrors = 1 })["network.crc.growth"]);
        Assert.Equal(
            HealthStatus.Warning,
            Network(Ethernet with { CrcErrors = 2 }, 1)["network.crc.growth"].Indicator!.Status);
        // Antes se podía leer, así que ya no es «no soportado».
        AssertUnknown(UnknownReason.ReadFailed, Network(Ethernet, 2)["network.crc.growth"]);
        AssertUnknown(
            UnknownReason.ReadFailed, Network(Ethernet with { CrcErrors = -1 }, 3)["network.crc.growth"]);
        AssertUnknown(
            UnknownReason.ReadFailed, Network(Ethernet with { ReceiveErrors = null }, 4)["network.receive_errors"]);
        AssertUnknown(
            UnknownReason.ReadFailed, Network(Ethernet with { SendErrors = -1 }, 5)["network.send_errors"]);
    }

    [Fact]
    public void AdapterWithoutId_StillUsesNoHistory()
    {
        var readings = Network(Ethernet with { Id = null, CrcErrors = 1 });

        AssertUnknown(UnknownReason.ReadFailed, readings["network.speed_deficit_mbps"]);
        AssertUnknown(UnknownReason.ReadFailed, readings["network.crc.growth"]);
    }

    [Theory]
    [InlineData(80, HealthStatus.Ok)]
    [InlineData(79, HealthStatus.Warning)]
    [InlineData(50, HealthStatus.Warning)]
    [InlineData(49, HealthStatus.Critical)]
    [InlineData(105, HealthStatus.Ok)]
    public void BatteryHealth_UsesApprovedLimits(int full, HealthStatus expected)
    {
        var health = Battery(100, full)["battery.health_percent"];

        Assert.Equal(full, health.Value);
        Assert.Equal(expected, health.Indicator!.Status);
    }

    [Theory]
    [InlineData(null, 80)]
    [InlineData(100, null)]
    [InlineData(0, 80)]
    [InlineData(100, 0)]
    [InlineData(-1, 80)]
    [InlineData(100, 201)]
    public void BatteryWithInvalidCapacity_IsUnknown(int? design, int? full) =>
        AssertUnknown(UnknownReason.ReadFailed, Battery(design, full)["battery.health_percent"]);

    [Fact]
    public void BatteryCycles_ZeroMeansNotAvailable()
    {
        Assert.Equal(10, Battery(100, 90)["battery.cycles"].Value);
        AssertUnknown(UnknownReason.NotSupported, Battery(100, 90, 0)["battery.cycles"]);
        AssertUnknown(UnknownReason.ReadFailed, Battery(100, 90, null)["battery.cycles"]);
        AssertUnknown(UnknownReason.ReadFailed, Battery(100, 90, -1)["battery.cycles"]);
    }

    [Theory]
    [InlineData(128, false)]
    [InlineData(1, true)]
    [InlineData(0, true)]
    [InlineData(8, true)]
    [InlineData(255, null)]
    public void BatteryFlag_DistinguishesAbsentFromUnknown(byte flag, bool? expected) =>
        Assert.Equal(expected, WindowsBattery.IsPresent(flag));

    [Theory]
    [InlineData(0, false)]
    [InlineData(1, true)]
    [InlineData(255, null)]
    public void AcLineStatus_IsFalseOnlyOnBattery(byte status, bool? expected) =>
        Assert.Equal(expected, WindowsBattery.IsOnline(status));
}
