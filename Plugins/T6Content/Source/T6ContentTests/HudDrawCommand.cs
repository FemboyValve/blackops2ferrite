using System.Buffers.Binary;
using System.Numerics;
using System.Text;
using T6.Content;
using T6.Content.Lui;
using T6.Content.Loader;
using T6.Content.LuiCod;
using T6.Content.Ui;

internal static class LegacyUiExpressionScratchChecks
{
    internal static int Run()
    {
        int checks = 0;
        void Check(bool ok, string name)
        {
            if (!ok) throw new InvalidOperationException("legacy expression scratch: " + name);
            checks++;
        }
        var memory = new XMemory();
        memory.Map(0x10000, 0x10000, "expression scratch behavioral fixture");
        var owner = new LegacyUiExpressionOwner(memory, Array.Empty<string>());
        var dvars = new Dvars();
        var engine = new LuiCodEngine { Dvars = dvars, Print = _ => { } };
        using var entered = engine.Enter();

        void Statement(uint statement, uint rpn, params (uint Type, int DataType, uint Word)[] entries)
        {
            memory.W32(statement + L.ExpressionStatement.numRpn, (uint)entries.Length);
            memory.W32(statement + L.ExpressionStatement.rpn, rpn);
            for (int i = 0; i < entries.Length; ++i)
            {
                uint row = rpn + (uint)(i * L.expressionRpn.Size);
                memory.W32(row, entries[i].Type);
                memory.W32(row + 4, (uint)entries[i].DataType);
                memory.W32(row + 8, entries[i].Word);
            }
        }
        void Text(uint address, ReadOnlySpan<byte> text)
        {
            text.CopyTo(memory.Span(address, text.Length));
            memory.Span(address + (uint)text.Length, 1)[0] = 0;
        }
        const uint scalar = 0x10000, scalarRpn = 0x10100;
        const uint textResult = 0x10200, textRpn = 0x10300, textBytes = 0x11000;
        const uint invalid = 0x10400, invalidRpn = 0x10500;
        const uint nested = 0x10600, nestedRpn = 0x10700;
        const uint dvarStatement = 0x10800, dvarRpn = 0x10900, dvarName = 0x11100;
        Statement(scalar, scalarRpn, (0, LuiCodExpDataType.VAL_INT, 777), (3, 0, 0));
        Check(owner.Evaluate(0, 0, scalar, out var scalarValue) && scalarValue.intVal == 777,
            "initial scalar evaluation");
        memory.W32(scalarRpn + 8, 991);
        Check(owner.Evaluate(0, 0, scalar, out scalarValue) && scalarValue.intVal == 991,
            "reused scratch reads mutable constant, never caches result");
        Text(textBytes, "prior"u8);
        Statement(textResult, textRpn, (0, LuiCodExpDataType.VAL_STRING, textBytes), (3, 0, 0));
        Check(owner.Evaluate(0, 0, textResult, out var savedString) && savedString.@string.Bytes.SequenceEqual("prior"u8),
            "authored string result");
        Text(textBytes, "after"u8);
        Check(owner.Evaluate(0, 0, textResult, out var nextString) && nextString.@string.Bytes.SequenceEqual("after"u8) &&
            savedString.@string.Bytes.SequenceEqual("prior"u8),
            "returned string lifetime survives scratch reuse and authored mutation");

        // Native DvarInt rewrites the constant alias to VAL_DVAR. The next
        // evaluation must read the rewritten handle and the current dvar value.
        var dvar = dvars.Dvar_RegisterInt("expression_scratch_probe"u8, 12, -100, 100, 0, "scratch test");
        Text(dvarName, "expression_scratch_probe"u8);
        Statement(dvarStatement, dvarRpn, (0, LuiCodExpDataType.VAL_STRING, dvarName),
            (2, unchecked((int)LegacyUiExpressionCallbacks.Addresses[31]), 0), (3, 0, 0));
        Check(owner.Evaluate(0, 0, dvarStatement, out var dvarValue) && dvarValue.intVal == 12 &&
            memory.I32(dvarRpn + 4) == LuiCodExpDataType.VAL_DVAR && memory.U32(dvarRpn + 8) == dvar.Address,
            "constant address alias preserves genuine dvar write-back");
        ((ILuiCodDvars)dvars).SetInt(dvar.Address, 23);
        Check(owner.Evaluate(0, 0, dvarStatement, out dvarValue) && dvarValue.intVal == 23,
            "rewritten constant evaluates current mutable dvar");

        Statement(invalid, invalidRpn, (0, LuiCodExpDataType.VAL_INT, 1), (1, 1, 0), (3, 0, 0));
        bool trapped = false;
        try { owner.Evaluate(0, 0, invalid, out _); }
        catch (T6.Content.Hks.HksTrapException) { trapped = true; }
        Check(trapped && owner.Evaluate(0, 0, scalar, out scalarValue) && scalarValue.intVal == 991,
            "exception releases scratch and cannot poison next evaluation");

        // !string reports an error and continues to push zero. Re-enter from
        // the actual print seam, beyond retained nesting depth, while clearing
        // dispatch metadata. Outer string write-back still needs its provenance.
        Statement(nested, nestedRpn, (0, LuiCodExpDataType.VAL_STRING, textBytes), (1, 8, 0), (3, 0, 0));
        int depth = 0, nestedCalls = 0;
        engine.Print = _ =>
        {
            owner.Clear();
            if (depth >= 12) return;
            depth++;
            try
            {
                if (!owner.Evaluate(0, 0, nested, out var nestedValue) || nestedValue.intVal != 0)
                    throw new InvalidOperationException("nested scratch result changed");
                nestedCalls++;
            }
            finally { depth--; }
        };
        Check(owner.Evaluate(0, 0, nested, out var outerValue) && outerValue.intVal == 0 && nestedCalls == 12 &&
            memory.I32(nestedRpn + 4) == LuiCodExpDataType.VAL_STRING && memory.U32(nestedRpn + 8) == textBytes,
            "nested callbacks use independent leases and defer provenance clear until idle");
        engine.Print = _ => { };

        // All popped and inactive slots, including hidden union references,
        // must be zeroed instead of only clearing the active operand count.
        var stack = new LUI_CoD_OperandStack();
        stack.stack[59].operands[9].SetString(savedString.@string);
        stack.stack[59].operands[9].address = new(stack.stack[58], 0);
        stack.stack[59].operandCount = 10;
        stack.Reset();
        Check(stack.numOperandLists == 0 && stack.stack[59].operandCount == 0 &&
            stack.stack[59].operands[9].@string.IsNull && stack.stack[59].operands[9].address.IsNull,
            "reset releases references in popped/inactive slots and union members");

        // No shipped callback currently returns Operand*, but preserve the
        // existing union contract if one does: detach cycles/shared targets as
        // well as the selected index before clearing a scratch lease.
        var aliasGraph = new LUI_CoD_OperandList { operandCount = 2 };
        aliasGraph.operands[0].SetInt(LuiCodExpDataType.VAL_INT, 41);
        aliasGraph.operands[1].dataType = LuiCodExpDataType.VAL_ADDRESS;
        aliasGraph.operands[1].address = new(aliasGraph, 0);
        var detach = typeof(LegacyUiExpressionOwner).GetMethod("DetachAddress",
            System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!;
        var escaped = (LuiCodOperandRef)detach.Invoke(null, [new LuiCodOperandRef(aliasGraph, 1)])!;
        Array.Clear(aliasGraph.operands);
        Check(escaped.Index == 1 && !ReferenceEquals(escaped.List, aliasGraph) &&
            ReferenceEquals(escaped.Target.address.List, escaped.List) && escaped.Target.address.Target.intVal == 41,
            "escaped alias graph retains index, shared references and cycles after lease clear");

        // Retention bounds are not authored expression limits: this expression
        // stays at two stack lists while exceeding the retained alias count.
        var manyConstants = new List<(uint Type, int DataType, uint Word)> { (0, LuiCodExpDataType.VAL_INT, 1) };
        for (int i = 1; i < 300; ++i)
        {
            manyConstants.Add((0, LuiCodExpDataType.VAL_INT, 1));
            manyConstants.Add((1, 5, 0));
        }
        manyConstants.Add((3, 0, 0));
        Statement(0x11200, 0x12000, manyConstants.ToArray());
        Check(owner.Evaluate(0, 0, 0x11200, out var manyValue) && manyValue.intVal == 300 &&
            owner.Evaluate(0, 0, scalar, out scalarValue) && scalarValue.intVal == 991,
            "constant overflow is transient and releases storage without an expression limit");

        var anotherOwner = new LegacyUiExpressionOwner(memory, Array.Empty<string>());
        Check(anotherOwner.Evaluate(0, 0, scalar, out scalarValue) && scalarValue.intVal == 991 &&
            owner.Evaluate(0, 0, scalar, out scalarValue) && scalarValue.intVal == 991,
            "owners do not share scratch");
        for (int i = 0; i < 64; ++i) owner.Evaluate(0, 0, scalar, out _);
        long allocatedBefore = GC.GetAllocatedBytesForCurrentThread();
        bool correct = true;
        for (int i = 0; i < 1000; ++i)
            correct &= owner.Evaluate(0, 0, scalar, out scalarValue) && scalarValue.intVal == 991;
        long allocated = GC.GetAllocatedBytesForCurrentThread() - allocatedBefore;
        Check(correct && allocated == 0, "warm scalar evaluation allocates zero operand/alias storage");
        Console.WriteLine($"legacy expression scratch: {checks} checks passed; warm 1000 evaluations allocated {allocated} bytes");
        return 0;
    }
}

internal static class LegacyHudNotifyChecks
{
    internal static int Run(LuiCodEngine engine)
    {
        int checks = 0;
        void Check(bool ok, string name)
        {
            if (!ok) throw new InvalidOperationException("legacy HUD notify: " + name);
            ++checks;
        }
        var originalCg = engine.cgArray;
        int originalFlags = engine.clientUIActiveFlags;
        var cg = new LuiCodCgame { time = 100 };
        var preservedMenuFlags = new Dictionary<uint, uint>();
        engine.cgArray = cg;
        try
        {
            // An empty display-context registry must not borrow a similarly
            // named Menu asset from elsewhere in the global database.
            engine.ClearLegacyHudMenus();
            engine.MenuShowNotify(0, 1);
            Check(cg.ammoFadeTime == 100 && cg.offhandFadeTime == 100 && engine.LegacyHudMenuCount == 0,
                "missing registered menu returns normally after independent fade updates");
            cg.offhandFadeTime = 0;
            cg.ammoFadeTime = 200;
            cg.time = 150;
            engine.MenuShowNotify(0, 5);
            Check(cg.ammoFadeTime == 200 && cg.offhandFadeTime == 150,
                "future ammo timestamp does not suppress independent offhand update");
            cg.time = 300;
            foreach (int type in new[] { 0, 3, 4, 6, 7, 8 }) engine.MenuShowNotify(0, type);
            Check(cg.healthFadeTime == 300 && cg.compassFadeTime == 300 && cg.stanceFadeTime == 300 &&
                cg.scoreFadeTime == 300 && cg.sprintFadeTime == 300 && cg.vehicleControlsFadeTime == 300,
                "paired client notification type fields");
            cg.time = 400;
            foreach (int type in new[] { -1, 2, 9 }) engine.MenuShowNotify(0, type);
            Check(cg.healthFadeTime == 300 && cg.ammoFadeTime == 200 && cg.compassFadeTime == 300,
                "type2 and out-of-range switches preserve timestamps");

            engine.LoadLegacyHudMenus();
            Console.WriteLine($"legacy HUD display context: {engine.LegacyHudMenuCount} registered menus from selected lists");
            var z = engine.Assets!.Database.Memory;
            foreach (var menuAsset in engine.Assets.Database.AssetsOfType(XAssetType.Menu))
            {
                uint flagAddress = menuAsset.Header + L.windowDef_t.dynamicFlags;
                preservedMenuFlags.TryAdd(flagAddress, z.U32(flagAddress));
            }
            // If the retail install contains a registered notify menu, exercise
            // the authored dynamicFlags word, retaining all other flag bits.
            foreach (var test in new[] { ("Health", 0, 1), ("Health_mp", 0, 0),
                         ("weaponinfo", 1, 1), ("weaponinfo_lowdef", 1, 1),
                         ("weaponinfo_mp", 1, 0), ("offhandinfo", 1, 1),
                         ("offhandinfo_mp", 1, 0), ("Compass", 3, 1), ("Compass_mp", 3, 0),
                         ("stance", 4, 1), ("stance_mp", 4, 0), ("objectiveinfo", 6, 1),
                         ("sprintMeter", 7, 1), ("sprintMeter_mp", 7, 0), ("RCBombHints", 8, 1) })
            {
                uint menu = engine.FindLegacyHudMenu(test.Item1);
                if (menu == 0) continue;
                uint address = menu + L.windowDef_t.dynamicFlags;
                uint original = z.U32(address);
                try
                {
                    z.W32(address, 0x80);
                    engine.clientUIActiveFlags = test.Item3;
                    cg.time += 100;
                    engine.MenuShowNotify(0, test.Item2);
                    Check(z.U32(address) == 0x84, test.Item1 + " authored visibility bit OR");
                    z.W32(address, 0x80);
                    engine.MenuShowNotify(0, test.Item2);
                    Check(z.U32(address) == 0x80, test.Item1 + " same-time notification suppressed");
                    cg.time--;
                    engine.MenuShowNotify(0, test.Item2);
                    Check(z.U32(address) == 0x80, test.Item1 + " backward-time notification suppressed");
                }
                finally { z.W32(address, original); }
            }
        }
        finally
        {
            if (engine.Assets is { } assets)
                foreach (var entry in preservedMenuFlags) assets.Database.Memory.W32(entry.Key, entry.Value);
            engine.cgArray = originalCg;
            engine.clientUIActiveFlags = originalFlags;
            engine.LoadLegacyHudMenus();
        }
        return checks;
    }
}

/// <summary>
/// T6ContentTests hud-draw &lt;install&gt;: G4's client-side native 2D hud elem pass (LuiCodHudDraw, Docs/T6HudPort.md "C2")
/// against t6mp's own functions. HudDrawOracle.g.cs (Tools/hudclient_oracle.py --emit-cs: ScrPlace_ApplyX / ApplyY,
/// GetHudElemOrg, OffsetHudElemY, SetHudElemPos, HudElemMaterialWidth / Height, the timer strings, HudElemColorToVec4,
/// ScrPlace_SetupFloatViewport and UI_GetFontHandle run in unicorn on hand-built structures) is replayed through the port
/// and compared bit for bit.
/// </summary>
internal static class HudDrawCommand
{
    static int failures_;
    static int passed_;

