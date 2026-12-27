using System.Numerics;
using System.Text;
using Ferrite.Managed;
using T6.Content.Gsc;
using T6.Content.LuiCod;

namespace T6.Game;

// ============================================================================
// The cgame rumble owner (retail rumbleGlobArray[localClient]: RumbleGlobals = graphs[96], infos[48], activeRumbles[32],
// receiverPos, receiverEntNum), transcribed from the recovered cg_rumble.obj. Addresses are the recovered image's:
//   CG_RegisterRumbles 00471740 (LoadRumbleGraph 004715e0, ReadRumbleGraph 004714f0, ParseRumbleGraph 00471360),
//   PlayRumbleInternal 004720e0 (DuplicateRumbleExists 00471ed0, NextAvailableRumble 00471f50),
//   CG_UpdateRumble 00471d80 (RemoveInactiveRumbles 00471950, CalcActiveRumbles 00471a30),
//   CG_StopRumble 00472340, CG_StopAllRumbles 004723e0, CG_PlayRumbleOnClient 00472310,
//   GetRumbleInfoIndexFromName 00471e70.
// Constants read out of the image: 1.0 (00ad3b7c), -1.0 (00ab24e8: the graph value before any knot) and 1000.0
// (00aba2a8: the duration's seconds to milliseconds).
//
// The output of this module is the pair s_gamePads[controller].lowRumble / highRumble (LowRumble / HighRumble here).
// Update() pushes that pair to Device every frame (matching retail's per-frame XInputSetState), defaulting to
// FerriteGamepadRumbleDevice.Instance (backed by Engine.Gamepads.Rumble / StopRumble). CG_StopAllRumbles also writes
// the zeroed state unconditionally when Device is non-null (null is retail's s_gamePads[0].enabled == false).
//
// The receiver (CG_DrawActiveFrame, cg_view_mp.cpp 516: receiverPos = cg.refdef.vieworg after the view is calculated,
// that is after CG_UpdateRumble of the same frame) is read from cg.refdefVieworg where retail reads receiverPos: the
// host fills the refdef in its view step, after the client script frame, so both hold the previous frame's view.
// ============================================================================

/// <summary>s_gamePads[0] motor sink: XInputSetState with both motor speeds.</summary>
internal interface IT6GamepadRumbleDevice
{
    void SetState(int controllerIndex, ushort leftMotorSpeed, ushort rightMotorSpeed);
}

/// <summary>Engine.Gamepads-backed rumble device (replaces retail's XInputSetState).</summary>
internal sealed class FerriteGamepadRumbleDevice : IT6GamepadRumbleDevice
{
    internal static readonly FerriteGamepadRumbleDevice Instance = new();
    // Refreshed every frame while active; short enough that motors stop promptly if gameplay pauses or exits.
    static readonly TimeSpan FrameRumbleDuration = TimeSpan.FromMilliseconds(250);

    public void SetState(int controllerIndex, ushort leftMotorSpeed, ushort rightMotorSpeed)
    {
        if ((uint)controllerIndex >= GamepadLibrary.MaxSlots || !Engine.IsAvailable) return;
        if (leftMotorSpeed == 0 && rightMotorSpeed == 0)
        {
            _ = Engine.Gamepads.StopRumble(controllerIndex);
            return;
        }
        _ = Engine.Gamepads.Rumble(controllerIndex, leftMotorSpeed / 65535f, rightMotorSpeed / 65535f, FrameRumbleDuration);
    }
}

internal sealed class T6ClientRumble
{
    internal const int MaxGraphs = 96, MaxInfos = 48, MaxActive = 32, MaxKnots = 16, FirstConfigString = 0x3f2;
    internal const int SourceInvalid = 0, SourceEntity = 1, SourcePosition = 2;

    internal sealed class Graph
    {
        internal string Name = "";
        internal readonly float[] Time = new float[MaxKnots], Value = new float[MaxKnots];
        internal int KnotCount;
    }

    internal sealed class Info
    {
        internal int RumbleNameIndex;
        internal float Duration, Range;
        internal Graph? HighRumbleGraph, LowRumbleGraph;
        internal int FadeWithDistance, Broadcast;
    }

