using System.Buffers.Binary;
using System.Text;

namespace T6.Content.Gsc;

// ============================================================================
// A compiled T6 GSC object as a ScriptParseTree asset carries it (ScriptParseTree.buffer / len, Load_ScriptParseTree
// 00523c10): the GSC_OBJ header and the tables the loader and linker walk. Layouts from the PDB-exact reference headers
// (BlackOps2 Engine/Include/ghidra_types.h: GSC_OBJ, GSC_EXPORT_ITEM, GSC_IMPORT_ITEM):
//   GSC_OBJ (0x40): magic[8] "\x80GSC\r\n\0\x06", source_crc, include_offset, animtree_offset, cseg_offset,
//     stringtablefixup_offset, exports_offset, imports_offset, fixup_offset, profile_offset, cseg_size, name (u16
//     offset of the script's own name), stringtablefixup_count, exports_count, imports_count, fixup_count,
//     profile_count (u16 each), include_count, animtree_count, flags (u8 each).
//   include: u32 offset of the included script's name, include_count of them.
//   GSC_EXPORT_ITEM (0x0c): checksum, address (u32), name (u16 offset), param_count, flags (u8).
//   GSC_IMPORT_ITEM (8, then 4 * num_address): name, name_space (u16 offsets), num_address (u16), param_count, flags
//     (u8), followed by the num_address code offsets that reference it. The resolver (t6mp GscObjResolve 004c4bd0)
//     switches on flags & 0xf: 1 function reference, 2 function call, 3 function thread, 4 method call, 5 method
//     thread; flags & 0x10 marks a developer call (inside /# #/).
// Names are the NUL-terminated byte strings at those offsets, kept as Latin-1 (one char per byte, as retail compares).
// ============================================================================

/// <summary>GSC_OBJ member offsets (ghidra_types.h GSC_OBJ, 0x40 bytes) for code that reads the object where it lies in
/// the zone address space (the linker, the VM); GSC_EXPORT_ITEM (0x0c) and GSC_IMPORT_ITEM (8) member offsets.</summary>
internal static class GSC_OBJ
{
    public const int Size = 0x40;
    public const int magic = 0x00, source_crc = 0x08, include_offset = 0x0c, animtree_offset = 0x10, cseg_offset = 0x14,
        stringtablefixup_offset = 0x18, exports_offset = 0x1c, imports_offset = 0x20, fixup_offset = 0x24,
        profile_offset = 0x28, cseg_size = 0x2c, name = 0x30, stringtablefixup_count = 0x32, exports_count = 0x34,
        imports_count = 0x36, fixup_count = 0x38, profile_count = 0x3a, include_count = 0x3c, animtree_count = 0x3d,
        flags = 0x3e;

    /// <summary>GSC_EXPORT_ITEM: checksum, address, name (u16), param_count, flags (u8).</summary>
    public const int EXPORT_SIZE = 0x0c, export_checksum = 0, export_address = 4, export_name = 8, export_param_count = 10,
        export_flags = 11;

    /// <summary>GSC_IMPORT_ITEM: name, name_space, num_address (u16), param_count, flags (u8); the num_address u32 code
    /// offsets follow.</summary>
    public const int IMPORT_SIZE = 8, import_name = 0, import_name_space = 2, import_num_address = 4, import_param_count = 6,
        import_flags = 7;
}

/// <summary>The GSC_OBJ header (0x40 bytes).</summary>
internal readonly record struct GscObjHeader(
    uint SourceCrc, uint IncludeOffset, uint AnimtreeOffset, uint CsegOffset, uint StringTableFixupOffset,
    uint ExportsOffset, uint ImportsOffset, uint FixupOffset, uint ProfileOffset, uint CsegSize, ushort Name,
    ushort StringTableFixupCount, ushort ExportsCount, ushort ImportsCount, ushort FixupCount, ushort ProfileCount,
    byte IncludeCount, byte AnimtreeCount, byte Flags);

/// <summary>One export record: a script function the object defines.</summary>
internal readonly record struct GscExport(uint Checksum, uint Address, string Name, byte ParamCount, byte Flags);

/// <summary>One import record: a call site group the linker resolves (a builtin or another script's export).</summary>
internal readonly record struct GscImport(string Name, string Namespace, byte ParamCount, byte Flags, uint[] Addresses)
{
    /// <summary>flags &amp; 0xf: the resolver's case (GscObjResolve 004c4bd0).</summary>
    public GscImportKind Kind => (GscImportKind)(Flags & 0xf);

    /// <summary>flags &amp; 0x10: the call is inside a developer block.</summary>
    public bool IsDevCall => (Flags & 0x10) != 0;
}

