namespace Atalaya.Core;

/// <summary>Valor leído, dato no soportado o fallo de lectura. El valor predeterminado es un fallo.</summary>
public readonly record struct SourceValue
{
    private SourceValue(decimal? value, bool isNotSupported)
    {
        Value = value;
        IsNotSupported = isNotSupported;
    }

    public static SourceValue NotSupported { get; } = new(null, true);

    public static SourceValue Failed => default;

    public decimal? Value { get; }

    public bool IsNotSupported { get; }

    internal UnknownReason Reason => IsNotSupported ? UnknownReason.NotSupported : UnknownReason.ReadFailed;

    public static implicit operator SourceValue(decimal value) => new(value, false);
}
