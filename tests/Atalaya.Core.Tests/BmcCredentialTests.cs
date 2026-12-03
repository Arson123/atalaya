using System.Text;
using Atalaya.Core;
using Atalaya.Linux;

namespace Atalaya.Tests;

public sealed class BmcCredentialTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"atalaya-{Guid.NewGuid():N}");

    public BmcCredentialTests() => Directory.CreateDirectory(_directory);

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public void ToString_NeverShowsThePassword()
    {
        var text = new BmcCredential("admin", "S3cr3t-Atalaya").ToString();

        Assert.DoesNotContain("S3cr3t", text);
        Assert.Contains("admin", text);
    }

    [Fact]
    public void Parse_RoundTrip_WithColonAndAccents()
    {
        var credential = new BmcCredential("admin", "pá:ss");

        Assert.Equal(credential, BmcCredential.Parse(credential.ToBytes()));
    }

    [Theory]
    [InlineData("", "clave")]
    [InlineData("admin", "")]
    [InlineData("ad\nmin", "clave")]
    [InlineData("admin", "cla\nve")]
    [InlineData("admin", "cla\rve")]
    public void Problem_RejectsNewlinesAndEmpty(string user, string password) =>
        Assert.NotNull(BmcCredential.Problem(user, password));

    [Fact]
    public void Problem_RejectsTooLong_AndAcceptsNormal()
    {
        Assert.NotNull(BmcCredential.Problem("admin", new string('x', 257)));
        Assert.NotNull(BmcCredential.Problem(new string('x', 257), "clave"));
        Assert.Null(BmcCredential.Problem("admin", "pá:ss"));
    }

    [Theory]
    [InlineData(new byte[0])]
    [InlineData(new byte[] { 0x61, 0x64, 0x6d })]
    [InlineData(new byte[] { 0x61, 0x0a, 0xff, 0xfe })]
    [InlineData(new byte[] { 0x0a, 0x61 })]
    public void Parse_Invalid_IsNull(byte[] data) => Assert.Null(BmcCredential.Parse(data));

    [Fact]
    public void Prompt_ReadsUserThenHiddenPassword()
    {
        var hidden = false;
        var (credential, problem) = BmcCredentialPrompt.Read(() => " admin ", () =>
        {
            hidden = true;
            return "pá:ss";
        });

        Assert.True(hidden);
        Assert.Null(problem);
        Assert.Equal(new BmcCredential("admin", "pá:ss"), credential);
    }

    [Fact]
    public void Prompt_InvalidOrMissingInput_IsAProblemWithoutThePassword()
    {
        var (credential, problem) = BmcCredentialPrompt.Read(() => "admin", () => null);
        Assert.Null(credential);
        Assert.NotNull(problem);

        (credential, problem) = BmcCredentialPrompt.Read(() => "admin", () => "S3cr3t-" + new string((char)120, 300));
        Assert.Null(credential);
        Assert.DoesNotContain("S3cr3t", problem);
    }

    [Fact]
    public void LinuxSecret_ReadsFromCredentialsDirectory_AndMissingIsNull()
    {
        Assert.Null(LinuxBmcSecret.Load(null));
        Assert.Null(LinuxBmcSecret.Load(_directory));

        File.WriteAllBytes(Path.Combine(_directory, "bmc"), Encoding.UTF8.GetBytes("admin\npá:ss"));
        Assert.Equal(new BmcCredential("admin", "pá:ss"), LinuxBmcSecret.Load(_directory));
    }

    [Fact]
    public void LinuxSecret_IsEncryptedWithFixedArguments() =>
        Assert.Equal(
            ["encrypt", "--name=bmc", "-", "/etc/atalaya/credentials/bmc.cred"], LinuxBmcSecret.EncryptArguments);
}
