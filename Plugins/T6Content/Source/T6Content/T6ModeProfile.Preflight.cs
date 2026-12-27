using System.Buffers.Binary;
using System.Text;
using System.Runtime.InteropServices;
using T6.Content.Loader;

namespace T6.Content;

public sealed record T6ModePreflight(string Language, IReadOnlyList<string> RequiredFiles,
    IReadOnlyList<string> RequiredModules, long DeclaredZoneBytes);

public sealed partial class T6ModeProfile
{
    /// <summary>Independent file/stream inspection; never constructs a database, Lua VM or live content owner.
    /// DeclaredZoneBytes is an allocation lower bound, not a renderer/VM memory prediction.</summary>
    public T6ModePreflight ValidateInstallation(string install, string language)
        => ValidateInstallation(install, language, AvailableMemoryBytes);

    // Deterministic capacity-fault seam used by lifecycle tests; ordinary callers use measured memory.
    internal T6ModePreflight ValidateInstallation(string install, string language, Func<long> availableMemory)
    {
        if (T6Languages.Abbr(language).Length == 0)
            throw new InvalidDataException($"Unsupported content language '{language}'.");
        // Common is needed by loadcommonff/frontend-return and local lobby tables; inspect it without changing
        // the authenticated client-only frontend load sequence.
        var zones = StartupZones.Concat(FrontendZones).Append(new XZoneInfo(CommonZone, 0x80, 0)).ToArray();
        var required = new List<string>();
        var fastfiles = new List<string>();
        var packs = new List<string>();
        string abbr = T6Languages.Abbr(language);
        foreach (var zone in zones)
        {
            AddFastfile(Path.Combine(install, "zone", "all", zone.Name + ".ff"));
            if (zone.AllocFlags is 2 or 8 or 0x80 or 0x2000000)
                AddFastfile(Path.Combine(install, "zone", language, abbr + zone.Name + ".ff"));
        }
        if (!IsZombies)
            AddFastfile(Path.Combine(install, "zone", "all", "common_patch_mp.ff"));
        // The startup zones' base pack also opens product and localized companions. No MP packs are admitted
        // for Zombies merely because an asset happens to have the same name.
        foreach (string pack in IsZombies ? new[] { "base", "zm", "patch_zm" } : new[] { "base", "mp", "so", "patch_mp" })
            AddPack(Path.Combine(install, "zone", "all", pack + ".ipak"));
        AddPack(Path.Combine(install, "zone", language, abbr + "base.ipak"));

        string[] modules = ["ui/t6/codbase.lua", "ui_mp/t6/main.lua", "ui_mp/t6/mainmenu.lua",
            "ui/t6/menus/popupmenus.lua", IsZombies ? "ui_mp/t6/zombie/ffotdzm.lua" : "ui_mp/t6/ffotdmp.lua"];
        var found = new HashSet<string>(StringComparer.Ordinal);
        long declaredZoneBytes = 0;
        foreach (string path in fastfiles)
        {
            using var stream = FastFileStream.Open(path);
            byte[] header = new byte[0x28];
            stream.Read(header);
            uint size = BinaryPrimitives.ReadUInt32LittleEndian(header);
            long blocks = 0;
            for (int i = 0; i < 8; ++i)
                blocks = checked(blocks + BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(8 + i * 4)));
            declaredZoneBytes = checked(declaredZoneBytes + blocks);
            long headroom = availableMemory();
            if (size > int.MaxValue || headroom <= size || headroom <= declaredZoneBytes)
                throw new InvalidOperationException($"Insufficient memory for {Mode} frontend content: " +
                    $"declared zone allocations {declaredZoneBytes} bytes, available headroom {headroom} bytes.");
            byte[] data = new byte[checked((int)size)];
            stream.Read(data);
            if (!stream.AtEnd())
                throw new InvalidDataException($"Frontend zone '{path}' exceeds its declared stream size.");
            foreach (string module in modules)
                if (ContainsRawLua(data, module))
                    found.Add(module);
        }
        foreach (string module in modules)
            if (!found.Contains(module))
                throw new InvalidDataException($"Required {Mode} frontend module '{module}' is absent or malformed.");
        foreach (string path in packs)
        {
            // Independent metadata/index reader: never registers this handle with the source image owner.
            using var pack = T6IPak.Open(Path.GetFileNameWithoutExtension(path), path);
            if (pack is null)
                throw new InvalidDataException($"Required {Mode} frontend pack is unreadable: {path}");
        }
        return new(language, required.AsReadOnly(), Array.AsReadOnly(modules), declaredZoneBytes);

        void Require(string path)
        {
            if (!File.Exists(path) || new FileInfo(path).Length == 0)
                throw new FileNotFoundException($"Required {Mode} frontend content is missing: {path}", path);
            required.Add(path);
        }
        void AddFastfile(string path) { Require(path); fastfiles.Add(path); }
        void AddPack(string path) { Require(path); packs.Add(path); }
    }

    static long AvailableMemoryBytes()
    {
        if (OperatingSystem.IsWindows())
        {
            var status = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
            if (!GlobalMemoryStatusEx(ref status))
                throw new InvalidOperationException("Unable to inspect available memory before frontend loading.");
            return checked((long)Math.Min(status.AvailablePhysical, status.AvailableVirtual));
        }
        var memory = GC.GetGCMemoryInfo();
        return memory.TotalAvailableMemoryBytes - GC.GetTotalMemory(false);
    }

    [StructLayout(LayoutKind.Sequential)]
    struct MemoryStatus
    {
        public uint Length, Load;
        public ulong TotalPhysical, AvailablePhysical, TotalPageFile, AvailablePageFile,
            TotalVirtual, AvailableVirtual, AvailableExtendedVirtual;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);

    // Read-only RawFile metadata recognizer, matching the retail inline name/length/buffer layout. This is
    // dependency preflight, not a substitute for the authenticated loader or VM initialization/readiness gate.
    static bool ContainsRawLua(ReadOnlySpan<byte> data, string name)
    {
        byte[] encoded = Encoding.ASCII.GetBytes(name + "\0");
        int start = 0;
        while (start < data.Length)
        {
            int relative = data[start..].IndexOf(encoded);
            if (relative < 0) return false;
            int offset = start + relative;
            int body = offset + encoded.Length;
            if (offset >= 12 && BinaryPrimitives.ReadUInt32LittleEndian(data[(offset - 12)..]) == uint.MaxValue &&
                BinaryPrimitives.ReadUInt32LittleEndian(data[(offset - 4)..]) == uint.MaxValue)
            {
                uint length = BinaryPrimitives.ReadUInt32LittleEndian(data[(offset - 8)..]);
                if (length >= 4 && length <= data.Length - body && data.Slice(body, 4).SequenceEqual("\u001bLua"u8))
                    return true;
            }
            start = offset + 1;
        }
        return false;
    }
}
