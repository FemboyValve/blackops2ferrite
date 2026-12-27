using System.Buffers.Binary;
using System.Numerics;
using System.Text;
using T6.Content;
using T6.Content.Gsc;
using T6.Content.Loader;
using T6.Content.LuiCod;

namespace T6.Game;

// The client script entities: the cg_entities slots 0x400..0x6ff the client owns (cg_fakeEntitiesInuseBitArray,
// T6ClientFakeEntities). CG_Spawn (t6mp body 0049ff20) hands one to a script `spawn` or to a client-only entity of the
// map's entity string (CG_SpawnEntitiesFromString 004a18d0 / CG_CallSpawn 004a0f60); CG_ProcessFakeEntity (00437410)
// runs every in-use one each frame from CG_AddPacketEntities; `delete` marks one and CG_TransitionSnapshot frees it
// through CG_Free (004a0030), which is also what `forcedelete`, deletefakeent and CG_ShutdownFakeEntities call.
//
// The centity members these entities use beyond their entityState image live in ClientCent: the flag words
// (field 0x378), the classname string, the trigger volume a client trigger spawns with, and (in the sibling files) the
// script mover, the link and the model state. The script-thread bit 0x800 stays with T6ClientEntityScriptThreads.
internal sealed partial class T6ClientScriptWorld
{
    internal sealed partial class ClientCent
    {
        // flags378 word 0: 0x2 valid, 0x40000 trigger, 0x80000 radius trigger, 0x100000 box trigger, 0x200000 trigger
        // "wait <= 0" / once, 0x40000000 moving, 0x80000000 rotating. Word 1: 0x1 pending free (CScrCmd_Delete).
        internal uint Flags, Flags1;
        internal ushort Classname;          // centity +0x364, a script string the entity owns
        internal ClientTrigger? Trigger;
        internal uint DestructibleDef;      // centity->destructible->ddef (CG_DestructibleClientOnlyCreate 0072a5b0)
        internal uint DestructibleModel;    // centity->destructible->ddef->model
    }

    // The pose union of a client trigger: mins at +8, maxs at +0x14 (CG_SetTriggerBrushModel 004a0890 from the brush
    // model, CG_SP_trigger_radius / _box from their keys) and the word at +0, which CG_InitSentientTrigger (004a09c0)
    // leaves as the sentient flags. Recorded as spawned; the client trigger touch pass is not part of this owner.
    internal sealed record ClientTrigger(Vector3 Mins, Vector3 Maxs, uint SentientFlags);

    readonly Dictionary<int, ClientCent> clientCents = [];   // by fake entity slot
    internal int FakeEntitiesFromMap { get; private set; }   // cg_fakeEntitiesInuseCountFromMap
    // The volumes CG_CallSpawn records (occlusion_override, info_volume "gravity", undertow_volume): spawned data only.
    internal readonly List<(Vector3 Mins, Vector3 Maxs)> OcclusionOverrides = [];
    internal readonly List<(string Name, Vector3 Mins, Vector3 Maxs, bool Airlock)> ZeroGravityVolumes = [];
    internal readonly List<(int Model, Vector3 Origin, Vector3 Direction, float Force)> UndertowVolumes = [];

    internal ClientCent? FindClientCent(int number) =>
        clientCents.TryGetValue(number - T6ClientFakeEntities.FirstEntity, out var cent) &&
        FakeEntities.FindEntity(number) != null ? cent : null;

    // The centity state of an in-use fake entity. A slot spawnfakeent took (CScr_GetFakeEntity 00475dc0) has flags 2.
    internal ClientCent RequireClientCent(int number)
    {
        int slot = number - T6ClientFakeEntities.FirstEntity;
        if (FakeEntities.FindEntity(number) == null)
            throw new GscTrapException(0x0049ff20, $"Client entity {number} is not an in-use client script entity.");
        if (!clientCents.TryGetValue(slot, out var cent))
        {
            clientCents[slot] = cent = new(entityRevision) { Flags = 2 };
            NoteCGameEntityTables();
        }
        return cent;
    }

    // ===== CG_Spawn (0049ff20) =====
    internal Entity SpawnClientEntity()
    {
        RequireGameplayPhase();
        int slot = FakeEntities.Allocate();
        if (slot < 0) GscSys.Com_Error(GscSys.ERR_DROP, "\u0015CG_Spawn: no free fake entities");
        var entity = FakeEntities.FindEntity(slot + T6ClientFakeEntities.FirstEntity)!;
        clientCents[slot] = new(entityRevision) { Flags = 2 };
        BinaryPrimitives.WriteUInt16LittleEndian(entity.Image.AsSpan(GL.entityState_s.lerp + GL.LerpEntityState.useCount), 1);
        entity.Image[GL.entityState_s.clientNum] = 0;
        entity.Touch();
        NoteCGameEntityTables();
        return entity;
    }

