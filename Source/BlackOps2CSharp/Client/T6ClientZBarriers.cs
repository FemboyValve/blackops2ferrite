using System.Buffers.Binary;
using System.Numerics;
using T6.Content;
using T6.Content.Gsc;
using T6.Content.Loader;

namespace T6.Game;

// The client presentation of a zbarrier (eType 0x14): the window boards and the mystery box. CG_ProcessEntity (t6zm
// 004cd4e0) case 0x14 runs CG_ZBarrier; the zbarrier entity itself holds no DObj. Each board is a client script mover
// (CG_Spawn + CG_InitScriptMover) linked to the zbarrier, with a DObj of the board model and a tree of the board's
// tear / repair animations, scripted at the zbarrier's pose: the piece's anim time is the server's per-piece byte in
// nextState.lerp.u.zbarrier, lerped by cg.frameInterpolation. A piece entering a state runs a state logic: a window
// board's teardown / repair sounds and effects, or the mystery box's rise logic, which spawns a weapon model mover that
// switches to a random box weapon (the cgame box-weapon table, T6ClientZombiesBuiltins.cs) at each "switch" notetrack
// of the rising piece's animation.
//
//   t6zm         function                                 t6mp recovered (BlackOps2 repo)
//   0079fe50     CG_ZBarrier                              00435a40 (CIL source_part27)
//   0079d080     CG_InitZBarrier                          00434780 (source_part22)
//   0079cf50     CG_CreateZBarrierPieceDObj               00434620 (source_part17)
//   0079fb40     CG_HandleZBarrierModelChanges            00434a80 (source_part22)
//   0079d250     CG_InitZBarrierPiece                     00434940 (source_part22)
//   0079d360     CG_UpdateZBarrierPieceAnim               00434bd0 (source_part26)
//   0079fc90     CG_UpdateZBarrierPieceState              00435850 (source_part26)
//   005853e0     zbarrier_piece_teardown_logic            00435660 (cg_ents_mp.cpp)
//   006799f0     zbarrier_repair_logic                    00434e40
//   00578240     zbarrier_piece_box_rise_logic            004353e0
//   00613990     zbarrier_piece_box_fly_away_logic        00435610
//   004f2d20     SwitchZombieBoxWeapon                    00435160
//   006138d0     ClearZombieBoxWeapon                     00435390
//   005e8d50     XAnimDoesNoteTrackExistAtPosAfterTime
//   0066a330     CScr_SetupClientZBarrierIndices (the per-board XAnim_s: root, tear 1, repair 2; T6ClientScriptWorld.cs)
//   0049a8d0     CG_SetNextSnap, the zbarrier arm (flagsChanged; cg_snapshot_mp.cpp 1434)
//
// PORT-OMITTED (reported once each through the cgame print): FX_PlayOrientedEffect (005f9770) plays through the client
// script FX scene when one is bound, else is reported; the demo-jump force update (CG_SetNextSnap's local_e0) has no
// demo playback owner; the piece's prevState.eFlags bit 1 (written by CG_HandleZBarrierModelChanges) has no reader for a
// client script entity; cg.iEntityLastType / pEntityLastXModel (005a2350) are the DObj owner's CG_PreProcess_GetDObj
// identity, kept here as the composed model list (ClientCent.ComposedModels).
// Sounds (SND_Play 00679980 / SND_PlayInternal: board repair, hover, and general repair sounds) play through
// AudioContext.PlayOneShot on handle ((localClientNum & 3) << 0x11) | 0x80fff at the piece's evaluated pose origin.
internal sealed partial class T6ClientScriptWorld
{
    internal const int ZBarrierEntityType = 0x14;
    // LerpEntityStateZBarrier in lerp.u: the one-based type index (int, cg_level.zbarrierTypes), then pieces[6] of
    // {flags, animTime}: flags 1 alternate model, 2 upgraded model, 4 closing, 8 hidden, 0x10 the box logic.
    const int ZBarrierU = GL.entityState_s.lerp + GL.LerpEntityState.u;
    const int ZBarrierUSize = 0x10;

    // ClientCent.ComposedModels (the model list Com_ClientDObjCreate was given by SwitchZombieBoxWeapon) is declared with
    // HasDObj in T6ClientScriptEntityModels.cs: both announce their writes to the received cgame model pass.

    // The rest of ZBarrierType (cg_level.zbarrierTypes[index], +0x38 boardModelIndex[6], +0x50 upgraded, +0x68 alternate:
    // 0 until CG_InitZBarrier resolves them, -1 for no model) and clientAnims[board].pAnimTree->anims (+8).
    sealed class ZBarrierTypeState(ClientZBarrierType type)
    {
        internal readonly ClientZBarrierType Type = type;
        internal readonly int[] BoardModelIndex = new int[6], UpgradedBoardModelIndex = new int[6], AlternateBoardModelIndex = new int[6];
        internal readonly T6XAnims?[] Anims = new T6XAnims?[6];
    }

    enum ZBarrierPieceLogic : byte { None, Teardown, Repair, BoxRise, BoxFlyAway }

    // _cgZBarrierPiece_t (0x1c): pPiece +0, curXModel +4, pStateLogic +8, timeVal +0xc, intVal +0x10, state +0x14,
    // prevState +0x15, subState +0x16, nextSubState +0x17, curAnim +0x18, flagsChanged +0x19.
    sealed class ZBarrierPiece
    {
        internal int Piece;                   // the client script entity number
        internal uint CurXModel;
        internal ZBarrierPieceLogic StateLogic;
        internal int TimeVal, IntVal;
        internal byte State, PrevState, SubState, NextSubState, CurAnim;
        internal bool FlagsChanged;
    }

    // cgZBarrier_s (0xac): forceUpdateForDemoJump +0, pieces[6] +4. With the lerp.u halves of the centity's prevState and
    // nextState this owner keeps (CG_SetNextSnap / CG_TransitionSnapshot: prevState takes nextState.lerp).
    sealed class ClientZBarrier(int generation)
    {
        internal readonly int Generation = generation;
        internal bool ForceUpdateForDemoJump;
        internal readonly ZBarrierPiece[] Pieces = [new(), new(), new(), new(), new(), new()];
        internal byte[] PrevU = new byte[ZBarrierUSize], NextU = new byte[ZBarrierUSize];
        internal object? Snapshot;
    }

    readonly Dictionary<int, ClientZBarrier> zbarriers = [];
    readonly Dictionary<byte, ZBarrierTypeState> zbarrierTypeStates = [];
    readonly HashSet<uint> zbarrierOmissions = [];
    /// <summary>DIAGNOSTIC: SwitchZombieBoxWeapon calls of the box-rise logic (piece 3's weapon model), for the suites.</summary>
    internal int ZBarrierBoxWeaponSwitches { get; private set; }

