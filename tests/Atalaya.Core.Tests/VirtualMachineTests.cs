using Atalaya.Core;

namespace Atalaya.Tests;

public class VirtualMachineTests
{
    [Theory]
    [InlineData("QEMU", "Standard PC (Q35 + ICH9, 2009)", true)]
    [InlineData("Microsoft Corporation", "Virtual Machine", true)]
    [InlineData("Microsoft Corporation", "Surface Laptop 5", false)]
    [InlineData("ASUSTeK COMPUTER INC.", "PRIME X570-P", false)]
    [InlineData("Xen", "HVM domU", true)]
    [InlineData(" ", null, null)]
    public void Detect_UsesManufacturerAndModel(string? manufacturer, string? model, bool? expected) =>
        Assert.Equal(expected, VirtualMachine.Detect(manufacturer, model));
}