    static void Check(bool ok, string what)
    {
        if (ok)
        {
            ++passed_;
            return;
        }
        ++failures_;
        if (failures_ <= 40)
            Console.WriteLine("FAIL " + what);
    }

    sealed class NullLevelHost : ILuiCodLevelHost
    {
        public void LoadLevel(string mapName) { }
    }

    static Dictionary<string, string> Parse(string args) =>
        args.Split(';', StringSplitOptions.RemoveEmptyEntries).Select(p => p.Split('=', 2)).ToDictionary(p => p[0], p => p[1]);

    static float F(string hex) => BitConverter.UInt32BitsToSingle(Convert.ToUInt32(hex, 16));
    static string Hex(float f) => BitConverter.SingleToUInt32Bits(f).ToString("x8");

    static float Rf(byte[] b, int o) => BinaryPrimitives.ReadSingleLittleEndian(b.AsSpan(o));
    static int Ri(byte[] b, int o) => BinaryPrimitives.ReadInt32LittleEndian(b.AsSpan(o));
    static short Rs(byte[] b, int o) => BinaryPrimitives.ReadInt16LittleEndian(b.AsSpan(o));

    static LuiCodScreenPlacement Place(byte[] b)
    {
        Vector2 V(int o) => new(Rf(b, o), Rf(b, o + 4));
        return new LuiCodScreenPlacement
        {
            scaleVirtualToReal = V(0x00), scaleVirtualToFull = V(0x08), scaleRealToVirtual = V(0x10),
            virtualViewableMin = V(0x18), virtualViewableMax = V(0x20), virtualTweakableMin = V(0x28),
            virtualTweakableMax = V(0x30), realViewportBase = V(0x38), realViewportSize = V(0x40), realViewportMid = V(0x48),
            realViewableMin = V(0x50), realViewableMax = V(0x58), realTweakableMin = V(0x60), realTweakableMax = V(0x68),
            subScreen = V(0x70), hudSplitscreenScale = Rf(b, 0x78),
        };
    }

    static string PlaceHex(LuiCodScreenPlacement p)
    {
        var b = new byte[0x7c];
        void V(int o, Vector2 v)
        {
            BinaryPrimitives.WriteSingleLittleEndian(b.AsSpan(o), v.X);
            BinaryPrimitives.WriteSingleLittleEndian(b.AsSpan(o + 4), v.Y);
        }
        V(0x00, p.scaleVirtualToReal); V(0x08, p.scaleVirtualToFull); V(0x10, p.scaleRealToVirtual);
        V(0x18, p.virtualViewableMin); V(0x20, p.virtualViewableMax); V(0x28, p.virtualTweakableMin);
        V(0x30, p.virtualTweakableMax); V(0x38, p.realViewportBase); V(0x40, p.realViewportSize); V(0x48, p.realViewportMid);
        V(0x50, p.realViewableMin); V(0x58, p.realViewableMax); V(0x60, p.realTweakableMin); V(0x68, p.realTweakableMax);
        V(0x70, p.subScreen);
        BinaryPrimitives.WriteSingleLittleEndian(b.AsSpan(0x78), p.hudSplitscreenScale);
        return Convert.ToHexString(b).ToLowerInvariant();
    }