    void ClearZBarriers()
    {
        zbarriers.Clear(); zbarrierTypeStates.Clear(); zbarrierOmissions.Clear();
        ZBarrierBoxWeaponSwitches = 0; clientCrtSeeded = false;
    }

    void ReportZBarrierOmission(uint address, string what)
    {
        if (zbarrierOmissions.Add(address))
            game.clientInst.host?.Com_PrintMessage(0x14, $"T6 cgame zbarrier: {what} (t6zm {address:x8}) is not ported\n", 0);
    }

    // ===== The client thread's CRT rand (00a6ec38: _getptd()->_holdrand * 0x343fd + 0x269ec3, >> 16 & 0x7fff) =====
    // CL_InitOnceForAllClients seeds it with srand(timeGetTime()); the port seeds it from the same environment clock at
    // its first draw. The other client-thread rand() callers (FX, sound, UI) keep their own state in this port.
    uint clientCrtHoldrand;
    bool clientCrtSeeded;
    int ClientCrtRand()
    {
        if (!clientCrtSeeded)
        {
            clientCrtHoldrand = (game.clientInst.host ?? throw new GscTrapException(0x004e06a0,
                "The client CRT rand seed (CL_InitOnceForAllClients' srand(timeGetTime())) has no client host.")).timeGetTime();
            clientCrtSeeded = true;
        }
        clientCrtHoldrand = unchecked(clientCrtHoldrand * 0x343fdu + 0x269ec3u);
        return (int)(clientCrtHoldrand >> 16 & 0x7fff);
    }

    // 0058b970: rand() * (max - min) * (1 / 32767) + min, left on the x87 stack.
    double ClientFlrandX87(float min, float max)
    {
        double r = ClientCrtRand();
        return (r * ((double)max - (double)min)) * (double)BitConverter.UInt32BitsToSingle(0x38000100) + (double)min;
    }

    // _ftol2 (00a6eaf0): truncation toward zero; out of range is the integer indefinite.
    static int Ftol(double value) =>
        double.IsNaN(value) || value >= 2147483648.0 || value < -2147483648.0 ? int.MinValue : (int)Math.Truncate(value);

    ZBarrierTypeState RequireZBarrierType(int index, uint address)
    {
        if ((uint)index > 0xff || !zbarrierTypeStates.TryGetValue((byte)index, out var state))
        {
            var type = zbarrierTypes.Values.FirstOrDefault(candidate => candidate.Index == index) ?? throw new GscTrapException(address,
                $"cg_level.zbarrierTypes[{index}] is empty (CScr_SetupClientZBarrierIndices gave no type that index): retail dereferences NULL.");
            zbarrierTypeStates.Add((byte)index, state = new(type));
        }
        return state;
    }

    // clientAnims[board].pAnimTree->anims: XAnimCreateAnims(def name, 3), XAnimBlend(0, "root", 1, 3, 0) (its parent store
    // lands in the allocation's alignment gap: entry 3), then XAnimCreate of the tear (1) and repair (2) animations, each
    // only for a nonempty name (CScr_SetupClientZBarrierIndices 0066a440..0066a499).
    T6XAnims ZBarrierBoardAnims(ZBarrierTypeState state, int board)
    {
        if (state.Anims[board] is { } existing) return existing;
        var memory = game.Database.Memory;
        var anims = new T6XAnims(memory.CString(memory.U32(state.Type.Def + L.ZBarrierDef.name)), 3, storageEntries: 4);
        anims.Blend(0, "root", 1, 3, 0);
        var (tear, repair) = state.Type.Boards[board];
        if (tear != null) anims.Create(1, ZBarrierAnimParts(tear));
        if (repair != null) anims.Create(2, ZBarrierAnimParts(repair));
        return state.Anims[board] = anims;
    }

    // XAnimCreate (00458310): XAnimPrecache, the default asset under the requested name for a missing one.
    T6XAnimParts ZBarrierAnimParts(string name)
    {
        var database = game.Database;
        var zone = database.LevelZone ?? throw new InvalidOperationException("Client zbarrier animations require the mounted level zone.");
        var asset = database.Find(XAssetType.XAnimParts, name);
        bool missing = asset == null || database.IsDefault(XAssetType.XAnimParts, name);
        asset ??= database.Find(XAssetType.XAnimParts, XAssetDatabase.DefaultAssetName(XAssetType.XAnimParts))
            ?? throw new InvalidDataException($"Zbarrier animation '{name}' and the default animation are both unavailable.");
        var parts = T6XAnimZoneParts.Create(zone, asset.Header, XAnimName, missing);
        parts.Name = name;
        return parts;
    }

    static int ZBarrierTypeIndex(byte[] u) => BinaryPrimitives.ReadInt32LittleEndian(u);
    static byte PieceFlags(byte[] u, int piece) => u[4 + piece * 2];
    static byte PieceAnimTime(byte[] u, int piece) => u[5 + piece * 2];

    // ===== CG_ZBarrier (t6zm 0079fe50; t6mp 00435a40) =====
    // The first call sets the centity's flag 0x800 (which also keeps CG_EntityNeedsScriptThread from starting
    // entityspawned on a zbarrier) and makes the pieces. Each piece that holds a DObj then takes its model changes, its
    // scripted animation set-up, its animation time and, for every piece, the state logic pass (CG_UpdateZBarrierPieceState
    // runs once per piece with a DObj, over all pieces).
    void ProcessZBarrier(int number, Entity entity, CentScript cent)
    {
        if (!cent.Thread)
        {
            cent.Thread = true;
            InitZBarrier(number, entity);
        }
        if (!zbarriers.TryGetValue(number, out var zbarrier)) return;
        AdmitZBarrierLerp(zbarrier, entity);
        var type = RequireZBarrierType(ZBarrierTypeIndex(zbarrier.NextU), 0x0079fe60);
        var memory = game.Database.Memory;
        uint def = type.Type.Def;
        for (int board = 0; board < memory.I32(def + L.ZBarrierDef.numBoardsInBarrier); ++board)
        {
            var piece = zbarrier.Pieces[board];
            if (FindClientCent(piece.Piece) is not { } pieceCent)
                throw new GscTrapException(0x0079fec0, $"Zbarrier {number} piece {board} (client entity {piece.Piece}) is not in use: retail reads a freed centity.");
            if (!pieceCent.HasDObj) continue;                                                    // 0079feda Com_GetClientDObj
            uint boardDef = def + L.ZBarrierDef.boards + (uint)(board * L.ZBarrierBoard.Size);
            var dobj = HandleZBarrierModelChanges(zbarrier, type, board, boardDef);
            InitZBarrierPiece(number, zbarrier, type, board, dobj);
            UpdateZBarrierPieceAnim(zbarrier, board, dobj);
            UpdateZBarrierPieceState(number, zbarrier, def);
            zbarrier.Pieces[board].FlagsChanged = false;
        }
        zbarrier.ForceUpdateForDemoJump = false;
    }

