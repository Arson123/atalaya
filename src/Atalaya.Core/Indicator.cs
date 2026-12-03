namespace Atalaya.Core;

public enum UnknownReason
{
    ReadFailed,
    NotSupported,
    NoReader,
    AwaitingSecondReading,
    MemoryTestMissing,
    MemoryTestExpired,
    VirtualMachine,
    Standby,
}

public sealed record Indicator
{
    public Indicator(HealthStatus status, UnknownReason? reason = null)
    {
        if (!Enum.IsDefined(status))
            throw new ArgumentException("Estado no válido.", nameof(status));
        if (reason is { } value && !Enum.IsDefined(value))
            throw new ArgumentException("Motivo no válido.", nameof(reason));
        if ((status == HealthStatus.Unknown) != reason.HasValue)
            throw new ArgumentException("Solo Unknown debe tener un motivo.", nameof(reason));

        Status = status;
        Reason = reason;
    }

    public HealthStatus Status { get; }

    public UnknownReason? Reason { get; }

    /// <summary>RG-04: un disco en Critical de un volumen que sigue protegido cuenta como Warning en el resumen.</summary>
    public bool IsProtectedByRedundancy { get; init; }

    // Excepciones aprobadas a RG-03: bajan la cobertura, pero no cambian el estado.
    internal bool IsKnownLimitation => Reason is UnknownReason.NotSupported or UnknownReason.NoReader;
}
