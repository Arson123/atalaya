using Atalaya.Core;

namespace Atalaya.Tests;

public class HealthStatusTests
{
    [Fact]
    public void HealthStatus_UsesNagiosCodes()
    {
        Assert.Equal(0, (int)HealthStatus.Ok);
        Assert.Equal(1, (int)HealthStatus.Warning);
        Assert.Equal(2, (int)HealthStatus.Critical);
        Assert.Equal(3, (int)HealthStatus.Unknown);
    }
}