    // ===== CG_SetNextSnap's zbarrier arm (0049a8d0; cg_snapshot_mp.cpp 1434) and the prevState copy of the transition =====
    // A new snapshot: prevState.u takes the nextState.u of the one before, and a piece whose flags differ is flagsChanged.
    void AdmitZBarrierLerp(ClientZBarrier zbarrier, Entity entity)
    {
        var identity = SnapshotIdentity;
        if (ReferenceEquals(zbarrier.Snapshot, identity)) return;
        byte[] next = entity.Image.AsSpan(ZBarrierU, ZBarrierUSize).ToArray();
        if (zbarrier.Snapshot != null && zbarrier.Generation == entity.Generation)
        {
            zbarrier.PrevU = zbarrier.NextU;
            var type = RequireZBarrierType(ZBarrierTypeIndex(next), 0x0049c7f0);
            int boards = game.Database.Memory.I32(type.Type.Def + L.ZBarrierDef.numBoardsInBarrier);
            for (int board = 0; board < boards; ++board)
                if (PieceFlags(zbarrier.PrevU, board) != PieceFlags(next, board)) zbarrier.Pieces[board].FlagsChanged = true;
        }
        else zbarrier.PrevU = next;   // ResetEntity_Internal: prevState takes nextState.lerp
        zbarrier.NextU = next;
        zbarrier.Snapshot = identity;
    }

    // ===== CG_InitZBarrier (t6zm 0079d080; t6mp 00434780) =====
    void InitZBarrier(int number, Entity entity)
    {
        var zbarrier = new ClientZBarrier(entity.Generation) { Snapshot = SnapshotIdentity };   // cg_zbarriers[numcgZBarriers++], zeroed
        zbarrier.NextU = zbarrier.PrevU = entity.Image.AsSpan(ZBarrierU, ZBarrierUSize).ToArray();
        zbarriers[number] = zbarrier;
        var type = RequireZBarrierType(ZBarrierTypeIndex(zbarrier.NextU), 0x0079d09f);
        var memory = game.Database.Memory;
        uint def = type.Type.Def;
        var pose = CentPose(number);
        for (int board = 0; board < memory.I32(def + L.ZBarrierDef.numBoardsInBarrier); ++board)
        {
            uint boardDef = def + L.ZBarrierDef.boards + (uint)(board * L.ZBarrierBoard.Size);
            if (type.BoardModelIndex[board] == 0)
            {
                type.BoardModelIndex[board] = BoardModelIndex(boardDef + L.ZBarrierBoard.pBoardModel);
                type.AlternateBoardModelIndex[board] = BoardModelIndex(boardDef + L.ZBarrierBoard.pAlternateBoardModel);
                type.UpgradedBoardModelIndex[board] = BoardModelIndex(boardDef + L.ZBarrierBoard.pUpgradedBoardModel);
            }
            var piece = SpawnClientEntity();                                                    // 0079d188 CG_Spawn
            piece.Origin = pose.Origin; piece.Angles = pose.Angles;
            InitClientScriptMover(piece);                                                       // 0079d1bf
            int pieceNumber = Number(piece);
            var record = zbarrier.Pieces[board];
            record.Piece = pieceNumber; record.State = 0; record.PrevState = 0; record.StateLogic = ZBarrierPieceLogic.None;
            CreateZBarrierPieceDObj(pieceNumber, piece, zbarrier, type, board, boardDef);      // 0079d201
            RequireClientCent(pieceNumber).Flags |= 2;                                          // 0079d206 packed_bits[0] |= 2
            RequireCGameModelState(pieceNumber).Flags1 |= 4;                                    // 0079d210 packed_bits[1] |= 4
        }

        int BoardModelIndex(uint field)
        {
            uint model = memory.U32(field);
            if (model == 0) return -1;
            string name = memory.CString(memory.U32(model + L.XModel.name));
            int index = ClientModelIndex(name);                                                 // 005a48f0 CG_GetModelIndex
            if (index < 0) throw new GscTrapException(0x005a48f0, $"Zbarrier board model '{name}' is not a registered game model.");
            return index;
        }
    }

    // ===== CG_CreateZBarrierPieceDObj (t6zm 0079cf50; t6mp 00434620) =====
    // The board model (the upgraded one with flag 2, else the alternate one with flag 1, when the board has it),
    // XModelPrecache'd into curXModel, its game model index into the piece, and a DObj of that model over a new tree of
    // the board's animations.
    void CreateZBarrierPieceDObj(int pieceNumber, Entity piece, ClientZBarrier zbarrier, ZBarrierTypeState type, int board, uint boardDef)
    {
        var cent = RequireClientCent(pieceNumber);
        if (cent.HasDObj) FreeClientEntityDObj(pieceNumber, cent);                             // 0079cf84 CG_SafeDObjFree
        var memory = game.Database.Memory;
        byte flags = PieceFlags(zbarrier.NextU, board);
        uint model = memory.U32(boardDef + L.ZBarrierBoard.pBoardModel);
        uint upgraded = memory.U32(boardDef + L.ZBarrierBoard.pUpgradedBoardModel);
        uint alternate = memory.U32(boardDef + L.ZBarrierBoard.pAlternateBoardModel);
        if ((flags & 2) != 0 && upgraded != 0) model = upgraded;
        else if ((flags & 1) != 0 && alternate != 0) model = alternate;
        if (model == 0) throw new GscTrapException(0x0079cfd9, $"Zbarrier board {board} has no board model: retail reads NULL->name.");
        string name = memory.CString(memory.U32(model + L.XModel.name));
        uint header = game.Database.Find(XAssetType.XModel, name)?.Header ??                   // 0079cfda XModelPrecache
            throw new InvalidDataException($"Zbarrier board model '{name}' is unavailable.");
        zbarrier.Pieces[board].CurXModel = header;
        int index = ClientModelIndex(name);                                                     // 0079d008 CG_GetModelIndex
        if (index < 0) throw new GscTrapException(0x005a48f0, $"Zbarrier board model '{name}' is not a registered game model.");
        BinaryPrimitives.WriteInt16LittleEndian(piece.Image.AsSpan(GL.entityState_s.index), (short)index);
        piece.Touch();
        // Com_ClientDObjCreate(&model, 1, tree, number): the DObj and piece->tree.
        cent.HasDObj = true;
        cent.ComposedModels = null;
        var dobj = AdmitClientEntityAnimDObj(pieceNumber, piece) ?? throw new GscTrapException(0x004cb9c0,
            $"Zbarrier piece {pieceNumber}: the created DObj has no model.");
        dobj.Tree = dobj.Obj.Tree = new T6XAnimTree(ZBarrierBoardAnims(type, board), XAnimPool) { Inst = 1 };
        NoteCGameModelMutation();
    }

