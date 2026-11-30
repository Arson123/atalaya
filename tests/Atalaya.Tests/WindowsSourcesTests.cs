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

    [Theory]
    [InlineData(new[] { 3 }, true, false)]      // SMBIOS: sin ECC
    [InlineData(new[] { 5 }, false, true)]      // SMBIOS: ECC de un bit
    [InlineData(new[] { 6 }, false, true)]      // SMBIOS: ECC de varios bits
    [InlineData(new[] { 3, 6 }, false, true)]
    [InlineData(new[] { 2 }, true, true)]       // SMBIOS no es concluyente: se comparan los anchos
    [InlineData(new[] { 2 }, false, false)]
    [InlineData(new[] { 3, 2 }, false, false)]
    [InlineData(new int[0], false, false)]
    public void Ecc_UsesSmbiosThenModuleWidth(int[] correction, bool wider, bool expected) =>
        Assert.Equal(expected, WindowsMemory.DetectEcc(correction, [new(64, wider ? 72 : 64)]));

    [Fact]
    public void Ecc_WithoutConclusiveData_IsUnknownNotFalse()
    {
        Assert.Null(WindowsMemory.DetectEcc([2], []));
        Assert.Null(WindowsMemory.DetectEcc([2], [new(0, 0)]));
        Assert.Null(WindowsMemory.DetectEcc([2], [new(64, 72), new(64, 64)]));
        Assert.Null(WindowsMemory.DetectEcc(null, null));
    }
}
