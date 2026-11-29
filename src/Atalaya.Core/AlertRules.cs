namespace Atalaya.Core;

public sealed record AlertState(
    HealthStatus Active, int OkCycles, int UnknownCycles, int KnownCycles, bool UnknownNotified)
{
    public static AlertState Initial { get; } = new(HealthStatus.Ok, 0, 0, 0, false);
}

public static class AlertRules
{
    /// <summary>Devuelve el nuevo estado y, solo si hay que avisar, la gravedad del aviso.</summary>
    public static (AlertState State, HealthStatus? Notify) Next(
        AlertState state, Indicator indicator, int unknownCycles, int recoveryCycles)
    {
        if (indicator.IsKnownLimitation)
            return (state, null);

        if (indicator.Status == HealthStatus.Unknown)
        {
            var cycles = Math.Min(state.UnknownCycles + 1, unknownCycles);
            var notify = !state.UnknownNotified && cycles >= unknownCycles;
            return (
                state with
                {
                    OkCycles = 0,
                    UnknownCycles = cycles,
                    KnownCycles = 0,
                    UnknownNotified = state.UnknownNotified || notify,
                },
                notify ? HealthStatus.Unknown : null);
        }

        var known = Math.Min(state.KnownCycles + 1, recoveryCycles);
        var next = state with
        {
            UnknownCycles = 0,
            KnownCycles = known,
            UnknownNotified = state.UnknownNotified && known < recoveryCycles,
        };

        if (indicator.Status == HealthStatus.Ok)
        {
            var ok = Math.Min(state.OkCycles + 1, recoveryCycles);
            return (next with { OkCycles = ok, Active = ok >= recoveryCycles ? HealthStatus.Ok : state.Active }, null);
        }

        // Active solo puede ser OK, Warning o Critical, cuyos códigos sí siguen el orden de gravedad.
        var isWorse = indicator.Status > state.Active;
        return (
            next with { OkCycles = 0, Active = isWorse ? indicator.Status : state.Active },
            isWorse ? indicator.Status : null);
    }
}
