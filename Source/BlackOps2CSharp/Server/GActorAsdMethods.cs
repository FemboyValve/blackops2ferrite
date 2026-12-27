using System.Numerics;
using T6.Content;
using T6.Content.Gsc;
using static T6.Content.Gsc.VarType;

namespace T6.Game;

// The actor animation-state-definition (ASD) and animation-mode script methods, transcribed from t6zm (the Zombies
// executable is the authority; the MP builtin addresses below are only the linker keys).
internal sealed partial class T6ServerGame
{
    void RegisterZombieActorAsdMethods()
    {
        Method(0x0090a480, (g, e) => g.ActorCmd_SetAnimStateFromASD(e));     // t6zm 00908850
        Method(0x0090a0c0, (g, e) => g.ActorCmd_SetAnimState(e));            // t6zm 00908490
        Method(0x0090a720, (g, e) => g.ActorCmd_GetAnimSubStateFromASD(e));  // t6zm 00908af0
        Method(0x0090a9b0, (g, e) => g.ActorCmd_GetAnimFromASD(e));          // t6zm 00908d80
        Method(0x0090a670, (g, e) => g.ActorCmd_HasAnimStateFromASD(e));     // t6zm 00908a40
        Method(0x0090a6d0, (g, e) => g.ActorCmd_GetAnimStateFromASD(e));     // t6zm 00908aa0
        Method(0x0090ad40, (g, e) => g.ActorCmd_GetAnimHasNotetrackFromASD(e)); // t6zm 00909110
        Method(0x0090ab80, (g, e) => g.ActorCmd_GetAnimLengthFromASD(e));    // t6zm 00908f50
        Method(0x0090a1d0, (g, e) => g.ActorCmd_SetAimAnimWeights(e));       // t6zm 009085a0
        Method(0x00907cf0, (g, e) => g.ActorCmd_AnimMode(e));                // t6zm 009060d0
        Method(0x00907ec0, (g, e) => g.ActorCmd_OrientMode(e));              // t6zm 009062a0
        Method(0x00907c50, (g, e) => g.ActorCmd_TraverseMode(e));            // t6zm 00906030
        Fn(0x00850430, g => g.GScr_GetMoveDelta());                           // t6zm 0084ef60
        Fn(0x005ba990, g => g.GScr_GetStartOrigin());                         // t6zm 005530d0
        Fn(0x00600ef0, g => g.GScr_GetStartAngles());                         // t6zm 004c4eb0
        Method(0x0090a070, (g, e) => g.ActorCmd_GetDeltaTurnYaw(e));         // t6zm 00908440
        Method(0x009082f0, (g, e) => g.ActorCmd_GetMotionAngle(e));          // t6zm 009066d0
        Method(0x00909fb0, (g, e) => g.ActorCmd_SetTalkToSpecies(e));        // t6zm 00908380
    }

    // ---- the entity's AnimStateDef (aiIndexMap[s.lerp.u.actor.aiType], t6zm 0103db38) ----

    // aiIndexMap[ent+6a & 0xff]; retail dereferences it unconditionally (an AI type without a precached ASD is a null read).
    ZombieAnimStateDef Asd_OfEntity(uint ent, uint consumer)
    {
        int type = mem.U16(ent + 0x6a) & 0xff;
        if (!zombieAiAnimDefs.TryGetValue(type, out var definition) || definition.States == null)
            throw Trap(consumer, $"AI type {type} has no loaded AnimStateDef (aiIndexMap entry is null)");
        return definition;
    }

    // printf %s of an SL string; the NULL string prints "(null)".
    string Asd_Text(uint value) => value == 0 ? "(null)" : S(sl.SL_ConvertToString(value));

    // ===== t6zm 0046e180: BG_AnimStateDef_GetAnimStateIndex(es, name): the state's index, -2 when absent =====
    int Asd_GetAnimStateIndex(uint ent, uint name, uint consumer)
    {
        var states = Asd_OfEntity(ent, consumer).States!;
        for (int i = 0; i < states.Length; ++i)
            if (states[i].Name == (ushort)name)
                return i;
        return -2;
    }

    // ===== t6zm 004faba0: BG_irand(min, max, &seed) =====
    // seed = seed * 0x343fd + 0x269ec3; (seed >> 17) * (max - min) >> 15 (signed 64-bit product) + min.
    static int Asd_SeededRandom(int min, int max, ref uint seed)
    {
        seed = unchecked(seed * 0x343fd + 0x269ec3);
        long product = (long)(int)(seed >> 17) * (max - min);
        return unchecked((int)(product >> 15)) + min;
    }

