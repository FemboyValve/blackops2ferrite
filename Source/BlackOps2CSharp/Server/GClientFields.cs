using T6.Content.Gsc;
using T6.Content.LuiCod;

namespace T6.Game;

// ============================================================================
// G4 (Docs/T6HudPort.md "Client fields"): the server game's replicated client-field system -- level_bgs's
// bgsClientFields_s (the shared BgClientFields of the plugin), its initialisation and finalization at their G_InitGame
// positions, and the script builtins that register and move field values (registerclientfield, codesetclientfield,
// codegetclientfield, codesetplayerstateclientfield, codegetplayerstateclientfield, codesetworldclientfield,
// codegetworldclientfield, getclientfieldversion; t6mp 00858400 .. 00858a60).
//
// Where the values live (t6mp, measured): a field is a bit range of one 32-bit word of its set's state record, and the
// state record is game memory the snapshot builder already carries to the clients: the world's fields are
// level.matchState.archivedState.worldFields[8] (the match state at level + 0x2f80, t6mp 02369b00), an entity's are the
// lerp state's clientFields word (entity + 4 + 0x78), a player's are playerState.clientFields / clientFields2 (the
// "toplayer" set) and playerState.entityStateClientFields (the player's "allplayers" word, which the snapshot also copies
// into the player entity's lerp state). So this file adds no storage and no transport of its own: G2's snapshot builder
// sends those words as part of the match state / entity state / player state, and the client's receiver
// (LuiCodClientFieldCarriers) hands them to its own BgClientFields (docs: "Client fields" in T6HudPort.md).
// ============================================================================

internal sealed partial class T6ServerGame
{
    /// <summary>level_bgs's client field system (bgs + 4 = 023498a8); null before BG_InitClientFields.</summary>
    public BgClientFields? clientFields;

    BgClientFields ClientFields =>
        clientFields ?? throw Trap(0x00616fb0, "the client field system is used before BG_InitClientFields");

    /// <summary>The state words of a record in game memory.</summary>
    sealed class GameMemoryWords(T6GameMemory mem, uint address) : IClientFieldWords
    {
        public ref uint Word(uint byteOffset) => ref mem.U32(address + byteOffset);
    }

    // ===== t6mp 00616fb0 (through the 006a7cc0 thunk): BG_InitClientFields (server 004096b0) =====
    // G_InitGame calls it (savegame == 0) after bgs = level_bgs is set (006a24b9) and before the scripts load.
    public void BG_InitClientFields() => clientFields = new BgClientFields(sl, new LevelBgsClientFieldApi());

    // ===== t6mp 00432060: BG_FinalizeClientFieldRegistration (server 0040b160) =====
    // G_InitGame calls it after the gametype / level scripts and their finalizeInitialization ran (006a2867).
    public void BG_FinalizeClientFieldRegistration()
    {
        ClientFields.FinalizeRegistration();
        LastFinalizedClientFields = ClientFields.Describe();   // NOT RETAIL, diagnostics: what a client whose field hash differs is compared with
    }

    /// <summary>The server registry of the latest finalized game (see T6ClientScriptFieldRegistry.ClientApi.CompareHashToGameState).</summary>
    internal static List<string>? LastFinalizedClientFields;

    /// <summary>entityType_t values the field-set selection tests (ghidra_types.h entityType_t__enumerators).</summary>
    static class ClientFieldEntityType
    {
        public const short ET_GENERAL = 0, ET_PLAYER = 1, ET_MISSILE = 4, ET_INVISIBLE = 5, ET_SCRIPTMOVER = 6,
            ET_TURRET = 11, ET_HELICOPTER = 12, ET_PLANE = 13, ET_VEHICLE = 14, ET_ACTOR = 16, ET_ACTOR_CORPSE = 18,
            ET_ZBARRIER = 20;
    }

