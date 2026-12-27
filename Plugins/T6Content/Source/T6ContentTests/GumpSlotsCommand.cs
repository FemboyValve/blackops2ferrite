using System.Reflection;
using System.Text.Json;
using System.Runtime.InteropServices;
using T6.Content.Loader;
using T6.Content;

// Leaf checks only. The oracle executes original ZM allocator/inlined release bytes; fixture
// masks do not establish loaded zones, PMem block reuse, CSC completion or bus-route streaming.
internal static class GumpSlotsCommand
{
    public static int Run(string[] args)
    {
        const string oracleFlag = "--memory-oracle=";
        const string loadOracleFlag = "--load-oracle=";
        string? loadOracle = args.FirstOrDefault(a => a.StartsWith(loadOracleFlag, StringComparison.Ordinal))?[loadOracleFlag.Length..];
        args = args.Where(a => !a.StartsWith(loadOracleFlag, StringComparison.Ordinal)).ToArray();
        string? memoryOracle = args.FirstOrDefault(a => a.StartsWith(oracleFlag, StringComparison.Ordinal))?[oracleFlag.Length..];
        args = args.Where(a => !a.StartsWith(oracleFlag, StringComparison.Ordinal)).ToArray();
        if (args.Length is not (1 or 2))
        {
            Console.Error.WriteLine("usage: T6ContentTests gump-slots <slots-oracle.json> [retail-install-for-source-lifecycle]");
            return 2;
        }
        using var document = JsonDocument.Parse(File.ReadAllText(args[0]));
        var root = document.RootElement;
        if (root.GetProperty("sha256").GetString() != "293647b8c9adac63a54eb21f1add24ca5aee8c0219814409b6c84c4bf457e2ce")
            throw new InvalidDataException("Unexpected retail oracle image");
        var field = typeof(T6GumpZoneSlots).GetField("zoneForSlot_", BindingFlags.Instance | BindingFlags.NonPublic)!;
        int checks = 0, failures = 0;
        void Check(bool passed, string detail)
        {
            ++checks;
            if (!passed) { ++failures; Console.WriteLine("FAIL " + detail); }
        }
        foreach (var test in root.GetProperty("cases").EnumerateArray())
        {
            var owner = new T6GumpZoneSlots(test.GetProperty("configuredCount").GetInt32());
            uint[] masks = (uint[])field.GetValue(owner)!;
            uint[] before = test.GetProperty("before").EnumerateArray().Select(v => v.GetUInt32()).ToArray();
            before.CopyTo(masks, 0); // Isolated native-data input boundary, never a production cache producer.
            int slot = test.GetProperty("slot").GetInt32();
            string operation = test.GetProperty("operation").GetString()!;
            uint result = operation == "allocate" ? owner.Allocate(slot) : owner.Release(slot);
            uint[] after = test.GetProperty("after").EnumerateArray().Select(v => v.GetUInt32()).ToArray();
            Check(result == test.GetProperty("result").GetUInt32() && masks.SequenceEqual(after),
                $"{operation} slot{slot} [{string.Join(',', before)}]");
        }
        Check(checks == 25000, "exhaustive configured-count oracle coverage");

        var shared = new T6GumpZoneSlots(4);
        Check(shared.Allocate(0) == 1, "initial allocation");
        shared.Share(1, 0);
        shared.Share(2, 0);
        Check(shared.Release(0) == 0 && shared.Release(1) == 0 && shared.Release(2) == 1,
            "final physical owner alone requests retirement");
        shared.Allocate(0);
        shared.Share(1, 0);
        Check(shared.Allocate(1) == 2 && shared.ZoneForSlot(0) == 1, "shared replacement preserves retained owner");
        Check(shared.Allocate(1) == 2, "unshared replacement reuses its current physical mask");
        var beforeInvalid = Enumerable.Range(0, 4).Select(shared.ZoneForSlot).ToArray();
        bool rejected = false;
        try { shared.Allocate(4); } catch (ArgumentOutOfRangeException) { rejected = true; }
        Check(rejected && Enumerable.Range(0, 4).Select(shared.ZoneForSlot).SequenceEqual(beforeInvalid), "invalid allocate rejects before mutation");
        rejected = false;
        try { shared.Release(-1); } catch (ArgumentOutOfRangeException) { rejected = true; }
        Check(rejected && Enumerable.Range(0, 4).Select(shared.ZoneForSlot).SequenceEqual(beforeInvalid), "invalid release rejects before mutation");
        rejected = false;
        try { shared.Share(0, 3); } catch (InvalidOperationException) { rejected = true; }
        Check(rejected && Enumerable.Range(0, 4).Select(shared.ZoneForSlot).SequenceEqual(beforeInvalid), "empty share rejects before mutation");
        Check(new T6GumpZoneSlots(0).Allocate(0) == 1, "native first allocation before preallocation count publication");
        var advancing = new T6GumpZoneSlots();
        advancing.Allocate(0);
        advancing.SetAllocatedZoneCount(1);
        Check(advancing.ZoneForSlot(0) == 1 && advancing.Allocate(1) == 2, "first preallocation count publication retains assigned masks");
        advancing.SetAllocatedZoneCount(2);
        advancing.Share(1, 0);
        Check(advancing.Allocate(1) == 2 && advancing.ZoneForSlot(0) == 1, "published second block count participates in shared-slot split");
        var masksBeforeInvalidCount = Enumerable.Range(0, 4).Select(advancing.ZoneForSlot).ToArray();
        rejected = false;
        try { advancing.SetAllocatedZoneCount(5); } catch (ArgumentOutOfRangeException) { rejected = true; }
        Check(rejected && Enumerable.Range(0, 4).Select(advancing.ZoneForSlot).SequenceEqual(masksBeforeInvalidCount), "invalid count update preserves assignments");
        advancing.Share(1, 0);
        Check(advancing.Release(0) == 0, "invalid count update preserves reference scan count");
        rejected = false;
        try { new T6GumpZoneSlots(5); } catch (ArgumentOutOfRangeException) { rejected = true; }
        Check(rejected, "configuration beyond four physical masks rejects");
        if (memoryOracle is not null) RunMemoryOracle(memoryOracle, Check);
        // Real managed backing: a retained source block survives replacement; final release
        // invalidates reads. This does not send a load/flush event or prove runtime streaming.
        var memory = new XMemory();
        uint cursor = 0x10000;
        var mapped = new Dictionary<uint, uint>();
        int allocations = 0, releases = 0;
        var heap = new T6GumpMemory((size, location) =>
        {
            ++allocations;
            if (location == 2) return 0x88888888;
            uint start = cursor;
            uint bytes = size + (location == 0 ? 15u : 0u);
            cursor = (start + bytes + 0xfff) & 0xfffff000;
            memory.Map(start, bytes, "gump-test");
            mapped.Add(start, bytes);
            return start;
        }, address =>
        {
            ++releases;
            if (address == 0x88888888) return;
            memory.Unmap(address);
            mapped.Remove(address);
        });
        heap.LoadMask = 8;
        uint slice3 = heap.Allocate(1024, 0, 0, "area-three");
        Check(heap.Count == 4 && heap.Stride(0) == 2048 && slice3 == heap.Base(0) + 6144,
            "first high physical owner fixes four-slice allocation and retail rounding");
        memory.W32(slice3, 0x12345678);
        heap.LoadMask = 1;
        uint slice0 = heap.Allocate(7000, 0, 0, "area-zero");
        Check(allocations == 1 && heap.Stride(0) == 2048 && slice0 == heap.Base(0) && memory.U32(slice3) == 0x12345678,
            "retained original stride and other physical slice survive later request");
        heap.UnloadMask = T6GumpMemory.NoWork;
        heap.Free(0, false);
        Check(heap.Used(0, 0) && heap.Name(0) == "area-zero", "invalid work unload is original no-op");
        heap.UnloadMask = 8;
        heap.Free(0, false);
        Check(heap.Count == 4 && releases == 0 && heap.Name(3) == "", "another physical owner retains backing");
        heap.UnloadMask = 1;
        heap.Free(0, true);
        Check(heap.Count == 4 && releases == 0 && memory.U32(slice3) == 0x12345678,
            "in-progress replacement retains unused mapped backing");
        heap.LoadMask = 1;
        Check(heap.Allocate(1024, 0, 0, "replacement") == slice0 && allocations == 1,
            "replacement reuses actual backing address");
        heap.UnloadMask = 1;
        heap.Free(0, false);
        rejected = false;
        try { memory.U32(slice0); } catch (ZoneMemoryException) { rejected = true; }
        Check(rejected && mapped.Count == 0 && heap.Count == 0 && releases == 1 &&
            heap.LoadMask == T6GumpMemory.NoWork && heap.UnloadMask == T6GumpMemory.NoWork,
            "final owner frees actual mapped backing and resets work masks");
        heap.LoadMask = 1;
        Check(heap.Allocate(1, 7, 2, "stream") == 0x88888888 && mapped.Count == 0,
            "original location-two stream sentinel allocates no managed bytes");
        heap.FreeAll();
        Check(heap.Count == 0 && heap.Base(7) == 0 && heap.Stride(7) == 0 && releases == 2,
            "sentinel block lifetime clears without unmapping an address");
        heap.LoadMask = 0;
        heap.Allocate(1, 1, 1, new string('x', 70) + "\0tail");
        Check(heap.Count == 1 && heap.Name(0).Length == 63, "no matching mask falls back zero and name truncates63");
        heap.FreeAll();
        using (var admission = new XAssetDatabase(".", "english", T6ModeProfile.Zombies))
        {
            rejected = false;
            try { admission.ValidateSelectedGumpBlocks([uint.MaxValue, 0, 0, 0, 0, 0, 0, 0]); }
            catch (FastFileException) { rejected = true; }
            Check(rejected && admission.ZoneMemoryEnd == XAssetDatabase.ZoneRegionStart &&
                admission.MappedBytes == 0 && admission.GumpMemory.Count == 0,
                "malformed source-size wrap rejects before publishing globals/heaps");
        }
        if (args.Length == 2)
        {
            string install = args[1];
            using var images = T6ImageSource.ForStaticInspection(install, TestInstall.Language(install), T6ModeProfile.Zombies);
            using var database = new XAssetDatabase(install, TestInstall.Language(install), T6ModeProfile.Zombies) { PackRegistry = images };
            database.ConfigureClientSoundAssetRegistration(false);
            database.LoadMpResidentZones();
            var resident = database.Zones.Select(z => z.Name).ToArray();
            var packs = images.Slots().Select(s => (s.Slot, s.Pack.Path, s.RefCount)).ToArray();
            LoadedZone? previous = null;
            uint previousBlock = 0;
            foreach (string location in new[] { "transit", "town", "farm", "transit" })
            {
                database.LoadZombiesInspectionLevel("zm_transit", "zsurvival", location, "zstandard");
                var areas = database.Zones.Where(z => (z.Flags & 0x200000) != 0).ToArray();
                Check(areas.Length == 1 && areas[0].Complete && database.GumpMemory.Count == 1 &&
                    database.GumpMemory.Stride(0) >= 2048 && database.GumpMemory.Used(0, 0),
                    $"real {location} area has completed source walk and genuine single-slot block backing");
                if (previous is not null)
                {
                    rejected = false;
                    try { previous.U32(previousBlock); } catch (InvalidOperationException) { rejected = true; }
                    Check(rejected && !previous.IsLoaded, "retired area's generation rejects a read after reload");
                }
                previous = areas.Single();
                previousBlock = database.GumpMemory.Base(0);
                uint areaMask = database.SourceGumpMask(0);
                string requested = database.SourceGumpRequested(0);
                Check(database.LoadSourceGump("", -1) is null && database.SourceGumpMask(0) == areaMask &&
                    database.SourceGumpRequested(0) == requested, "empty source request returns before slot validation or mutation");
                rejected = false;
                try { database.LoadSourceGump(previous.Name, 1); } catch (InvalidOperationException) { rejected = true; }
                Check(rejected && previous.IsLoaded && database.GumpMemory.Count == 1 && database.SourceGumpMask(1) == 0 &&
                    database.SourceGumpRequested(1) == "", "count-one source rejects out-of-domain alias before mutation");
                Check(ReferenceEquals(previous, database.LoadSourceGump(previous.Name.ToUpperInvariant(), 0)) &&
                    database.GumpMemory.Base(0) == previousBlock,
                    "case-insensitive same-slot source request reuses real resident generation and backing");
                requested = database.SourceGumpRequested(0); // The genuine uppercase request has now been published.
                var clipMaps = database.AssetsOfType(XAssetType.ClipMapPvs).Where(a => !a.IsDefault).ToArray();
                int authoredDynEnts = clipMaps.Sum(a => (int)database.Memory.U16(a.Header + L.clipMap_t.dynEntCount));
                int sweeps = database.SourceDynEntSweepCount;
                database.FlushSourceGump(3); // Authentic no-physical-release branch still checks DynEnts.
                Check(authoredDynEnts > 0 && database.SourceDynEntSweepCount == sweeps + 1 &&
                    database.LastSourceDynEntChecked == authoredDynEnts && previous.IsLoaded,
                    "empty logical flush walks real installed clipmap DynEnts without retiring the area's source");
                uint liveClient = database.Memory.U32(clipMaps.First(a => database.Memory.U16(a.Header + L.clipMap_t.dynEntCount) != 0)
                    .Header + L.clipMap_t.dynEntClientList);
                uint savedPhysics = database.Memory.U32(liveClient + L.DynEntityClient.physObjId);
                database.Memory.W32(liveClient + L.DynEntityClient.physObjId, 42); // Isolated actual-array boundary input, restored below.
                try
                {
                    rejected = false;
                    try { database.FlushSourceGump(0); }
                    catch (InvalidOperationException e) when (e.Message.Contains("live DynEnt physics", StringComparison.Ordinal)) { rejected = true; }
                    Check(rejected && previous.IsLoaded && database.SourceGumpMask(0) == areaMask &&
                        database.SourceGumpRequested(0) == requested && database.SourceDynEntSweepCount == sweeps + 1 &&
                        database.Memory.U32(liveClient + L.DynEntityClient.physObjId) == 42,
                        "live source DynEnt physics rejects before logical/source retirement and preserves handle");
                }
                finally { database.Memory.W32(liveClient + L.DynEntityClient.physObjId, savedPhysics); }
                Console.WriteLine($"source area={previous.Name} mappedBytes={database.MappedBytes} blockCount={database.GumpMemory.Count}");
            }
            int finalSweep = database.SourceDynEntSweepCount;
            database.FlushSourceGump(0);
            Check(previous is { IsLoaded: false } && database.SourceDynEntSweepCount == finalSweep + 1 &&
                database.LastSourceDynEntChecked > 0 && database.Zone("zm_transit") is { IsLoaded: true },
                "final physical GUMP release checks retained base clipmap after registry and backing retirement");
            database.UnloadZombiesInspectionLevel();
            rejected = false;
            try { database.Memory.U32(previousBlock); } catch (ZoneMemoryException) { rejected = true; }
            Check(rejected && database.GumpMemory.Count == 0 && database.ZoneMemoryEnd == database.ResidentZoneMemoryEnd,
                "source area final unload unmaps block backing and restores resident cursor");
            Check(database.Zones.Select(z => z.Name).SequenceEqual(resident) &&
                images.Slots().Select(s => (s.Slot, s.Pack.Path, s.RefCount)).SequenceEqual(packs),
                "source reload sequence restores resident zones and image-pack references");
            // Deliberately fail the publication callback AFTER a genuine installed area has
            // decoded and registered its packs. This exercises partial production rollback,
            // not a fabricated asset/heap fixture, and does not alter installed content.
            var failingPacks = new FailingAreaPacks(images);
            database.PackRegistry = failingPacks;
            rejected = false;
            try { database.LoadZombiesInspectionLevel("zm_transit", "zsurvival", "transit", "zstandard"); }
            catch (InvalidOperationException e) when (e.Message == FailingAreaPacks.Failure) { rejected = true; }
            Check(rejected && database.Zone("zm_transit") is { Complete: true } && database.GumpMemory.Count == 0 &&
                !database.Zones.Any(z => (z.Flags & 0x200000) != 0),
                "genuine area post-pack failure rolls back source heaps and registry while preserving base owner");
            Check(database.ZoneMemoryEnd == failingPacks.BaseEnd &&
                images.Slots().Select(s => (s.Slot, s.Pack.Path, s.RefCount)).SequenceEqual(failingPacks.Before),
                "failed source area restores pre-area cursor and image-pack references");
            database.PackRegistry = images;
            database.LoadZombiesInspectionLevel("zm_transit", "zsurvival", "transit", "zstandard");
            Check(database.GumpMemory.Count == 1 && database.Zone("zm_transit_gump_busstation") is { Complete: true },
                "fresh source load succeeds after failed area rollback");
            database.UnloadZombiesInspectionLevel();
            if (loadOracle is not null && !RunLoadOracle(database, images, install, loadOracle, Check)) return 3;
        }
        Console.WriteLine($"GUMP slot leaves: {checks} checks, {failures} failures; no runtime load/flush completion claimed");
        return failures == 0 ? 0 : 1;
    }