    internal sealed class ActiveRumble
    {
        internal Info? RumbleInfo;
        internal int StartTime;
        internal bool Loop;
        internal int SourceType;
        internal int EntityNum;
        internal Vector3 Position;
        // The centity pose a broadcasting entity source was last seen at (retail reads cg_entities[n].pose.origin,
        // which keeps its last value while the entity is out of the snapshot).
        internal Vector3 LastPoseOrigin;
        internal bool HasPoseOrigin;
    }

    /// <summary>What the module reads of cg_entities[n]: flags378 bit 2 (in the snapshot), nextState.eType,
    /// nextState.lerp.eFlags, pose.origin, and whether any snapshot ever filled the slot.</summary>
    internal readonly record struct Centity(bool Valid, int Type, uint EFlags, Vector3 PoseOrigin, bool EverAdmitted);

    readonly LuiCodEngine engine;
    readonly Func<int, Centity> centity;
    readonly Func<int, bool> centityLoopBit;
    readonly Func<string, byte[]?> loadRawFile;
    readonly Action<string> print;
    readonly Graph[] graphs = Enumerable.Range(0, MaxGraphs).Select(_ => new Graph()).ToArray();
    readonly Info[] infos = Enumerable.Range(0, MaxInfos).Select(_ => new Info()).ToArray();
    readonly ActiveRumble[] active = Enumerable.Range(0, MaxActive).Select(_ => new ActiveRumble()).ToArray();

    internal IReadOnlyList<ActiveRumble> Active => active;
    internal IReadOnlyList<Info> Infos => infos;
    internal IReadOnlyList<Graph> Graphs => graphs;
    /// <summary>s_gamePads[controller].lowRumble / highRumble.</summary>
    internal float LowRumble { get; private set; }
    internal float HighRumble { get; private set; }
    /// <summary>The gamepad motor sink (defaults to <see cref="FerriteGamepadRumbleDevice.Instance"/>; null: disabled).</summary>
    internal IT6GamepadRumbleDevice? Device { get; set; } = FerriteGamepadRumbleDevice.Instance;
    bool motorsActive;

    /// <param name="centityLoopBit">cg_entities[n].flags378 bit 0x1000 (playrumblelooponentity sets it on the entity
    /// the script named).</param>
    internal T6ClientRumble(LuiCodEngine engine, Func<int, Centity> centity, Func<int, bool> centityLoopBit,
        Func<string, byte[]?> loadRawFile, Action<string> print)
    {
        this.engine = engine ?? throw new ArgumentNullException(nameof(engine));
        this.centity = centity ?? throw new ArgumentNullException(nameof(centity));
        this.centityLoopBit = centityLoopBit ?? throw new ArgumentNullException(nameof(centityLoopBit));
        this.loadRawFile = loadRawFile ?? throw new ArgumentNullException(nameof(loadRawFile));
        this.print = print ?? throw new ArgumentNullException(nameof(print));
    }

    LuiCodCgame Cg => engine.cgArray ?? throw new GscTrapException(0x004720e0, "The rumble owner has no cgame (cgArray is NULL).");

    /// <summary>cls.gameState's configstring 0x3f2 + index (the rumble names the server precached).</summary>
    internal byte[] ConfigString(int index) => engine.gameState.Get(FirstConfigString + index).ToArray();

    // clientGameStates[localClient].localClientNum == localClient ? controllerIndex : INVALID_CONTROLLER_PORT.
    int Controller => engine.clientGameStates[0].localClientNum == 0 ? engine.clientGameStates[0].controllerIndex : -1;