    // ===== t6mp 00858550: GScr_GetFieldSetForEntityType(ent, &system, &data) =====
    // The field set of an entity by its eType and the record its words live in: the player types (ET_PLAYER, and
    // ET_INVISIBLE with a client) the set "allplayers" (level_bgs: 4) over the gclient_t (the player state at +0), the
    // others over the entity's lerp state (entity + 4): missile 10, scriptmover 6, turret 9, helicopter 7, plane 8,
    // vehicle 2, actor 1 (ET_ACTOR / ET_ACTOR_CORPSE), zbarrier 11. Any other type leaves the set -1.
    (int system, uint data) GScr_GetFieldSetForEntityType(uint ent)
    {
        short eType = mem.I16(ent + GE.s_eType);
        uint client = mem.U32(ent + GE.client);
        uint lerp = ent + (uint)GL.entityState_s.lerp;
        switch (eType)
        {
            case ClientFieldEntityType.ET_PLAYER:
                return (ClientFieldSet.AllPlayersServer, client);
            case ClientFieldEntityType.ET_INVISIBLE:
                return client != 0 ? (ClientFieldSet.AllPlayersServer, client) : (-1, 0);
            case ClientFieldEntityType.ET_MISSILE: return (ClientFieldSet.Missile, lerp);
            case ClientFieldEntityType.ET_SCRIPTMOVER: return (ClientFieldSet.ScriptMover, lerp);
            case ClientFieldEntityType.ET_TURRET: return (ClientFieldSet.Turret, lerp);
            case ClientFieldEntityType.ET_HELICOPTER: return (ClientFieldSet.Helicopter, lerp);
            case ClientFieldEntityType.ET_PLANE: return (ClientFieldSet.Plane, lerp);
            case ClientFieldEntityType.ET_VEHICLE: return (ClientFieldSet.Vehicle, lerp);
            case ClientFieldEntityType.ET_ACTOR:
            case ClientFieldEntityType.ET_ACTOR_CORPSE:
                return (ClientFieldSet.Actor, lerp);
            case ClientFieldEntityType.ET_ZBARRIER: return (ClientFieldSet.ZBarrier, lerp);
            default: return (-1, 0);
        }
    }

    /// <summary>The world's state record: level.matchState (level + 0x2f80, t6mp 02369b00).</summary>
    uint WorldFieldsRecord => T6GameMemory.Level(GL.level_locals_t.matchState);

    // ===== t6mp 00057df30: the entity of an entity reference =====
    // classnum 0: g_entities[entnum]; any other class is the script error "not an entity" (error_index -1,
    // Scr_ObjectError; t6mp 006303e0).
    uint EntityOfRef(scr_entref_t entref)
    {
        if (entref.classnum == 0)
            return T6GameMemory.Ent(entref.entnum);
        GscVm.Scr_ObjectError(inst, "not an entity");
        return 0;
    }

    void RegisterClientFields()
    {
        // ZM008581f0/00858270, canonical set/getentityanimrate identities.
        Method(0x00859450, (g, self) =>
        {
            g.EntityOfRef(self);
            float rate = (float)GscVm.Scr_GetFloat(g.inst, 0);
            if (rate < 0) { GscVm.Scr_ParamError(g.inst, 0, "must be > 0"); return; }
            if (rate > 1) { GscVm.Scr_ParamError(g.inst, 0, "must be < 1"); return; }
            if ((g.SessionModeStateForPmove & 0x10) != 0) T6EntityAnimRates.For(g.Database).SetServer(self.entnum, rate);
        });
        Method(0x008594d0, (g, self) =>
        {
            g.EntityOfRef(self);
            GscVm.Scr_AddFloat(g.inst, (g.SessionModeStateForPmove & 0x10) != 0
                ? T6EntityAnimRates.For(g.Database).Server(self.entnum) : 1);
        });
        Fn(0x00858400, g => g.GScr_RegisterClientField());
        Fn(0x00858640, g => g.GScr_CodeSetClientField());
        Fn(0x00858870, g => g.GScr_CodeGetClientField());
        Fn(0x00858740, g => g.GScr_CodeSetPlayerStateClientField());
        Fn(0x00858950, g => g.GScr_CodeGetPlayerStateClientField());
        Fn(0x00858800, g => g.GScr_CodeSetWorldClientField());
        Fn(0x00858a00, g => g.GScr_CodeGetWorldClientField());
        Fn(0x00858a60, g => g.GScr_GetClientFieldVersion());
    }

