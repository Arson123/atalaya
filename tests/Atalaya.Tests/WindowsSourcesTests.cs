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
}