    // ===== CG_InitScriptMover (004a07c0) =====
    internal void InitClientScriptMover(Entity entity)
    {
        var image = entity.Image.AsSpan();
        int lerp = GL.entityState_s.lerp;
        BinaryPrimitives.WriteUInt32LittleEndian(image[(lerp + GL.LerpEntityState.eFlags)..],
            BinaryPrimitives.ReadUInt32LittleEndian(image[(lerp + GL.LerpEntityState.eFlags)..]) | 0x10);
        BinaryPrimitives.WriteUInt16LittleEndian(image[GL.entityState_s.eType..], 6);
        WriteVector(image, lerp + GL.LerpEntityState.pos + GL.trajectory_t.trBase, entity.Origin);
        image[lerp + GL.LerpEntityState.pos + GL.trajectory_t.trType] = 0;
        WriteVector(image, lerp + GL.LerpEntityState.apos + GL.trajectory_t.trBase, entity.Angles);
        image[lerp + GL.LerpEntityState.apos + GL.trajectory_t.trType] = 0;
        // lerp.u (0x20 bytes) zeroed, then scriptMover.attachedEntNum (+0x12) = 0x3ff and the int at +0x14
        // (scriptMover.attachedEntTime; the store goes through the turret view's `overheating`) = -1.
        image.Slice(lerp + GL.LerpEntityState.u, 0x20).Clear();
        BinaryPrimitives.WriteInt16LittleEndian(image[(lerp + GL.LerpEntityState.u + 0x12)..], 0x3ff);
        BinaryPrimitives.WriteInt32LittleEndian(image[(lerp + GL.LerpEntityState.u + 0x14)..], -1);
        // The prevState trajectory bases it also writes have no reader on a client entity: CG_InterpolateEntityAngles
        // and CG_InterpolateEntityPosition evaluate nextState for entities 0x400 and up.
        entity.Touch();
    }

    // ===== CG_DestructibleClientOnlyCreate (0072a5b0) =====
    // Client-only destructibles (ddef->clientOnly != 0) live in the fake entity pool as eType 6 script movers with
    // eFlags |= 0x20000 and their DObj built directly from ddef->model.
    void InitClientOnlyDestructible(Entity entity, uint ddef)
    {
        int number = Number(entity);
        var cent = RequireClientCent(number);
        uint model = game.Database.Memory.U32(ddef + L.DestructibleDef.model);
        cent.DestructibleDef = ddef;
        cent.DestructibleModel = model;

        var image = entity.Image.AsSpan();
        int lerp = GL.entityState_s.lerp;
        BinaryPrimitives.WriteUInt16LittleEndian(image[GL.entityState_s.eType..], 6);
        WriteVector(image, lerp + GL.LerpEntityState.pos + GL.trajectory_t.trBase, entity.Origin);
        image[lerp + GL.LerpEntityState.pos + GL.trajectory_t.trType] = 0;
        WriteVector(image, lerp + GL.LerpEntityState.apos + GL.trajectory_t.trBase, entity.Angles);
        image[lerp + GL.LerpEntityState.apos + GL.trajectory_t.trType] = 0;
        BinaryPrimitives.WriteUInt32LittleEndian(image[(lerp + GL.LerpEntityState.eFlags)..],
            BinaryPrimitives.ReadUInt32LittleEndian(image[(lerp + GL.LerpEntityState.eFlags)..]) | 0x20000);
        image.Slice(lerp + GL.LerpEntityState.u, 0x20).Clear();
        BinaryPrimitives.WriteInt16LittleEndian(image[(lerp + GL.LerpEntityState.u + 0x12)..], 0x3ff);
        BinaryPrimitives.WriteInt32LittleEndian(image[(lerp + GL.LerpEntityState.u + 0x14)..], -1);
        entity.Touch();

        cent.HasDObj = model != 0;
        cent.ComposedModels = model != 0 ? [new T6ClientModelScene.Model(model)] : null;
    }

    // CG_UpdateFakeEntityLink (T6ClientScriptLinks.cs), CG_PumpEntityLoopSound (T6ClientEntityLoopSounds.cs) and the
    // script mover case of CG_ProcessFakeEntity (T6ClientScriptMovers.cs).
    partial void UpdateClientEntityLink(int number, Entity entity, ClientCent cent);
    partial void PumpClientEntityLoopSound(int number, Entity entity, ClientCent cent);
    partial void ProcessClientScriptMover(T6ClientScriptRuntime runtime, int number, Entity entity, ClientCent cent);

    void ClearEntityScriptThread(int number)
    {
        if (centScripts.TryGetValue(number, out var cent)) cent.Thread = false;
    }