    // ===== t6mp 00858400: GScr_RegisterClientField (server 005eb580) =====
    // (setName, fieldName, version, numBits, typeName [, floatMin, floatMax]): the set from its name (-1: the parameter
    // error "%s not a valid name for a clientfield set." on parameter 0); numBits outside 1..32 the parameter error
    // "RegisterClientField can only accept bit ranges between 1 and 32.  %i requested." (reported on parameter 1, as t6mp
    // does); the type from scr_const cf_int / cf_float (Com_Error otherwise); a float field takes floatMin / floatMax from
    // parameters 5 and 6 when more than five are given (defaults 0 and 1), set on the field the registration returned.
    void GScr_RegisterClientField()
    {
        string setName = ParamString(0);
        string fieldName = ParamString(1);
        int version = GscVm.Scr_GetInt(inst, 2);
        int numBits = GscVm.Scr_GetInt(inst, 3);
        ushort typeName = (ushort)GscVm.Scr_GetConstString(inst, 4);
        int system = ClientFields.GetClientFieldSetFromSetName(setName);
        if (system == -1)
        {
            GscVm.Scr_ParamError(inst, 0, $"{setName} not a valid name for a clientfield set.");
            return;
        }
        if ((uint)(numBits - 1) >= 0x20)
        {
            GscVm.Scr_ParamError(inst, 1, $"RegisterClientField can only accept bit ranges between 1 and 32.  {numBits} requested.");
            return;
        }
        uint type = BG_GetClientFieldTypeFromTypeName(typeName);
        if (type != ClientFieldType.Float)
        {
            ClientFields.RegisterClientFieldInternal(system, fieldName, version, (uint)numBits, type, 0, 0, 0);
            return;
        }
        float min = 0.0f, max = 1.0f;
        if (inst.gScrVmPub.outparamcount > 5)
        {
            min = (float)GscVm.Scr_GetFloat(inst, 5);
            max = (float)GscVm.Scr_GetFloat(inst, 6);
        }
        ClientField? field = ClientFields.RegisterClientFieldInternal(system, fieldName, version, (uint)numBits, ClientFieldType.Float, 0, 0, 0);
        if (field == null)
            return;
        field.floatMin = min;
        field.floatMax = max;
    }

    // ===== t6mp 0067a760: BG_GetClientFieldTypeFromTypeName (server 0040ab20) =====
    // scr_const cf_int 0, cf_float 1; any other name is Com_Error "Unknown type passed to BG_GetClientFieldTypeFromTypeName"
    // (retail then returns 0).
    uint BG_GetClientFieldTypeFromTypeName(ushort typeName)
    {
        if (typeName == scr_const["cf_int"])
            return ClientFieldType.Int;
        if (typeName == scr_const["cf_float"])
            return ClientFieldType.Float;
        GscSys.Com_Error(GscSys.ERR_DROP, "Unknown type passed to BG_GetClientFieldTypeFromTypeName");
        return ClientFieldType.Int;
    }

    // ===== t6mp 00858640: GScr_CodeSetClientField (server 005eb820) =====
    // (entity, fieldName, value): the entity of parameter 0's reference; eType 0 (a free slot) does nothing; the entity's
    // set and record; no set the Scr_Error "Unknown client field set."; an unregistered field "Client field does not
    // exist."; an int field takes Scr_GetInt(2), a float field Scr_GetFloat(2) (as a float).
    void GScr_CodeSetClientField()
    {
        scr_entref_t entref = GscVm.Scr_GetEntityRef(inst, 0);
        uint ent = EntityOfRef(entref);
        if (ent == 0)
        {
            GscVm.Scr_Error(inst, "Entity does not exist.", false);
            return;
        }
        if (mem.U16(ent + GE.s_eType) == 0)
            return;
        (int system, uint data) = GScr_GetFieldSetForEntityType(ent);
        if (system == -1)
        {
            GscVm.Scr_Error(inst, "Unknown client field set.", false);
            return;
        }
        ClientField? field = ClientFields.GetClientField(system, ParamString(1));
        if (field == null)
        {
            GscVm.Scr_Error(inst, "Client field does not exist.", false);
            return;
        }
        SetFieldFromParameter(field, new GameMemoryWords(mem, data), 2);
    }

    // The tail every setter shares: the field's type picks Scr_GetInt or Scr_GetFloat of <paramref name="index"/>.
    void SetFieldFromParameter(ClientField field, IClientFieldWords data, uint index)
    {
        if (field.fieldType == ClientFieldType.Int)
            BgClientFields.SetClientFieldIntVal(field, data, GscVm.Scr_GetInt(inst, index));
        else if (field.fieldType == ClientFieldType.Float)
            BgClientFields.SetClientFieldFloatVal(field, data, (float)GscVm.Scr_GetFloat(inst, index));
    }

    // The tail every getter shares: the field's type picks Scr_AddInt or Scr_AddFloat of its value.
    void AddFieldValue(int system, string name, ClientField field, IClientFieldWords data)
    {
        if (field.fieldType == ClientFieldType.Int)
            GscVm.Scr_AddInt(inst, (int)ClientFields.GetClientFieldIntVal(system, name, data));
        else if (field.fieldType == ClientFieldType.Float)
            GscVm.Scr_AddFloat(inst, ClientFields.GetClientFieldFloatVal(system, name, data));
    }