    // The CentAnim of a client script entity's DObj for its owner's per-frame work: what Com_GetClientDObj gives
    // (ClientAnimDObj) without asking the presentation, whose composition of a client script entity is this world's own
    // (ClientScriptEntityModels). A record of another composition is the freed DObj's.
    CentAnim? AdmitClientEntityAnimDObj(int number, Entity entity)
    {
        centAnims.TryGetValue(number, out var cent);
        if (ClientScriptEntityModels(number) is not { } models)
        {
            if (cent != null) FreeCentAnim(number, cent);
            return null;
        }
        if (cent != null && (cent.Generation != entity.Generation || cent.Type != 6 || !cent.Models.AsSpan().SequenceEqual(models)))
        {
            FreeCentAnim(number, cent);
            cent = null;
        }
        if (cent != null) return cent;
        var parts = models.Select(XAnimModel).ToArray();
        var obj = new T6XAnimDObj
        {
            ModelBoneNames = parts.Select(part => part.Names).ToArray(),
            Models = parts.Select(part => part.Model).ToArray(),
            EntNum = number,
        };
        cent = new(entity.Generation, 6, models, obj);
        centAnims.Add(number, cent);
        NoteCGameModelMutation();
        return cent;
    }

    // CG_SafeDObjFree (004174d0) of a client script entity: the DObj (with any composed model list) and its tree.
    void FreeClientEntityDObj(int number, ClientCent cent)
    {
        cent.HasDObj = false;
        cent.ComposedModels = null;
        if (centAnims.TryGetValue(number, out var anim)) FreeCentAnim(number, anim);
    }

    // ===== CG_HandleZBarrierModelChanges (t6zm 0079fb40; t6mp 00434a80) =====
    // The model index the piece flags select; flag 8 hides the piece (eFlags 0x20 and 1); a DObj of another model is
    // made again (CG_PreProcess_GetDObj with type 6).
    CentAnim? HandleZBarrierModelChanges(ClientZBarrier zbarrier, ZBarrierTypeState type, int board, uint boardDef)
    {
        var memory = game.Database.Memory;
        byte flags = PieceFlags(zbarrier.NextU, board);
        int index = type.BoardModelIndex[board];
        if ((flags & 2) != 0 && memory.U32(boardDef + L.ZBarrierBoard.pUpgradedBoardModel) != 0) index = type.UpgradedBoardModelIndex[board];
        else if ((flags & 1) != 0 && memory.U32(boardDef + L.ZBarrierBoard.pAlternateBoardModel) != 0) index = type.AlternateBoardModelIndex[board];
        int pieceNumber = zbarrier.Pieces[board].Piece;
        var piece = FakeEntities.FindEntity(pieceNumber)!;
        var cent = RequireClientCent(pieceNumber);
        int eFlagsAt = GL.entityState_s.lerp + GL.LerpEntityState.eFlags;
        uint eFlags = BinaryPrimitives.ReadUInt32LittleEndian(piece.Image.AsSpan(eFlagsAt));
        eFlags = (flags & 8) != 0 ? eFlags | 0x21 : eFlags & ~0x21u;
        BinaryPrimitives.WriteUInt32LittleEndian(piece.Image.AsSpan(eFlagsAt), eFlags);
        piece.Touch();
        var dobj = cent.HasDObj ? AdmitClientEntityAnimDObj(pieceNumber, piece) : null;
        if (dobj != null && index != BinaryPrimitives.ReadInt16LittleEndian(piece.Image.AsSpan(GL.entityState_s.index)))
        {
            BinaryPrimitives.WriteInt16LittleEndian(piece.Image.AsSpan(GL.entityState_s.index), (short)index);
            piece.Touch();
            // CG_PreProcess_GetDObj(gameModels[index]): another base model frees the DObj and makes one without a tree.
            FreeClientEntityDObj(pieceNumber, cent);
            UpdateClientEntityDObj(pieceNumber, piece, cent);
            dobj = cent.HasDObj ? AdmitClientEntityAnimDObj(pieceNumber, piece) : null;
        }
        return dobj;
    }

    // ===== CG_InitZBarrierPiece (t6zm 0079d250; t6mp 00434940) =====
    // A DObj without a tree gets a new one over the board's animations (curAnim 0). A piece without its scripted record
    // gets one playing animation 1 from the zbarrier's pose, and a link to the zbarrier (no tag).
    void InitZBarrierPiece(int parent, ClientZBarrier zbarrier, ZBarrierTypeState type, int board, CentAnim? dobj)
    {
        if (dobj == null) throw new GscTrapException(0x0079d25a, $"Zbarrier {parent} piece {board}: CG_InitZBarrierPiece reads a NULL DObj.");
        if (dobj.Obj.Tree == null)
        {
            dobj.Tree = dobj.Obj.Tree = new T6XAnimTree(ZBarrierBoardAnims(type, board), XAnimPool) { Inst = 1 };   // 0079d26a
            zbarrier.Pieces[board].CurAnim = 0;
            NoteCGameModelMutation();
        }
        int pieceNumber = zbarrier.Pieces[board].Piece;
        var cent = RequireClientCent(pieceNumber);
        if (cent.Scripted != null) return;
        var piece = FakeEntities.FindEntity(pieceNumber)!;
        var pose = CentPose(parent);
        cent.Scripted = new ScriptedAnim { Anim = 1 };                                          // 0079d2a2 MT_AllocIndex(0x34)
        WriteVector(piece.Image, AposTrajectory + GL.trajectory_t.trDelta, pose.Angles);
        WriteVector(piece.Image, PosTrajectory + GL.trajectory_t.trDelta, pose.Origin);
        cent.PrevAnimScriptedAnim = 1;
        BinaryPrimitives.WriteUInt16LittleEndian(piece.Image.AsSpan(NextAnimScriptedAnim), 1);
        piece.Touch();
        cent.Link ??= new ClientLink { LinkEnt = parent, Tag = null };                          // 0079d30b MT_AllocIndex(0x48)
    }