    // ===== t6zm 006077c0: BG_AnimStateDef_GetAnimSubStateIndex(es, stateIndex, alias, subStateIndex, &seed) =====
    // -3: stateIndex out of range. No alias: -1 picks at random; an index not below the count is -5 (the signed compare
    // passes a negative index through). An alias: a random one of the substates carrying it, -4 when none does.
    int Asd_GetAnimSubStateIndex(uint ent, int stateIndex, uint alias, int subStateIndex, ref uint seed, uint consumer)
    {
        var states = Asd_OfEntity(ent, consumer).States!;
        if (stateIndex >= states.Length)
            return -3;
        if (stateIndex < 0)
            throw Trap(consumer, $"BG_AnimStateDef_GetAnimSubStateIndex: negative state index {stateIndex} (retail reads before the state array)");
        var state = states[stateIndex];
        int count = state.SubStates.Length;
        if ((ushort)alias == 0)
        {
            if (subStateIndex == -1)
                subStateIndex = Asd_SeededRandom(0, count, ref seed);                       // 00607848 004faba0
            return subStateIndex < count ? subStateIndex : -5;
        }
        Span<int> matches = stackalloc int[64];
        int found = 0;
        for (int i = 0; i < count; ++i)
            if (state.SubStates[i].Alias == (ushort)alias)
                matches[found++] = i;
        if (found == 0)
            return -4;
        return matches[Asd_SeededRandom(0, found, ref seed)];                                // 006078a7 004faba0
    }

    // ===== t6zm 004b6d80: BG_AnimStateDef_GetAnimFromStateAndSubState(es, state, subState, &anim) =====
    // 1 with the animation; -3 state out of range; -5 substate out of range.
    int Asd_GetAnim(uint ent, int stateIndex, int subStateIndex, out ushort anim, uint consumer)
    {
        anim = 0;
        var states = Asd_OfEntity(ent, consumer).States!;
        if (stateIndex >= states.Length)
            return -3;
        if (stateIndex < 0)
            throw Trap(consumer, $"BG_AnimStateDef_GetAnim: negative state index {stateIndex} (retail reads before the state array)");
        var state = states[stateIndex];
        if (subStateIndex < 0 || subStateIndex >= state.SubStates.Length)
            return -5;
        anim = state.SubStates[subStateIndex].Animation;
        return 1;
    }

    // ===== t6zm 0069f040: BG_AnimStateDef_SetAnimState(es, state, subState) =====
    // The state toggles bit 0x100 (a restart marker) and takes the new index; the substate byte follows.
    void Asd_SetAnimState(uint ent, int stateIndex, int subStateIndex)
    {
        mem.U16(ent + 0x90) = (ushort)((~mem.U16(ent + 0x90) & 0x100) | (ushort)stateIndex);
        mem.U8(ent + 0x92) = (byte)subStateIndex;
    }

    // ===== t6zm 00484be0: the current state (without bit 0x100) and substate =====
    void Asd_GetCurrent(uint ent, out int stateIndex, out int subStateIndex)
    {
        stateIndex = mem.I16(ent + 0x90) & unchecked((int)0xfffffeff);
        subStateIndex = mem.U8(ent + 0x92);
    }

    // ===== t6zm 0051ed10: the server anim-tree slot (xanim lookup, counting down from its last) holding an XAnim_s, else 0 =====
    uint Asd_AnimTreeIndex(T6XAnims anims)
    {
        for (uint index = inst.gScrAnimPub.xanim_num[1]; index != 0; --index)
            if (zombieScriptAnims_.TryGetValue(index, out var candidate) && ReferenceEquals(candidate, anims))
                return index;
        return 0;
    }

    // The subStateIndex / stateIndex error texts shared by the ASD getters (retail formats each with va, then Scr_Error).
    void Asd_SubStateError(string command, int result, int stateIndex, uint stateName, uint alias, int subStateIndex, ZombieAnimStateDef def)
    {
        if (result == -5)
            GscVm.Scr_Error(inst, $"{command}: subStateIndex '{subStateIndex}' not found in state '{Asd_Text(stateName)}' in AnimStateDef '{Asd_Text(def.Name)}'", false);
        else if (result == -4)
            GscVm.Scr_Error(inst, $"{command}: subStateAlias '{Asd_Text(alias)}' not found in state '{Asd_Text(stateName)}' in AnimStateDef '{Asd_Text(def.Name)}'", false);
        else if (result == -3)
            GscVm.Scr_Error(inst, $"{command}: stateIndex '{stateIndex}' out of range in AnimStateDef '{Asd_Text(def.Name)}'", false);
    }