    static bool RunLoadOracle(XAssetDatabase database, T6ImageSource images, string install, string path, Action<bool, string> check)
    {
        using var json = JsonDocument.Parse(File.ReadAllText(path));
        if (json.RootElement.GetProperty("sha256").GetString() != "293647b8c9adac63a54eb21f1add24ca5aee8c0219814409b6c84c4bf457e2ce")
            throw new InvalidDataException("Unexpected source load/flush oracle image");
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Expanded source fixture requires measured Windows physical and commit headroom");
        ulong bytes = 0;
        using (var prealloc = FastFileStream.Open(Path.Combine(install, "zone", "all", "zm_transit_gump_prealloc_0.ff"), "zm_transit_gump_prealloc_0"))
        {
            Span<byte> header = stackalloc byte[40];
            prealloc.Read(header);
            for (int b = 0; b < 7; ++b) // location2 block7 is the stream sentinel, no mapped heap.
            {
                ulong size = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(header[(8 + b * 4)..]);
                if (b == 0) size = Math.Max(size, 1024);
                if (size != 0) bytes = checked(bytes + ((size + 0x40e) & ~1023UL) * 4 + 15 + 4096);
            }
        }
        const ulong required = 7_073_741_824; // Same unchanged expanded TranZit physical/commit policy.
        var status = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
        if (!GlobalMemoryStatusEx(ref status)) throw new InvalidOperationException("Cannot measure expanded source fixture headroom");
        bool admitted = status.AvailablePhysical >= required && status.AvailablePageFile >= required;
        Console.WriteLine(JsonSerializer.Serialize(new { boundary = "gump-expanded-source-fixture", actualPreallocFourSliceBytes = bytes,
            availablePhysicalBytes = status.AvailablePhysical, availableCommitBytes = status.AvailablePageFile, requiredFreeBytes = required, admitted }));
        if (!admitted) { Console.WriteLine("Expanded source fixture blocked before allocation; existing capacity reserve retained"); return false; }
        database.LoadZombiesInspectionLevel("zm_transit", "zsurvival");
        // Explicit offline caller fixture: a genuine prealloc_0 header first requested at logical3
        // establishes physical count4. This is NOT the authored single-player CSC producer.
        LoadedZone? bus = null;
        foreach (var step in json.RootElement.GetProperty("steps").EnumerateArray())
        {
            string op = step.GetProperty("operation").GetString()!;
            string name = step.GetProperty("name").GetString()!;
            int slot = step.GetProperty("slot").GetInt32();
            if (op == "load") database.LoadSourceGump(name, slot);
            else if (op == "flush") database.FlushSourceGump(slot);
            else database.FlushSourceGumps();
            check(Enumerable.Range(0, 4).Select(database.SourceGumpMask).SequenceEqual(step.GetProperty("masks").EnumerateArray().Select(v => v.GetUInt32())) &&
                Enumerable.Range(0, 4).Select(database.GumpMemory.Name).SequenceEqual(step.GetProperty("names").EnumerateArray().Select(v => v.GetString())) &&
                Enumerable.Range(0, 4).Select(database.SourceGumpRequested).SequenceEqual(step.GetProperty("requests").EnumerateArray().Select(v => v.GetString())),
                "unchanged original source load/flush masks, names and requests " + op + " " + name);
            check(!database.SourceGumpLoadInProgress && !database.SourceGumpSuppressPrints,
                "completed managed source walk clears source work flags without a client event");
            if (op == "load" && slot == 0 && name.EndsWith("busstation", StringComparison.Ordinal)) bus = database.Zone(name);
            if (op == "load" && name == "ZM_TRANSIT_GUMP_BUSSTATION")
            {
                check(!database.IsSourceGumpLoaded(name) && database.IsSourceGumpLoaded(name.ToLowerInvariant()),
                    "case-sensitive resident query differs from case-insensitive source alias");
                database.FlushSourceGump(0);
                check(bus is { IsLoaded: true } && database.SourceGumpMask(1) == 1,
                    "shared source generation survives a non-final logical release");
                database.LoadSourceGump(name.ToLowerInvariant(), 0);
                check(ReferenceEquals(bus, database.Zone(name)) && database.SourceGumpMask(0) == 1,
                    "same-resident source load preserves actual generation");
            }
            if (op == "load" && name.EndsWith("farm", StringComparison.Ordinal))
            {
                check(bus is { IsLoaded: true } && database.SourceGumpMask(0) == 1 && database.SourceGumpMask(1) == 2,
                    "shared replacement splits into retained physical slice without retiring other generation");
                int count = database.Zones.Count();
                database.LoadXAssets([new(null, 0, 0x80200000)]);
                check(count == database.Zones.Count() && bus is { IsLoaded: true },
                    "generic GUMP freeFlags with no work slice cannot retire unrelated sources");
            }
            if (op == "flush" && slot == 0 && bus is not null)
            {
                bool rejected = false;
                try { bus.U32(database.GumpMemory.Base(0)); } catch (InvalidOperationException) { rejected = true; }
                check(rejected && !bus.IsLoaded && database.Zone("zm_transit_gump_farm") is { IsLoaded: true },
                    "physical source flush invalidates exactly its generation and preserves other slice");
            }
            if (op == "load" && name.EndsWith("town", StringComparison.Ordinal))
            {
                var retained = database.Zone(name)!;
                var masks = Enumerable.Range(0, 4).Select(database.SourceGumpMask).ToArray();
                var requested = Enumerable.Range(0, 4).Select(database.SourceGumpRequested).ToArray();
                bool rejected = false;
                try { database.LoadSourceGump("does_not_exist", 2); } catch (FileNotFoundException) { rejected = true; }
                check(rejected && Enumerable.Range(0, 4).Select(database.SourceGumpMask).SequenceEqual(masks) &&
                    Enumerable.Range(0, 4).Select(database.SourceGumpRequested).SequenceEqual(requested),
                    "missing source preflight rejects before logical/requested-name mutation");
                var failing = new FailingAreaPacks(images);
                database.PackRegistry = failing;
                rejected = false;
                try { database.LoadSourceGump("zm_transit_gump_busstation", 2); }
                catch (InvalidOperationException e) when (e.Message == FailingAreaPacks.Failure) { rejected = true; }
                check(rejected && retained.IsLoaded && database.SourceGumpMask(0) == 1 && database.SourceGumpMask(1) == 2 &&
                    database.SourceGumpMask(2) == 0 && database.SourceGumpMask(3) == 8 && database.GumpMemory.Count == 4,
                    "genuine post-pack source failure preserves other physical owners and backing");
                check(images.Slots().Select(s => (s.Slot, s.Pack.Path, s.RefCount)).SequenceEqual(failing.Before),
                    "failed physical source generation restores image-pack references");
                database.PackRegistry = images;
                database.LoadSourceGump("zm_transit_gump_busstation", 2);
                check(database.Zone("zm_transit_gump_busstation") is { Complete: true } && retained.IsLoaded,
                    "genuine physical source loads again after local failure");
                database.FlushSourceGump(2);
            }
        }
        check(database.GumpMemory.Count == 0 && Enumerable.Range(0, 4).All(i => database.SourceGumpMask(i) == 0),
            "source flush-all retires every logical reference and final real backing");
        database.UnloadZombiesInspectionLevel();
        return true;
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

    static void RunMemoryOracle(string path, Action<bool, string> check)
    {
        using var json = JsonDocument.Parse(File.ReadAllText(path));
        if (json.RootElement.GetProperty("sha256").GetString() != "293647b8c9adac63a54eb21f1add24ca5aee8c0219814409b6c84c4bf457e2ce")
            throw new InvalidDataException("Unexpected memory oracle original image");
        foreach (var sequence in json.RootElement.GetProperty("sequences").EnumerateArray())
        {
            var allocations = new List<(uint Size, uint Location, uint Result)>();
            int freeCalls = 0;
            var owner = new T6GumpMemory((size, location) =>
            {
                uint result = location == 2 ? 0x88888888 : 0x20000000 + (uint)allocations.Count * 0x10000;
                allocations.Add((size, location, result));
                return result;
            }, _ => ++freeCalls);
            foreach (var op in sequence.EnumerateArray())
            {
                uint result = 0;
                string operation = op.GetProperty("operation").GetString()!;
                if (operation == "allocate")
                {
                    owner.LoadMask = op.GetProperty("mask").GetUInt32();
                    result = owner.Allocate(op.GetProperty("size").GetUInt32(), op.GetProperty("block").GetInt32(),
                        op.GetProperty("location").GetUInt32(), op.GetProperty("name").GetString());
                }
                else if (operation == "free")
                {
                    owner.UnloadMask = op.GetProperty("mask").GetUInt32();
                    owner.Free(op.GetProperty("block").GetInt32(), op.GetProperty("progress").GetBoolean());
                }
                else owner.FreeAll();
                var after = op.GetProperty("after");
                check(result == op.GetProperty("result").GetUInt32() && owner.Count == after.GetProperty("count").GetInt32() &&
                    Enumerable.Range(0, 8).Select(owner.Base).SequenceEqual(after.GetProperty("bases").EnumerateArray().Select(v => v.GetUInt32())) &&
                    Enumerable.Range(0, 8).Select(owner.Stride).SequenceEqual(after.GetProperty("strides").EnumerateArray().Select(v => v.GetUInt32())) &&
                    Enumerable.Range(0, 32).Select(i => owner.Used(i / 8, i % 8)).SequenceEqual(after.GetProperty("used").EnumerateArray().Select(v => v.GetBoolean())) &&
                    Enumerable.Range(0, 4).Select(owner.Name).SequenceEqual(after.GetProperty("names").EnumerateArray().Select(v => v.GetString())) &&
                    owner.LoadMask == after.GetProperty("loadMask").GetUInt32() && owner.UnloadMask == after.GetProperty("unloadMask").GetUInt32() &&
                    allocations.SequenceEqual(after.GetProperty("allocations").EnumerateArray().Select(v => (v[0].GetUInt32(), v[1].GetUInt32(), v[2].GetUInt32()))) &&
                    freeCalls == after.GetProperty("freeCalls").GetInt32(), "unchanged original memory-owner " + operation);
            }
        }
    }

    sealed class FailingAreaPacks(T6ImageSource images) : IXZonePackRegistry
    {
        internal const string Failure = "GUMP focused post-pack failure";
        internal uint BaseEnd;
        internal (int Slot, string Path, int RefCount)[] Before = [];
        public void AddPackfilesForZone(XAssetDatabase database, string name)
        {
            if (!name.StartsWith("zm_transit_gump_", StringComparison.Ordinal))
            {
                images.AddPackfilesForZone(database, name);
                BaseEnd = database.ZoneMemoryEnd;
                return;
            }
            Before = images.Slots().Select(s => (s.Slot, s.Pack.Path, s.RefCount)).ToArray();
            images.AddPackfilesForZone(database, name);
            throw new InvalidOperationException(Failure);
        }
        public void RemovePackfilesForZone(XAssetDatabase database, string name) => images.RemovePackfilesForZone(database, name);
    }
}