    // ===== 00471740: CG_RegisterRumbles =====
    // Every precached name from index 1 up to the first empty configstring: "rumble/<name>" is an info string under
    // the identifier "RUMBLE" (highRumbleFile, lowRumbleFile and the rumbleFields table at 00bda1a4: duration and range
    // floats, fadeWithDistance and broadcast booleans), its two graphs are shared by file name, the duration becomes
    // milliseconds.
    internal void Register()
    {
        for (int index = 1; index < MaxInfos; ++index)
        {
            Info info = infos[index];
            string name = Encoding.Latin1.GetString(ConfigString(index));
            if (name.Length == 0) return;
            string file = "rumble/" + name;
            byte[] text = Com_LoadInfoString_FastFile(file, "rumble info file", "RUMBLE");
            string high = Truncate(Value(text, "highRumbleFile")), low = Truncate(Value(text, "lowRumbleFile"));
            // KeyValueToField (00707900): type 8 is (float)atof, type 7 is atoi != 0; neither can fail.
            if (Value(text, "duration") is { Length: > 0 } duration) info.Duration = (float)GscCrt.atof(duration);
            if (Value(text, "range") is { Length: > 0 } range) info.Range = (float)GscCrt.atof(range);
            if (Value(text, "fadeWithDistance") is { Length: > 0 } fade) info.FadeWithDistance = GscCrt.atoi(fade) != 0 ? 1 : 0;
            if (Value(text, "broadcast") is { Length: > 0 } broadcast) info.Broadcast = GscCrt.atoi(broadcast) != 0 ? 1 : 0;
            if (info.Broadcast != 0 && info.Range == 0f)
                GscSys.Com_Error(GscSys.ERR_DROP, $"\u0015Rumble info file [{name}] cannot have broadcast set to true and range set to 0\n");
            LoadRumbleGraph(info, high, low);
            info.Duration *= 1000f;
            info.RumbleNameIndex = index + FirstConfigString;
        }

        // I_strncpyz into a char[64].
        static string Truncate(byte[] value) => Encoding.Latin1.GetString(value.AsSpan(0, Math.Min(value.Length, 63)));
        static byte[] Value(byte[] info, string key) => LuiCodParty.Info_ValueForKey(info, Encoding.Latin1.GetBytes(key)).ToArray();
    }

    // Com_LoadInfoString_FastFile (t6mp 0066c990; see T6ServerGame's copy): the rawfile must exist, start with the
    // identifier and hold neither a quote nor a semicolon. Returns the info string after the identifier.
    byte[] Com_LoadInfoString_FastFile(string name, string description, string identifier)
    {
        byte[]? file = loadRawFile(name);
        if (file == null) { GscSys.Com_Error(GscSys.ERR_DROP, $"Could not load {description} file [{name}]\n"); return []; }
        int end = Array.IndexOf(file, (byte)0);
        ReadOnlySpan<byte> whole = file.AsSpan(0, end < 0 ? file.Length : end);
        byte[] id = Encoding.Latin1.GetBytes(identifier);
        if (!whole.StartsWith(id)) GscSys.Com_Error(GscSys.ERR_DROP, $"File [{name}] is not a {description} file\n");
        ReadOnlySpan<byte> info = whole[id.Length..];
        if (info.IndexOf((byte)'"') >= 0 || info.IndexOf((byte)';') >= 0)
            GscSys.Com_Error(GscSys.ERR_DROP, $"\u0015File [{name}] is not a valid {description}\n");
        return info.ToArray();
    }

    // ===== 004715e0: LoadRumbleGraph =====
    // The loaded graphs (up to the first empty slot) are matched by name without case. A missing one is read into the
    // first empty slot: the high graph first, and when the low graph is still missing after that, the low graph into
    // the next empty slot (so an info whose two files are one unloaded file loads it twice, as retail).
    void LoadRumbleGraph(Info info, string highFile, string lowFile)
    {
        info.HighRumbleGraph = info.LowRumbleGraph = null;
        int index = 0;
        for (; index < MaxGraphs; ++index)
        {
            Graph graph = graphs[index];
            if (graph.KnotCount == 0) break;
            if (Same(graph.Name, highFile)) info.HighRumbleGraph = graph;
            if (Same(graph.Name, lowFile)) info.LowRumbleGraph = graph;
        }
        if (info.HighRumbleGraph != null && info.LowRumbleGraph != null) return;
        if (index == MaxGraphs) GscSys.Com_Error(GscSys.ERR_DROP, "\u0015No more room to allocate anymore rumble graphs");
        if (info.HighRumbleGraph == null) { ReadRumbleGraph(graphs[index], highFile); info.HighRumbleGraph = graphs[index]; }
        else { ReadRumbleGraph(graphs[index], lowFile); info.LowRumbleGraph = graphs[index]; }
        if (info.HighRumbleGraph != null && info.LowRumbleGraph != null) return;
        for (index = 0; index < MaxGraphs && graphs[index].KnotCount != 0; ++index) { }
        if (index == MaxGraphs) GscSys.Com_Error(GscSys.ERR_DROP, "\u0015No more room to allocate anymore rumble graphs");
        ReadRumbleGraph(graphs[index], lowFile);
        info.LowRumbleGraph = graphs[index];

        static bool Same(string a, string b) => GscQShared.I_strnicmp(Encoding.Latin1.GetBytes(a + "\0"), Encoding.Latin1.GetBytes(b + "\0"), 0x7fffffff) == 0;
    }