    static LuiCodHudElem Elem(byte[] b) => new()
    {
        x = Rf(b, 0), y = Rf(b, 4), fontScaleStartTime = Ri(b, 0x14), scaleStartTime = Ri(b, 0x24), fromX = Rf(b, 0x28),
        fromY = Rf(b, 0x2c), moveStartTime = Ri(b, 0x30), time = Ri(b, 0x34), fontScaleTime = Rs(b, 0x52), width = Rs(b, 0x58),
        height = Rs(b, 0x5a), fromWidth = Rs(b, 0x5c), fromHeight = Rs(b, 0x5e), scaleTime = Rs(b, 0x60), moveTime = Rs(b, 0x62),
        glowColor = BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(0x44)), fxBirthTime = Ri(b, 0x48), flags = BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(0x4c)),
        fxLetterTime = BinaryPrimitives.ReadUInt16LittleEndian(b.AsSpan(0x66)), fxDecayStartTime = BinaryPrimitives.ReadUInt16LittleEndian(b.AsSpan(0x68)),
        fxDecayDuration = BinaryPrimitives.ReadUInt16LittleEndian(b.AsSpan(0x6a)),
        type = b[0x70], alignOrg = b[0x72], alignScreen = b[0x73], fromAlignOrg = b[0x76], fromAlignScreen = b[0x77],
    };

    // "x,y,width,height,fontHeight (hex float bits),timeNow".
    static LuiCodCgHudElem Cghe(string text)
    {
        string[] p = text.Split(',');
        return new LuiCodCgHudElem { x = F(p[0]), y = F(p[1]), width = F(p[2]), height = F(p[3]), fontHeight = F(p[4]), timeNow = int.Parse(p[5]) };
    }

    public static int Run(string[] args)
    {
        if (args.Length == 1 && args[0] == "--expression-scratch")
            return LegacyUiExpressionScratchChecks.Run();
        if (args.Length < 1)
        {
            Console.Error.WriteLine("usage: hud-draw <install>");
            return 2;
        }
        string install = args[0];
        string language = TestInstall.Language(install);
        using var images = new T6ImageSource(install, language);
        using var database = new XAssetDatabase(install, language) { PackRegistry = images };
        var ui = new T6UiAssets(database, images);
        database.LoadMpStartupZones();
        ui.InitFontIconHandles();
        var sink = new T6.Content.Lui.LuiRenderRecordingSink();
        using var host = new LuiCodHost(ui, sink);
        host.Print = _ => { };
        host.Hardware = new T6SystemHardwareFacts(install, 1280, 720, windowFullscreen: false);
        host.LevelHost = new NullLevelHost();
        host.LoadedFraction = () => 1.0f;
        host.SetTime(1000);
        host.ComInit();
        host.PrepareFrontEnd();
        database.LoadMpFrontEnd();
        host.Init(frontEnd: true);
        using (host.Enter())
            ReplayOracle(host.Engine, sink);
        using (host.Enter())
            PassChecks(host.Engine, sink);
        using (host.Enter())
            NewHudChecks(host.Engine, sink);
        LegacyUiExpressionScratchChecks.Run();
        Console.WriteLine($"hud-draw: {HudDrawOracle.Cases.Length} oracle cases (t6mp sha1 {HudDrawOracle.Sha1}), {passed_} checks passed, {failures_} failed");
        Console.WriteLine(failures_ == 0 ? "hud-draw checks passed" : $"{failures_} hud-draw check(s) failed");
        return failures_ == 0 ? 0 : 1;
    }

    // The Font_s the text cases draw with, read from HudDrawOracle.FontBlob at its absolute addresses.
    sealed class BlobAssets(uint baseAddress, byte[] blob) : ILuiAssets
    {
        public uint DefaultMaterial => throw new NotSupportedException();
        public uint FindMaterial(ReadOnlySpan<byte> name) => throw new NotSupportedException();
        public uint FindFont(ReadOnlySpan<byte> name) => throw new NotSupportedException();
        ReadOnlySpan<byte> At(uint address, int size) => blob.AsSpan((int)(address - baseAddress), size);
        public byte ZoneU8(uint address) => At(address, 1)[0];
        public sbyte ZoneI8(uint address) => (sbyte)At(address, 1)[0];
        public ushort ZoneU16(uint address) => BinaryPrimitives.ReadUInt16LittleEndian(At(address, 2));
        public int ZoneI32(uint address) => BinaryPrimitives.ReadInt32LittleEndian(At(address, 4));
        public uint ZoneU32(uint address) => BinaryPrimitives.ReadUInt32LittleEndian(At(address, 4));
        public float ZoneF32(uint address) => BinaryPrimitives.ReadSingleLittleEndian(At(address, 4));
        public ReadOnlySpan<byte> ZoneCString(uint address) => throw new NotSupportedException();
    }

    // "count|digest" of the quads the sink recorded, in the oracle's canonical text ("material color corner*4" per quad).
    static string LastQuads = "";

    static string QuadDigest(LuiRenderRecordingSink sink)
    {
        var lines = new List<string>();
        foreach (LuiRecordedCommand c in sink.Commands)
        {
            if (c.Kind != LuiRenderCommandKind.DrawUIQuads)
                continue;
            for (int q = 0; q < c.QuadCount; ++q)
            {
                var corners = new List<string>();
                for (int k = 0; k < 4; ++k)
                    corners.Add($"{Hex(c.Xyz![q * 12 + k * 3])},{Hex(c.Xyz[q * 12 + k * 3 + 1])},{Hex(c.St![q * 8 + k * 2])},{Hex(c.St[q * 8 + k * 2 + 1])}");
                lines.Add($"{c.Material:x8} {c.Colors![q]:x8} {string.Join(' ', corners)}");
            }
        }
        string text = $"{lines.Count}|{string.Join('|', lines)}";
        LastQuads = text;
        return $"{lines.Count}|{Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(Encoding.ASCII.GetBytes(text))).ToLowerInvariant()}";
    }

    sealed class FakeGates(bool reticle, bool tv) : ILuiCodHudGates
    {
        public bool OverlayReticleActive(LuiCodCgame cg) => reticle;
        public bool IsTvguided(LuiCodCgame cg) => tv;
    }

    static int Quads(LuiRenderRecordingSink sink) =>
        sink.Commands.Where(c => c.Kind == LuiRenderCommandKind.DrawUIQuads).Sum(c => (int)c.QuadCount);

    // The pass (CG_Draw2dHudElems -> list gates -> DrawSingleHudElem2d) over a hand-built snapshot: the order (sort, then the
    // CRT qsort), each gate of 007a7030, the text and material painters' emission, and the loud traps.
    static void PassChecks(LuiCodEngine engine, LuiRenderRecordingSink sink)
    {
        LuiCodHudDraw draw = engine.hudDraw;
        var env = new LuiCodHudDraw.ViewEnvironment(1280, 720, 1.0f, 1.0f, 1.0f, false, false, false, 0.0f, 0.0f);
        draw.ScrPlace_SetupFloatViewport(draw.scrPlaceView[0], env, 0.0f, 0.0f, 1280.0f, 720.0f, false);
        string[] cs = new string[0xaf6];
        Array.Fill(cs, "");
        cs[0x1e8 + 1] = "Hello";
        cs[0x82a + 1] = "white";
        engine.gameState.SetAll(cs);
        var cg = new LuiCodCgame { time = 5000 };
        cg.nextSnap = new LuiCodSnapshot();
        engine.cgArray = cg;
        LuiCodPlayerState ps = cg.nextSnap.ps;

        LuiCodHudElem Text(float sort, uint flags = 1) => new()
        {
            type = 1, text = 1, sort = sort, flags = flags, ui3dWindow = 0xff, color = 0xffffffff, fontScale = 1.0f, font = 1, x = 100,
            y = 100,
        };

        // order: current then archival, type 0 skipped, sorted ascending by .sort
        ps.hudCurrent[0].CopyFrom(Text(3.0f));
        ps.hudCurrent[1].CopyFrom(Text(1.0f));
        ps.hudCurrent[3].CopyFrom(Text(2.0f));
        ps.hudArchival[0].CopyFrom(Text(0.5f));
        List<LuiCodHudElem> sorted = draw.GetSortedHudElems(cg);
        Check(sorted.Count == 4 && sorted.Select(e => e.sort).SequenceEqual([0.5f, 1.0f, 2.0f, 3.0f]),
            "007a6fc0: sorted by sort across current + archival");

        // gates (foreground flag 1 elems draw with foreground = true)
        void Gate(string what, Action<LuiCodHudElem> set, bool drawn, bool foreground = true, bool dead = true, bool killCam = false,
            bool reticle = false, bool tv = false)
        {
            draw.Gates = new FakeGates(reticle, tv);
            LuiCodHudElem e = Text(1.0f);
            set(e);
            sink.Commands.Clear();
            draw.CG_Draw2dHudElemList(cg, [e], 0, foreground, dead, killCam);
            Check((Quads(sink) > 0) == drawn, "007a7030 gate: " + what);
        }
        Gate("plain foreground elem draws", _ => { }, true);
        Gate("ui3dWindow >= 0 is skipped", e => e.ui3dWindow = 0, false);
        Gate("hideWhenDead (2) skipped when the player is not alive", e => e.flags |= 2, false, dead: false);
        Gate("hideWhenDead (2) draws when alive", e => e.flags |= 2, true, dead: true);
        Gate("foreground elem is skipped by the background pass", _ => { }, false, foreground: false);
        Gate("background elem draws in the background pass", e => e.flags &= ~1u, true, foreground: false);
        Gate("background elem is skipped by the foreground pass", e => e.flags &= ~1u, false);
        Gate("flag 0x40 skipped in the kill cam", e => e.flags |= 0x40, false, killCam: true);
        Gate("flag 0x40 draws outside the kill cam", e => e.flags |= 0x40, true);
        Gate("flag 0x2000 skipped under the overlay reticle", e => e.flags |= 0x2000, false, reticle: true);
        Gate("flag 0x400 skipped for a tv-guided player", e => e.flags |= 0x400, false, tv: true);
        Gate("flag 0x400 draws otherwise", e => e.flags |= 0x400, true);
        byte uiActive = T6.Content.Hks.Hks.M.U8(LuiCod.T6_LUI_CoD_block_034263b8 + 1);
        T6.Content.Hks.Hks.M.W8(LuiCod.T6_LUI_CoD_block_034263b8 + 1, 0);
        Gate("flag 4 draws while no menu is up", e => e.flags |= 4, true);
        T6.Content.Hks.Hks.M.W8(LuiCod.T6_LUI_CoD_block_034263b8 + 1, 1);
        Gate("flag 4 (hideWhenInMenu) is skipped while the UI is active (499a70)", e => e.flags |= 4, false);
        T6.Content.Hks.Hks.M.W8(LuiCod.T6_LUI_CoD_block_034263b8 + 1, uiActive);
        ps.eFlags2 |= 0x10000000;
        Gate("flag 0x400 skipped under eFlags2 0x10000000", e => e.flags |= 0x400, false);
        ps.eFlags2 = 0;

        // the text painter: style 3 (shadow): two quads (shadow, text) per character of "Hello"
        draw.Gates = new FakeGates(false, false);
        sink.Commands.Clear();
        draw.CG_Draw2dHudElems(0, true);
        Check(Quads(sink) == 4 * 5 * 2, $"CG_Draw2dHudElems: 4 text elems x 'Hello' x (shadow + text) quads ({Quads(sink)})");
        sink.Commands.Clear();
        draw.CG_Draw2dHudElems(0, false);
        Check(Quads(sink) == 0, "CG_Draw2dHudElems: no background elems");

        // a fully transparent elem draws nothing
        sink.Commands.Clear();
        ps.hudCurrent[0].color = 0x00ffffff;
        ps.hudCurrent[1].Clear();
        ps.hudCurrent[3].Clear();
        ps.hudArchival[0].Clear();
        draw.CG_Draw2dHudElems(0, true);
        Check(Quads(sink) == 0, "007a6ce0: alpha 0 draws nothing");

        // the material painter
        ps.hudCurrent[0].Clear();
        ps.hudCurrent[0].CopyFrom(new LuiCodHudElem
        {
            type = 8, materialIndex = 1, flags = 1, ui3dWindow = 0xff, color = 0xffffffff, width = 64, height = 32, x = 50, y = 60,
        });
        sink.Commands.Clear();
        draw.CG_Draw2dHudElems(0, true);
        LuiRecordedCommand? pic = sink.Commands.FirstOrDefault(c => c.Kind == LuiRenderCommandKind.DrawUIQuads);
        Check(pic != null && pic.QuadCount == 1 && pic.Material == T6.Content.Lui.Lui.LUI_Material_RegisterHandle_desc("white"u8),
            "007a5760: one quad with the configstring 0x82b material");
        if (pic != null)
            Check(pic.St![0] == 0.0f && pic.St[1] == 0.0f && pic.St[6] == 1.0f && pic.St[7] == 1.0f, "007a5760: texture rect (0, 0, 1, 1)");

        // loud traps
        void Traps(string what, byte type)
        {
            ps.hudCurrent[0].Clear();
            ps.hudCurrent[0].CopyFrom(new LuiCodHudElem
            {
                type = type, flags = 1, ui3dWindow = 0xff, color = 0xffffffff, x = 10, y = 10, width = 10, height = 10, fontScale = 1.0f,
                font = 1, text = 1,
            });
            bool trapped = false;
            try
            {
                draw.CG_Draw2dHudElems(0, true);
            }
            catch (T6.Content.Hks.HksTrapException)
            {
                trapped = true;
            }
            Check(trapped, what);
        }
        // the clock painter (007a5540): the face, then the needle rotated about the centre
        LuiCodHudElem Clock(byte type, int time, byte material = 1) => new()
        {
            type = type, materialIndex = material, flags = 1, ui3dWindow = 0xff, color = 0xffffffff, width = 64, height = 64, x = 50,
            y = 60, time = time,
        };
        List<LuiRecordedCommand> DrawClock(LuiCodHudElem elem)
        {
            ps.hudCurrent[0].Clear();
            ps.hudCurrent[0].CopyFrom(elem);
            sink.Commands.Clear();
            draw.CG_Draw2dHudElems(0, true);
            return sink.Commands.Where(c => c.Kind == LuiRenderCommandKind.DrawUIQuads).ToList();
        }
        static bool Near(float a, float b) => MathF.Abs(a - b) < 0.01f;
        Check(DrawClock(Clock(13, 5000, material: 0)).Count == 0, "007a5540: a clock without a material draws nothing");
        var still = DrawClock(Clock(13, 4000));
        Check(still.Count == 2 && still[0].Material == T6.Content.Lui.Lui.LUI_Material_RegisterHandle_desc("white"u8) &&
            still[1].Material == T6.Content.Lui.Lui.LUI_Material_RegisterHandle_desc("whiteneedle"u8),
            "007a5540: the face material and the \"<name>needle\" material, one quad each");
        if (still.Count == 2)
            Check(Enumerable.Range(0, 12).All(i => Near(still[0].Xyz![i], still[1].Xyz![i])),
                "007a5540: an expired countdown (type 13) leaves the needle at 0 degrees, over the face");
        // 15 s left without a duration: 0.006 degrees per millisecond = a quarter turn.
        var quarter = DrawClock(Clock(13, 5000 + 15000));
        if (quarter.Count == 2)
        {
            float[] face = quarter[0].Xyz!, needle = quarter[1].Xyz!;
            // sink corners are the backend vertices 0, 1, 3, 2: the needle's first vertex is the face's top right corner.
            Check(Near(needle[0], face[3]) && Near(needle[1], face[4]) && Near(needle[3], face[9]) && Near(needle[4], face[10]),
                "00431a70: a quarter turn moves each needle corner to the next face corner (clockwise)");
        }
        else
            Check(false, "007a5540: a running clock draws the face and the needle");
        var up = DrawClock(new LuiCodHudElem
        {
            type = 14, materialIndex = 1, flags = 1, ui3dWindow = 0xff, color = 0xffffffff, width = 64, height = 64, x = 50, y = 60,
            time = 5000 - 500, duration = 1000,
        });
        if (up.Count == 2)
            Check(Near(up[1].Xyz![0], up[0].Xyz![9]) && Near(up[1].Xyz![1], up[0].Xyz![10]),
                "007a5540: a count-up clock (type 14) half way through its duration points the needle down");
        else
            Check(false, "007a5540: a count-up clock draws the face and the needle");

        // 007a5e70: a waypoint without an offscreen material draws nothing in the 2D pass; one with it is not ported yet.
        ps.hudCurrent[0].Clear();
        ps.hudCurrent[0].CopyFrom(new LuiCodHudElem { type = 15, flags = 1, ui3dWindow = 0xff, color = 0xffffffff, x = 10, y = 10 });
        sink.Commands.Clear();
        draw.CG_Draw2dHudElems(0, true);
        Check(Quads(sink) == 0, "007a5e91: a waypoint without an offscreen material draws nothing in the 2D pass");
        ps.hudCurrent[0].offscreenMaterialIdx = 1;
        bool waypointTrapped = false;
        try { draw.CG_Draw2dHudElems(0, true); }
        catch (T6.Content.Hks.HksTrapException ex) { waypointTrapped = ex.Address == 0x007a5ea1; }
        Check(waypointTrapped, "a waypoint with an offscreen material is an explicit trap");
        ps.hudCurrent[0].flags |= 0x1000;
        sink.Commands.Clear();
        draw.CG_Draw2dHudElems(0, true);
        Check(Quads(sink) == 0, "007a6ce0: a 3D waypoint (flag 0x1000) is not drawn by the 2D pass");
        draw.Gates = new UntranscribedHudGates();
        ps.hudCurrent[0].Clear();
        ps.hudCurrent[0].CopyFrom(Text(1.0f));
        bool gateTrapped = false;
        try
        {
            draw.CG_Draw2dHudElems(0, true);
        }
        catch (T6.Content.Hks.HksTrapException)
        {
            gateTrapped = true;
        }
        Check(gateTrapped, "the weapon gates trap by default");
        engine.cgArray = null;
    }

    // t6mp 007751b0 / 0074eca0: the "r_applyPicmip" command of the video options.
    static void ApplyPicmipChecks(LuiCodEngine engine)
    {
        Dvars dvars = Dvars.Current;
        Dvar Var(string name) => dvars.Dvar_FindVar(Encoding.Latin1.GetBytes(name)) ??
            throw new InvalidOperationException(name + " is not registered");
        Dvar manual = Var("r_picmip_manual"), picmip = Var("r_picmip"), bump = Var("r_picmip_bump"), spec = Var("r_picmip_spec"),
            sysMB = Var("sys_sysMB");
        bool savedManual = Dvars.Dvar_GetBool(manual);
        int savedPicmip = Dvars.Dvar_GetInt(picmip), savedBump = Dvars.Dvar_GetInt(bump), savedSpec = Dvars.Dvar_GetInt(spec),
            savedSysMB = Dvars.Dvar_GetInt(sysMB);
        var savedPrint = engine.Print; var savedMemory = engine.AdapterVideoMemoryMB;
        var printed = new List<string>();
        void Set(int a, int b, int c)
        {
            dvars.Dvar_SetIntFromSource(picmip, a, DvarSetSource.Internal);
            dvars.Dvar_SetIntFromSource(bump, b, DvarSetSource.Internal);
            dvars.Dvar_SetIntFromSource(spec, c, DvarSetSource.Internal);
        }
        bool Is(int a, int b, int c) => Dvars.Dvar_GetInt(picmip) == a && Dvars.Dvar_GetInt(bump) == b && Dvars.Dvar_GetInt(spec) == c;
        try
        {
            engine.Print = printed.Add;
            engine.picmipReloadReported = engine.picmipVideoMemoryReported = false;
            engine.AdapterVideoMemoryMB = null;
            dvars.Dvar_SetBool(manual, true);
            Set(0, 0, 0);
            LuiCodCmdClient.R_ApplyPicmip_f();
            Check(printed.Count == 0 && Is(0, 0, 0), "007751b0: a manual picmip of 0 / 0 / 0 reloads nothing and reports nothing");
            Set(2, 1, 0);
            LuiCodCmdClient.R_ApplyPicmip_f();
            LuiCodCmdClient.R_ApplyPicmip_f();
            Check(printed.Count == 1 && printed[0].Contains("007751b0") && Is(2, 1, 0),
                "007751b0: a non-zero manual picmip keeps the dvars and reports the image reload dependency once");
            printed.Clear();
            engine.picmipReloadReported = false;
            dvars.Dvar_SetBool(manual, false);
            dvars.Dvar_SetIntFromSource(sysMB, 2559, DvarSetSource.Internal);
            Set(0, 0, 0);
            LuiCodCmdClient.R_PickPicmip();
            Check(Is(3, 3, 3) && printed.Count == 0, "0074eca0: under 2560 MB of system memory the picmips are 3 / 3 / 3");
            dvars.Dvar_SetIntFromSource(sysMB, 8192, DvarSetSource.Internal);
            Set(1, 2, 3);
            LuiCodCmdClient.R_PickPicmip();
            LuiCodCmdClient.R_PickPicmip();
            Check(Is(1, 2, 3) && printed.Count == 1 && printed[0].Contains("00780170"),
                "0074eca0: without the adapter's video memory the automatic tier is not chosen: dvars kept, dependency reported once");
            printed.Clear();
            foreach (var (memory, a, b) in new[] { (700, 0, 0), (699, 0, 1), (450, 0, 1), (449, 1, 1) })
            {
                engine.AdapterVideoMemoryMB = () => memory;
                Set(3, 3, 3);
                LuiCodCmdClient.R_PickPicmip();
                Check(Is(a, b, b), $"0074eca0: {memory} MB of video memory is picmip {a} / {b} / {b}");
            }
            engine.AdapterVideoMemoryMB = () => 800;
            LuiCodCmdClient.R_ApplyPicmip_f();
            Check(Is(0, 0, 0) && printed.Count == 0, "007751b0: an automatic 0 / 0 / 0 reloads nothing and reports nothing");
        }
        finally
        {
            engine.Print = savedPrint; engine.AdapterVideoMemoryMB = savedMemory;
            engine.picmipReloadReported = engine.picmipVideoMemoryReported = false;
            dvars.Dvar_SetBool(manual, savedManual);
            Set(savedPicmip, savedBump, savedSpec);
            dvars.Dvar_SetIntFromSource(sysMB, savedSysMB, DvarSetSource.Internal);
        }
    }

    // t6mp 006e4fd0 / 00736190: the "vid_restart" command.
    static void VidRestartChecks(LuiCodEngine engine)
    {
        Dvars dvars = Dvars.Current;
        Dvar Var(string name) => dvars.Dvar_FindVar(Encoding.Latin1.GetBytes(name)) ??
            throw new InvalidOperationException(name + " is not registered");
        Dvar[] all = [Var("r_mode"), Var("r_fullscreen"), Var("r_aaSamples"), Var("r_monitor")];
        var savedLatched = all.Select(dvar => dvar.Latched).ToArray();
        var savedPrint = engine.Print;
        bool savedRestart = engine.dxVidRestart, savedReported = engine.vidRestartReported,
            savedCapture = engine.webmCaptureActive, savedOverride = engine.hudDraw.ui3dScaleOverride;
        var printed = new List<string>();
        try
        {
            engine.Print = printed.Add;
            engine.dxVidRestart = engine.vidRestartReported = engine.webmCaptureActive = false;
            engine.hudDraw.ui3dScaleOverride = false;
            foreach (var dvar in all) dvar.Latched = dvar.Current;
            LuiCodCmdClient.CL_Vid_Restart_f();
            Check(!engine.dxVidRestart && printed.Count == 0, "00736190: without a latched video dvar vid_restart does nothing");
            for (int i = 0; i < all.Length; ++i)
            {
                foreach (var dvar in all) dvar.Latched = dvar.Current;
                var latched = all[i].Current;
                latched.Integer ^= 1;
                all[i].Latched = latched;
                Check(Dvars.Dvar_HasLatchedValue(all[i]), $"the fixture latches {i}");
                engine.dxVidRestart = false;
                engine.webmCaptureActive = true;
                LuiCodCmdClient.CL_Vid_Restart_f();
                Check(!engine.dxVidRestart, "006e4fd0: a running WebM capture blocks vid_restart");
                engine.webmCaptureActive = false;
                engine.hudDraw.ui3dScaleOverride = true;
                LuiCodCmdClient.CL_Vid_Restart_f();
                Check(!engine.dxVidRestart, "007361da: the UI3D scale override blocks vid_restart");
                engine.hudDraw.ui3dScaleOverride = false;
                LuiCodCmdClient.CL_Vid_Restart_f();
                Check(engine.dxVidRestart && Dvars.Dvar_HasLatchedValue(all[i]),
                    $"00736190: latched dvar {i} sets dx.vidRestart; the value stays latched for the device restart");
            }
            Check(printed.Count == 1 && printed[0].Contains("00736190"), "the device-restart dependency is reported once");
        }
        finally
        {
            engine.Print = savedPrint;
            engine.dxVidRestart = savedRestart; engine.vidRestartReported = savedReported;
            engine.webmCaptureActive = savedCapture; engine.hudDraw.ui3dScaleOverride = savedOverride;
            for (int i = 0; i < all.Length; ++i) all[i].Latched = savedLatched[i];
        }
    }

    static void NewHudChecks(LuiCodEngine engine, LuiRenderRecordingSink sink)
    {
        ApplyPicmipChecks(engine);
        VidRestartChecks(engine);
        var cg = new LuiCodCgame { time = 1000, clientNum = 3 };
        engine.cgArray = cg;
        var ci = cg.clientinfo[3]; ci.infoValid = true; ci.team = 2; ci.ffaTeam = 1;
        cg.serverTeamScores[2] = 17;
        cg.nextSnap = new LuiCodSnapshot(); cg.nextSnap.matchState.teamScores[2] = 99;
        LUI_CoD_Operand Team(string field)
        {
            var stack = new LUI_CoD_OperandStack { numOperandLists = 1 };
            stack.stack[0].operandCount = 1;
            stack.stack[0].operands[0].SetString(LuiCStr.Copy(Encoding.Latin1.GetBytes(field)));
            LuiCodUiExpr.LUI_CoD_Hud_ExpressionFunction(50)!(0, 0, stack);
            return stack.stack[stack.numOperandLists - 1].operands[0];
        }
        Check(Team("SCORE").intVal == 17, "Team(score) reads source command score array, independent of snapshot score");
        Check(Team("index").intVal == 2 && Team("name").@string.Text == "TEAM_AXIS", "Team uses cg.clientNum valid clientinfo");
        Check(Team("ffaname").@string.Text == "TEAM_AXIS", "Team(ffaname) uses source FFA name mapping");
        ci.infoValid = false;
        Check(Team("index").intVal == 0 && Team("name").@string.Text == "TEAM_FREE", "Team invalid client uses TEAM_FREE");
        ci.infoValid = true;

        var source = "^1AB CD\nE"u8.ToArray();
        var atBirth = LuiCodHudDraw.SetupCOD7Decode(source, int.MaxValue, 1000, 1000, 100, 1000, 200);
        Check(atBirth.draw && atBirth.maxLength == 6 && atBirth.randomLength == 6 && !atBirth.decaying,
            "COD7 decode counts UTF8 glyphs, skips color escapes/newlines and retains spaces");
        var revealBoundary = LuiCodHudDraw.SetupCOD7Decode(source, int.MaxValue, 1600, 1000, 100, 1000, 200);
        Check(revealBoundary.randomLength == 0 && !revealBoundary.decaying, "COD7 decode resolves entire suffix at letter boundary");
        Check(!LuiCodHudDraw.SetupCOD7Decode(source, 99, 2201, 1000, 100, 1000, 200).draw,
            "COD7 decode expires strictly beyond decay start plus duration");
        Check(LuiCodHudDraw.SetupCOD7Decode(source, 99, 2200, 1000, 100, 1000, 200).draw,
            "COD7 decode retains final exact lifetime boundary");
        Check(LuiCodHudDraw.DecayingStringAlpha(100, 200, 255) == 128 &&
            LuiCodHudDraw.DecayingStringAlpha(0, 33, 255) == 0 &&
            LuiCodHudDraw.DecayingStringAlpha(0, 34, 255) == 255,
            "retail decay alpha uses nearest-even rounding and duration*.001*30 gate");

        ILuiAssets? saved = T6.Content.Lui.Lui.Assets;
        T6.Content.Lui.Lui.Assets = new BlobAssets(HudDrawOracle.FontAddress, Convert.FromHexString(HudDrawOracle.FontBlob));
        try
        {
            string Draw(uint flags, int time)
            {
                cg.time = time; sink.Commands.Clear();
                var cmd = new LuiCodHudDraw.Text2DCommand { text = "ABC"u8.ToArray(), x = 10, y = 40, w = 1,
                    font = HudDrawOracle.FontAddress, xScale = 1, yScale = 1, color = 0xffffffff, maxChars = int.MaxValue,
                    flags = flags, fxBirthTime = 1000, fxLetterTime = 100, fxDecayStart = 1000, fxDecayDuration = 200 };
                var batch = new LuiCodHudDraw.QuadBatch(); engine.hudDraw.DrawText2D(batch, cmd, 0, 1); batch.Flush();
                return QuadDigest(sink);
            }
            string plain = Draw(4, 1500);
            Check(Draw(0x10004, 1500) == plain, "resolved COD7 decode emits exactly the original glyph/shadow quads");
            Check(Draw(0x10004, 1000) != plain && Quads(sink) == 6, "unresolved COD7 decode emits substituted digit/shadow glyph quads");
            Draw(0x10004, 2201); Check(Quads(sink) == 0, "expired COD7 decode emits no draw commands");
            // pop-in (0x2000): the newest letter at twice the scale; typed out, the plain string.
            Draw(0x2004, 1150); Check(Quads(sink) == 2, "pop-in draws one letter (and its shadow) per letter time");
            Check(Draw(0x2004, 1500) == plain, "typed-out pop-in text is the plain text");
            Draw(0x44, 2201); Check(Quads(sink) == 0, "expired pulse text emits no draw commands");
            // "^F" text is drawn only while the flash toggle is set: both states draw either all or none of the glyphs.
            sink.Commands.Clear();
            {
                var cmd = new LuiCodHudDraw.Text2DCommand { text = "^FAB"u8.ToArray(), x = 10, y = 40, w = 1,
                    font = HudDrawOracle.FontAddress, xScale = 1, yScale = 1, color = 0xffffffff, maxChars = int.MaxValue };
                var batch = new LuiCodHudDraw.QuadBatch(); engine.hudDraw.DrawText2D(batch, cmd, 0, 1); batch.Flush();
                Check(Quads(sink) is 0 or 2, "the ^F flash toggle hides or shows the whole flashing run");
            }
            Check(Draw(0x84, 1500) == plain, "flag 0x80 with a zero extra advance is the plain text");
        }
        finally { T6.Content.Lui.Lui.Assets = saved; }
        {
            // 007a41c0: the "[{directive}]" texts of hud elem strings.
            static string Text(byte[] bytes) => Encoding.Latin1.GetString(bytes);
            int savedInput = engine.clientGameStates[0].lastInput;
            try
            {
                cg.time = 12345;
                Check(Text(engine.hudDraw.GetHudelemDirective(0, "FAKE_INTRO_SECONDS:5"u8)) == "17",
                    "007a40e0: FAKE_INTRO_SECONDS is the argument plus cg.time / 1000, two digits");
                Check(Text(engine.hudDraw.GetHudelemDirective(0, "FAKE_INTRO_SECONDS:99"u8)) == "12",
                    "007a40e0: an argument outside 0..40 counts as 0");
                string unbound = Text(engine.hudDraw.GetHudelemDirective(0, "t6_no_such_command"u8));
                Check(unbound.EndsWith("(t6_no_such_command)") && unbound.Length > "(t6_no_such_command)".Length,
                    "007a42c3: an unbound command is \"<KEY_UNBOUND>(directive)\"");
                engine.clientGameStates[0].lastInput = 1;
                Check(Text(engine.hudDraw.GetHudelemDirective(0, "+rsleft"u8)) == "^BMOUSE_ANIM_LEFT^",
                    "004e8680: the right stick directives are the mouse glyphs on the keyboard");
                engine.clientGameStates[0].lastInput = 0;
                Check(Text(engine.hudDraw.GetHudelemDirective(0, "+rsleft"u8)) == "^BBUTTON_RS_ANIM_LEFT^" &&
                    Text(engine.hudDraw.GetHudelemDirective(0, "+ACTIONSLOTS"u8)) == "^BBUTTON_LUI_DPAD_ALL^",
                    "004e8680: on the gamepad they are the stick glyphs (I_stricmp)");
            }
            finally { engine.clientGameStates[0].lastInput = savedInput; }
        }
        try
        {
            // The effect helpers against hand-derived values of the t6mp bodies.
            byte[] abc = "A^1B\nC"u8.ToArray();
            Check(LuiCodHudDraw.PrintStrlen(abc) == 3 && LuiCodHudDraw.PrintStrlen("^^x"u8.ToArray()) == 3,
                "0065a4b0: colour codes and newlines are not printed letters; \"^^\" is");
            Check(LuiCodHudDraw.SetupTypewriterFXVars(abc, 99, 1250, 1000, 100, 1000, 200, out bool rnd, out int seed, out int max,
                out bool dec, out int decT) && !rnd && seed == 0 && max == 2 && !dec && decT == 0,
                "007459b0: while typing, maxLength is elapsed / letterTime");
            Check(LuiCodHudDraw.SetupTypewriterFXVars(abc, 99, 2100, 1000, 100, 1000, 200, out _, out _, out max, out dec, out decT) &&
                max == 99 && dec && decT == 100, "007459b0: past decayStart the text decays");
            Check(!LuiCodHudDraw.SetupTypewriterFXVars(abc, 99, 2201, 1000, 100, 1000, 200, out _, out seed, out max, out _, out _) &&
                seed == 1 && max == 99, "007459b0: nothing after decayStart + decayDuration");
            float pop = 1.0f;
            Check(LuiCodHudDraw.SetupPopInFXVars(abc, 99, 1250, 1000, 100, 1000, 200, ref pop, out _, out max, out _, out _) &&
                pop == 2.0f && max == 2, "00745a60: the pop-in scale is 2");
            Check(LuiCodHudDraw.SetupPulseFXVars(abc, 99, 1130, 1000, 100, 1000, 200, out rnd, out seed, out max, out dec, out _) &&
                rnd && max == 2 && !dec, "00745b10: while typing, one more letter and a random last letter");
            {
                // seed = (30 / 25) + 3 + 1 + 1000, stepped twice
                int expected = 1005;
                expected = unchecked(expected * 0x41c64e6d + 0x3039);
                expected = unchecked(expected * 0x41c64e6d + 0x3039);
                Check(seed == expected, "00745b10: the typing seed is rest / quarter + length + typed + birth, stepped twice");
            }
            Check(LuiCodHudDraw.SetupPulseFXVars(abc, 99, 2100, 1000, 100, 1000, 200, out rnd, out _, out max, out dec, out decT) &&
                !rnd && max == 99 && dec && decT == 100, "00745b10: past decayStart the text decays");
            int letterSeed = 7;
            LuiCodHudDraw.GetDecayingLetterInfo(ref letterSeed, 0, 200, out bool skip, out byte letterAlpha, out bool extra);
            int slotSeed = unchecked(7 * 0x41c64e6d + 0x3039);
            int slot = ((slotSeed + ((slotSeed >> 31) & 0xffff)) >> 16 & 0x7fff) % 6;
            Check(letterSeed == slotSeed && skip == (0 >= slot * (200 / 6)) && letterAlpha == 255 && !extra,
                "00745f60: a letter is skipped once the decay passes its random slot of duration / (duration * 0.03)");
            Check(LuiCodHudDraw.GetShiftColor(0xff0000ff, 1500, 1000, 400, 200, 0x80ff0000) == 0x807f007f &&
                LuiCodHudDraw.GetShiftColor(0xff0000ff, 1300, 1000, 400, 200, 0x80ff0000) == 0x80ff0000 &&
                LuiCodHudDraw.GetShiftColor(0xff0000ff, 1601, 1000, 400, 200, 0x80ff0000) == 0xff0000ff,
                "00745c50: the colour shifts linearly between decayStart and decayStart + decayDuration, keeping the start alpha");
        }
        finally { T6.Content.Lui.Lui.Assets = saved; }

        // Exercise the exact DrawSingleHudElem2d -> DrawHudElemString -> 007a537b route, using
        // the real game-state text/font assets rather than only the backend oracle font.
        var decodeElem = new LuiCodHudElem { type = 1, ui3dWindow = 0xff, color = 0xffffffff,
            font = 1, fontScale = 1, x = 100, y = 100, text = 1 };
        sink.Commands.Clear(); engine.hudDraw.DrawSingleHudElem2d(0, decodeElem);
        string originalText = QuadDigest(sink);
        Check(Quads(sink) > 0, "decode front-door fixture resolves actual hudelem configstring and font");
        decodeElem.fxLetterTime = 40;
        sink.Commands.Clear(); engine.hudDraw.DrawSingleHudElem2d(0, decodeElem);
        Check(QuadDigest(sink) == originalText, "generic text timing with birth0 remains inactive despite nonzero letter time");
        // The effect times alone (setpulsefx: command flags 0x880, DrawText2D 007461fa): the string fades in over the decay
        // duration, holds, and is not drawn after decayStart + decayDuration.
        decodeElem.fxBirthTime = 100000; decodeElem.fxLetterTime = 0;
        decodeElem.fxDecayStartTime = 1000; decodeElem.fxDecayDuration = 200;
        cg.time = 100000; sink.Commands.Clear(); engine.hudDraw.DrawSingleHudElem2d(0, decodeElem);
        Check(Quads(sink) > 0 && QuadDigest(sink) != originalText, "hud effect times: the first frame draws the glyphs transparent");
        cg.time = 100500; sink.Commands.Clear(); engine.hudDraw.DrawSingleHudElem2d(0, decodeElem);
        Check(QuadDigest(sink) == originalText, "hud effect times: the faded-in string is the plain string");
        cg.time = 101200; sink.Commands.Clear(); engine.hudDraw.DrawSingleHudElem2d(0, decodeElem);
        Check(QuadDigest(sink) == originalText, "hud effect times: still drawn at decayStart + decayDuration");
        cg.time = 101201; sink.Commands.Clear(); engine.hudDraw.DrawSingleHudElem2d(0, decodeElem);
        Check(Quads(sink) == 0, "hud effect times: nothing after decayStart + decayDuration");
        // The COD7 typewriter (settypewriterfx: elem flag 0x4000, command flag 0x1000): one letter per letter time, the
        // last one drawn as the '_' caret.
        decodeElem.flags = 0x4000; decodeElem.fxLetterTime = 100;
        cg.time = 100200; sink.Commands.Clear(); engine.hudDraw.DrawSingleHudElem2d(0, decodeElem);
        int typedQuads = Quads(sink);
        cg.time = 100300; sink.Commands.Clear(); engine.hudDraw.DrawSingleHudElem2d(0, decodeElem);
        Check(typedQuads > 0 && Quads(sink) > typedQuads, "hud typewriter: another letter every letter time");
        cg.time = 100900; sink.Commands.Clear(); engine.hudDraw.DrawSingleHudElem2d(0, decodeElem);
        Check(QuadDigest(sink) == originalText, "hud typewriter: the typed string is the plain string");
        decodeElem.flags = 0x80;
        bool redactTrapped = false;
        try { engine.hudDraw.DrawSingleHudElem2d(0, decodeElem); }
        catch (T6.Content.Hks.HksTrapException ex) { redactTrapped = ex.Address == 0x007a52f9; }
        Check(redactTrapped, "hud redact effect (flag 0x80) is an explicit trap");
        decodeElem.flags = 0x800; decodeElem.fxBirthTime = 1000; decodeElem.fxLetterTime = 40;
        decodeElem.fxDecayStartTime = 1000; decodeElem.fxDecayDuration = 200;
        cg.time = 1000; sink.Commands.Clear(); engine.hudDraw.DrawSingleHudElem2d(0, decodeElem);
        Check(Quads(sink) > 0 && QuadDigest(sink) != originalText,
            "type1 decode hudelem reaches original7a537b route and emits unresolved numeric glyphs");
        cg.time = 1500; sink.Commands.Clear(); engine.hudDraw.DrawSingleHudElem2d(0, decodeElem);
        Check(QuadDigest(sink) == originalText, "type1 decode hudelem resolves back to exact original font glyphs");
        cg.time = 2201; sink.Commands.Clear(); engine.hudDraw.DrawSingleHudElem2d(0, decodeElem);
        Check(Quads(sink) == 0, "type1 decode hudelem expires through the actual HUD painter");

        engine.Unlockables.BG_UnlockableItemsInit();
        var u = engine.Unlockables;
        int total = u.I32(BgUnlockables.numSpecialtyCollectionOffset);
        Check(total > 0, "perk fixture uses actual startup unlockable specialty collections");
        var he = new LuiCodHudElem { type = 16, ui3dWindow = 0xff, color = 0xffffffff, width = 24, height = 24,
            font = 1, fontScale = 1, x = 400, y = 200 };
        cg.predictedPlayerState.perks[0] = 0; cg.predictedPlayerState.perks[1] = 0;
        sink.Commands.Clear(); engine.hudDraw.DrawSingleHudElem2d(0, he);
        Check(Quads(sink) == 0, "perk HUD with no matching specialty masks emits no icons or names");
        if (total > 0)
        {
            int coll = BgUnlockables.specialtyCollectionOffset;
            cg.predictedPlayerState.perks[0] = unchecked((uint)u.I32(coll + 4));
            cg.predictedPlayerState.perks[1] = unchecked((uint)u.I32(coll + 8));
            sink.Commands.Clear(); engine.hudDraw.DrawSingleHudElem2d(0, he);
            Check(Quads(sink) > 1, "authored specialty emits its actual material icon plus localized glyphs");
        }
        var dual = Dvars.Current.Dvar_FindVar("r_dualPlayActive"u8)!;
        bool savedDual = Dvars.Dvar_GetBool(dual);
        try
        {
            foreach (bool enabled in new[] { false, true })
            {
                Dvars.Current.Dvar_SetBool(dual, enabled); sink.Commands.Clear();
                engine.hudDraw.DrawPerkPhysicalPicture(100, 200, 24, 12, Vector4.One, T6.Content.Lui.Lui.Assets!.DefaultMaterial);
                var pic = sink.Commands.Single(c => c.Kind == LuiRenderCommandKind.DrawUIQuads);
                float left = enabled ? 88 : 100, right = enabled ? 136 : 124;
                Check(pic.Xyz![0] == left && pic.Xyz[3] == right && pic.Xyz[1] == 200 && pic.Xyz[7] == 212,
                    "perk physical picture dual-active width doubles about original center with unchanged height");
            }
        }
        finally { Dvars.Current.Dvar_SetBool(dual, savedDual); }
        engine.cgArray = null;
    }

    static void ReplayOracle(LuiCodEngine engine, LuiRenderRecordingSink sink)
    {
        ILuiAssets? savedAssets = T6.Content.Lui.Lui.Assets;
        byte[] fontBlob = Convert.FromHexString(HudDrawOracle.FontBlob);
        var fontAssets = new BlobAssets(HudDrawOracle.FontAddress, fontBlob);
        LuiCodHudDraw draw = engine.hudDraw;
        var dvars = Dvars.Current;
        foreach (var (kind, argText, expected) in HudDrawOracle.Cases)
        {
            var a = Parse(argText);
            draw.cg_hudSplitscreenScale = a.TryGetValue("g", out string? g) ? F(g) : 1.0f;
            string actual;
            switch (kind)
            {
                case "applyx":
                case "applyy":
                {
                    LuiCodScreenPlacement p = Place(Convert.FromHexString(a["place"]));
                    int align = int.Parse(a["align"]);
                    float v = F(a["value"]);
                    actual = Hex(kind == "applyx" ? draw.ScrPlace_ApplyX(p, v, align) : draw.ScrPlace_ApplyY(p, v, align));
                    break;
                }
                case "getorg":
                {
                    LuiCodScreenPlacement p = Place(Convert.FromHexString(a["place"]));
                    draw.GetHudElemOrg(p, int.Parse(a["alignOrg"]), int.Parse(a["alignScreen"]), F(a["x"]), F(a["y"]), F(a["width"]),
                        F(a["height"]), out float ox, out float oy);
                    actual = Hex(ox) + " " + Hex(oy);
                    break;
                }
                case "offsety":
                    actual = Hex(LuiCodHudDraw.OffsetHudElemY(Elem(Convert.FromHexString(a["elem"])), Cghe(a["cghe"]),
                        F(a["offset"])));
                    break;
                case "setpos":
                {
                    LuiCodScreenPlacement p = Place(Convert.FromHexString(a["place"]));
                    LuiCodCgHudElem cghe = Cghe(a["cghe"]);
                    draw.SetHudElemPos(p, Elem(Convert.FromHexString(a["elem"])), cghe);
                    actual = Hex(cghe.x) + " " + Hex(cghe.y);
                    break;
                }
                case "matwidth":
                case "matheight":
                {
                    LuiCodScreenPlacement p = Place(Convert.FromHexString(a["place"]));
                    LuiCodHudElem elem = Elem(Convert.FromHexString(a["elem"]));
                    LuiCodCgHudElem cghe = Cghe(a["cghe"]);
                    actual = Hex(kind == "matwidth" ? draw.HudElemMaterialWidth(p, elem, cghe) : draw.HudElemMaterialHeight(p, elem, cghe));
                    break;
                }
                case "timer":
                case "tenths":
                {
                    LuiCodHudElem elem = Elem(Convert.FromHexString(a["elem"]));
                    int now = int.Parse(a["now"]);
                    actual = Encoding.Latin1.GetString(kind == "timer" ? LuiCodHudDraw.HudElemTimerString(elem, now)
                        : LuiCodHudDraw.HudElemTenthsTimerString(elem, now));
                    break;
                }
                case "color":
                {
                    dvars.Dvar_SetIntFromSource(dvars.Dvar_FindVar("cl_paused"u8)!, int.Parse(a["paused"]), DvarSetSource.Internal);
                    dvars.Dvar_SetFloatFromSource(dvars.Dvar_FindVar("hudElemPausedBrightness"u8)!, F(a["brightness"]), DvarSetSource.Internal);
                    Vector4 v = draw.HudElemColorToVec4(Convert.ToUInt32(a["rgba"]));
                    dvars.Dvar_SetIntFromSource(dvars.Dvar_FindVar("cl_paused"u8)!, 0, DvarSetSource.Internal);
                    actual = $"{Hex(v.X)} {Hex(v.Y)} {Hex(v.Z)} {Hex(v.W)}";
                    break;
                }
                case "viewport":
                {
                    string[] display = a["display"].Split(',');
                    string[] viewport = a["viewport"].Split(',');
                    string[] safe = a["safe"].Split(',');
                    var env = new LuiCodHudDraw.ViewEnvironment(uint.Parse(display[0]), uint.Parse(display[1]), F(a["aspect"]), F(safe[0]),
                        F(safe[1]), a["dual"] == "1", false, false, 0.0f, 0.0f);
                    var p = new LuiCodScreenPlacement();
                    draw.ScrPlace_SetupFloatViewport(p, env, F(viewport[0]), F(viewport[1]), F(viewport[2]), F(viewport[3]), a["split"] == "1");
                    actual = PlaceHex(p);
                    break;
                }
                case "font":
                {
                    LuiCodScreenPlacement p = Place(Convert.FromHexString(a["place"]));
                    dvars.Dvar_SetFloatFromSource(dvars.Dvar_FindVar("ui_smallFont"u8)!, F(a["small"]), DvarSetSource.Internal);
                    dvars.Dvar_SetFloatFromSource(dvars.Dvar_FindVar("ui_bigFont"u8)!, F(a["big"]), DvarSetSource.Internal);
                    string name = draw.UI_GetFontName(p, int.Parse(a["enum"]), F(a["scale"]));
                    string[] names = ["bigfont", "smallfont", "consoleFont", "boldfont", "normalfont", "extrabigfont", "extrasmallfont", "distfont"];
                    actual = ((uint)(0xf0000000 + Array.IndexOf(names, name))).ToString("x8");
                    break;
                }
                case "hstr":
                {
                    dvars.Dvar_SetIntFromSource(dvars.Dvar_FindVar("cl_paused"u8)!, int.Parse(a["paused"]), DvarSetSource.Internal);
                    dvars.Dvar_SetFloatFromSource(dvars.Dvar_FindVar("hudElemPausedBrightness"u8)!, F(a["brightness"]), DvarSetSource.Internal);
                    byte[] cb = Convert.FromHexString(a["cgheb"]);
                    T6.Content.Lui.Lui.Assets = fontAssets;
                    var cghe = new LuiCodCgHudElem
                    {
                        x = Rf(cb, 0), y = Rf(cb, 4), rotation = Rf(cb, 8), width = Rf(cb, 0xc), height = Rf(cb, 0x10),
                        font = BinaryPrimitives.ReadUInt32LittleEndian(cb.AsSpan(0x21c)), fontScale = Rf(cb, 0x220), fontHeight = Rf(cb, 0x224),
                        color = new Vector4(Rf(cb, 0x228), Rf(cb, 0x22c), Rf(cb, 0x230), Rf(cb, 0x234)), timeNow = Ri(cb, 0x238),
                    };
                    LuiCodHudDraw.HudStringCommand c = draw.HudElemStringCommand(cghe, Place(Convert.FromHexString(a["place"])),
                        Elem(Convert.FromHexString(a["elem"])));
                    T6.Content.Lui.Lui.Assets = savedAssets;
                    dvars.Dvar_SetIntFromSource(dvars.Dvar_FindVar("cl_paused"u8)!, 0, DvarSetSource.Internal);
                    string H(float f) => Hex(f);
                    actual = string.Join(' ', "00000000", "7fffffff", c.font.ToString("x8"), H(c.x), H(c.y), H(c.w), H(c.xScale), H(c.yScale),
                        H(c.color.X), H(c.color.Y), H(c.color.Z), H(c.color.W), c.style.ToString("x8"), H(c.glow.X), H(c.glow.Y),
                        H(c.glow.Z), H(c.glow.W), "00000000", "00000000", c.fxBirthTime.ToString("x8"), ((uint)c.fxLetterTime).ToString("x8"),
                        ((uint)c.fxDecayStart).ToString("x8"), ((uint)c.fxDecayDuration).ToString("x8"));
                    break;
                }
                case "text2d":
                {
                    T6.Content.Lui.Lui.Assets = fontAssets;
                    sink.Commands.Clear();
                    var cmd = new LuiCodHudDraw.Text2DCommand
                    {
                        text = Convert.FromHexString(a["text"]), x = F(a["x"]), y = F(a["y"]), w = F(a["w"]), font = HudDrawOracle.FontAddress,
                        xScale = F(a["xScale"]), yScale = F(a["yScale"]), color = uint.Parse(a["color"]), maxChars = int.Parse(a["maxChars"]),
                        flags = uint.Parse(a["flags"]), glowColor = uint.Parse(a["glow"]), param15 = F(a["param15"]),
                    };
                    var batch = new LuiCodHudDraw.QuadBatch();
                    draw.DrawText2D(batch, cmd, F(a["sin"]), F(a["cos"]));
                    batch.Flush();
                    T6.Content.Lui.Lui.Assets = savedAssets;
                    actual = QuadDigest(sink);
                    break;
                }
                default:
                    throw new InvalidOperationException(kind);
            }
            if (actual != expected && kind == "text2d" && Environment.GetEnvironmentVariable("HUD_DUMP") == "1" && failures_ == 0)
                Console.WriteLine("DUMP " + argText + "\n" + LastQuads.Replace("|", "\n"));
            Check(actual == expected, $"{kind}({argText[..Math.Min(argText.Length, 120)]}): got {actual}, t6mp {expected}");
        }
    }
}
