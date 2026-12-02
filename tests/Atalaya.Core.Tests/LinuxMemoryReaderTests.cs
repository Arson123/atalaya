using System.Text;
using Atalaya.Core;
using Atalaya.Linux;

namespace Atalaya.Tests;

/// <summary>Usa carpetas y tablas simuladas con la estructura de /sys y SMBIOS.</summary>
public sealed class LinuxMemoryReaderTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"atalaya-{Guid.NewGuid():N}");

    public LinuxMemoryReaderTests() => Directory.CreateDirectory(_root);

    private string Sys => Path.Combine(_root, "sys");

    private string Proc => Path.Combine(_root, "proc");

    private string Mc => Path.Combine(Sys, "devices", "system", "edac", "mc");

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private static void Write(string file, string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, content + "\n");
    }

    private void WriteController(int index, int ce, int ue, int ceNoInfo = 0, int ueNoInfo = 0, int seconds = 500)
    {
        var folder = Path.Combine(Mc, $"mc{index}");
        Write(Path.Combine(folder, "ce_count"), $"{ce}");
        Write(Path.Combine(folder, "ue_count"), $"{ue}");
        Write(Path.Combine(folder, "ce_noinfo_count"), $"{ceNoInfo}");
        Write(Path.Combine(folder, "ue_noinfo_count"), $"{ueNoInfo}");
        Write(Path.Combine(folder, "seconds_since_reset"), $"{seconds}");
    }

    private void WriteDimm(int controller, string name, string label, string location, string ce, string ue)
    {
        var folder = Path.Combine(Mc, $"mc{controller}", name);
        Write(Path.Combine(folder, "dimm_label"), label);
        Write(Path.Combine(folder, "dimm_location"), location);
        Write(Path.Combine(folder, "dimm_ce_count"), ce);
        Write(Path.Combine(folder, "dimm_ue_count"), ue);
    }

    [Fact]
    public void Edac_ReadsControllersAndModules()
    {
        Write(Path.Combine(Proc, "sys", "kernel", "random", "boot_id"), "arranque-1");
        WriteController(0, ce: 3, ue: 1, ceNoInfo: 1);
        WriteDimm(0, "dimm0", "DIMM_A1", "channel 0 slot 0 ", "2", "1");
        WriteDimm(0, "dimm1", "", "channel 1 slot 0 ", "0", "abc");
        WriteController(1, ce: 0, ue: 0);
        WriteDimm(1, "rank0", "mc#1csrow#0channel#0", "csrow 0 channel 0 ", "0", "0");
        Directory.CreateDirectory(Path.Combine(Mc, "mc1", "power"));
        Directory.CreateDirectory(Path.Combine(Mc, "otro"));

        var input = LinuxMemory.ReadEdac(Sys, Proc);

        Assert.Equal("arranque-1", input.BootId);
        Assert.Equal(2, input.Controllers!.Count);
        var first = input.Controllers[0];
        Assert.Equal(
            (0, (SourceValue)500, (SourceValue)3, (SourceValue)1, (SourceValue)1, (SourceValue)0),
            (first.Index, first.SecondsSinceReset, first.Corrected, first.Uncorrected, first.CorrectedNoInfo,
                first.UncorrectedNoInfo));
        Assert.Equal(
            [
                new EdacDimmInput("dimm0", "DIMM_A1", "channel 0 slot 0", 2, 1),
                new EdacDimmInput("dimm1", "", "channel 1 slot 0", 0, SourceValue.Failed),
            ],
            first.Dimms!);
        Assert.Equal("rank0", Assert.Single(input.Controllers[1].Dimms!).Name);
    }

    [Fact]
    public void Edac_WithoutFolder_IsEmptyNotFailure()
    {
        Assert.Empty(LinuxMemory.ReadEdac(Sys, Proc).Controllers!);

        Directory.CreateDirectory(Mc);
        Assert.Empty(LinuxMemory.ReadEdac(Sys, Proc).Controllers!);
        Assert.Null(LinuxMemory.ReadEdac(Sys, Proc).BootId);
    }

    [Fact]
    public void Edac_MissingCounters_AreFailures()
    {
        Directory.CreateDirectory(Path.Combine(Mc, "mc0"));

        var controller = Assert.Single(LinuxMemory.ReadEdac(Sys, Proc).Controllers!);

        Assert.Equal(SourceValue.Failed, controller.Uncorrected);
        Assert.Empty(controller.Dimms!);
    }

    [LinuxFact]
    public void Edac_FoldersWithoutPermission_AreFailures()
    {
        // El atributo CA1416 no reconoce LinuxFact.
        if (!OperatingSystem.IsLinux())
            return;

        WriteController(0, ce: 0, ue: 0);
        WriteDimm(0, "dimm0", "A1", "channel 0 slot 0", "0", "0");
        const UnixFileMode all = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
        var controller = Path.Combine(Mc, "mc0");

        File.SetUnixFileMode(controller, UnixFileMode.None);
        Assert.Null(Assert.Single(LinuxMemory.ReadEdac(Sys, Proc).Controllers!).Dimms);
        File.SetUnixFileMode(controller, all);

        File.SetUnixFileMode(Mc, UnixFileMode.None);
        Assert.Null(LinuxMemory.ReadEdac(Sys, Proc).Controllers);
        File.SetUnixFileMode(Mc, all);

        var table = Path.Combine(Sys, "firmware", "dmi", "tables", "DMI");
        Directory.CreateDirectory(Path.GetDirectoryName(table)!);
        File.WriteAllBytes(table, Smbios(Array(6)));
        File.SetUnixFileMode(table, UnixFileMode.None);
        Assert.Null(LinuxMemory.ReadSmbios(Sys));
    }

    /// <summary>Crea una estructura SMBIOS con su cabecera, sus datos y sus textos.</summary>
    private static byte[] Structure(byte type, byte[] data, params string[] texts)
    {
        var bytes = new List<byte> { type, (byte)(4 + data.Length), 0, 0 };
        bytes.AddRange(data);
        foreach (var text in texts)
            bytes.AddRange([.. Encoding.ASCII.GetBytes(text), 0]);
        if (texts.Length == 0)
            bytes.Add(0);
        bytes.Add(0);
        return [.. bytes];
    }

    /// <summary>Tipo 16: matriz de memoria del sistema (uso 3) con su tipo de corrección de errores.</summary>
    private static byte[] Array(byte correction, byte use = 3) =>
        Structure(16, [1, use, correction, 0, 0, 0, 0, 0, 0, 0, 0]);

    /// <summary>Tipo 17: módulo con su tamaño en MB y sus anchos; los textos son el banco y la ranura.</summary>
    private static byte[] Module(int sizeMb, int total = 64, int data = 64, uint extendedMb = 0, bool kilobytes = false)
    {
        // 0xFFFF significa que el tamaño es desconocido; 0x7FFF, que está en el campo ampliado.
        var size = sizeMb == 0xFFFF ? 0xFFFF : sizeMb > 0x7FFE ? 0x7FFF : sizeMb | (kilobytes ? 0x8000 : 0);
        var bytes = new byte[0x22 - 4];
        BitConverter.TryWriteBytes(bytes.AsSpan(0x08 - 4), (ushort)total);
        BitConverter.TryWriteBytes(bytes.AsSpan(0x0A - 4), (ushort)data);
        BitConverter.TryWriteBytes(bytes.AsSpan(0x0C - 4), (ushort)size);
        bytes[0x10 - 4] = 1;
        bytes[0x11 - 4] = 2;
        BitConverter.TryWriteBytes(bytes.AsSpan(0x1C - 4), extendedMb);
        return Structure(17, bytes, "DIMM_A1", "BANK 0");
    }

    private static byte[] Smbios(params byte[][] structures) =>
        [.. structures.SelectMany(s => s), .. Structure(127, [])];

    [Fact]
    public void Smbios_ReadsModulesAndEcc()
    {
        var input = LinuxMemory.ParseSmbios(Smbios(
            Array(5), Module(16384, 72, 64), Module(0), Module(0x7FFF, 72, 64, extendedMb: 65536),
            Module(512, 72, 64, kilobytes: true)));

        Assert.True(input.HasEcc);
        Assert.Equal(
            [new MemoryModule("BANK 0/DIMM_A1", 16), new("BANK 0/DIMM_A1", 64), new("BANK 0/DIMM_A1", 512m / 1024 / 1024)],
            input.Modules!);
    }

    [Theory]
    [InlineData(3, 72, false)]
    [InlineData(6, 64, true)]
    [InlineData(2, 72, true)]
    [InlineData(2, 64, false)]
    public void Smbios_UsesTheSameEccRuleAsWindows(byte correction, int totalWidth, bool expected) =>
        Assert.Equal(
            expected, LinuxMemory.ParseSmbios(Smbios(Array(correction), Module(8192, totalWidth, 64))).HasEcc);

    [Fact]
    public void Smbios_IgnoresArraysThatAreNotSystemMemory() =>
        Assert.Null(LinuxMemory.ParseSmbios(Smbios(Array(5, use: 4), Module(8192, 0xFFFF, 0xFFFF))).HasEcc);

    [Fact]
    public void Smbios_UnknownSize_IsUnknownNotZero() =>
        Assert.Null(LinuxMemory.ParseSmbios(Smbios(Array(3), Module(0xFFFF))).Modules);

    [Fact]
    public void Smbios_DamagedTable_IsFailure()
    {
        var valid = Smbios(Array(3), Module(8192));
        foreach (var damaged in new[]
        {
            valid[..^3],
            valid[..10],
            Smbios(Structure(17, new byte[3])),
            [16, 2, 0, 0],
            [],
        })
        {
            Assert.Equal(new SmbiosMemoryInput(null, null), LinuxMemory.ParseSmbios(damaged));
        }
    }

    [Fact]
    public void Smbios_MissingTable_IsFailure()
    {
        Assert.Null(LinuxMemory.ReadSmbios(Sys));

        var table = Path.Combine(Sys, "firmware", "dmi", "tables", "DMI");
        Directory.CreateDirectory(Path.GetDirectoryName(table)!);
        File.WriteAllBytes(table, Smbios(Array(3), Module(8192)));
        Assert.False(LinuxMemory.ReadSmbios(Sys)!.HasEcc);
    }
}