    // ===== 004714f0: ReadRumbleGraph =====
    void ReadRumbleGraph(Graph graph, string rumbleFileName)
    {
        string file = "rumble/" + rumbleFileName;
        byte[] text = Com_LoadInfoString_FastFile(file, "rumble graph file", "RUMBLEGRAPHFILE");
        graph.KnotCount = 0;
        if (!ParseRumbleGraph(graph, text, rumbleFileName))
            GscSys.Com_Error(GscSys.ERR_DROP, $"\u0015\"{file}\" Error in parsing a rumble graph file");
        graph.Name = rumbleFileName.Length > 63 ? rumbleFileName[..63] : rumbleFileName;
    }

    // ===== 00471360: ParseRumbleGraph =====
    // A parse session over the text: the knot count, then (time, value) pairs up to the end or a '}'. A seventeenth
    // pair is "has too many graph knots"; the count read must match the pairs read.
    static bool ParseRumbleGraph(Graph graph, byte[] text, string fileName)
    {
        BgParse.Com_BeginParseSession(Encoding.Latin1.GetBytes(fileName));
        BgCharPtr data = BgCharPtr.Of(text);
        graph.KnotCount = GscCrt.atoi(Token(BgParse.Com_Parse(ref data)));
        int count = 0;
        while (true)
        {
            byte[] token = Token(BgParse.Com_Parse(ref data));
            if (token.Length == 0 || token[0] == (byte)'}') break;
            float time = (float)GscCrt.atof(token);
            byte[] value = Token(BgParse.Com_Parse(ref data));
            // Retail stores the time before it reads the value: a file that ends between the two keeps it.
            if (count < MaxKnots) graph.Time[count] = time;
            if (value.Length == 0 || value[0] == (byte)'}') break;
            if (count < MaxKnots) graph.Value[count] = (float)GscCrt.atof(value);
            ++count;
            if (count > 0xf) GscSys.Com_Error(GscSys.ERR_DROP, $"\u0015\"{fileName}\" has too many graph knots");
        }
        BgParse.Com_EndParseSession();
        return count == graph.KnotCount;

        static byte[] Token(BgParseInfo parse)
        {
            int length = Array.IndexOf(parse.token, (byte)0);
            return parse.token.AsSpan(0, length < 0 ? parse.token.Length : length).ToArray();
        }
    }

    // ===== 00471e70: GetRumbleInfoIndexFromName =====
    // An exact (case-sensitive) match over the configstrings of indices 1..0x2f; -1 for none.
    internal int GetRumbleInfoIndexFromName(ReadOnlySpan<byte> rumbleName)
    {
        for (int index = 1; index < MaxInfos; ++index)
            if (ConfigString(index).AsSpan().SequenceEqual(rumbleName)) return index;
        return -1;
    }

    // ===== 00472310: CG_PlayRumbleOnClient =====
    internal void PlayRumbleOnClient(ReadOnlySpan<byte> rumbleName)
    {
        var snap = Cg.nextSnap ?? throw new GscTrapException(0x00472310, "CG_PlayRumbleOnClient before the first snapshot (cg.nextSnap is NULL)");
        PlayRumbleInternal(rumbleName, false, SourceEntity, snap.ps.clientNum, default);
    }

