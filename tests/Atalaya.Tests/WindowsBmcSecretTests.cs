using System.Security.Principal;
using System.Text;
using Atalaya.Core;
using Atalaya.Windows;

namespace Atalaya.Tests;

public sealed class WindowsBmcSecretTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"atalaya-{Guid.NewGuid():N}");

    public WindowsBmcSecretTests() => Directory.CreateDirectory(_directory);

    private string SecretPath => Path.Combine(_directory, "bmc.bin");

    private static string CurrentUser => WindowsIdentity.GetCurrent().Name;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public void RoundTrip_AndTheFileHasNoPlaintext()
    {
        var credential = new BmcCredential("admin", "S3cr3t-Atalaya");

        WindowsBmcSecret.Save(SecretPath, credential, CurrentUser);

        Assert.Equal(credential, WindowsBmcSecret.Load(SecretPath));
        var bytes = File.ReadAllBytes(SecretPath);
        Assert.Equal(-1, bytes.AsSpan().IndexOf(Encoding.UTF8.GetBytes("S3cr3t")));
        Assert.Equal(-1, bytes.AsSpan().IndexOf(Encoding.Unicode.GetBytes("S3cr3t")));
    }

    [Fact]
    public void TamperedOrMissingFile_IsNull()
    {
        Assert.Null(WindowsBmcSecret.Load(SecretPath));

        WindowsBmcSecret.Save(SecretPath, new BmcCredential("admin", "clave"), CurrentUser);
        // La cuenta lectora no puede modificar el archivo (un administrador sí): se manipula una copia.
        if (!NotAdminFactAttribute.IsAdmin)
            Assert.Throws<UnauthorizedAccessException>(() => File.WriteAllBytes(SecretPath, [1]));
        var bytes = File.ReadAllBytes(SecretPath);
        bytes[^5] ^= 0xff;
        var tampered = Path.Combine(_directory, "manipulado.bin");
        File.WriteAllBytes(tampered, bytes);

        Assert.Null(WindowsBmcSecret.Load(tampered));
    }

    [Fact]
    public void File_DoesNotInheritPermissions()
    {
        WindowsBmcSecret.Save(SecretPath, new BmcCredential("admin", "clave"), CurrentUser);

        var security = new FileInfo(SecretPath).GetAccessControl();
        Assert.True(security.AreAccessRulesProtected);
    }

    [Fact]
    public void ConsoleToken_IsStoredLikeTheBmcCredential()
    {
        var token = ConsoleToken.Generate();
        var path = Path.Combine(_directory, "console.bin");

        WindowsSecret.Save(path, Encoding.UTF8.GetBytes(token), CurrentUser, "Console");

        Assert.Equal(token, Encoding.UTF8.GetString(WindowsSecret.Load(path, "Console")!));
        Assert.Null(WindowsSecret.Load(path, "Bmc"));
        Assert.Equal(-1, File.ReadAllBytes(path).AsSpan().IndexOf(Encoding.UTF8.GetBytes(token)));
    }
}
