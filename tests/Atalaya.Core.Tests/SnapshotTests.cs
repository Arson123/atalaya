using System.Text.Json.Nodes;
using Atalaya.Core;

namespace Atalaya.Tests;

public class SnapshotTests
{
    private static readonly DateTimeOffset Now = new(2026, 6, 30, 12, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan MaxAge = TimeSpan.FromMinutes(3);
    private static readonly Threshold Limit = new(ThresholdOperator.Above, Warning: 0);

    private static ReadingContext Context(string component) =>
        new(component, "ID-PRUEBA", "MODELO", "fuente", Now, "0.1.0");

    private static Reading Value(string component, decimal value = 0) =>
        Reading.Measured(Context(component), $"{component}.m", value, "u", null, Limit);

    private static Reading[] Healthy =>
    [
        Value("disk"), Value("cpu"), Value("memory"),
        Reading.Unknown(Context("sensors"), "sensors.fans", UnknownReason.NoReader),
    ];

    private static MachineSnapshot Create(IEnumerable<Reading> readings, bool? isVirtual = false) =>
        MachineSnapshot.Create(readings, isVirtual, Now, "0.1.0");

    private static ComponentSnapshot Component(MachineSnapshot snapshot, string name) =>
        snapshot.Components.Single(c => c.Name == name);

    [Fact]
    public void HealthyMachine_IsOkWithVisibleCoverage()
    {
        var snapshot = Create(Healthy);

        Assert.Equal(HealthStatus.Ok, snapshot.Status);
        Assert.Equal(3, snapshot.Read);
        Assert.Equal(4, snapshot.Expected);
        Assert.Equal(HealthStatus.Unknown, Component(snapshot, "sensors").Status);
    }

    [Theory]
    [InlineData("disk")]
    [InlineData("cpu")]
    [InlineData("memory")]
    [InlineData("sensors")]
    public void MissingRequiredComponent_IsUnknownNotHidden(string name)
    {
        var snapshot = Create(Healthy.Where(r => r.Context.Component != name));

        Assert.Equal(HealthStatus.Unknown, snapshot.Status);
        Assert.Equal(HealthStatus.Unknown, Component(snapshot, name).Status);
        Assert.Equal(
            UnknownReason.ReadFailed, Assert.Single(Component(snapshot, name).Readings).Reason);
    }

    [Fact]
    public void RequiredComponentWithOnlyInformation_IsUnknown()
    {
        var information = Reading.Information(Context("cpu"), "whea.17.count", 0, null);

        var snapshot = Create([.. Healthy.Where(r => r.Context.Component != "cpu"), information]);

        Assert.Equal(HealthStatus.Unknown, Component(snapshot, "cpu").Status);
        Assert.Equal(HealthStatus.Unknown, snapshot.Status);
    }

    [Fact]
    public void OptionalComponent_CanBeAbsentOrOnlyInformational()
    {
        Assert.DoesNotContain(Create(Healthy).Components, c => c.Name == "battery");

        var cable = Reading.Information(Context("network"), "network.connected", 0, null);
        var snapshot = Create([.. Healthy, cable]);

        Assert.Null(Component(snapshot, "network").Status);
        Assert.Equal(HealthStatus.Ok, snapshot.Status);
        Assert.Equal(4, snapshot.Expected);
    }

    [Fact]
    public void OptionalComponentWithProblem_AffectsMachine() =>
        Assert.Equal(HealthStatus.Warning, Create([.. Healthy, Value("network", 1)]).Status);

    [Fact]
    public void VirtualMachine_IsUnknownAndExplainsWhy()
    {
        var snapshot = Create([.. Healthy, Value("network", 1)], isVirtual: true);

        Assert.Equal(HealthStatus.Unknown, snapshot.Status);
        Assert.Equal(
            UnknownReason.VirtualMachine, Assert.Single(Component(snapshot, "machine").Readings).Reason);
    }

    [Fact]
    public void UnknownMachineType_IsNeverOk_ButDoesNotHideProblems()
    {
        Assert.Equal(HealthStatus.Unknown, Create(Healthy, isVirtual: null).Status);
        Assert.Equal(HealthStatus.Warning, Create([.. Healthy, Value("network", 1)], isVirtual: null).Status);
    }

    [Fact]
    public void Json_RoundTripKeepsEverythingTheAppShows()
    {
        var original = Create([.. Healthy, Value("network", 2)]);

        var copy = MachineSnapshot.Parse(original.ToJson())!;

        Assert.Equal(original.ToJson(), copy.ToJson());
        var reading = Assert.Single(Component(copy, "network").Readings);
        Assert.Equal(2, reading.Value);
        Assert.Equal("u", reading.Unit);
        Assert.Equal(HealthStatus.Warning, reading.Status);
        Assert.Equal("> 0", reading.Limit);
        Assert.Equal("fuente", reading.DataSource);
        Assert.Equal(Now, reading.Timestamp);
        Assert.Equal("ID-PRUEBA", reading.StableId);
        Assert.Contains("límite: > 0", reading.Explanation);
    }

    [Fact]
    public void HealthyReading_AlsoShowsItsLimit()
    {
        var reading = Reading.Measured(
            Context("battery"), "battery.health_percent", 95, "%", null, new(ThresholdOperator.Below, 80, 50));

        var snapshot = Create([.. Healthy, reading]);

        Assert.Equal("< 80 / < 50", Assert.Single(Component(snapshot, "battery").Readings).Limit);
    }

    public static TheoryData<string> InvalidJson
    {
        get
        {
            static string Change(Action<JsonObject> change)
            {
                var json = JsonNode.Parse(Create(Healthy).ToJson())!.AsObject();
                change(json);
                return json.ToJsonString();
            }

            return new()
            {
                "",
                "null",
                "{}",
                "[]",
                Change(j => j["status"] = 0),
                Change(j => j["status"] = "Perfecto"),
                Change(j => j.Remove("status")),
                Change(j => j.Remove("timestamp")),
                Change(j => j["components"] = null),
                Change(j => j["components"] = new JsonArray()),
                Change(j => j["components"]!.AsArray().Add(null)),
                Change(j => j["components"]![0]!["readings"] = null),
                Change(j => j["read"] = -1),
                Change(j => j["read"] = 99),
            };
        }
    }

    [Theory]
    [MemberData(nameof(InvalidJson))]
    public void InvalidSnapshot_IsRejected(string json)
    {
        Assert.Null(MachineSnapshot.Parse(json));
        Assert.Equal(HealthStatus.Unknown, MachineSnapshot.StatusToShow(MachineSnapshot.Parse(json), Now, MaxAge));
    }

    [Theory]
    [InlineData(0, HealthStatus.Ok)]
    [InlineData(180, HealthStatus.Ok)]
    [InlineData(181, HealthStatus.Unknown)]
    [InlineData(-60, HealthStatus.Ok)]
    [InlineData(-61, HealthStatus.Unknown)]
    public void OldOrFutureSnapshot_NeverShowsLastOk(int ageSeconds, HealthStatus expected) =>
        Assert.Equal(
            expected, MachineSnapshot.StatusToShow(Create(Healthy), Now.AddSeconds(ageSeconds), MaxAge));

    [Fact]
    public void WithoutService_AppShowsUnknown() =>
        Assert.Equal(HealthStatus.Unknown, MachineSnapshot.StatusToShow(null, Now, MaxAge));
}