    // ===== 004720e0: PlayRumbleInternal =====
    // Only while the local client is the snapshot's player, is not in pm_type 5 and no demo plays.
    internal void PlayRumbleInternal(ReadOnlySpan<byte> rumbleName, bool loop, int sourceType, int entityNum, Vector3 position)
    {
        LuiCodCgame cg = Cg;
        var snap = cg.nextSnap;
        if (snap == null || snap.ps.clientNum != cg.clientNum || snap.ps.pm_type == 5 || engine.demoPlaying) return;
        string shown = Encoding.Latin1.GetString(rumbleName);
        int index = GetRumbleInfoIndexFromName(rumbleName);
        if (index < 0)
        {
            GscSys.Com_Error(GscSys.ERR_DROP, $"\u0015Could not play rumble asset '{shown}' because it was not registered and loaded.");
            return;
        }
        Info info = infos[index];
        if (info.RumbleNameIndex == 0)
            GscSys.Com_Error(GscSys.ERR_DROP, $"\u0015Could not play rumble '{shown}' because it was not registered and loaded.  Make sure to \"precacheRumble\" before playing from script.");
        if (DuplicateRumbleExists(cg, info, loop, sourceType, entityNum, position)) return;
        ActiveRumble rumble = NextAvailableRumble(cg);
        Centity cent = default;
        if (sourceType == SourceEntity)
        {
            if (info.Broadcast == 0)
            {
                cent = centity(entityNum);
                if (!cent.Valid) return;
                if (cent.Type != 1)
                {
                    // Retail prints prevState.pos.trBase, which this owner does not read: the pose origin stands in the message only.
                    print($"Non-player entity #{entityNum} of type {cent.Type} at ({cent.PoseOrigin.X:F0}, {cent.PoseOrigin.Y:F0}, {cent.PoseOrigin.Z:F0}) is trying to play non-broadcasting rumble \"{shown}\" on themselves.\n");
                    return;
                }
            }
            rumble.EntityNum = entityNum;
            rumble.HasPoseOrigin = false;
        }
        else
        {
            if (info.Broadcast == 0)
            {
                print($"Rumble \"{shown}\" is being played on position ({position.X:F0}, {position.Y:F0}, {position.Z:F0}), but is not a broadcast type.\n");
                return;
            }
            rumble.Position = position;
        }
        rumble.SourceType = sourceType;
        rumble.StartTime = cg.time;
        rumble.RumbleInfo = info;
        rumble.Loop = loop;
        CalcActiveRumbles();
    }

    // ===== 00471ed0: DuplicateRumbleExists =====
    bool DuplicateRumbleExists(LuiCodCgame cg, Info info, bool loop, int sourceType, int entityNum, Vector3 position)
    {
        foreach (ActiveRumble rumble in active)
        {
            if (rumble.StartTime != cg.time || !ReferenceEquals(rumble.RumbleInfo, info) || rumble.Loop != loop ||
                rumble.SourceType != sourceType) continue;
            if (sourceType == SourceEntity) { if (rumble.EntityNum == entityNum) return true; }
            else if (sourceType != SourcePosition) return true;
            else if (rumble.Position.X == position.X && rumble.Position.Y == position.Y && rumble.Position.Z == position.Z) return true;
        }
        return false;
    }

    // ===== 00471f50: NextAvailableRumble =====
    // The first slot whose startTime is below 1. With none, the non-looping rumble that is not on the snapshot's own
    // player and is furthest through its duration; with no such rumble either, slot 0 after a warning.
    ActiveRumble NextAvailableRumble(LuiCodCgame cg)
    {
        foreach (ActiveRumble rumble in active)
            if (rumble.StartTime < 1) return rumble;
        int player = (cg.nextSnap ?? throw new GscTrapException(0x00471f50, "NextAvailableRumble without a snapshot")).ps.clientNum;
        int best = MaxActive;
        float furthest = 0f;
        for (int index = 0; index < MaxActive; ++index)
        {
            ActiveRumble rumble = active[index];
            if (rumble.Loop || (rumble.SourceType == SourceEntity && rumble.EntityNum == player)) continue;
            float fraction = (float)(cg.time - rumble.StartTime) / rumble.RumbleInfo!.Duration;
            if (furthest < fraction) { best = index; furthest = fraction; }
        }
        if (best == MaxActive)
        {
            print("FindClosestToDyingActiveRumble(): Couldn't find a suitable rumble to stop, defaulting to index zero.\n");
            best = 0;
        }
        return active[best];
    }