    // ===== t6zm 00908850: ActorCmd_SetAnimStateFromASD(state, [substate int / alias string / undefined]) =====
    // Sets the entity's ASD state and substate (an unspecified substate is chosen with the seed (n + level.time) * n);
    // returns the substate.
    void ActorCmd_SetAnimStateFromASD(scr_entref_t self)
    {
        const string command = "ActorCmd_SetAnimStateFromASD";
        uint actor = Actor_ScriptMethodOwner(self);
        uint ent = mem.U32(actor + 4);
        uint stateName = (ushort)GscVm.Scr_GetConstString(inst, 0);
        int stateIndex = Asd_GetAnimStateIndex(ent, stateName, 0x0090889d);
        if (stateIndex == -2)
            GscVm.Scr_Error(inst, $"{command}: state '{Asd_Text(stateName)}' not found in AnimStateDef '{Asd_Text(Asd_OfEntity(ent, 0x009088af).Name)}'", false);
        uint alias = 0;
        int subStateIndex = -1;
        if (GscVm.Scr_GetNumParam(inst) > 1 && GscVm.Scr_GetType(inst, 1) != VAR_UNDEFINED)
        {
            int type = GscVm.Scr_GetType(inst, 1);
            if (type == VAR_INTEGER)
                subStateIndex = GscVm.Scr_GetInt(inst, 1);
            else if (type == VAR_STRING)
                alias = (ushort)GscVm.Scr_GetConstString(inst, 1);
            else
                GscVm.Scr_ParamError(inst, 1, $"{command}: substate must be either int, string, or unspecified (to select at random)");
        }
        int number = mem.I32(ent + GE.s_number);
        uint seed = unchecked((uint)((number + level_time) * number));
        int result = Asd_GetAnimSubStateIndex(ent, stateIndex, alias, subStateIndex, ref seed, 0x00908969);
        if (result is -5 or -4 or -3)
            Asd_SubStateError(command, result, stateIndex, stateName, alias, result, Asd_OfEntity(ent, 0x00908986));
        Asd_SetAnimState(ent, stateIndex, result);                                              // 00908a21 0069f040
        GscVm.Scr_AddInt(inst, result);
    }

    // ===== t6zm 00908490: ActorCmd_SetAnimState =====
    // The Zombies executable's guard (00915920) answers true unconditionally, so the method returns before reading
    // its entity or parameters: setanimstate does nothing in Zombies (the MP body below the guard is unreachable).
    void ActorCmd_SetAnimState(scr_entref_t self)
    {
    }

    // ===== t6zm 00908af0: ActorCmd_GetAnimSubStateFromASD([state, [alias]]) =====
    // No parameters: the current substate. Otherwise the substate the state (and optional alias) would select now.
    void ActorCmd_GetAnimSubStateFromASD(scr_entref_t self)
    {
        const string command = "ActorCmd_GetAnimSubStateFromASD";
        uint actor = Actor_ScriptMethodOwner(self);
        uint ent = mem.U32(actor + 4);
        if (GscVm.Scr_GetNumParam(inst) == 0)
        {
            GscVm.Scr_AddInt(inst, mem.U8(ent + 0x92));                                         // 00908b39 005b4e80
            return;
        }
        uint stateName = (ushort)GscVm.Scr_GetConstString(inst, 0);
        int stateIndex = Asd_GetAnimStateIndex(ent, stateName, 0x00908b62);
        if (stateIndex == -2)
            GscVm.Scr_Error(inst, $"{command}: state '{Asd_Text(stateName)}' not found in AnimStateDef '{Asd_Text(Asd_OfEntity(ent, 0x00908b74).Name)}'", false);
        uint alias = 0;
        if (GscVm.Scr_GetNumParam(inst) > 1)
        {
            if (GscVm.Scr_GetType(inst, 1) == VAR_STRING)
                alias = (ushort)GscVm.Scr_GetConstString(inst, 1);
            else
                GscVm.Scr_ParamError(inst, 1, $"{command}: substate must be string");
        }
        int number = mem.I32(ent + GE.s_number);
        uint seed = unchecked((uint)((number + level_time) * number));
        int result = Asd_GetAnimSubStateIndex(ent, stateIndex, alias, -1, ref seed, 0x00908c09);
        if (result is -5 or -4 or -3)
            Asd_SubStateError(command, result, stateIndex, stateName, alias, result, Asd_OfEntity(ent, 0x00908c26));
        GscVm.Scr_AddInt(inst, result);
    }

    // The (state, substate) parameters of getanimfromasd / getanimlengthfromasd (t6zm 00908de1..00908e88 /
    // 00908fb1..00909058): exactly 0 (the current state) or 2.
    (int State, int SubState, uint StateName) Asd_StateAndSubStateParams(uint ent, string command, uint stateConsumer)
    {
        if (GscVm.Scr_GetNumParam(inst) == 0)
        {
            Asd_GetCurrent(ent, out int current, out int currentSub);                          // 00484be0
            return (current, currentSub, 0);
        }
        if (GscVm.Scr_GetNumParam(inst) != 2)
            GscVm.Scr_Error(inst, $"{command}: improper param count, must be 0 or 2", false);
        uint stateName = (ushort)GscVm.Scr_GetConstString(inst, 0);
        int stateIndex = Asd_GetAnimStateIndex(ent, stateName, stateConsumer);
        if (stateIndex == -2)
            GscVm.Scr_Error(inst, $"{command}: state '{Asd_Text(stateName)}' not found in AnimStateDef '{Asd_Text(Asd_OfEntity(ent, stateConsumer).Name)}'", false);
        int subStateIndex = 0;
        if (GscVm.Scr_GetType(inst, 1) == VAR_INTEGER)
            subStateIndex = GscVm.Scr_GetInt(inst, 1);
        else
            GscVm.Scr_ParamError(inst, 1, $"{command}: substate must be int");
        return (stateIndex, subStateIndex, stateName);
    }