    // CG_EntityNeedsScriptThread (00411560), then entityspawned(localClientNum) on the entity.
    void StartEntitySpawnedThread(T6ClientScriptRuntime runtime, int number)
    {
        var cent = Cent(number);
        if (cent.Thread || !LoadScriptsEnabled(runtime.Instance)) return;
        cent.Thread = true;
        using (T6Profile.Scope(T6ProfileScopes.CscScriptentsCallbacks))
        {
            GscVm.Scr_AddInt(runtime.Instance, 0);
            runtime.ExecuteEntityCallback("entityspawned", number, 1);
        }
    }

    // CG_LoadScripts (004114f0): g_loadScripts (see T6ClientScriptRuntime.LoadScriptAndLabel). Asked once per entity per
    // frame, so the name is the UTF-8 literal the span overload of Dvar_FindVar takes: no per-call byte[] for the lookup.
    static bool LoadScriptsEnabled(GscInstance instance) =>
        Dvars.Dvar_GetBool(instance.host!.Dvars.Dvar_FindVar("g_loadScripts"u8));

    static int Number(Entity entity) => BinaryPrimitives.ReadInt32LittleEndian(entity.Image.AsSpan(GL.entityState_s.number));
    static void WriteVector(Span<byte> image, int offset, Vector3 value)
    {
        BitConverter.TryWriteBytes(image[offset..], value.X);
        BitConverter.TryWriteBytes(image[(offset + 4)..], value.Y);
        BitConverter.TryWriteBytes(image[(offset + 8)..], value.Z);
    }

    // ===== CG_Free (004a0030) =====
    // CG_ShutdownEntity(cent, true) (the entityshutdown notify, the callback of an entity that had its thread,
    // CScr_FreeFields and Scr_FreeEntityNum), CG_SafeDObjFree, the in-use bit, the centity zeroed. Retail runs the script
    // half on a slot that is not in use too (a zeroed centity of type 0).
    internal void FreeClientEntity(int number)
    {
        RequireGameplayPhase();
        int slot = number - T6ClientFakeEntities.FirstEntity;
        if ((uint)slot >= T6ClientFakeEntities.Capacity)
            throw new GscTrapException(0x004a0030, $"CG_Free({number}) is outside the client script entity range.");
        var entity = FakeEntities.FindEntity(number);
        int type = entity == null ? 0 : BinaryPrimitives.ReadUInt16LittleEndian(entity.Image.AsSpan(GL.entityState_s.eType));
        if (type == 0x14) throw new GscTrapException(0x004a0030, "CG_Free of a zbarrier needs the zbarrier piece owner.");
        ShutdownEntityScript(number, type);
        if (entity == null) return;
        ReleaseClientEntityStrings(number, entity);
        clientCents.Remove(slot);
        FakeEntities.Delete(slot);
        NoteCGameEntityTables();
    }

    // CScr_FreeFields (004a02e0): the script-string spawn fields of the centity, classname and targetname.
    void ReleaseClientEntityStrings(int number, Entity entity)
    {
        if (clientCents.TryGetValue(number - T6ClientFakeEntities.FirstEntity, out var cent) && cent.Classname != 0)
        { game.sl.SL_RemoveRefToString(cent.Classname); cent.Classname = 0; }
        if (entity.OwnedTargetName != 0)
        {
            game.sl.SL_RemoveRefToString(entity.OwnedTargetName);
            entity.OwnedTargetName = 0;
            BinaryPrimitives.WriteUInt16LittleEndian(entity.Image.AsSpan(GL.entityState_s.targetname), 0);
            entity.Touch();
        }
    }

    // ===== CG_ShutdownFakeEntities (004a01c0) =====
    internal void ShutdownClientEntities()
    {
        RequireGameplayPhase();
        for (int slot = FakeEntities.NextInUse(0); slot >= 0; slot = FakeEntities.NextInUse(slot + 1))
            FreeClientEntity(slot + T6ClientFakeEntities.FirstEntity);
        clientCents.Clear();
        NoteCGameEntityTables();
        FakeEntitiesFromMap = 0;
    }

    // Level retirement: the strings and the state, without the script half (the VM is being torn down by its owner).
    void ClearClientEntities()
    {
        for (int slot = FakeEntities.NextInUse(0); slot >= 0; slot = FakeEntities.NextInUse(slot + 1))
            ReleaseClientEntityStrings(slot + T6ClientFakeEntities.FirstEntity, FakeEntities.FindEntity(slot + T6ClientFakeEntities.FirstEntity)!);
        clientCents.Clear();
        NoteCGameEntityTables();
        ClearClientTriggers();
        FakeEntitiesFromMap = 0;
        OcclusionOverrides.Clear(); ZeroGravityVolumes.Clear(); UndertowVolumes.Clear();
    }