    // ===== CG_UpdateZBarrierPieceAnim (t6zm 0079d360; t6mp 00434bd0) =====
    // The time is the piece's anim byte / 255, lerped from prevState to nextState by cg.frameInterpolation unless the two
    // are more than 64 apart, clamped into [0, 1]. A changed flag, no animation yet or a demo jump selects animation
    // 2 (flag 4, closing) or 1: a different one clears the tree and plays it at weight 1 at once.
    void UpdateZBarrierPieceAnim(ClientZBarrier zbarrier, int board, CentAnim? dobj)
    {
        if (dobj?.Obj.Tree is not { } tree) throw new GscTrapException(0x0079d453, $"Zbarrier piece {board}: the DObj has no tree.");
        const float Inv255 = 0.003921568859368563f;                                            // 00c2e6f8
        float previous = PieceAnimTime(zbarrier.PrevU, board), next = PieceAnimTime(zbarrier.NextU, board);
        float time;
        if (MathF.Abs(previous - next) > 64.0f || zbarrier.ForceUpdateForDemoJump) time = next * Inv255;
        else
        {
            float interpolation = FrameInterpolation();                                         // cg +0x48084
            time = (1.0f - interpolation) * (previous * Inv255) + next * Inv255 * interpolation;
        }
        float clamped = time - 1.0f >= 0.0f ? 1.0f : time;
        if (0.0f <= -time) clamped = 0.0f;
        var piece = zbarrier.Pieces[board];
        if (piece.FlagsChanged || piece.CurAnim == 0 || zbarrier.ForceUpdateForDemoJump)
        {
            byte anim = (byte)((PieceFlags(zbarrier.NextU, board) & 4) != 0 ? 2 : 1);
            if (anim != piece.CurAnim)
            {
                tree.XAnimClearTreeGoalWeights(0, 0.0f);                                        // 0079d460 (00523830)
                piece.CurAnim = anim;
                var cent = RequireClientCent(piece.Piece);
                cent.Scripted!.Anim = anim;                                                     // 0079d49a scripted->anim
                cent.PrevAnimScriptedAnim = anim;                                               // 0079d4a2 prevState.u.scriptMover.animScriptedAnim
                tree.XAnimSetGoalWeight(dobj.Obj, anim, 1.0f, 0.0f, 1.0f, 0, 0, true, -1);       // 0079d4a9 (004c6210)
            }
        }
        tree.XAnimSetTime(piece.CurAnim, clamped, -1);                                          // 0079d4cf (004d5880)
        NoteCGameModelMutation();
    }

    // ===== CG_UpdateZBarrierPieceState (t6zm 0079fc90; t6mp 00435850) =====
    // Every piece's state from nextState (flag 4: 3 closing, 0 closed at 255; else 1 opening, 2 open at 255); then per
    // piece: entering 1 starts the teardown logic (the box rise logic with flag 0x10), 3 from 2 plays the board's hover
    // sound, 0 from 3 starts the repair logic (the box fly-away logic); the piece's logic then runs.
    void UpdateZBarrierPieceState(int number, ClientZBarrier zbarrier, uint def)
    {
        var memory = game.Database.Memory;
        int boards = memory.I32(def + L.ZBarrierDef.numBoardsInBarrier);
        for (int board = 0; board < boards; ++board)
        {
            bool open = PieceAnimTime(zbarrier.NextU, board) == 0xff;
            zbarrier.Pieces[board].State = (PieceFlags(zbarrier.NextU, board) & 4) != 0 ? (byte)(open ? 0 : 3) : (byte)(open ? 2 : 1);
        }
        for (int board = 0; board < boards; ++board)
        {
            var piece = zbarrier.Pieces[board];
            byte flags = PieceFlags(zbarrier.NextU, board);
            uint boardDef = def + L.ZBarrierDef.boards + (uint)(board * L.ZBarrierBoard.Size);
            if (zbarrier.ForceUpdateForDemoJump)
            {
                if ((flags & 0x10) != 0 && piece.IntVal != 0)
                {
                    FreeClientEntity(piece.IntVal);                                             // 0079fd41 CG_Free
                    piece.IntVal = 0;
                }
                piece.StateLogic = ZBarrierPieceLogic.None;
            }
            else if (piece.State != piece.PrevState)
            {
                if (piece.State == 1)
                {
                    piece.StateLogic = (flags & 0x10) != 0 ? ZBarrierPieceLogic.BoxRise : ZBarrierPieceLogic.Teardown;
                    piece.SubState = 0;
                }
                else if (piece.State == 3 && piece.PrevState == 2)
                {
                    // t6zm 0079fdc3 / t6mp 00435850 (source_part26.cpp:1851): SND_PlayInternal(boardRepairHoverSound, ...).
                    PlayZBarrierSound(piece.Piece, memory.U32(boardDef + L.ZBarrierBoard.boardRepairHoverSound));
                }
                else if (piece.State == 0 && piece.PrevState == 3)
                {
                    piece.StateLogic = (flags & 0x10) != 0 ? ZBarrierPieceLogic.BoxFlyAway : ZBarrierPieceLogic.Repair;
                    piece.SubState = 0;
                }
                piece.PrevState = piece.State;
            }
            switch (piece.StateLogic)
            {
                case ZBarrierPieceLogic.Teardown: TeardownLogic(def, piece, board); break;
                case ZBarrierPieceLogic.Repair: RepairLogic(def, piece, board, flags); break;
                case ZBarrierPieceLogic.BoxRise: BoxRiseLogic(number, zbarrier, piece, board); break;
                case ZBarrierPieceLogic.BoxFlyAway: BoxFlyAwayLogic(zbarrier, piece, board); break;
            }
        }
    }

    // ===== SND_Play / SND_PlayInternal (t6zm 00679980; t6mp 00435850 / 00435660 / 00434e40) =====
    // Plays the board or general repair sound alias hash at the piece's evaluated pose origin on the non-entity world
    // handle ((localClientNum & 3) << 0x11) | 0x80fff with fade 0 and volume 1.0f.
    void PlayZBarrierSound(int pieceNumber, uint alias)
    {
        if (alias == 0) return;
        const int localClientNum = 0;   // the client script world is local client 0 (T6ClientScriptRuntime.LocalClientNum)
        AudioContext.PlayOneShot(new(localClientNum, ((localClientNum & 3) << 0x11) | 0x80fff, alias,
            CentPose(pieceNumber).Origin, 0, 1.0f));
    }