    static void Invalidate(ActiveRumble rumble)
    {
        rumble.StartTime = -1; rumble.RumbleInfo = null; rumble.SourceType = SourceInvalid;
    }

    // ===== 00471d80: CG_UpdateRumble =====
    // CG_DrawActiveFrame runs it after CG_AddPacketEntities (cg_view_mp.cpp 278).
    internal void Update()
    {
        LuiCodCgame cg = Cg;
        var snap = cg.nextSnap;
        if (snap == null || (snap.ps.clientNum == cg.clientNum && snap.ps.pm_type != 5 && !engine.demoPlaying))
        {
            RemoveInactiveRumbles();
            CalcActiveRumbles();
            PushDeviceState();
            return;
        }
        // The local client is not the snapshot's player (or it is in pm_type 5, or a demo plays): the leading run of
        // started rumbles is dropped (retail stops at the first slot whose startTime is below 1) and the pad is zeroed.
        foreach (ActiveRumble rumble in active)
        {
            if (rumble.StartTime < 1) break;
            Invalidate(rumble);
        }
        // An invalid controller indexes s_gamePads[-1] in retail; this client has the one pad.
        if (Controller != -1) { LowRumble = 0f; HighRumble = 0f; PushDeviceState(); }
    }

    // Pushes s_gamePads[controller].lowRumble / highRumble to the gamepad device each frame (matching retail's
    // per-frame XInputSetState). Idle (0, 0) frames after the motors have already stopped are skipped.
    void PushDeviceState()
    {
        int controller = Controller;
        if (controller < 0 || Device == null) return;
        ushort left = (ushort)Math.Clamp(MathF.Round(Math.Clamp(LowRumble, 0f, 1f) * 65535f), 0f, 65535f);
        ushort right = (ushort)Math.Clamp(MathF.Round(Math.Clamp(HighRumble, 0f, 1f) * 65535f), 0f, 65535f);
        if (left == 0 && right == 0)
        {
            if (!motorsActive) return;
            motorsActive = false;
            Device.SetState(controller, 0, 0);
            return;
        }
        motorsActive = true;
        Device.SetState(controller, left, right);
    }

    // ===== 00471950: RemoveInactiveRumbles =====
    // A looping rumble on an entity lives while the entity is in the snapshot and carries eFlags 0x1000 (the player
    // state's eFlags for the snapshot's own player) or the centity's loop bit; anything else that has run its duration
    // ends, or restarts when it loops.
    void RemoveInactiveRumbles()
    {
        LuiCodCgame cg = Cg;
        foreach (ActiveRumble rumble in active)
        {
            if (rumble.RumbleInfo == null) continue;
            if (rumble.SourceType == SourceEntity && rumble.Loop)
            {
                var snap = cg.nextSnap ?? throw new GscTrapException(0x00471950, "RemoveInactiveRumbles: a looping entity rumble without a snapshot (retail reads NULL->ps)");
                Centity cent = centity(rumble.EntityNum);
                uint flags = rumble.EntityNum == snap.ps.clientNum ? snap.ps.eFlags : cent.EFlags;
                if (!(cent.Valid && ((flags & 0x1000) != 0 || centityLoopBit(rumble.EntityNum))))
                {
                    Invalidate(rumble);
                    continue;
                }
            }
            if ((float)rumble.StartTime + rumble.RumbleInfo.Duration <= (float)cg.time)
            {
                if (!rumble.Loop) Invalidate(rumble);
                else rumble.StartTime = cg.time;
            }
        }
    }

