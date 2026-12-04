using Atalaya.Core;

namespace Atalaya.Tests;

/// <summary>Espera del lector SMART entre lecturas (HU-021): una suspensión no debe retrasar la siguiente lectura.</summary>
public sealed class ReaderPauseTests
{
    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(30);

    /// <summary>Hora real y reloj que solo avanza con el equipo encendido, como Task.Delay.</summary>
    private sealed class FakeClocks
    {
        public DateTimeOffset Now { get; set; } = new(2026, 12, 2, 18, 0, 0, TimeSpan.Zero);

        public TimeSpan Elapsed { get; private set; }

        public TimeSpan Waited { get; private set; }

        public int Steps { get; private set; }

        /// <summary>Se ejecuta antes de cada paso de espera; sirve para simular una suspensión o un cambio de hora.</summary>
        public Action<int>? BeforeStep { get; set; }

        public Task Delay(TimeSpan step, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Assert.InRange(step, TimeSpan.FromTicks(1), ReaderPause.Step);
            BeforeStep?.Invoke(Steps);
            Steps++;
            Now += step;
            Elapsed += step;
            Waited += step;
            return Task.CompletedTask;
        }

        public Task Wait(CancellationToken cancellationToken = default) =>
            ReaderPause.WaitAsync(Interval, () => Now, () => Elapsed, Delay, cancellationToken);
    }

    [Fact]
    public async Task WithoutSuspension_WaitsTheWholeInterval()
    {
        var clocks = new FakeClocks();

        await clocks.Wait();

        Assert.Equal(Interval, clocks.Waited);
    }

    [Fact]
    public async Task AfterASuspension_TheNextReadingComesWithinAMinute()
    {
        // Suspendido 48 minutos tras 12 de espera: la hora real ya pasó el intervalo.
        var clocks = new FakeClocks();
        clocks.BeforeStep = step =>
        {
            if (step == 12)
                clocks.Now += TimeSpan.FromMinutes(48);
        };

        await clocks.Wait();

        Assert.True(clocks.Waited <= TimeSpan.FromMinutes(13), $"Esperó {clocks.Waited}.");
    }

    [Fact]
    public async Task WhenTheClockGoesBack_ItStillEndsAfterTheInterval()
    {
        // Como al volver de Ubuntu, la hora real retrocede 5 horas.
        var clocks = new FakeClocks();
        clocks.BeforeStep = step =>
        {
            if (step == 1)
                clocks.Now -= TimeSpan.FromHours(5);
        };

        await clocks.Wait();

        Assert.Equal(Interval, clocks.Waited);
    }

    [Fact]
    public async Task StoppingTheService_CancelsTheWait()
    {
        var clocks = new FakeClocks();
        using var stop = new CancellationTokenSource();
        clocks.BeforeStep = step =>
        {
            if (step == 3)
                stop.Cancel();
        };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => clocks.Wait(stop.Token));
    }
}