    // The animation of (state, substate) and its error reports (t6zm 00908e9b.. / 0090906b..): -5 names the substate
    // index with the state name (the NULL name for the current-state form), -3 the state index.
    ushort Asd_AnimOrError(uint ent, string command, (int State, int SubState, uint StateName) at, uint consumer)
    {
        int result = Asd_GetAnim(ent, at.State, at.SubState, out ushort anim, consumer);
        if (result == -5)
            GscVm.Scr_Error(inst, $"{command}: subStateIndex '{at.SubState}' not found in state '{Asd_Text(at.StateName)}' in AnimStateDef '{Asd_Text(Asd_OfEntity(ent, consumer).Name)}'", false);
        else if (result == -3)
            GscVm.Scr_Error(inst, $"{command}: stateIndex '{at.State}' out of range in AnimStateDef '{Asd_Text(Asd_OfEntity(ent, consumer).Name)}'", false);
        return anim;
    }

    // ===== t6zm 00908d80: ActorCmd_GetAnimFromASD([state, substate]): the animation, as a script anim value =====
    void ActorCmd_GetAnimFromASD(scr_entref_t self)
    {
        const string command = "ActorCmd_GetAnimFromASD";
        uint actor = Actor_ScriptMethodOwner(self);
        uint ent = mem.U32(actor + 4);
        var at = Asd_StateAndSubStateParams(ent, command, 0x00908e0f);
        ushort anim = Asd_AnimOrError(ent, command, at, 0x00908e9b);
        // 00908f13 005fcfb0 (aiIndexMap[type]->anims), 0051ed10 (its server tree slot), 0067c8b0 Scr_AddAnim.
        uint tree = Asd_AnimTreeIndex(ZombieScriptAnims(Asd_OfEntity(ent, 0x00908f13).TreeIndex));
        GscVm.Scr_AddAnim(inst, (tree << 16) | anim);
    }

    // ===== t6zm 00908a40: ActorCmd_HasAnimStateFromASD(state) =====
    void ActorCmd_HasAnimStateFromASD(scr_entref_t self)
    {
        uint actor = Actor_ScriptMethodOwner(self);
        uint ent = mem.U32(actor + 4);
        uint stateName = (ushort)GscVm.Scr_GetConstString(inst, 0);
        GscVm.Scr_AddInt(inst, Asd_GetAnimStateIndex(ent, stateName, 0x00908a83) != -2 ? 1 : 0);
    }

    // ===== t6zm 00908aa0: ActorCmd_GetAnimStateFromASD(): the current state's name =====
    void ActorCmd_GetAnimStateFromASD(scr_entref_t self)
    {
        uint actor = Actor_ScriptMethodOwner(self);
        uint ent = mem.U32(actor + 4);
        // 0064bdb0: states[s.un2.animState.state & ~0x100].name (unchecked index in retail).
        var states = Asd_OfEntity(ent, 0x00908ad5).States!;
        int index = mem.I16(ent + 0x90) & unchecked((int)0xfffffeff);
        if ((uint)index >= (uint)states.Length)
            throw Trap(0x0064bdb0, $"getanimstatefromasd: the entity's state {index} is outside its AnimStateDef (retail reads past the state array)");
        GscVm.Scr_AddConstString(inst, states[index].Name);                                    // 00908ae0 004fa0d0
    }