    // ===== CG_GetZBarrierEffectPosition (t6zm 0064c230; t6mp 00434d80), then FX_PlayOrientedEffect (005f9770) =====
    // The offset through the piece's pose axis; the effect plays at cg.time with that axis.
    void PlayZBarrierEffect(int pieceNumber, uint effect, uint offsetField, uint address)
    {
        var memory = game.Database.Memory;
        var (origin, angles) = CentPose(pieceNumber);
        Span<float> axis = stackalloc float[9];
        GscBuiltinsCommon.AnglesToAxis([angles.X, angles.Y, angles.Z], axis);
        Vector3 offset = new(memory.F32(offsetField), memory.F32(offsetField + 4), memory.F32(offsetField + 8));
        Vector3 position = new(
            axis[3] * offset.Y + offset.X * axis[0] + axis[6] * offset.Z + origin.X,
            axis[1] * offset.X + axis[4] * offset.Y + axis[7] * offset.Z + origin.Y,
            axis[2] * offset.X + axis[5] * offset.Y + axis[8] * offset.Z + origin.Z);
        if (!ScriptFx.Bound)
        {
            ReportZBarrierOmission(address, "a zbarrier repair effect without a bound client FX scene (FX_PlayOrientedEffect 005f9770)");
            return;
        }
        Span<float> quat = stackalloc float[4];
        GscBuiltinsCommon.AxisToQuat(axis, quat);
        ScriptFx.Play(effect, new T6FxScheduling.Frame(position, new Quaternion(quat[0], quat[1], quat[2], quat[3])), ClientTime);
    }

    // ===== zbarrier_piece_teardown_logic (t6zm 005853e0; t6mp 00435660) =====
    // 0: repair effect 1, the board repair sound; with pauseAndRepeatRepSound a random pause (minPause..maxPause seconds)
    // then 3: repair effect 2 and the sound again. The logic ends after 0 (no repeat) or 3.
    void TeardownLogic(uint def, ZBarrierPiece piece, int board)
    {
        var memory = game.Database.Memory;
        uint boardDef = def + L.ZBarrierDef.boards + (uint)(board * L.ZBarrierBoard.Size);
        switch (piece.SubState)
        {
            case 0:
                if (memory.U32(boardDef + L.ZBarrierBoard.repairEffect1) is var effect1 and not 0)
                    PlayZBarrierEffect(piece.Piece, effect1, boardDef + L.ZBarrierBoard.repairEffect1Offset, 0x0058544d);
                // t6zm 00585487 / t6mp 00435660 (cg_ents_mp.cpp:2689): SND_Play(boardRepairSound, ...).
                PlayZBarrierSound(piece.Piece, memory.U32(boardDef + L.ZBarrierBoard.boardRepairSound));
                if (memory.I32(boardDef + L.ZBarrierBoard.pauseAndRepeatRepSound) != 0)
                {
                    piece.SubState = 1; piece.NextSubState = 3;                                 // 0058549e
                    return;
                }
                piece.StateLogic = ZBarrierPieceLogic.None;
                return;
            case 1:
                piece.TimeVal = ClientTime - Ftol(ClientFlrandX87(memory.F32(boardDef + L.ZBarrierBoard.minPause),
                    memory.F32(boardDef + L.ZBarrierBoard.maxPause)) * -1000.0);                // 005854d6..005854f1
                piece.SubState = 2;
                goto case 2;
            case 2:
                if (ClientTime > piece.TimeVal) piece.SubState = piece.NextSubState;
                return;
            case 3:
                if (memory.U32(boardDef + L.ZBarrierBoard.repairEffect2) is var effect2 and not 0)
                    PlayZBarrierEffect(piece.Piece, effect2, boardDef + L.ZBarrierBoard.repairEffect2Offset, 0x0058555d);
                // t6zm 00585597 / t6mp 00435660 (cg_ents_mp.cpp:2728): SND_Play(boardRepairSound, ...).
                PlayZBarrierSound(piece.Piece, memory.U32(boardDef + L.ZBarrierBoard.boardRepairSound));
                piece.StateLogic = ZBarrierPieceLogic.None;
                return;
        }
    }

    // ===== zbarrier_repair_logic (t6zm 006799f0; t6mp 00434e40) =====
    // 0: the general repair sound 1 (the upgraded one with flag 2), then (after delayBetweenRepSoundsDuration seconds when
    // set) 3: sound 2, the earthquake on repair (random scale and duration) and repair effect 1, a random pause, then
    // 4: repair effect 2, and the logic ends.
    void RepairLogic(uint def, ZBarrierPiece piece, int board, byte flags)
    {
        var memory = game.Database.Memory;
        uint boardDef = def + L.ZBarrierDef.boards + (uint)(board * L.ZBarrierBoard.Size);
        switch (piece.SubState)
        {
            case 0:
                // t6zm 00679a5a / t6mp 00434e40 (cg_ents_mp.cpp:2777): SND_Play(generalRepairSound1 / upgraded, ...).
                PlayZBarrierSound(piece.Piece, memory.U32(def + (uint)((flags & 2) != 0 ? L.ZBarrierDef.upgradedGeneralRepairSound1 : L.ZBarrierDef.generalRepairSound1)));
                if (memory.I32(def + L.ZBarrierDef.delayBetweenRepSounds) == 0)
                {
                    piece.SubState = 3;
                    return;
                }
                piece.TimeVal = ClientTime - T6PmoveMath.Cvttss2si(memory.F32(def + L.ZBarrierDef.delayBetweenRepSoundsDuration) * -1000.0f);
                piece.SubState = 2; piece.NextSubState = 3;                                     // 00679a8a
                return;
            case 1:
                piece.TimeVal = ClientTime - Ftol(ClientFlrandX87(memory.F32(boardDef + L.ZBarrierBoard.minPause),
                    memory.F32(boardDef + L.ZBarrierBoard.maxPause)) * -1000.0);                // 00679acc..00679ae7
                piece.SubState = 2;
                goto case 2;
            case 2:
                if (ClientTime > piece.TimeVal) piece.SubState = piece.NextSubState;
                return;
            case 3:
                // t6zm 00679b50 / t6mp 00434e40 (cg_ents_mp.cpp:2815): SND_Play(generalRepairSound2 / upgraded, ...).
                PlayZBarrierSound(piece.Piece, memory.U32(def + (uint)((flags & 2) != 0 ? L.ZBarrierDef.upgradedGeneralRepairSound2 : L.ZBarrierDef.generalRepairSound2)));
                if (memory.I32(def + L.ZBarrierDef.earthquakeOnRepair) != 0)
                {
                    float scale = (float)ClientFlrandX87(memory.F32(def + L.ZBarrierDef.earthquakeMinScale),
                        memory.F32(def + L.ZBarrierDef.earthquakeMaxScale));                    // 00679b76 fstp
                    int duration = Ftol(ClientFlrandX87(memory.F32(def + L.ZBarrierDef.earthquakeMinDuration),
                        memory.F32(def + L.ZBarrierDef.earthquakeMaxDuration)) * 1000.0);       // 00679b94..00679b9f
                    var cg = engine.cgArray ?? throw new GscTrapException(0x007958b0, "CG_StartShakeCamera has no cgame owner.");
                    CameraShake.StartShakeCamera(cg.time, new(cg.refdefVieworg[0], cg.refdefVieworg[1], cg.refdefVieworg[2]),
                        scale, duration, CentPose(piece.Piece).Origin, memory.F32(def + L.ZBarrierDef.earthquakeRadius));   // 00679bc5
                }
                if (memory.U32(boardDef + L.ZBarrierBoard.repairEffect1) is var effect1 and not 0)
                    PlayZBarrierEffect(piece.Piece, effect1, boardDef + L.ZBarrierBoard.repairEffect1Offset, 0x00679c10);
                piece.SubState = 1; piece.NextSubState = 4;                                     // 00679c1a
                return;
            case 4:
                if (memory.U32(boardDef + L.ZBarrierBoard.repairEffect2) is var effect2 and not 0)
                    PlayZBarrierEffect(piece.Piece, effect2, boardDef + L.ZBarrierBoard.repairEffect2Offset, 0x00679c6d);
                piece.StateLogic = ZBarrierPieceLogic.None;
                return;
        }
    }