    // ===== CScrCmd_Delete (t6mp 007c28e0, body 00482c00) =====
    // The death and entityshutdown notifies, the script-thread bit cleared without the shutdown callback, the script
    // entity freed, and bit 1 of the second flag word: CG_TransitionSnapshot frees the slot. On a packet entity
    // (retail checks neither the class nor the range) that bit has no reader.
    internal void DeleteEntity(GscInstance instance, int number)
    {
        RequireGameplayPhase();
        GscVm.CScr_NotifyNum(instance, 0, number, 0, instance.scr_const!["death"], 0);
        GscVm.CScr_NotifyNum(instance, 0, number, 0, instance.scr_const!["entityshutdown"], 0);
        ClearEntityScriptThread(number);
        if (instance.gScrClassMap[0].entArrayId != 0)
        {
            if (number >= T6ClientFakeEntities.FirstEntity && FakeEntities.FindEntity(number) is { } entity)
                ReleaseClientEntityStrings(number, entity);
            GscVariable.Scr_FreeEntityNum(instance, number, 0);
        }
        if (FindClientCent(number) is { } cent) cent.Flags1 |= 1;
    }

    // ===== CScrCmd_ForceDelete (t6mp 007c2a10, body 00482d20) =====
    internal void ForceDeleteEntity(GscInstance instance, int number)
    {
        RequireGameplayPhase();
        GscVm.CScr_NotifyNum(instance, 0, number, 0, instance.scr_const!["death"], 0);
        GscVm.CScr_NotifyNum(instance, 0, number, 0, instance.scr_const!["entityshutdown"], 0);
        ClearEntityScriptThread(number);
        FreeClientEntity(number);
    }

    // ===== CG_TransitionSnapshot (0049a210): the in-use fake entities, ascending; a pending one is freed =====
    // (a primary light's prevState takes its nextState there too: the light owner's.)
    void TransitionClientEntities()
    {
        for (int slot = FakeEntities.NextInUse(0); slot >= 0; slot = FakeEntities.NextInUse(slot + 1))
            if (clientCents.TryGetValue(slot, out var cent) && (cent.Flags1 & 1) != 0)
                FreeClientEntity(slot + T6ClientFakeEntities.FirstEntity);
        TransitionPrimaryLights();
    }

    // ===== CG_AddPacketEntities (00437ad0): CG_ProcessEntity (0043afb0) for packet primary lights, then
    // CG_ProcessFakeEntity (00437410) per in-use fake entity, ascending =====
    // After the client-field callbacks of the frame.
    public void ProcessClientScriptEntities(T6ClientScriptRuntime runtime)
    {
        RequireGameplayPhase();
        if (snapshot == null) return;
        ProcessPacketPrimaryLights();
        // Only the in-use slots (cg_fakeEntitiesInuseBitArray), ascending, read live: a slot a callback frees ahead of the
        // cursor is skipped and one it takes ahead of it is visited, as the test of every slot of the range would.
        for (int slot = FakeEntities.NextInUse(0); slot >= 0; slot = FakeEntities.NextInUse(slot + 1))
        {
            int number = slot + T6ClientFakeEntities.FirstEntity;
            if (FakeEntities.FindEntity(number) is not { } entity) continue;
            var cent = RequireClientCent(number);
            UpdateClientEntityLink(number, entity, cent);
            PumpClientEntityLoopSound(number, entity, cent);
            int type = BinaryPrimitives.ReadUInt16LittleEndian(entity.Image.AsSpan(GL.entityState_s.eType));
            switch (type)
            {
                case 0:
                    // A trigger is linked into the client collision world once (T6ClientTriggers.cs). CG_General: a
                    // fake entity of type 0 has no model (its index is never set).
                    if ((cent.Flags & 0x40000) != 0) LinkClientTrigger(number, entity, cent);
                    break;
                case 6:
                    using (T6Profile.Scope(T6ProfileScopes.CscScriptentsMovers))
                    {
                        ProcessClientScriptMover(runtime, number, entity, cent);
                        // CG_ScriptMover (00435b80): the DObj of the mover (a notify above may have freed the entity).
                        if (FakeEntities.FindEntity(number) == entity) RefreshClientScriptMoverDObj(number, entity, cent);
                    }
                    break;
                case 8: case 9: break;   // CG_Fx / CG_LoopFx: T6ClientScriptFx.Frame
                case 10: ProcessClientPrimaryLight(number, entity, cent); break;   // T6ClientScriptLights.cs
            }
            // The script tail: CG_EntityNeedsScriptThread, then entityspawned(localClientNum).
            if (FakeEntities.FindEntity(number) != null)
                StartEntitySpawnedThread(runtime, number);
        }
    }

