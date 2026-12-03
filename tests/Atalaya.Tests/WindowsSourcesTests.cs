using Atalaya.Core;
using Atalaya.Windows;

namespace Atalaya.Tests;

public class WindowsSourcesTests
{
    [Fact]
    public void CA01_MissingEventLog_IsFailureNotZeroEvents() =>
        Assert.Null(WindowsEventLog.Read("Proveedor", [1], logName: "Atalaya-No-Existe"));

    [Fact]
    public void ReadableLogWithoutMatches_IsEmpty() =>
        Assert.Empty(WindowsEventLog.Read("Atalaya-Proveedor-Inexistente", [1])!);

    [Fact]
    public void CA01_MissingWmiClass_IsFailureNotZeroItems() =>
        Assert.Null(Wmi.Query("SELECT * FROM Atalaya_No_Existe", _ => 1));

    [Fact]
    public void WmiClass_DistinguishesMissingClassFromFailedQuery()
    {
        Assert.True(Wmi.ClassExists("Win32_OperatingSystem"));
        Assert.False(Wmi.ClassExists("Atalaya_No_Existe"));
        Assert.Null(Wmi.ClassExists("Win32_OperatingSystem", @"root\Atalaya_No_Existe"));
    }

    [Theory]
    [InlineData("  BATERIA-1  ", "PUERTO", "BATERIA-1")]
    [InlineData("", "PUERTO", "PUERTO")]
    [InlineData(null, "PUERTO", "PUERTO")]
    [InlineData(null, null, null)]
    public void BatteryId_PrefersItsOwnIdOverThePort(string? uniqueId, string? port, string? expected) =>
        Assert.Equal(expected, WindowsBattery.SelectId(uniqueId, port));

    [Fact]
    public void MissingWmiValue_IsNullNotZero()
    {
        Assert.Null(Wmi.Number(null));
        Assert.Equal(0, Wmi.Number(0u));
        Assert.Equal(ulong.MaxValue, Wmi.Number(ulong.MaxValue));
    }

    // Valores de HealthStatus de MSFT_VirtualDisk: 0 sano, 1 aviso, 2 no sano, 5 desconocido.
    [Theory]
    [InlineData(0, RaidState.Ok, 0)]
    [InlineData(1, RaidState.Degraded, null)]
    [InlineData(2, RaidState.Failed, null)]
    [InlineData(5, RaidState.Unknown, null)]
    [InlineData(9, RaidState.Unknown, null)]
    public void StorageSpace_HealthDecidesTheState(int health, RaidState state, int? missing)
    {
        var volume = WindowsRaid.ToVolume("ID-1", "Espejo", "Mirror", 1, health, [new("DISCO:A", true)]);

        Assert.Equal((state, missing, 1), (volume.State, volume.Missing, volume.Redundancy));
    }

    [Fact]
    public void StorageSpace_MissingData_IsNeverHealthy()
    {
        var volume = WindowsRaid.ToVolume(null, null, null, null, null, null);

        Assert.Equal(new RaidVolumeInput(null, "?", "?", null, null, RaidState.Unknown, null), volume);
    }

    [Fact]
    public void StorageSpaces_CanBeRead()
    {
        // Este PC no tiene espacios de almacenamiento: la lectura funciona y devuelve una lista vacía.
        Assert.NotNull(WindowsRaid.Read());
    }
}