    // ===== zbarrier_piece_box_fly_away_logic (t6zm 00613990; t6mp 00435610) =====
    void BoxFlyAwayLogic(ClientZBarrier zbarrier, ZBarrierPiece piece, int board)
    {
        if (piece.SubState == 0) { piece.TimeVal = 0; piece.SubState = 1; return; }
        if (piece.SubState == 1 && PieceAnimTime(zbarrier.NextU, board) == 0xff) piece.StateLogic = ZBarrierPieceLogic.None;
    }

    // ===== zbarrier_piece_box_rise_logic (t6zm 00578240; t6mp 004353e0) =====
    // 0: a client script mover for the weapon model (intVal), shown as tag_origin. 2: it takes the piece's pose; on piece
    // 3, a "switch" notetrack of the piece's animation after the last switch time (timeVal / 255) up to the anim byte
    // switches it to a random box weapon (and piece 4's mover to the same weapon when the record's flag is set, else
    // back to tag_origin). At 255 the mover is freed and the logic ends.
    void BoxRiseLogic(int parent, ClientZBarrier zbarrier, ZBarrierPiece piece, int board)
    {
        if (piece.SubState == 0)
        {
            piece.TimeVal = 0;
            piece.SubState = 2;
            var spawned = SpawnClientEntity();                                                  // 00578419 CG_Spawn
            InitClientScriptMover(spawned);                                                     // 00578421
            UpdateClientEntityDObj(Number(spawned), spawned, RequireClientCent(Number(spawned)));   // 00578428 CG_ScriptMover_GetDObj
            piece.IntVal = Number(spawned);
            ClearZombieBoxWeapon(piece.IntVal);
            return;
        }
        if (piece.SubState != 2) return;
        var weapon = FakeEntities.FindEntity(piece.IntVal) ?? throw new GscTrapException(0x00578285,
            $"Box rise logic of zbarrier {parent} piece {board}: client entity {piece.IntVal} is not in use (retail writes a freed centity).");
        var (origin, angles) = CentPose(piece.Piece);
        WriteVector(weapon.Image, PosTrajectory + GL.trajectory_t.trBase, origin);              // 0057829e..005782b0
        WriteVector(weapon.Image, AposTrajectory + GL.trajectory_t.trBase, angles);            // 005782b8..005782cd
        weapon.Touch();
        byte animTime = PieceAnimTime(zbarrier.NextU, board);
        if (board == 3)
        {
            var pieceEntity = FakeEntities.FindEntity(piece.Piece)!;
            var pieceCent = RequireClientCent(piece.Piece);
            UpdateClientEntityDObj(piece.Piece, pieceEntity, pieceCent);                        // 005782dd CG_ScriptMover_GetDObj
            if (!pieceCent.HasDObj) throw new GscTrapException(0x00578318, "Box rise logic: the piece has no DObj (DObjGetTree of NULL).");
            const float Inv255 = 0.003921568859368563f;
            float start = (float)piece.TimeVal * Inv255, check = (float)animTime * Inv255;
            if (AdmitClientEntityAnimDObj(piece.Piece, pieceEntity)?.Obj.Tree is { } tree &&
                XAnimDoesNoteTrackExistAtPosAfterTime(tree.Anims, piece.CurAnim, XAnimName("switch"), start, check))
            {
                int count = ZombieBoxWeaponCount;
                if (count == 0) throw new GscTrapException(0x00578374, "Box rise logic: gNumZombieWeaponsInBox is 0 (retail divides by zero).");
                long scaled = (long)ClientCrtRand() * 0x20 / 0x7fff;                           // 0057836e 006f96f0 randint(0, 0x20)
                int index = (int)scaled % count;                                                // 00578374 idiv
                var record = ZombieBoxWeapons[index];
                SwitchZombieBoxWeapon(piece.IntVal, record);                                    // 0057838e
                ++ZBarrierBoxWeaponSwitches;
                piece.TimeVal = animTime;                                                       // 0057839f
                int partner = zbarrier.Pieces[4].IntVal;                                        // 005783a8 zbarrier +0x84
                if (record.Upgraded) SwitchZombieBoxWeapon(partner, record);                    // 005783c8
                else ClearZombieBoxWeapon(partner);                                             // 005783d4
            }
        }
        if (animTime == 0xff)
        {
            if (piece.IntVal != 0)
            {
                FreeClientEntity(piece.IntVal);                                                 // 005783f5 CG_Free
                piece.IntVal = 0;
            }
            piece.StateLogic = ZBarrierPieceLogic.None;
        }
    }

    // ===== XAnimDoesNoteTrackExistAtPosAfterTime (t6zm 005e8d50) =====
    // A notetrack of that name of the leaf animation strictly after startTime and before checkTime.
    static bool XAnimDoesNoteTrackExistAtPosAfterTime(T6XAnims anims, uint animIndex, uint name, float startTime, float checkTime)
    {
        var parts = anims.Entries[animIndex].Parts ?? throw new GscTrapException(0x005e8d5d,
            $"XAnimDoesNoteTrackExistAtPosAfterTime: animation {animIndex} of '{anims.Name}' is not a created leaf (retail reads NULL->notify).");
        foreach (var notify in parts.Notify)
            if (notify.Name == name && !(startTime >= notify.Time) && checkTime > notify.Time) return true;
        return false;
    }