    // ===== CScr_Spawn (t6mp 007c0480, body 0047d450) =====
    // (localClientNum, origin [, classname]): script_model and script_origin become script movers.
    internal void SpawnFromScript(GscInstance instance)
    {
        RequireGameplayPhase();
        if (!T6ClientEntityQueryBuiltins.LocalClient(instance)) return;
        Span<float> origin = stackalloc float[3];
        GscVm.Scr_GetVector(instance, 1, origin);
        var entity = SpawnClientEntity();
        entity.Origin = new(origin[0], origin[1], origin[2]);
        if (instance.gScrVmPub.outparamcount > 2)
        {
            string classname = Encoding.Latin1.GetString(instance.sl.SL_ConvertToString(GscVm.Scr_GetConstString(instance, 2))).TrimEnd('\0');
            if (classname.Equals("script_model", StringComparison.OrdinalIgnoreCase) ||
                classname.Equals("script_origin", StringComparison.OrdinalIgnoreCase))
                InitClientScriptMover(entity);
        }
        GscVm.Scr_AddObject(instance, GscVariable.Scr_GetEntityId(instance, Number(entity), 0, 0));
    }

    // ===== CG_GetModelIndex (004a0290): the registered game model of that name, -1 without one =====
    internal int ClientModelIndex(string name)
    {
        for (int index = 0; index < 0x200; ++index)
        {
            string model = Encoding.Latin1.GetString(engine.gameState.Get(0x436 + index));
            if (model.Length != 0 && model.Equals(name, StringComparison.OrdinalIgnoreCase)) return index;
        }
        return -1;
    }

    // ===== CG_SpawnEntitiesFromString (004a18d0) / CG_CallSpawn (004a0f60) =====
    // Called once the structs are loaded, after CG_ShutdownFakeEntities; the count it leaves is
    // cg_fakeEntitiesInuseCountFromMap.
    public void SpawnClientEntitiesFromMap(T6ClientScriptRuntime runtime)
    {
        RequireGameplayPhase();
        ShutdownClientEntities();
        OcclusionOverrides.Clear(); ZeroGravityVolumes.Clear(); UndertowVolumes.Clear();
        bool first = true;
        foreach (var fields in T6ClientScriptStructs.ReadEntities(game.CM_ClientEntityStrings()))
        {
            // The first G_ParseSpawnVars result (the worldspawn) is parsed and dropped before the loop.
            if (first) { first = false; continue; }
            CallSpawn(runtime.Instance, fields);
        }
        FakeEntitiesFromMap = FakeEntities.Count;
    }

    static string? SpawnString(IReadOnlyList<KeyValuePair<string, string>> fields, string key)
    {
        // G_SpawnString: the first spawn var whose key matches exactly.
        foreach (var field in fields)
            if (field.Key == key) return field.Value;
        return null;
    }

