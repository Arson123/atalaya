using Atalaya.Core;

namespace Atalaya.Tests;

public class MemoryEccTests
{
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
        Assert.Equal(expected, MemoryEcc.Detect(correction, [new(64, wider ? 72 : 64)]));

    [Fact]
    public void Ecc_WithoutConclusiveData_IsUnknownNotFalse()
    {
        Assert.Null(MemoryEcc.Detect([2], []));
        Assert.Null(MemoryEcc.Detect([2], [new(0, 0)]));
        Assert.Null(MemoryEcc.Detect([2], [new(64, 72), new(64, 64)]));
        Assert.Null(MemoryEcc.Detect(null, null));
    }
}
