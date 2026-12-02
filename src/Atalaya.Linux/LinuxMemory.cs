using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Atalaya.Core;

namespace Atalaya.Linux;

/// <summary>Lee los contadores de errores de EDAC y los módulos de SMBIOS.</summary>
public static partial class LinuxMemory
{
    // Las tablas SMBIOS reales ocupan unos pocos KB.
    private const int MaxTableBytes = 1024 * 1024;

    /// <summary>Si EDAC no existe, devuelve una lista vacía; si no se puede leer, null.</summary>
    public static EdacInput ReadEdac(string sysRoot = "/sys", string procRoot = "/proc")
    {
        var bootId = KernelFile.ReadText(Path.Combine(procRoot, "sys", "kernel", "random", "boot_id"));
        var root = Path.Combine(sysRoot, "devices", "system", "edac", "mc");
        try
        {
            if (!Directory.Exists(root))
                return new(bootId, []);

            return new(
                bootId,
                [
                    .. Directory.GetDirectories(root)
                        .Select(folder => (Folder: folder, Match: ControllerFolder().Match(Path.GetFileName(folder))))
                        .Where(c => c.Match.Success)
                        .Select(c => (c.Folder, Index: int.Parse(c.Match.Groups[1].Value, CultureInfo.InvariantCulture)))
                        .OrderBy(c => c.Index)
                        .Select(c => ReadController(c.Folder, c.Index)),
                ]);
        }
        catch (Exception e) when (KernelFile.IsReadFailure(e))
        {
            return new(bootId, null);
        }
    }

    private static EdacControllerInput ReadController(string folder, int index)
    {
        SourceValue Number(string name) => KernelFile.ReadNumber(Path.Combine(folder, name));

        List<EdacDimmInput>? dimms;
        try
        {
            // Las carpetas csrow* repiten los mismos datos con la interfaz antigua.
            dimms =
            [
                .. Directory.GetDirectories(folder)
                    .Where(d => DimmFolder().IsMatch(Path.GetFileName(d)))
                    .Order(StringComparer.Ordinal)
                    .Select(d => new EdacDimmInput(
                        Path.GetFileName(d),
                        KernelFile.ReadText(Path.Combine(d, "dimm_label")),
                        KernelFile.ReadText(Path.Combine(d, "dimm_location")),
                        KernelFile.ReadNumber(Path.Combine(d, "dimm_ce_count")),
                        KernelFile.ReadNumber(Path.Combine(d, "dimm_ue_count")))),
            ];
        }
        catch (Exception e) when (KernelFile.IsReadFailure(e))
        {
            dimms = null;
        }

        return new(
            index, Number("seconds_since_reset"), Number("ce_count"), Number("ue_count"), Number("ce_noinfo_count"),
            Number("ue_noinfo_count"), dimms);
    }

    /// <summary>Linux solo permite leer la tabla a root. Devuelve null si no se puede leer.</summary>
    public static SmbiosMemoryInput? ReadSmbios(string sysRoot = "/sys")
    {
        try
        {
            using var file = File.OpenRead(Path.Combine(sysRoot, "firmware", "dmi", "tables", "DMI"));
            var buffer = new byte[MaxTableBytes + 1];
            var length = file.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
            return length > MaxTableBytes ? null : ParseSmbios(buffer.AsSpan(0, length));
        }
        catch (Exception e) when (KernelFile.IsReadFailure(e))
        {
            return null;
        }
    }

    /// <summary>
    /// Lee los tipos 16 (matriz de memoria) y 17 (módulo) de SMBIOS. Si la tabla está dañada, no confía en ningún dato.
    /// </summary>
    internal static SmbiosMemoryInput ParseSmbios(ReadOnlySpan<byte> table)
    {
        var failed = new SmbiosMemoryInput(null, null);
        var corrections = new List<int>();
        var modules = new List<MemoryModule>();
        var widths = new List<ModuleWidth>();
        var unknownSize = false;
        var offset = 0;
        while (offset < table.Length)
        {
            if (table.Length - offset < 4 || table[offset + 1] < 4 || table.Length - offset < table[offset + 1])
                return failed;

            var type = table[offset];
            var data = table.Slice(offset, table[offset + 1]);
            // Los textos terminan con dos ceros seguidos.
            var stringsEnd = table[(offset + data.Length)..].IndexOf("\0\0"u8);
            if (stringsEnd < 0)
                return failed;

            var strings = Encoding.ASCII.GetString(table.Slice(offset + data.Length, stringsEnd)).Split('\0');
            offset += data.Length + stringsEnd + 2;

            switch (type)
            {
                case 127:
                    offset = table.Length;
                    break;
                case 16 when data.Length < 0x07:
                    return failed;
                case 16:
                    // Uso 3 = memoria del sistema.
                    if (data[0x05] == 3)
                        corrections.Add(data[0x06]);
                    break;
                case 17 when data.Length < 0x12:
                    return failed;
                case 17:
                    var size = BinaryPrimitives.ReadUInt16LittleEndian(data[0x0C..]);
                    decimal? megabytes = size switch
                    {
                        0 => 0,
                        0xFFFF => null,
                        0x7FFF when data.Length >= 0x20 =>
                            BinaryPrimitives.ReadUInt32LittleEndian(data[0x1C..]) & 0x7FFFFFFF,
                        0x7FFF => null,
                        _ when (size & 0x8000) != 0 => (size & 0x7FFF) / 1024m,
                        _ => size,
                    };
                    if (megabytes is null)
                        unknownSize = true;
                    if (megabytes is not > 0)
                        break;

                    var (device, bank) = (data[0x10], data[0x11]);
                    modules.Add(new($"{Text(strings, bank)}/{Text(strings, device)}", megabytes.Value / 1024));
                    widths.Add(new(
                        Width(BinaryPrimitives.ReadUInt16LittleEndian(data[0x0A..])),
                        Width(BinaryPrimitives.ReadUInt16LittleEndian(data[0x08..]))));
                    break;
            }
        }

        if (modules.Count == 0 && !unknownSize)
            return failed;

        // Un módulo sin tamaño conocido indica una lectura incompleta, igual que en Windows.
        return new(unknownSize ? null : modules, MemoryEcc.Detect(corrections, widths));
    }

    /// <summary>Los textos se numeran desde 1; 0 significa que no hay texto.</summary>
    private static string Text(string[] strings, byte index) =>
        index > 0 && index <= strings.Length ? strings[index - 1] : "";

    /// <summary>0xFFFF significa que el ancho es desconocido.</summary>
    private static int Width(ushort width) => width == 0xFFFF ? 0 : width;

    [GeneratedRegex("^mc([0-9]{1,4})$")]
    private static partial Regex ControllerFolder();

    [GeneratedRegex("^(dimm|rank)[0-9]{1,4}$")]
    private static partial Regex DimmFolder();
}