    void CallSpawn(GscInstance instance, IReadOnlyList<KeyValuePair<string, string>> fields)
    {
        string classname = SpawnString(fields, "classname") ?? "";
        int spawnflags = CRuntime.Atoi(Encoding.Latin1.GetBytes(SpawnString(fields, "spawnflags") ?? ""));
        bool clientFlag = (spawnflags & 2) != 0;
        if (classname is "script_model" or "script_origin" or "script_brushmodel")
        {
            string? definition = SpawnString(fields, "destructibledef");
            if (definition == null)
            {
                string? clientside = SpawnString(fields, "clientside");
                if (clientFlag || (clientside != null && CRuntime.Atof(Encoding.Latin1.GetBytes(clientside)) == 1.0))
                {
                    var entity = SpawnClientEntity();
                    ParseClientEntityFields(instance, entity, fields, false);
                    InitClientScriptMover(entity);
                    return;
                }
            }
            else
            {
                uint header = game.Database.Find(XAssetType.DestructibleDef, definition)?.Header ?? 0;
                if (header != 0 && game.Database.Memory.I32(header + L.DestructibleDef.clientOnly) != 0)
                {
                    var entity = SpawnClientEntity();
                    ParseClientEntityFields(instance, entity, fields, true);
                    InitClientOnlyDestructible(entity, header);
                    return;
                }
            }
        }
        if ((spawnflags & 0x880) != 0)
        {
            switch (classname)
            {
                case "trigger_multiple":
                {
                    var entity = SpawnClientEntity();
                    ParseClientEntityFields(instance, entity, fields, false);
                    var cent = RequireClientCent(Number(entity));
                    // CG_SP_trigger_multiple (004a0a20).
                    TriggerWait(cent, fields);
                    InitClientTrigger(entity, cent, spawnflags, null);
                    cent.Flags |= 0x40000;
                    return;
                }
                case "trigger_radius":
                {
                    var entity = SpawnClientEntity();
                    ParseClientEntityFields(instance, entity, fields, false);
                    var cent = RequireClientCent(Number(entity));
                    // CG_SP_trigger_radius (004a0aa0).
                    string? radius = SpawnString(fields, "radius"), height = SpawnString(fields, "height");
                    if (radius == null) GscSys.Com_Error(GscSys.ERR_DROP, $"radius not specified for trigger_radius at ({G(entity.Origin.X)} {G(entity.Origin.Y)} {G(entity.Origin.Z)})");
                    if (height == null) GscSys.Com_Error(GscSys.ERR_DROP, $"height not specified for trigger_radius at ({G(entity.Origin.X)} {G(entity.Origin.Y)} {G(entity.Origin.Z)})");
                    float r = (float)CRuntime.Atof(Encoding.Latin1.GetBytes(radius!)), h = (float)CRuntime.Atof(Encoding.Latin1.GetBytes(height!));
                    InitClientTrigger(entity, cent, spawnflags, trigger => trigger with { Mins = new(-r, -r, 0), Maxs = new(r, r, h) });
                    TriggerWait(cent, fields);
                    cent.Flags = cent.Flags & 0xffefffff | 0xc0000;
                    return;
                }
                case "trigger_box":
                {
                    var entity = SpawnClientEntity();
                    ParseClientEntityFields(instance, entity, fields, false);
                    var cent = RequireClientCent(Number(entity));
                    // CG_SP_trigger_box (004a0d20): half extents, the mins their negation.
                    float[] size = new float[3];
                    string[] keys = ["width", "length", "height"];
                    for (int axis = 0; axis < 3; ++axis)
                    {
                        string? value = SpawnString(fields, keys[axis]);
                        if (value == null) GscSys.Com_Error(GscSys.ERR_DROP, $"{keys[axis]} not specified for trigger_box at ({G(entity.Origin.X)} {G(entity.Origin.Y)} {G(entity.Origin.Z)})");
                        size[axis] = (float)CRuntime.Atof(Encoding.Latin1.GetBytes(value!)) * 0.5f;
                    }
                    Vector3 half = new(size[0], size[1], size[2]);
                    InitClientTrigger(entity, cent, spawnflags, trigger => trigger with { Mins = -half, Maxs = half });
                    TriggerWait(cent, fields);
                    cent.Flags = cent.Flags & 0xfff7ffff | 0x140000;
                    return;
                }
                case "trigger_once":
                {
                    var entity = SpawnClientEntity();
                    ParseClientEntityFields(instance, entity, fields, false);
                    var cent = RequireClientCent(Number(entity));
                    InitClientTrigger(entity, cent, spawnflags | 0x40, null);
                    cent.Flags |= 0x40000;
                    return;
                }
            }
        }
        // heli_height_lock is spawned here only without a running server (with one, G_SpawnEntitiesFromString owns it).
        // G_SpawnHeliHeightLock (t6mp 00504620) fills the height-lock patch table helicopter flight reads; no
        // helicopter owner keeps that table in the port (the server's spawn reports the same omission), so the entity
        // is reported and its patch dropped.
        if (!instance.host!.com_sv_running && classname == "heli_height_lock")
        {
            instance.host.Com_PrintMessage(0, "T6 cgame: G_SpawnHeliHeightLock (t6mp 00504620) is not ported: " +
                "the height-lock patch table is read by helicopter flight only\n", 0);
            return;
        }
        if (OcclusionOverrides.Count < 0x20 && classname == "occlusion_override")
        {
            Vector3 origin = ScanVector(SpawnString(fields, "origin"));
            var (mins, maxs) = BrushModelBounds(BrushModel(SpawnString(fields, "model")));
            OcclusionOverrides.Add((mins + origin, maxs + origin));
        }
        if (ZeroGravityVolumes.Count < 0x20 && classname == "info_volume")
        {
            string? model = SpawnString(fields, "model"), name = SpawnString(fields, "targetname"), script = SpawnString(fields, "script_string");
            if (model != null && name != null && script != null && script.Contains("gravity", StringComparison.Ordinal))
            {
                Vector3 origin = ScanVector(SpawnString(fields, "origin"));
                var (mins, maxs) = BrushModelBounds(BrushModel(model));
                ZeroGravityVolumes.Add((name, mins + origin, maxs + origin, name.Contains("airlock", StringComparison.Ordinal)));
            }
        }
        if (classname == "undertow_volume" && UndertowVolumes.Count < 0x20)
        {
            Vector3 origin = ScanVector(SpawnString(fields, "origin"));
            Vector3 force = new(0, 0, -200);
            if (SpawnString(fields, "force") is { Length: > 0 } text)
            {
                float[] scanned = [force.X, force.Y, force.Z];
                CRuntime.ScanFloats(Encoding.Latin1.GetBytes(text), scanned, false);
                force = new(scanned[0], scanned[1], scanned[2]);
            }
            float length = MathF.Sqrt(force.Y * force.Y + force.X * force.X + force.Z * force.Z);
            float scale = 1f / length;
            UndertowVolumes.Add((BrushModel(SpawnString(fields, "model")), origin, new(force.X * scale, force.Y * scale, force.Z * scale), length));
        }
    }