    // ===== t6zm 00909110: ActorCmd_GetAnimHasNotetrackFromASD([state, substate,] notetrack) =====
    void ActorCmd_GetAnimHasNotetrackFromASD(scr_entref_t self)
    {
        const string command = "ActorCmd_GetAnimHasNotetrackFromASD";
        uint actor = Actor_ScriptMethodOwner(self);
        uint ent = mem.U32(actor + 4);
        (int State, int SubState, uint StateName) at;
        uint notetrack;
        if (GscVm.Scr_GetNumParam(inst) == 1)
        {
            Asd_GetCurrent(ent, out int current, out int currentSub);                          // 00909169 00484be0
            at = (current, currentSub, 0);
            notetrack = (ushort)GscVm.Scr_GetConstString(inst, 0);
        }
        else
        {
            if (GscVm.Scr_GetNumParam(inst) != 3)
                GscVm.Scr_Error(inst, $"{command}: improper param count, must be 1 or 3", false);
            uint stateName = (ushort)GscVm.Scr_GetConstString(inst, 0);
            int stateIndex = Asd_GetAnimStateIndex(ent, stateName, 0x009091ab);
            if (stateIndex == -2)
                GscVm.Scr_Error(inst, $"{command}: state '{Asd_Text(stateName)}' not found in AnimStateDef '{Asd_Text(Asd_OfEntity(ent, 0x009091bf).Name)}'", false);
            int subStateIndex = 0;
            if (GscVm.Scr_GetType(inst, 1) == VAR_INTEGER)
                subStateIndex = GscVm.Scr_GetInt(inst, 1);
            else
                GscVm.Scr_ParamError(inst, 1, $"{command}: substate must be int");
            notetrack = (ushort)GscVm.Scr_GetConstString(inst, 2);
            at = (stateIndex, subStateIndex, stateName);
        }
        ushort anim = Asd_AnimOrError(ent, command, at, 0x00909246);
        var anims = ZombieScriptAnims(Asd_OfEntity(ent, 0x009092c8).TreeIndex);
        // 00428870 XAnimNotetrackExists: the leaf's notify list holds the name (no list: false).
        var parts = anims.Entries[anim].Parts ?? throw Trap(0x00428870, "XAnimNotetrackExists: the ASD animation is not a leaf (retail reads a null XAnimParts)");
        bool exists = false;
        foreach (var notify in parts.Notify)
            if ((ushort)notify.Name == (ushort)notetrack) { exists = true; break; }
        GscVm.Scr_AddInt(inst, exists ? 1 : 0);
    }

    // ===== t6zm 00908f50: ActorCmd_GetAnimLengthFromASD([state, substate]): numframes / framerate =====
    void ActorCmd_GetAnimLengthFromASD(scr_entref_t self)
    {
        const string command = "ActorCmd_GetAnimLengthFromASD";
        uint actor = Actor_ScriptMethodOwner(self);
        uint ent = mem.U32(actor + 4);
        var at = Asd_StateAndSubStateParams(ent, command, 0x00908fdf);
        ushort anim = Asd_AnimOrError(ent, command, at, 0x0090906b);
        var anims = ZombieScriptAnims(Asd_OfEntity(ent, 0x009090e9).TreeIndex);
        // 006e8a40 XAnimGetLength: fild numframes, fdiv framerate (x87), stored as a float.
        var parts = anims.Entries[anim].Parts ?? throw Trap(0x006e8a40, "XAnimGetLength: the ASD animation is not a leaf (retail reads a null XAnimParts)");
        GscVm.Scr_AddFloat(inst, (float)((double)parts.NumFrames / parts.Framerate));
    }

    // ===== t6zm 009085a0: ActorCmd_SetAimAnimWeights(a, b): entity +98 / +9c =====
    void ActorCmd_SetAimAnimWeights(scr_entref_t self)
    {
        uint actor = Actor_ScriptMethodOwner(self);
        mem.F32(mem.U32(actor + 4) + 0x98) = (float)GscVm.Scr_GetFloat(inst, 0);
        mem.F32(mem.U32(actor + 4) + 0x9c) = (float)GscVm.Scr_GetFloat(inst, 1);
    }

    // ===== t6zm 009060d0: ActorCmd_AnimMode(mode, [clearPath = true]) =====
    // Any mode but "none" clears the path unless the second argument is false. A tag-linked actor whose link blends
    // (tagInfo +0xa) keeps its mode. "nophysics" (8) flags the entity 0x2000; every other mode clears that flag.
    void ActorCmd_AnimMode(scr_entref_t self)
    {
        uint actor = Actor_ScriptMethodOwner(self);
        uint mode = GscVm.Scr_GetConstString(inst, 0);
        bool clearPath = true;
        if (GscVm.Scr_GetNumParam(inst) > 1)
            clearPath = GscVm.Scr_GetInt(inst, 1) != 0;
        if (mode != scr_const["none"] && clearPath)
            Actor_ClearPath(actor);                                                             // 00906142 0054b450
        uint ent = mem.U32(actor + 4);
        uint tag = mem.U32(ent + GL.gentity_t.tagInfo);
        if (tag != 0 && mem.U8(tag + TagBlend) != 0)
            return;
        if (mode == scr_const["nophysics"])
        {
            mem.I32(actor + 0x52c) = 8;
            mem.U32(ent + GE.flags) |= 0x2000;
            return;
        }
        mem.U32(ent + GE.flags) &= ~0x2000u;
        (string Name, int Mode)[] modes =
        [
            ("gravity", 4), ("nogravity", 6), ("angle_deltas", 3), ("pos_deltas", 2), ("zonly_physics", 7),
            ("none", 0), ("normal", 1), ("point_relative", 9), ("noclip", 5), ("slide", 10),
        ];
        foreach (var (name, value) in modes)
            if (mode == scr_const[name])
            {
                mem.I32(actor + 0x52c) = value;
                return;
            }
        GscVm.Scr_Error(inst, "illegal call to animmode()\n", false);
    }