/// <summary>The resolver's import cases (flags &amp; 0xf).</summary>
internal enum GscImportKind : byte
{
    FunctionReference = 1,
    FunctionCall = 2,
    FunctionThread = 3,
    MethodCall = 4,
    MethodThread = 5,
}

internal sealed class GscObj
{
    public const int HeaderSize = 0x40;

    /// <summary>GSC_OBJ.magic of every retail object (the loader's s__GSC__, BlackOps2 cscr_main.cpp).</summary>
    public static ReadOnlySpan<byte> Magic => [0x80, (byte)'G', (byte)'S', (byte)'C', 0x0d, 0x0a, 0x00, 0x06];

    public byte[] Buffer { get; }
    public GscObjHeader Header { get; }
    public string Name { get; }
    public IReadOnlyList<string> Includes { get; }
    public IReadOnlyList<GscExport> Exports { get; }
    public IReadOnlyList<GscImport> Imports { get; }

    GscObj(byte[] buffer, GscObjHeader header, string name, string[] includes, GscExport[] exports, GscImport[] imports)
    {
        Buffer = buffer;
        Header = header;
        Name = name;
        Includes = includes;
        Exports = exports;
        Imports = imports;
    }

    /// <summary>Reads an object; throws <see cref="InvalidDataException"/> when the magic or a table does not fit.</summary>
    public static GscObj Parse(byte[] buffer)
    {
        if (buffer.Length < HeaderSize || !buffer.AsSpan(0, 8).SequenceEqual(Magic))
            throw new InvalidDataException("not a T6 GSC object (magic)");
        ReadOnlySpan<byte> b = buffer;
        var header = new GscObjHeader(
            U32(b, 0x08), U32(b, 0x0c), U32(b, 0x10), U32(b, 0x14), U32(b, 0x18), U32(b, 0x1c), U32(b, 0x20),
            U32(b, 0x24), U32(b, 0x28), U32(b, 0x2c), U16(b, 0x30), U16(b, 0x32), U16(b, 0x34), U16(b, 0x36),
            U16(b, 0x38), U16(b, 0x3a), b[0x3c], b[0x3d], b[0x3e]);

        var includes = new string[header.IncludeCount];
        for (int i = 0; i < includes.Length; ++i)
            includes[i] = CString(b, U32(b, Checked(b, header.IncludeOffset + 4u * (uint)i, 4)));

        var exports = new GscExport[header.ExportsCount];
        for (int i = 0; i < exports.Length; ++i)
        {
            int e = Checked(b, header.ExportsOffset + 0x0cu * (uint)i, 0x0c);
            exports[i] = new GscExport(U32(b, e), U32(b, e + 4), CString(b, U16(b, e + 8)), b[e + 10], b[e + 11]);
        }

        var imports = new GscImport[header.ImportsCount];
        uint p = header.ImportsOffset;
        for (int i = 0; i < imports.Length; ++i)
        {
            int r = Checked(b, p, 8);
            int count = U16(b, r + 4);
            Checked(b, p + 8, 4 * count);
            var addresses = new uint[count];
            for (int k = 0; k < count; ++k)
                addresses[k] = U32(b, r + 8 + 4 * k);
            imports[i] = new GscImport(CString(b, U16(b, r)), CString(b, U16(b, r + 2)), b[r + 6], b[r + 7], addresses);
            p += 8u + 4u * (uint)count;
        }
        return new GscObj(buffer, header, CString(b, header.Name), includes, exports, imports);
    }

    static int Checked(ReadOnlySpan<byte> b, uint offset, int size)
    {
        if (offset > (uint)b.Length || (uint)b.Length - offset < (uint)size)
            throw new InvalidDataException($"GSC table record at 0x{offset:x} (+{size}) outside the {b.Length}-byte object");
        return (int)offset;
    }

    static string CString(ReadOnlySpan<byte> b, uint offset)
    {
        if (offset >= (uint)b.Length)
            throw new InvalidDataException($"GSC string at 0x{offset:x} outside the {b.Length}-byte object");
        int end = b[(int)offset..].IndexOf((byte)0);
        if (end < 0)
            throw new InvalidDataException($"GSC string at 0x{offset:x} is not terminated");
        return Encoding.Latin1.GetString(b.Slice((int)offset, end));
    }

    static uint U32(ReadOnlySpan<byte> b, int o) => BinaryPrimitives.ReadUInt32LittleEndian(b[o..]);
    static uint U32(ReadOnlySpan<byte> b, uint o) => U32(b, (int)o);
    static ushort U16(ReadOnlySpan<byte> b, int o) => BinaryPrimitives.ReadUInt16LittleEndian(b[o..]);
}
