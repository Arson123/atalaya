using System.Text.Json.Nodes;
using Atalaya.Core;

namespace Atalaya.Tests;

public class BmcConfigTests
{
    private const string Fingerprint =
        "ab:cd:ef:01:23:45:67:89:ab:cd:ef:01:23:45:67:89:ab:cd:ef:01:23:45:67:89:ab:cd:ef:01:23:45:67:89";

    private static string Json(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, file));

    private static AtalayaConfig WithBmc(string url, string fingerprint = Fingerprint, int? interval = null)
    {
        var json = JsonNode.Parse(Json("atalaya.json"))!.AsObject();
        var bmc = new JsonObject { ["url"] = url, ["certificateSha256"] = fingerprint };
        if (interval is { } seconds)
            bmc["intervalSeconds"] = seconds;
        json["bmc"] = bmc;
        return AtalayaConfig.Parse(json.ToJsonString());
    }

    [Fact]
    public void Config_WithoutBmc_IsStillValid()
    {
        Assert.Null(AtalayaConfig.Parse(Json("atalaya.json")).Bmc);
        Assert.Null(AtalayaConfig.Parse(Json("atalaya.linux.json"), LinuxRules.RequiredMetrics).Bmc);
    }

    [Theory]
    [InlineData("https://192.0.2.10", "192.0.2.10")]
    [InlineData("https://192.0.2.10/", "192.0.2.10")]
    [InlineData("https://192.0.2.10:8443", "192.0.2.10")]
    [InlineData("https://[::1]:8443", "::1")]
    public void Bmc_Valid_IsNormalized(string url, string host)
    {
        var bmc = WithBmc(url).Bmc!;

        Assert.Equal(host, bmc.Host);
        Assert.Equal("ABCDEF0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF0123456789", bmc.NormalizedFingerprint);
        Assert.Equal(300, bmc.IntervalSeconds);
    }

    [Theory]
    [InlineData("http://192.0.2.10", Fingerprint, 300)]
    [InlineData("https://bmc.local", Fingerprint, 300)]
    [InlineData("https://user:pw@192.0.2.10", Fingerprint, 300)]
    [InlineData("https://192.0.2.10/redfish", Fingerprint, 300)]
    [InlineData("https://192.0.2.10?a=1", Fingerprint, 300)]
    [InlineData("192.0.2.10", Fingerprint, 300)]
    [InlineData("https://192.0.2.10", "abcdef0123456789abcdef0123456789abcdef0123456789abcdef012345678", 300)]
    [InlineData("https://192.0.2.10", "abcdef0123456789abcdef0123456789abcdef0123456789abcdef01234567890", 300)]
    [InlineData("https://192.0.2.10", "zzcdef0123456789abcdef0123456789abcdef0123456789abcdef0123456789", 300)]
    [InlineData("https://192.0.2.10", Fingerprint, 59)]
    [InlineData("https://192.0.2.10", Fingerprint, 3601)]
    public void Bmc_Invalid_IsRejected(string url, string fingerprint, int interval) =>
        Assert.Throws<InvalidDataException>(() => WithBmc(url, fingerprint, interval));

    [Fact]
    public void ConfigFile_SetAndForgetBmc_KeepsEverythingElse()
    {
        var path = Path.Combine(Path.GetTempPath(), $"atalaya-{Guid.NewGuid():N}.json");
        File.WriteAllText(path, Json("atalaya.json"));
        try
        {
            Assert.Null(BmcConfigFile.Update(path, new BmcSettings("https://192.0.2.10", Fingerprint), null));
            var withBmc = AtalayaConfig.Parse(File.ReadAllText(path));
            Assert.Equal("192.0.2.10", withBmc.Bmc!.Host);
            Assert.Equal(AtalayaConfig.Parse(Json("atalaya.json")).FastIntervalSeconds, withBmc.FastIntervalSeconds);

            var before = File.ReadAllText(path);
            Assert.NotNull(BmcConfigFile.Update(path, new BmcSettings("https://bmc.local", Fingerprint), null));
            Assert.Equal(before, File.ReadAllText(path));

            Assert.Null(BmcConfigFile.Update(path, null, null));
            Assert.Null(AtalayaConfig.Parse(File.ReadAllText(path)).Bmc);
        }
        finally
        {
            File.Delete(path);
        }
    }
}
