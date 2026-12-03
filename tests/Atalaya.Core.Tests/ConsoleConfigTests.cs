using System.Text;
using System.Text.Json.Nodes;
using Atalaya.Core;
using Atalaya.Linux;

namespace Atalaya.Tests;

public sealed class ConsoleConfigTests : IDisposable
{
    private const string Fingerprint = "ABCDEF0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF0123456789";

    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"atalaya-{Guid.NewGuid():N}");

    public ConsoleConfigTests() => Directory.CreateDirectory(_directory);

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private static AtalayaConfig WithConsole(JsonObject console)
    {
        var json = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "atalaya.json")))!.AsObject();
        json["console"] = console;
        return AtalayaConfig.Parse(json.ToJsonString());
    }

    [Fact]
    public void Console_IsOptional_AndValidatedLikeTheBmc()
    {
        Assert.Null(AtalayaConfig.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "atalaya.json"))).Console);

        var console = WithConsole(new() { ["url"] = "https://192.0.2.20:8443", ["certificateSha256"] = Fingerprint }).Console!;
        Assert.Equal(("192.0.2.20", 60), (console.Host, console.IntervalSeconds));

        Assert.Throws<InvalidDataException>(() => WithConsole(new() { ["url"] = "http://192.0.2.20", ["certificateSha256"] = Fingerprint }));
        Assert.Throws<InvalidDataException>(() => WithConsole(new() { ["url"] = "https://consola.local", ["certificateSha256"] = Fingerprint }));
        Assert.Throws<InvalidDataException>(() => WithConsole(new()
        {
            ["url"] = "https://192.0.2.20", ["certificateSha256"] = Fingerprint, ["intervalSeconds"] = 59,
        }));
    }

    [Fact]
    public void Token_IsRandomBase64Url_AndValidated()
    {
        var token = ConsoleToken.Generate();

        Assert.Equal(43, token.Length);
        Assert.True(ConsoleToken.IsValid(token));
        Assert.NotEqual(token, ConsoleToken.Generate());
        Assert.False(ConsoleToken.IsValid(token[..42]));
        Assert.False(ConsoleToken.IsValid(token[..42] + "+"));
        Assert.False(ConsoleToken.IsValid(""));
    }

    [Fact]
    public void LinuxSecrets_HaveTheirOwnName()
    {
        File.WriteAllBytes(Path.Combine(_directory, "console"), Encoding.UTF8.GetBytes("token"));

        Assert.Equal("token", Encoding.UTF8.GetString(LinuxSecret.Load(_directory, "console")!));
        Assert.Null(LinuxSecret.Load(_directory, "bmc"));
        Assert.Equal(["encrypt", "--name=console", "-", "/etc/atalaya/credentials/console.cred"], LinuxSecret.EncryptArguments("console"));
    }
}