    // ===== t6zm 00906030: ActorCmd_TraverseMode(mode): +51c = gravity 1 / nogravity 2 / noclip 3 =====
    void ActorCmd_TraverseMode(scr_entref_t self)
    {
        uint actor = Actor_ScriptMethodOwner(self);
        uint mode = GscVm.Scr_GetConstString(inst, 0);
        if (mode == scr_const["gravity"]) mem.I32(actor + 0x51c) = 1;
        else if (mode == scr_const["nogravity"]) mem.I32(actor + 0x51c) = 2;
        else if (mode == scr_const["noclip"]) mem.I32(actor + 0x51c) = 3;
        else GscVm.Scr_Error(inst, "traverseMode must be 'gravity', 'nogravity', or 'noclip'\n", false);
    }

    // ===== t6zm 00526980: Actor_FaceVector(orient @ECX, dir @EDX): the desired angles of vectoangles(dir) =====
    void Actor_FaceVector(uint orientation, Vector3 direction)
    {
        Vector3 angles = T6Angles.VecToAngles(direction);                                      // 0052698c 006d9c60
        Actor_SetDesiredAngles(orientation, angles.X, angles.Y);
    }

    // ===== t6zm 00419f30: Actor_ClearScriptOrient (actor @ECX) =====
    // With the script mode already 0 (none) the code orientation is copied over it; otherwise the script orientation
    // becomes the code one. The script mode ends 0.
    void Actor_ClearScriptOrient(uint actor)
    {
        if (mem.I32(actor + 0x1c4) == 0)
            mem.Bytes(actor + 0x1b4, 16).CopyTo(mem.Bytes(actor + 0x1c4, 16));
        else
            mem.Bytes(actor + 0x1c4, 16).CopyTo(mem.Bytes(actor + 0x1b4, 16));
        mem.I32(actor + 0x1c4) = 0;
    }

    // ===== t6zm 009062a0: ActorCmd_OrientMode(mode, [angle / vector], [snap]) =====
    // ScriptOrient (+1c4) mode and desired angles; a positive third argument snaps the code body yaw and the entity's
    // angles to the script yaw (004d4790, 004d55e0).
    void ActorCmd_OrientMode(scr_entref_t self)
    {
        uint actor = Actor_ScriptMethodOwner(self);
        uint script = actor + 0x1c4;
        uint mode = GscVm.Scr_GetConstString(inst, 0);
        Span<float> vector = stackalloc float[3];
        if (mode == scr_const["face_angle"])
        {
            mem.I32(script) = 1;
            float yaw = (float)GscVm.Scr_GetFloat(inst, 1);
            Actor_SetDesiredAngles(script, 0f, yaw);                                            // 00906312 004d0620
        }
        else if (mode == scr_const["face_current"])
        {
            mem.I32(script) = 1;
            mem.F32(actor + 0x1d0) = mem.F32(actor + 0x164);
        }
        else if (mode == scr_const["face_direction"])
        {
            GscVm.Scr_GetVector(inst, 1, vector);
            if (vector[0] == 0f && vector[1] == 0f)
                GscVm.Scr_Error(inst, "cannot face (0, 0, *)", false);
            mem.I32(script) = 1;
            Actor_FaceVector(script, new Vector3(vector[0], vector[1], vector[2]));             // 009063a1 00526980
        }
        else if (mode == scr_const["face_enemy"]) mem.I32(script) = 3;
        else if (mode == scr_const["face_enemy_or_motion"]) mem.I32(script) = 4;
        else if (mode == scr_const["face_goal"]) mem.I32(script) = 6;
        else if (mode == scr_const["face_motion"]) mem.I32(script) = 2;
        else if (mode == scr_const["face_point"])
        {
            GscVm.Scr_GetVector(inst, 1, vector);
            uint ent = mem.U32(actor + 4);
            float dx = vector[0] - mem.F32(ent + GE.r_currentOrigin);
            float dy = vector[1] - mem.F32(ent + GE.r_currentOrigin + 4);
            float dz = vector[2] - mem.F32(ent + GE.r_currentOrigin + 8);
            mem.I32(script) = 1;
            if (dy * dy + dx * dx >= 1f)                                                        // comiss / jb: NaN keeps the angles
                Actor_FaceVector(script, new Vector3(dx, dy, dz));                              // 00906493 00526980
        }
        else if (mode == scr_const["face_default"])
            Actor_ClearScriptOrient(actor);                                                     // 009064a7 00419f30
        else
            GscVm.Scr_Error(inst, "orientMode must be 'face angle', 'face current', 'face direction', 'face enemy', 'face enemy or motion', 'face goal', 'face motion', 'face point', or 'face default'\n'face direction' and 'face point' take a second argument that is a vector giving the way to face\n'face angle' takes a second argument that is a yaw angle\n", false);
        if (GscVm.Scr_GetNumParam(inst) > 2 && GscVm.Scr_GetInt(inst, 2) > 0)
        {
            float yaw = mem.F32(actor + 0x1d0);
            mem.F32(actor + 0x1b4 + 0xc) = T6GrenadeMath.AngleNormalize360(yaw);                // 004d4790: CodeOrient body yaw
            // 004d55e0 Actor_SetBodyAngle: the entity's angles (0, yaw, 0); its trailing Dvar_GetInt read (233c9ac) is
            // discarded by the original.
            uint ent = mem.U32(actor + 4);
            mem.F32(ent + GE.r_currentAngles) = 0f;
            mem.F32(ent + GE.r_currentAngles + 4) = T6GrenadeMath.AngleNormalize360(yaw);
            mem.F32(ent + GE.r_currentAngles + 8) = 0f;
        }
    }