    // ===== 00471a30: CalcActiveRumbles =====
    // The pad takes the greatest scaled graph value of the rumbles that reach the receiver: a non-broadcast rumble only
    // from a position source or from the snapshot's own player, a broadcast one within its range (scaled down with
    // distance when it fades). Both motors start from -1, so one rumble whose graphs evaluate below it is still set.
    internal void CalcActiveRumbles()
    {
        LuiCodCgame cg = Cg;
        Vector3 receiver = new(cg.refdefVieworg[0], cg.refdefVieworg[1], cg.refdefVieworg[2]);
        int count = 0;
        float low = -1f, high = -1f;
        foreach (ActiveRumble rumble in active)
        {
            Info? info = rumble.RumbleInfo;
            if (info == null || rumble.SourceType == SourceInvalid) continue;
            float elapsed = (float)(cg.time - rumble.StartTime) / info.Duration;
            float fraction = elapsed;
            if (0f <= elapsed - 1f) fraction = 1f;
            if (0f <= -elapsed) fraction = 0f;
            float scale = 1f;
            if (info.Broadcast == 0)
            {
                if (rumble.SourceType == SourceEntity)
                {
                    var snap = cg.nextSnap ?? throw new GscTrapException(0x00471a30, "CalcActiveRumbles: an entity rumble without a snapshot (retail reads NULL->ps)");
                    if (rumble.EntityNum != snap.ps.clientNum) continue;
                }
            }
            else
            {
                Vector3 source;
                if (rumble.SourceType == SourceEntity)
                {
                    Centity cent = centity(rumble.EntityNum);
                    if (cent.Valid) { rumble.LastPoseOrigin = cent.PoseOrigin; rumble.HasPoseOrigin = true; }
                    else if (!rumble.HasPoseOrigin)
                    {
                        if (cent.EverAdmitted)
                            throw new GscTrapException(0x00471a30, $"CalcActiveRumbles: entity {rumble.EntityNum} left the snapshot before this rumble saw its pose (retail reads the stale centity pose)");
                        rumble.LastPoseOrigin = default; // a centity no snapshot ever filled is zeroed memory
                    }
                    source = rumble.LastPoseOrigin;
                }
                else source = rumble.Position;
                float dy = receiver.Y - source.Y, dx = receiver.X - source.X, dz = receiver.Z - source.Z;
                float distance = MathF.Sqrt(dy * dy + dx * dx + dz * dz);
                if (!(distance <= info.Range)) continue;
                if (info.FadeWithDistance != 0)
                {
                    float near = distance / info.Range;
                    float clamped = near;
                    if (0f <= near - 1f) clamped = 1f;
                    scale = -near < 0f ? 1f - clamped : 1f - 0f;
                }
            }
            float lowValue = Evaluate(info.LowRumbleGraph!, fraction), highValue = Evaluate(info.HighRumbleGraph!, fraction);
            if (low < lowValue * scale) low = lowValue * scale;
            if (high < highValue * scale) high = highValue * scale;
            ++count;
        }
        if (Controller == -1) return;
        if (count == 0) { LowRumble = 0f; HighRumble = 0f; return; }
        LowRumble = low; HighRumble = high;

        // The graph at a time: the segment that ends at the first knot at or past it, -1 with no such knot.
        static float Evaluate(Graph graph, float time)
        {
            for (int knot = 1; knot < graph.KnotCount; ++knot)
                if (time <= graph.Time[knot])
                    return (time - graph.Time[knot - 1]) / (graph.Time[knot] - graph.Time[knot - 1]) *
                        (graph.Value[knot] - graph.Value[knot - 1]) + graph.Value[knot - 1];
            return -1f;
        }
    }

    // ===== 00472340: CG_StopRumble =====
    // The first started entity rumble on that entity whose registered name is exactly the given one.
    internal void StopRumble(int entityNum, ReadOnlySpan<byte> rumbleName)
    {
        foreach (ActiveRumble rumble in active)
        {
            if (rumble.StartTime <= 0 || rumble.SourceType != SourceEntity || rumble.EntityNum != entityNum) continue;
            if (!engine.gameState.Get(rumble.RumbleInfo!.RumbleNameIndex).SequenceEqual(rumbleName)) continue;
            Invalidate(rumble);
            return;
        }
    }

    // ===== 004723e0: CG_StopAllRumbles =====
    internal void StopAllRumbles()
    {
        foreach (ActiveRumble rumble in active) Invalidate(rumble);
        LowRumble = 0f; HighRumble = 0f;
        motorsActive = false;
        Device?.SetState(0, 0, 0);
    }
}