    static string G(float value) => ((double)value).ToString("G6", System.Globalization.CultureInfo.InvariantCulture);
    static int BrushModel(string? model) =>
        model == null ? throw new GscTrapException(0x004a0f60, "A client volume without a model key (retail reads NULL + 1).")
            : CRuntime.Atoi(Encoding.Latin1.GetBytes(model.Length > 0 ? model[1..] : "")) & 0xffff;
    static Vector3 ScanVector(string? text)
    {
        float[] value = new float[3];
        if (text == null) throw new GscTrapException(0x004a0f60, "A client volume without an origin key (retail scans NULL).");
        CRuntime.ScanFloats(Encoding.Latin1.GetBytes(text), value, false);
        return new(value[0], value[1], value[2]);
    }

    // "wait" <= 0 on a trigger: bit 0x200000.
    static void TriggerWait(ClientCent cent, IReadOnlyList<KeyValuePair<string, string>> fields)
    {
        if (SpawnString(fields, "wait") is { } wait && (float)CRuntime.Atof(Encoding.Latin1.GetBytes(wait)) <= 0f)
            cent.Flags |= 0x200000;
    }

    // ===== CG_InitTrigger (004a0940): CG_SetTriggerBrushModel (004a0890), eFlags |= 0x21, then the caller's shape and
    // CG_InitSentientTrigger (004a09c0) =====
    void InitClientTrigger(Entity entity, ClientCent cent, int spawnflags, Func<ClientTrigger, ClientTrigger>? shape)
    {
        int model = BinaryPrimitives.ReadInt16LittleEndian(entity.Image.AsSpan(GL.entityState_s.index)) & 0xffff;
        var (mins, maxs) = BrushModelBounds(model);
        BinaryPrimitives.WriteInt32LittleEndian(entity.Image.AsSpan(GL.entityState_s.solid), 0xffffff);
        int flagsAt = GL.entityState_s.lerp + GL.LerpEntityState.eFlags;
        BinaryPrimitives.WriteUInt32LittleEndian(entity.Image.AsSpan(flagsAt),
            BinaryPrimitives.ReadUInt32LittleEndian(entity.Image.AsSpan(flagsAt)) | 0x21);
        entity.Touch();
        // The word at +0 of the pose union: CG_SetTriggerBrushModel stores the model's contents, CG_InitTrigger
        // overwrites it with 0x405c0008 and CG_InitSentientTrigger with the sentient flags below.
        var trigger = new ClientTrigger(mins, maxs, 0);
        if (shape != null) trigger = shape(trigger);
        uint sentient = 0;
        if ((spawnflags & 8) == 0) sentient = 0x40000000;
        if ((spawnflags & 1) != 0) sentient |= 0x40000;
        if ((spawnflags & 2) != 0) sentient |= 0x80000;
        if ((spawnflags & 4) != 0) sentient |= 0x100000;
        if ((spawnflags & 0x10) != 0) sentient |= 8;
        if ((spawnflags & 0x40) != 0) cent.Flags |= 0x200000;
        cent.Trigger = trigger with { SentientFlags = sentient };
    }

    // CM_ModelBounds / CM_ClipHandleToModel: cm.cmodels[model], the world model (0) for a handle past numSubModels.
    (Vector3 Mins, Vector3 Maxs) BrushModelBounds(int model)
    {
        var memory = game.Database.Memory;
        var zone = game.Database.LevelZone ?? throw new GscTrapException(0x004a0890, "client brush model: no level zone");
        uint clipMap = zone.OfType(XAssetType.ClipMapPvs).Concat(zone.OfType(XAssetType.ClipMap)).First().Header;
        uint count = memory.U32(clipMap + L.clipMap_t.numSubModels);
        uint cmodel = memory.U32(clipMap + L.clipMap_t.cmodels) + ((uint)model < count ? (uint)model : 0) * (uint)L.cmodel_t.Size;
        Vector3 Read(uint at) => new(memory.F32(at), memory.F32(at + 4), memory.F32(at + 8));
        return (Read(cmodel + L.cmodel_t.mins), Read(cmodel + L.cmodel_t.maxs));
    }