    // ===== t6zm 0084ef60: GScr_GetMoveDelta(anim, [start = 0], [end = 1]) =====
    // The translation of the leaf from start to end (XAnimGetRelDelta 006b7e70); a blend node has none.
    void GScr_GetMoveDelta()
    {
        float start = 0f, end = 1f;
        uint count = GscVm.Scr_GetNumParam(inst);
        if (count != 1)
        {
            if (count != 2)
            {
                end = (float)GscVm.Scr_GetFloat(inst, 2);
                if (0f > end || end > 1f)
                    GscVm.Scr_ParamError(inst, 2, "end time must be between 0 and 1");
            }
            start = (float)GscVm.Scr_GetFloat(inst, 1);
            if (0f > start || start > 1f)
                GscVm.Scr_ParamError(inst, 1, "start time must be between 0 and 1");
        }
        uint anim = GscVm.Scr_GetAnim(inst, 0);
        var anims = ZombieScriptAnims(anim >> 16);                                              // 0084f032 00601380
        Span<float> rot = stackalloc float[2], trans = stackalloc float[3];
        T6XAnimCalc.XAnimGetRelDelta(anims, anim & 0xffff, rot, trans, start, end);             // 0084f03b 006b7e70
        GscVm.Scr_AddVector(inst, trans);
    }

    // ===== t6zm 005530d0: GScr_GetStartOrigin(origin, angles, anim) =====
    // The animation's time-0 translation (XAnimGetAbsDelta) taken into the frame of (angles, origin): 008c54b0
    // MatrixTransformVector43, x = ((axis1.x * t.y + t.x * axis0.x) + axis2.x * t.z) + origin.x.
    void GScr_GetStartOrigin()
    {
        Span<float> origin = stackalloc float[3], angles = stackalloc float[3];
        GscVm.Scr_GetVector(inst, 0, origin);
        GscVm.Scr_GetVector(inst, 1, angles);
        uint anim = GscVm.Scr_GetAnim(inst, 2);
        Span<float> rot = stackalloc float[4], trans = stackalloc float[3], axis = stackalloc float[9];
        T6XAnimCalc.XAnimGetAbsDelta(ZombieScriptAnims(anim >> 16), anim & 0xffff, rot, trans, 0f);   // 00553121 00443a00
        GscBuiltinsCommon.AnglesToAxis(angles, axis);                                           // 0055315a 00429360
        Span<float> result = stackalloc float[3];
        for (int i = 0; i < 3; ++i)
            result[i] = ((axis[3 + i] * trans[1] + trans[0] * axis[i]) + axis[6 + i] * trans[2]) + origin[i];
        GscVm.Scr_AddVector(inst, result);
    }

    // ===== t6zm 004c4eb0: GScr_GetStartAngles(origin, angles, anim) =====
    // AxisToAngles(QuatToAxis(time-0 rotation) * AnglesToAxis(angles)).
    void GScr_GetStartAngles()
    {
        Span<float> origin = stackalloc float[3], angles = stackalloc float[3];
        GscVm.Scr_GetVector(inst, 0, origin);
        GscVm.Scr_GetVector(inst, 1, angles);
        uint anim = GscVm.Scr_GetAnim(inst, 2);
        Span<float> rot = stackalloc float[4], trans = stackalloc float[3];
        T6XAnimCalc.XAnimGetAbsDelta(ZombieScriptAnims(anim >> 16), anim & 0xffff, rot, trans, 0f);   // 004c4f04 00443a00
        Span<float> axis = stackalloc float[9], rotation = stackalloc float[9], combined = stackalloc float[9];
        GscBuiltinsCommon.AnglesToAxis(angles, axis);                                           // 004c4f37 00429360
        T6ServerDObjMath.QuatToAxis(new Quaternion(rot[0], rot[1], rot[2], rot[3]), rotation);   // 004c4f49 0053b670
        for (int i = 0; i < 3; ++i)                                                             // 004c4f63 004497c0 MatrixMultiply
            for (int j = 0; j < 3; ++j)
                combined[i * 3 + j] = (rotation[i * 3] * axis[j] + rotation[i * 3 + 1] * axis[3 + j]) + rotation[i * 3 + 2] * axis[6 + j];
        Span<float> result = stackalloc float[3];
        GscBuiltinsCommon.AxisToAngles(combined, result);                                       // 004c4f75 005872d0
        GscVm.Scr_AddVector(inst, result);
    }