    // The client script entity CG_GetEntity gives the box logic (cg_entities[number]): only a mover the logic spawned is
    // in reach of it.
    (Entity Entity, ClientCent Cent) BoxWeaponEntity(int number, uint address) =>
        FakeEntities.FindEntity(number) is { } entity && FindClientCent(number) is { } cent ? (entity, cent)
            : throw new GscTrapException(address, $"The box weapon entity {number} is not an in-use client script entity (retail writes cg_entities[{number}]).");

    // ===== ClearZombieBoxWeapon (t6zm 006138d0; t6mp 00435390) =====
    // The index becomes CG_GetModelIndex("tag_origin") and CG_PreProcess_GetDObj makes the DObj of that model.
    void ClearZombieBoxWeapon(int number)
    {
        var (entity, cent) = BoxWeaponEntity(number, 0x006138d0);
        int index = ClientModelIndex("tag_origin");                                             // 006138e2
        BinaryPrimitives.WriteInt16LittleEndian(entity.Image.AsSpan(GL.entityState_s.index), (short)index);
        entity.Touch();
        PreProcessClientEntityDObj(number, entity, cent, index);                               // 0061390d
    }

    // ===== SwitchZombieBoxWeapon (t6zm 004f2d20; t6mp 00435160) =====
    // partBits cleared; the DObj freed and made again from the weapon's worldModel[0] (bone name tag_weapon_right) with
    // BG_AddWorldModelWeaponAttachments' models on tag_weapon; the index is the record's model, kept by
    // CG_PreProcess_GetDObj while it is that base model; then each of the variant's hideTags (at most 32, to the first
    // empty one) that DObjGetBoneIndex finds hides its bone.
    void SwitchZombieBoxWeapon(int number, ZombieBoxWeapon record)
    {
        var (entity, cent) = BoxWeaponEntity(number, 0x004f2d20);
        entity.Image.AsSpan(GL.entityState_s.partBits, 20).Clear();                             // 004f2d3f..004f2d55
        BinaryPrimitives.WriteInt16LittleEndian(entity.Image.AsSpan(GL.entityState_s.index), unchecked((short)record.ModelIndex));
        entity.Touch();
        FreeClientEntityDObj(number, cent);                                                     // 004f2d6e CG_SafeDObjFree
        var memory = game.Database.Memory;
        var defs = game.WeaponDefs;
        uint worldModels = defs.Def(record.Weapon).worldModel;
        uint worldModel = worldModels == 0 ? 0 : memory.U32(worldModels);
        var composed = new List<T6ClientModelScene.Model>();
        if (worldModel != 0)
        {
            composed.Add(new(worldModel));                                                      // DObjModel_s[0]: its bone name has no parent model
            var specs = new List<T6DObjModelSpec>();
            T6BgWorldModelAttachments.Add(defs, memory, record.Weapon, specs, "tag_weapon", 0, false);   // 004f2dca (006bd600)
            foreach (var spec in specs) composed.Add(new(spec.Model, spec.BoneName, spec.Trans, spec.Rot));
        }
        // Com_ClientDObjCreate (004f2de5) of that list; cg.pEntityLastXModel takes worldModel[0] (004f2e11).
        cent.ComposedModels = composed.Count == 0 ? null : composed.ToArray();
        PreProcessClientEntityDObj(number, entity, cent, record.ModelIndex);                   // 004f2e47
        if (!cent.HasDObj) return;
        // BG_GetHideTags (008766a0 / t6zm 004d85f0), by DObjGetBoneIndex over the DObj's models in order (004f2e60..004f2eb1).
        ushort[] hideTags = T6BgWeaponsAttach.GetHideTags((T6ZoneWeaponDefs)defs, record.Weapon);
        var models = cent.ComposedModels?.Select(model => model.Header).ToArray() ?? [ReceivedModel(record.ModelIndex)];
        Span<uint> bits = stackalloc uint[5];
        foreach (ushort tag in hideTags)
        {
            if (tag == 0) break;
            string tagName = game.Database.ScriptString(tag);
            int flat = 0, found = -1;
            foreach (uint model in models)
            {
                int bones = memory.U8(model + L.XModel.numBones);
                uint names = memory.U32(model + L.XModel.field5_0x8);
                for (int bone = 0; bone < bones && found < 0; ++bone)
                {
                    ushort boneName = memory.U16(names + (uint)bone * 2);
                    if (boneName != 0 && string.Equals(game.Database.ScriptString(boneName), tagName, StringComparison.Ordinal))
                        found = flat + bone;
                }
                if (found >= 0) break;
                flat += bones;
            }
            if (found < 0) continue;
            if (found >= 160) throw new GscTrapException(0x004f2e8e, "Box weapon hide tag bone exceeds the five partBits words.");
            bits[found >> 5] |= 0x80000000u >> (found & 31);
        }
        // DObjSetHidePartBits (004e1a00) and FX_MarkEntUpdateHidePartBits (00639620) take the entity's partBits.
        for (int word = 0; word < 5; ++word)
            BinaryPrimitives.WriteUInt32LittleEndian(entity.Image.AsSpan(GL.entityState_s.partBits + word * 4), bits[word]);
        entity.Touch();
    }

    // CG_PreProcess_GetDObj (t6zm 0063cab0) of a client script entity with an explicit game model: a DObj of another base
    // model (or another composition's) is freed and made from that model; none without a registered model.
    void PreProcessClientEntityDObj(int number, Entity entity, ClientCent cent, int index)
    {
        if ((uint)index >= 0x200) throw new GscTrapException(0x0063cab0, $"Client entity {number}: model index {index} is outside cgs.gameModels.");
        bool exists = engine.gameState.Get(0x436 + index).Length != 0;
        if (cent.ComposedModels is { } composed && (!exists || composed[0].Header != ReceivedModel(index)))
            FreeClientEntityDObj(number, cent);
        cent.HasDObj = exists;
    }

    // The model list of a client script entity's DObj (T6ClientScriptEntityModels.cs / T6ClientScriptWorld.ModelScene.cs).
    internal T6ClientModelScene.Model[]? ComposedClientEntityModels(int number) => FindClientCent(number)?.ComposedModels;
    internal uint ClientDestructibleModelHeader(int number) => FindClientCent(number)?.DestructibleModel ?? 0;

    /// <summary>DIAGNOSTIC: the client zbarriers this owner holds and their pieces ("number: piece=entity state/logic/anim").</summary>
    internal IEnumerable<string> ZBarrierSummary() => zbarriers.Select(pair => $"{pair.Key}: " + string.Join(' ',
        pair.Value.Pieces.Select((piece, board) => (piece, board)).Where(item => item.piece.Piece != 0).Select(item =>
            $"{item.board}={item.piece.Piece} s{item.piece.State}/{item.piece.StateLogic}/a{item.piece.CurAnim} t{PieceAnimTime(pair.Value.NextU, item.board)}")));
}