    // ===== CG_ParseEntityFields (004a0370) over client_spawn_fields (classname, origin, angles, model, targetname) =====
    // A key outside the table is a radiant script field of the entity object (CG_SetEntityScriptVariableInternal
    // 0048b840); keys compare without case.
    void ParseClientEntityFields(GscInstance instance, Entity entity, IReadOnlyList<KeyValuePair<string, string>> fields, bool destructible)
    {
        int number = Number(entity);
        var cent = RequireClientCent(number);
        foreach (var (key, value) in fields)
        {
            byte[] bytes = Encoding.Latin1.GetBytes(value);
            if (key.Equals("classname", StringComparison.OrdinalIgnoreCase))
            {
                if (cent.Classname != 0) game.sl.SL_RemoveRefToString(cent.Classname);
                cent.Classname = checked((ushort)instance.sl.SL_GetString([.. bytes, 0], 0, 6));
            }
            else if (key.Equals("origin", StringComparison.OrdinalIgnoreCase))
            {
                float[] vector = new float[3];
                CRuntime.ScanFloats(bytes, vector, false);
                entity.Origin = new(vector[0], vector[1], vector[2]);
            }
            else if (key.Equals("angles", StringComparison.OrdinalIgnoreCase))
            {
                float[] vector = new float[3];
                CRuntime.ScanFloats(bytes, vector, false);
                entity.Angles = new(vector[0], vector[1], vector[2]);
            }
            else if (key.Equals("model", StringComparison.OrdinalIgnoreCase))
            {
                if (destructible) continue;
                int index;
                if (value.StartsWith('*')) index = CRuntime.Atoi(bytes.AsSpan(1).ToArray());
                else { index = ClientModelIndex(value); cent.Flags |= 2; }
                BinaryPrimitives.WriteInt16LittleEndian(entity.Image.AsSpan(GL.entityState_s.index), unchecked((short)index));
                entity.Touch();
            }
            else if (key.Equals("targetname", StringComparison.OrdinalIgnoreCase))
            {
                if (entity.OwnedTargetName != 0) game.sl.SL_RemoveRefToString(entity.OwnedTargetName);
                ushort name = checked((ushort)instance.sl.SL_GetString([.. bytes, 0], 0, 6));
                entity.OwnedTargetName = name;
                BinaryPrimitives.WriteUInt16LittleEndian(entity.Image.AsSpan(GL.entityState_s.targetname), name);
                entity.Touch();
            }
            else
            {
                uint field = structs.PushValue(key, value);
                if (field == 0) continue;
                uint parent = GscVariable.Scr_GetEntityId(instance, number, 0, 0);
                uint variable = GscVariable.Scr_GetVariableFieldIndex(instance, parent, field);
                instance.gScrVmPub.inparamcount = 0;
                GscVariable.SetVariableFieldValue(instance, variable, instance.vmValues[instance.gScrVmPub.top]);
                --instance.gScrVmPub.top;
            }
        }
    }
}

internal static class T6ClientScriptEntityBuiltins
{
    internal static void Register()
    {
        GscNatives.Register(0x007c0480, (GscBuiltinFunction)(instance =>
            T6ClientEntityQueryBuiltins.World(instance, 0x007c0480).SpawnFromScript(instance)));
        GscNatives.Register(0x007c28e0, (GscBuiltinMethod)((instance, reference) =>
        {
            var world = T6ClientEntityQueryBuiltins.World(instance, 0x007c28e0);
            if (reference.client != 0) throw new GscTrapException(0x007c28e0, "delete has no local-client owner.");
            world.DeleteEntity(instance, reference.entnum);
        }));
        // ===== t6mp 007c9c30 (body 0048b400): CScr_SetAmbientTrigger =====
        // ORs 0xc0008 (8 alone in Zombies) into the word at +0 of cg_entities[entnum]'s pose union: the sentient flags
        // of a client trigger. Any other entity keeps a different member of that union there.
        GscNatives.Register(0x007c9c30, (GscBuiltinMethod)((instance, reference) =>
        {
            var world = T6ClientEntityQueryBuiltins.World(instance, 0x007c9c30);
            if (reference.client != 0) throw new GscTrapException(0x007c9c30, "setambienttrigger has no local-client owner.");
            var cent = world.FindClientCent(reference.entnum);
            if (cent?.Trigger is not { } trigger)
                throw new GscTrapException(0x007c9c30, $"setambienttrigger on entity {reference.entnum}, which is not a client trigger (the pose union word belongs to another owner)");
            cent.Trigger = trigger with { SentientFlags = trigger.SentientFlags | ((instance.host!.sSessionModeState & 0x10) != 0 ? 8u : 0xc0008u) };
        }));
        GscNatives.Register(0x007c2a10, (GscBuiltinMethod)((instance, reference) =>
        {
            var world = T6ClientEntityQueryBuiltins.World(instance, 0x007c2a10);
            if (reference.client != 0) throw new GscTrapException(0x007c2a10, "forcedelete has no local-client owner.");
            world.ForceDeleteEntity(instance, reference.entnum);
        }));
    }
}