    // ===== t6zm 00579730: vectoyaw(v) =====
    // 0 for (0, 0, *); else (float)atan2(y, x) (CRT, doubles) * 180 * (1 / pi) (SSE), +360 when not >= 0.
    static float Actor_VecToYaw(float x, float y)
    {
        if (y == 0f && x == 0f)
            return 0f;
        float yaw = (float)T6Sse2Atan2.Atan2(y, x);
        yaw *= 180f;                                                                            // c561a4
        yaw *= BitConverter.Int32BitsToSingle(0x3ea2f983);                                      // c5b6e8 1 / pi
        return (yaw >= 0f ? 0f : 360f) + yaw;
    }

    // ===== t6zm 00908440: ActorCmd_GetDeltaTurnYaw -> 00600e90 =====
    // No path: 0. A path found this frame first has its lookahead refreshed twice. Then the lookahead direction's yaw
    // relative to the entity's, wrapped to [-180, 180) in x87 arithmetic (the turn count stored as a float, CRT floor).
    void ActorCmd_GetDeltaTurnYaw(scr_entref_t self)
    {
        uint actor = Actor_ScriptMethodOwner(self);
        float result = 0f;
        if (Actor_HasPath(actor))                                                               // 00600e94 004cb0b0
        {
            uint ent = mem.U32(actor + 4);
            if (mem.I32(actor + 0x914) == level_time)
            {
                for (int pass = 0; pass < 2; ++pass)
                    Path_UpdateLookahead(actor + 0x540, new Vector3(mem.F32(ent + GE.r_currentOrigin),
                        mem.F32(ent + GE.r_currentOrigin + 4), mem.F32(ent + GE.r_currentOrigin + 8)), 0, 0, 1, 1);   // 004fcde0
            }
            float yaw = Actor_VecToYaw(mem.F32(actor + 0x8e8), mem.F32(actor + 0x8ec));        // 00600ef1 00579730
            // fsub / fmul on the x87 stack; fst rounds the turn count to a float, but the floor's argument is the
            // unrounded product + 0.5 (fadd before fstp qword).
            double product = ((double)yaw - mem.F32(ent + GE.r_currentAngles + 4)) * BitConverter.Int32BitsToSingle(0x3b360b61);
            float turns = (float)product;
            result = (float)(((double)turns - Math.Floor(product + 0.5)) * 360.0);
        }
        GscVm.Scr_AddFloat(inst, result);
    }

    // ===== t6zm 009066d0: ActorCmd_GetMotionAngle =====
    // The physics velocity's yaw relative to the entity (when its horizontal speed squared exceeds 1), else the path
    // lookahead direction's, else 0; wrapped to [-180, 180) in SSE arithmetic.
    void ActorCmd_GetMotionAngle(scr_entref_t self)
    {
        uint actor = Actor_ScriptMethodOwner(self);
        uint ent = mem.U32(actor + 4);
        float vx = mem.F32(actor + 0x1b9c), vy = mem.F32(actor + 0x1ba0);
        if (vx * vx + vy * vy > 1f)
            GscVm.Scr_AddFloat(inst, Actor_MotionAngleDelta(Actor_VecToYaw(vx, vy), mem.F32(ent + GE.r_currentAngles + 4)));
        else if (Actor_HasPath(actor))                                                          // 009067d1 004cb0b0
            GscVm.Scr_AddFloat(inst, Actor_MotionAngleDelta(Actor_VecToYaw(mem.F32(actor + 0x8e8), mem.F32(actor + 0x8ec)),
                mem.F32(ent + GE.r_currentAngles + 4)));
        else
            GscVm.Scr_AddFloat(inst, 0f);
    }

    // ===== t6zm 00908380: ActorCmd_SetTalkToSpecies(species...) =====
    // WorldObject flags bits 6..10: "all" sets every bit; otherwise one bit per recognised species name. The original reads
    // parameter 0 on every pass of its loop (once per parameter), so only the first name counts.
    void ActorCmd_SetTalkToSpecies(scr_entref_t self)
    {
        uint actor = Actor_ScriptMethodOwner(self);
        uint mask = 0;
        string[] species = ["dog", "bigdog", "zombie", "zombie_dog"];                           // d65f88
        for (uint i = 0; i < GscVm.Scr_GetNumParam(inst); ++i)
        {
            uint name = GscVm.Scr_GetConstString(inst, 0);
            if (name == scr_const["all"])
            {
                mem.U32(actor) |= 0x7c0;
                return;
            }
            int index = Array.FindIndex(species, s => name == scr_const[s]);
            if (index >= 0)
                mask |= 1u << index;
        }
        mem.U32(actor) ^= ((mask << 6) ^ mem.U32(actor)) & 0x7c0;
    }
}
