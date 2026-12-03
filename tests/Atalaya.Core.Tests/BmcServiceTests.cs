using System.Net;
using Atalaya.Core;
using Atalaya.Core.Redfish;

namespace Atalaya.Tests;

public sealed class BmcServiceTests : IDisposable
{
    private const string Password = "S3cr3t-Atalaya";

    private static readonly DateTimeOffset Now = new(2026, 6, 30, 12, 0, 0, TimeSpan.Zero);

    private static readonly BmcSettings Settings = new("https://192.0.2.10", new string('A', 64), 120);

    private static readonly BmcCredential Credential = new("admin", Password);

    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"atalaya-{Guid.NewGuid():N}");

    public BmcServiceTests() => Directory.CreateDirectory(_directory);

    private string ReportPath => Path.Combine(_directory, "bmc.json");

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private sealed class Handler(HttpStatusCode code, string body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(new HttpResponseMessage(code) { Content = new StringContent(body) });
    }

    private Task<TimeSpan> RunOnce(BmcSettings? settings, BmcCredential? credential, HttpMessageHandler handler) =>
        BmcService.RunOnceAsync(
            settings, credential, ReportPath, Now, (s, c) => new RedfishClient(s, c, handler), CancellationToken.None);

    [Fact]
    public async Task WithoutSettingsOrCredential_DoesNotConnect_AndRemovesTheOldReport()
    {
        File.WriteAllText(ReportPath, "{}");
        BmcService.CreateClient never = (_, _) => throw new InvalidOperationException("No debe conectarse.");

        Assert.Equal(TimeSpan.FromSeconds(300), await BmcService.RunOnceAsync(null, Credential, ReportPath, Now, never, CancellationToken.None));
        Assert.Equal(TimeSpan.FromSeconds(120), await BmcService.RunOnceAsync(Settings, null, ReportPath, Now, never, CancellationToken.None));
        Assert.False(File.Exists(ReportPath));
    }

    [Fact]
    public async Task Reachable_WritesAReport()
    {
        var delay = await RunOnce(Settings, Credential, new Handler(HttpStatusCode.OK, "{}"));

        Assert.Equal(TimeSpan.FromSeconds(120), delay);
        var report = BmcReport.Read(ReportPath, Now, TimeSpan.FromMinutes(5))!;
        Assert.Null(report.Error);
        Assert.True(report.Complete);
        Assert.Empty(report.Resources!);
    }

    [Fact]
    public async Task Secret_NeverAppearsInTheReportLogsOrSnapshot()
    {
        await RunOnce(Settings, Credential, new Handler(HttpStatusCode.Unauthorized, "{}"));
        Assert.DoesNotContain(Password, File.ReadAllText(ReportPath));

        var config = AtalayaConfig.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "atalaya.json"))) with
        {
            Bmc = Settings,
        };
        using var history = new HistoryStore(Path.Combine(_directory, "history.db"));
        var logs = Path.Combine(_directory, "logs");
        var cycle = new CollectorCycle(
            config, history, Path.Combine(_directory, "smart.json"), logs, "0.3.0",
            new WindowsRules(config, history, "0.3.0"), (_, _) => Task.FromResult<string?>(null), ReportPath);

        var snapshot = await cycle.RunAsync(Now, isSubscribed: true, CancellationToken.None);

        var json = snapshot.ToJson();
        Assert.Contains("credenciales rechazadas", json);
        Assert.DoesNotContain(Password, json);
        Assert.All(Directory.GetFiles(logs), file => Assert.DoesNotContain(Password, File.ReadAllText(file)));
    }
}
