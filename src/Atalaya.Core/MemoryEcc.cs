namespace Atalaya.Core;

public sealed record ModuleWidth(int Data, int Total);

public static class MemoryEcc
{
    /// <summary>Usa SMBIOS y, si no es concluyente, el ancho de los módulos. Null significa que no se sabe.</summary>
    public static bool? Detect(IReadOnlyList<int>? correction, IReadOnlyList<ModuleWidth>? widths)
    {
        // Códigos de SMBIOS: 3 = sin corrección; 5 = ECC de un bit; 6 = ECC de varios bits.
        if (correction?.Any(c => c is 5 or 6) == true)
            return true;
        if (correction is { Count: > 0 } && correction.All(c => c == 3))
            return false;
        if (widths is not { Count: > 0 } || widths.Any(w => w.Data <= 0 || w.Total < w.Data))
            return null;
        if (widths.All(w => w.Total > w.Data))
            return true;
        return widths.All(w => w.Total == w.Data) ? false : null;
    }
}