    // ===== t6mp 00858870: GScr_CodeGetClientField (server 005ebb70) =====
    // eType 0 answers int 0; else the same set selection as the setter; the field is looked up without a NULL test (an
    // unregistered field is retail's crash: a loud trap).
    void GScr_CodeGetClientField()
    {
        scr_entref_t entref = GscVm.Scr_GetEntityRef(inst, 0);
        uint ent = EntityOfRef(entref);
        if (mem.U16(ent + GE.s_eType) == 0)
        {
            GscVm.Scr_AddInt(inst, 0);
            return;
        }
        (int system, uint data) = GScr_GetFieldSetForEntityType(ent);
        if (system == -1)
        {
            GscVm.Scr_Error(inst, "Unknown client field set.", false);
            return;
        }
        string name = ParamString(1);
        ClientField field = ClientFields.GetClientField(system, name)
            ?? throw Trap(0x00858870, $"codegetclientfield: field '{name}' is not registered (retail dereferences NULL)");
        AddFieldValue(system, name, field, new GameMemoryWords(mem, data));
    }

    // The player test the player-state builtins share: eType ET_PLAYER, or ET_INVISIBLE with a client; else the Scr_Error
    // "<builtin>: must be called on a player."
    uint PlayerEntityOfParameter(string builtin)
    {
        uint ent = EntityOfRef(GscVm.Scr_GetEntityRef(inst, 0));
        short eType = mem.I16(ent + GE.s_eType);
        if (eType != ClientFieldEntityType.ET_PLAYER && (eType != ClientFieldEntityType.ET_INVISIBLE || mem.U32(ent + GE.client) == 0))
            GscVm.Scr_Error(inst, $"{builtin}: must be called on a player.", false);
        return ent;
    }

    // ===== t6mp 00858740: GScr_CodeSetPlayerStateClientField (server 005eb990) =====
    // (player, fieldName, value) on the "toplayer" set (5) over the player's gclient_t; the field is not NULL-tested.
    void GScr_CodeSetPlayerStateClientField()
    {
        uint ent = PlayerEntityOfParameter("GScr_CodeSetPlayerStateClientField");
        string name = ParamString(1);
        ClientField field = ClientFields.GetClientField(ClientFieldSet.ToPlayer, name)
            ?? throw Trap(0x00858740, $"codesetplayerstateclientfield: field '{name}' is not registered (retail dereferences NULL)");
        SetFieldFromParameter(field, new GameMemoryWords(mem, mem.U32(ent + GE.client)), 2);
    }

    // ===== t6mp 00858950: GScr_CodeGetPlayerStateClientField (server 005ebcb0) =====
    void GScr_CodeGetPlayerStateClientField()
    {
        uint ent = PlayerEntityOfParameter("GScr_CodeGetPlayerStateClientField");
        string name = ParamString(1);
        ClientField field = ClientFields.GetClientField(ClientFieldSet.ToPlayer, name)
            ?? throw Trap(0x00858950, $"codegetplayerstateclientfield: field '{name}' is not registered (retail dereferences NULL)");
        AddFieldValue(ClientFieldSet.ToPlayer, name, field, new GameMemoryWords(mem, mem.U32(ent + GE.client)));
    }

    // ===== t6mp 00858800: GScr_CodeSetWorldClientField (server 005ebad0) =====
    // (fieldName, value) on the "world" set (0) over level.matchState.
    void GScr_CodeSetWorldClientField()
    {
        string name = ParamString(0);
        ClientField field = ClientFields.GetClientField(ClientFieldSet.World, name)
            ?? throw Trap(0x00858800, $"codesetworldclientfield: field '{name}' is not registered (retail dereferences NULL)");
        SetFieldFromParameter(field, new GameMemoryWords(mem, WorldFieldsRecord), 1);
    }

    // ===== t6mp 00858a00: GScr_CodeGetWorldClientField (server 005ebde0) =====
    void GScr_CodeGetWorldClientField()
    {
        string name = ParamString(0);
        ClientField field = ClientFields.GetClientField(ClientFieldSet.World, name)
            ?? throw Trap(0x00858a00, $"codegetworldclientfield: field '{name}' is not registered (retail dereferences NULL)");
        AddFieldValue(ClientFieldSet.World, name, field, new GameMemoryWords(mem, WorldFieldsRecord));
    }

    // ===== t6mp 00858a60: GScr_GetClientFieldVersion (server 005ebe60) =====
    // (setName, fieldName) -> BG_GetClientFieldVersion (0054d240).
    void GScr_GetClientFieldVersion()
    {
        string setName = ParamString(0);
        string fieldName = ParamString(1);
        GscVm.Scr_AddInt(inst, (int)ClientFields.GetClientFieldVersion(setName, fieldName));
    }
}
