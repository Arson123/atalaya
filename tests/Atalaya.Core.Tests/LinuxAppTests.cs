using Atalaya.App;
using Atalaya.Core;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.LogicalTree;

namespace Atalaya.Tests;

/// <summary>Inicia la app de Linux para las pruebas, sin ventanas visibles.</summary>
public static class LinuxTestAppBuilder
{
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<AtalayaApp>().UseHeadless(new AvaloniaHeadlessPlatformOptions());
}

public sealed class LinuxAppTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"atalaya-{Guid.NewGuid():N}");

    public LinuxAppTests() => Directory.CreateDirectory(_directory);

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public void Notification_UsesFixedArguments_AndTextCannotAddMarkupOrOptions()
    {
        var arguments = LinuxAppPlatform.NotifyArguments("Atalaya: 1 aviso", "--help <b>disco</b> & RAM", isCritical: true);

        Assert.Equal(
            ["--app-name=Atalaya", "--urgency=critical", "--", "Atalaya: 1 aviso", "--help &lt;b&gt;disco&lt;/b&gt; &amp; RAM"],
            arguments);
        Assert.Contains("--urgency=normal", LinuxAppPlatform.NotifyArguments("t", "x", isCritical: false));
    }

    [Fact]
    public async Task Window_ShowsTheStatusOnLinux()
    {
        var now = DateTimeOffset.UtcNow;
        var snapshot = MachineSnapshot.Create(
            [Reading.Measured(new("cpu", "cpu", null, "hwmon", now, "0.3.0"), "cpu.m", 5, "°C", null, new(ThresholdOperator.Above, Warning: 0))],
            false, now, "0.3.0");
        using var session = HeadlessUnitTestSession.StartNew(typeof(LinuxTestAppBuilder));

        await session.Dispatch(() =>
        {
            var window = new MainWindow();
            window.Show();
            window.Update(DisplayState.Create(snapshot, now));
            var texts = window.GetLogicalDescendants().OfType<TextBlock>().Select(t => t.Text).ToList();
            Assert.Contains("Equipo: WARNING", texts);

            window.Update(DisplayState.Create(null, now));
            Assert.DoesNotContain("Equipo: WARNING", window.GetLogicalDescendants().OfType<TextBlock>().Select(t => t.Text));
        }, CancellationToken.None);
    }

    [LinuxFact]
    public void SingleInstance_OpensTheWindowOfTheFirstCopy_AndRecoversFromAStaleFile()
    {
        var path = Path.Combine(_directory, "app.sock");
        using var requests = new SemaphoreSlim(0);
        var first = SingleInstance.TryAcquire(path, requestShow: true);
        Assert.NotNull(first);
        first.Listen(() => requests.Release());

        Assert.Null(SingleInstance.TryAcquire(path, requestShow: true));
        Assert.True(requests.Wait(TimeSpan.FromSeconds(5)));
        // Una copia que arranca en la bandeja no abre la ventana de la primera.
        Assert.Null(SingleInstance.TryAcquire(path, requestShow: false));
        Assert.False(requests.Wait(TimeSpan.FromSeconds(1)));

        first.Dispose();
        File.WriteAllText(path, "");
        using var again = SingleInstance.TryAcquire(path, requestShow: true);
        Assert.NotNull(again);
    }
}
