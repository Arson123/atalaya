using System.Text.Json;
using Atalaya.Console;
using Atalaya.Core;

namespace Atalaya.Tests;

public class ConsoleReportTests
{
    private static readonly DateTimeOffset Now = new(2026, 6, 30, 12, 0, 0, TimeSpan.Zero);

    private static string Snapshot(params (string Id, string Model, string Firmware, HealthStatus Status)[] disks) =>
        MachineSnapshot.Create(
            [
                .. disks.Select(d => Reading.Reported(
                    new("disk", d.Id, d.Model, "smartctl", Now, "0.3.0", d.Firmware), "ata.5.raw", d.Status, 0, null, "prueba")),
                Reading.Reported(new("cpu", "cpu", null, "WHEA", Now, "0.3.0"), "whea.18.count", HealthStatus.Ok, 0, null, "prueba"),
            ],
            isVirtualMachine: false, Now, "0.3.0").ToJson();

    private static AgentInfo Agent(string name, string lote, string? snapshot, double minutesAgo = 1, bool revoked = false) =>
        new(name, lote, Now.AddDays(-1), revoked, snapshot is null ? null : Now.AddMinutes(-minutesAgo), snapshot);

    private static readonly AgentInfo[] Fleet =
    [
        Agent("srv-1", "lote-a", Snapshot(("DISCO X:1", "DISCO X", "FW1", HealthStatus.Ok), ("DISCO X:2", "DISCO X", "FW2", HealthStatus.Critical))),
        Agent("srv-2", "lote-a", Snapshot(("DISCO X:3", "DISCO X", "FW1", HealthStatus.Warning))),
        Agent("srv-3", "lote-b", Snapshot(("DISCO Y:4", "DISCO Y", "FW9", HealthStatus.Ok)), minutesAgo: 30),
        Agent("srv-4", "lote-b", null),
        Agent("srv-5", "lote-b", Snapshot(("DISCO Y:5", "DISCO Y", "FW9", HealthStatus.Ok)), revoked: true),
    ];

    private static JsonElement[] Rows(string by) =>
        [.. JsonDocument.Parse(ConsoleReport.Build(Fleet, by, Now, "json")).RootElement.EnumerateArray()];

    [Fact]
    public void ByModel_CountsUnitsAgentsAndStatuses_OnlyWithFreshData()
    {
        var x = Assert.Single(Rows("model"), r => r.GetProperty("model").GetString() == "DISCO X");

        Assert.Equal("disk", x.GetProperty("component").GetString());
        Assert.Equal(3, x.GetProperty("units").GetInt32());
        Assert.Equal(2, x.GetProperty("agents").GetInt32());
        Assert.Equal((1, 1, 1, 0), (x.GetProperty("ok").GetInt32(), x.GetProperty("warning").GetInt32(), x.GetProperty("critical").GetInt32(), x.GetProperty("unknown").GetInt32()));
        // srv-3 lleva 30 minutos sin datos y srv-5 está revocado: no cuentan.
        Assert.DoesNotContain(Rows("model"), r => r.GetProperty("model").GetString() == "DISCO Y");
    }

    [Fact]
    public void ByFirmware_SeparatesVersionsOfTheSameModel()
    {
        var rows = Rows("firmware").Where(r => r.GetProperty("model").GetString() == "DISCO X").ToList();

        Assert.Equal(2, rows.Single(r => r.GetProperty("firmware").GetString() == "FW1").GetProperty("units").GetInt32());
        Assert.Equal(1, rows.Single(r => r.GetProperty("firmware").GetString() == "FW2").GetProperty("critical").GetInt32());
    }

    [Fact]
    public void ByLote_CountsAgentsWithoutData_NeverAsOk()
    {
        var b = Assert.Single(Rows("lote"), r => r.GetProperty("lote").GetString() == "lote-b");

        Assert.Equal(2, b.GetProperty("agents").GetInt32());
        Assert.Equal(2, b.GetProperty("noData").GetInt32());
        Assert.Equal(0, b.GetProperty("ok").GetInt32());
    }

    [Fact]
    public void AgentList_ShowsStatusOrNoData()
    {
        var rows = Rows("agents").ToDictionary(r => r.GetProperty("name").GetString()!);

        Assert.Equal("Critical", rows["srv-1"].GetProperty("status").GetString());
        Assert.Equal("sin datos", rows["srv-3"].GetProperty("status").GetString());
        Assert.Equal("sin datos", rows["srv-4"].GetProperty("status").GetString());
        Assert.Equal("revocado", rows["srv-5"].GetProperty("status").GetString());
    }

    [Fact]
    public void Csv_EscapesCommasQuotesAndLineBreaks()
    {
        AgentInfo[] fleet = [Agent("srv,\"1\"", "lote\nraro", null)];

        var csv = ConsoleReport.Build(fleet, "agents", Now, "csv");

        Assert.StartsWith("name,lote,status,", csv);
        Assert.Contains("\"srv,\"\"1\"\"\",\"lote\nraro\",sin datos,", csv);
    }

    [Fact]
    public void Text_IsReadable_AndUnknownOptionsAreRejected()
    {
        var text = ConsoleReport.Build(Fleet, "model", Now, "text");

        Assert.Contains("DISCO X", text);
        Assert.Throws<ArgumentException>(() => ConsoleReport.Build(Fleet, "color", Now, "text"));
        Assert.Throws<ArgumentException>(() => ConsoleReport.Build(Fleet, "model", Now, "xml"));
    }

    [Theory]
    [InlineData(new string[0], "agents", "text")]
    [InlineData(new[] { "--by", "firmware" }, "firmware", "text")]
    [InlineData(new[] { "--format", "csv", "--by", "lote" }, "lote", "csv")]
    public void ReportOptions_AreParsedInAnyOrder(string[] options, string by, string format) =>
        Assert.Equal((by, format), ConsoleCommands.ParseReport(options));

    [Theory]
    [InlineData("--by")]
    [InlineData("--by color")]
    [InlineData("--format xml")]
    [InlineData("--otra cosa")]
    public void InvalidReportOptions_AreRejected(string options) => Assert.Null(ConsoleCommands.ParseReport(options.Split(' ')));
}
