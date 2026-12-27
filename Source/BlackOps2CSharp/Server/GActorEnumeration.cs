using T6.Content.Gsc;
using static T6.Content.Gsc.VarType;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    void RegisterActorEnumerationBuiltins()
    {
        // Canonical MP00841d50 -> paired ZM008400e0. Team mask producer,
        // FirstActor005f49e0 / NextActor004e37f0 and IsDog004d52a0 were
        // authenticated in research-bootstrap/getaiarray-retail.txt.
        Fn(0x00841d50, game => game.Scr_GetAIArray(game.ParamTeamMaskOrAll()));
        // Canonical MP00841d30 -> paired ZM008400c0 -> 006f09f0.
        Fn(0x00841d30, game => GscVm.Scr_AddInt(game.inst, game.Actor_FreeCount()));
        // MP00841dd0 -> ZM00840160: one team parameter, optional species.
        Fn(0x00841dd0, game => game.Scr_GetAISpeciesArray());
        // MP008420a0 / ZM00840430 walk the entity table, not the corpse
        // metadata pools. ZM omits MP's additional player-corpse (type 2) arm.
        Fn(0x008420a0, game => game.Scr_GetCorpseArray());
    }

    void Scr_GetCorpseArray()
    {
        bool zombies = (env_.SessionModeState() & 0x10) != 0;
        GscVm.Scr_MakeArray(inst);
        for (int i = 0; i < level_num_entities; ++i)
        {
            uint entity = LevelU32(GL.level_locals_t.gentities) + (uint)i * T6GameMemory.GENTITY_SIZE;
            if (mem.U8(entity + GE.r_inuse) == 0) continue;
            ushort type = mem.U16(entity + GE.s_eType);
            if (type != 0x12 && type != 0xf && (zombies || type != 2)) continue;
            Scr_AddEntity(entity);
            GscVm.Scr_AddArray(inst);
        }
    }

    [HudSuite("zombies-corpse-array")]
    static void ZombiesCorpseArrayRegression(T6HudRig rig)
    {
        using var isolation = rig.Isolate();
        var game = rig.Game;
        uint savedSession = game.env_.SessionModeState(), savedMode = game.env_.GameModeState();
        int[] Query()
        {
            var inst = rig.Inst; var vm = inst.gScrVmPub; int bottom = vm.top;
            vm.outparamcount = 0; vm.inparamcount = 0;
            try
            {
                GscNatives.Function(0x008420a0)(inst);
                var value = inst.vmValues[vm.top]; var glob = inst.gScrVarGlob;
                rig.Check(vm.inparamcount == 1 && value.type == VAR_POINTER &&
                    (glob.objectVariableValue[value.u].w & 0x7f) == VAR_ARRAY,
                    "getcorpsearray returns exactly one real VM array");
                var result = new int[(int)glob.objectVariableValue[value.u].u_f_next];
                for (uint i = 0; i < result.Length; ++i)
                {
                    uint child = GscVariable.FindVariable(inst, value.u, (i + 0xff800000u) & 0xffffff);
                    ref var item = ref glob.childVariableValue[child];
                    rig.Check(item.type == VAR_POINTER && (glob.objectVariableValue[item.u].w & 0x7f) == VAR_ENTITY,
                        "corpse array contains retained entity objects");
                    result[i] = (int)(glob.objectVariableValue[item.u].u_f_next & 0x3fff);
                }
                return result;
            }
            finally
            {
                while (vm.top > bottom)
                {
                    GscVariable.RemoveRefToValue(inst, inst.vmValues[vm.top].type, inst.vmValues[vm.top].u);
                    --vm.top;
                }
                vm.inparamcount = 0;
            }
        }
        try
        {
            game.mem.Bytes(T6GameMemory.EntitiesAddress, 9 * T6GameMemory.GENTITY_SIZE).Clear();
            void Record(int slot, int number, ushort type, byte inUse = 1)
            {
                uint entity = T6GameMemory.Ent(slot);
                game.mem.I32(entity + GE.s_number) = number;
                game.mem.U16(entity + GE.s_eType) = type;
                game.mem.U8(entity + GE.r_inuse) = inUse;
            }
            Record(0, 10, 0xf); Record(1, 11, 2); Record(2, 12, 0x12, 2);
            Record(3, 13, 0xf, 0); Record(4, 14, 16); Record(5, 15, 0x112);
            Record(6, 16, 0x12, 0); Record(7, 17, 0xf); Record(8, 18, 0x12);
            game.level_num_entities = 8;
            byte[] before = game.mem.Bytes(T6GameMemory.EntitiesAddress, 9 * T6GameMemory.GENTITY_SIZE).ToArray();
            rig.SetModes(0x10, 0);
            rig.Check(Query().SequenceEqual(new[] { 10, 12, 17 }),
                "ZM native result uses nonzero inuse, exact 16-bit types, entity s.number and ascending table order");
            rig.SetModes(0, 0);
            rig.Check(Query().SequenceEqual(new[] { 10, 11, 12, 17 }), "MP native result additionally includes type 2");
            rig.Check(game.mem.Bytes(T6GameMemory.EntitiesAddress, 9 * T6GameMemory.GENTITY_SIZE).SequenceEqual(before),
                "enumeration leaves all entity bytes unchanged and does not read the slot beyond num_entities");
            game.level_num_entities = 0;
            rig.Check(Query().Length == 0, "empty table returns an actual empty script array");
            game.level_num_entities = -1;
            rig.Check(Query().Length == 0, "negative signed table count follows native early return");
        }
        finally { rig.SetModes((int)savedSession, (int)savedMode); }
    }

    int Scr_GetSpecies(ushort name)
    {
        // ZM00840070's D65F88 table points to dog, bigdog, zombie,
        // zombie_dog in that order. Its error retains the retail human text.
        if (name == scr_const["all"]) return 4;
        string[] names = ["dog", "bigdog", "zombie", "zombie_dog"];
        for (int i = 0; i < names.Length; ++i)
            if (name == scr_const[names[i]]) return i;
        GscVm.Scr_Error(inst, $"unknown species '{S(sl.SL_ConvertToString(name))}' (should be human, dog, bigdog or all)", false);
        return 4;
    }

    void Scr_GetAISpeciesArray()
    {
        uint count = GscVm.Scr_GetNumParam(inst);
        int teams = count == 0 || (ushort)GscVm.Scr_GetConstString(inst, 0) == scr_const["all"]
            ? AllTeamsMask : 1 << Scr_GetTeam(0);
        int species = count <= 1 ? 4 : Scr_GetSpecies((ushort)GscVm.Scr_GetConstString(inst, 1));
        GscVm.Scr_MakeArray(inst);
        foreach (uint actor in Actor_EventActors(teams))
        {
            if (mem.I32(actor + 0x1bc8) == 0 || mem.U8(actor + 0x1db) != 0 ||
                (species != 4 && species != mem.I32(actor + 0xc))) continue;
            Scr_AddEntity(mem.U32(actor + 4));
            GscVm.Scr_AddArray(inst);
        }
    }

    int Actor_FreeCount()
    {
        uint actors = LevelU32(GL.level_locals_t.actors);
        if (actors == 0)
            throw Trap(0x006f09f0, "Actor_FreeCount: G_InitActors has not established actor storage");
        int free = 0;
        for (uint slot = 0; slot < GameObjectCount; ++slot)
            if ((mem.U8(actors + slot * ActorSize) & 1) == 0) ++free;
        return free;
    }

    IEnumerable<uint> Actor_LiveNonDogEntities(int teamMask)
    {
        foreach (uint actor in Actor_EventActors(teamMask))
        {
            // Retail tests bAlive, bDelayedDeath, then species exactly in
            // this order. Health/entity type are not alternate predicates.
            if (mem.I32(actor + 0x1bc8) == 0 || mem.U8(actor + 0x1db) != 0)
                continue;
            int species = mem.I32(actor + 0xc);
            if (species is 0 or 3) continue;
            yield return mem.U32(actor + 4);
        }
    }

    void Scr_GetAIArray(int teamMask)
    {
        GscVm.Scr_MakeArray(inst);
        foreach (uint entity in Actor_LiveNonDogEntities(teamMask))
        {
            Scr_AddEntity(entity);
            GscVm.Scr_AddArray(inst);
        }
    }

    // Focused native-contract fixture. These records are not natural spawning
    // or gameplay acceptance; the authored Zombies scripts remain the producer.
    [HudSuite("zombies-actor-enumeration")]
    static void ZombiesActorEnumerationRegression(T6HudRig rig)
    {
        using var isolation = rig.Isolate();
        var game = rig.Game;
        game.G_InitActors();
        game.TestInitializeSentientPool();
        rig.CheckResult(rig.CallFn(0x00841d30), "int:32", "initialized actor pool has 32 free slots");

        uint Record(int number, int team, int species = 2, bool alive = true, byte delayedDeath = 0)
        {
            uint entity = T6GameMemory.Ent(number);
            game.mem.U8(entity + GE.r_inuse) = 1;
            game.mem.I32(entity + GE.s_number) = number;
            uint sentient = game.TestSentientAllocate(entity);
            uint actor = game.Actor_Alloc();
            game.mem.U32(actor + 4) = entity;
            game.mem.U32(actor + 8) = sentient;
            game.mem.I32(sentient + 4) = team;
            game.mem.I32(actor + 0xc) = species;
            game.mem.I32(actor + 0x1bc8) = alive ? 1 : 0;
            game.mem.U8(actor + 0x1db) = delayedDeath;
            return actor;
        }

        Record(62, 1);
        Record(63, 2);
        Record(64, 1, alive: false);
        Record(65, 1, delayedDeath: 2);
        Record(66, 1, species: 0);
        Record(67, 1, species: 3);
        uint inactive = Record(68, 1);
        Record(69, 0);
        Record(70, 9);
        Record(71, 33, species: 1);
        game.mem.U8(inactive) &= 0xfe;
        rig.CheckResult(rig.CallFn(0x00841d30), "int:23", "free actor count reads allocation bits, including the inactive released slot");
        uint[] Entities(params int[] numbers) => numbers.Select(T6GameMemory.Ent).ToArray();
        rig.Check(game.Actor_LiveNonDogEntities(AllTeamsMask).SequenceEqual(Entities(62, 63, 71)),
            "all teams mask excludes none/spectator, inactive, dead, delayed death and dog species in pool order");
        rig.Check(game.Actor_LiveNonDogEntities(1 << 1).SequenceEqual(Entities(62, 71)),
            "team filtering retains x86 shift masking for team 33 and non-dog species 1");
        rig.Check(game.Actor_LiveNonDogEntities(1).SequenceEqual(Entities(69)), "explicit none mask includes team zero");
        rig.Check(game.Actor_LiveNonDogEntities(1 << 9).SequenceEqual(Entities(70)), "explicit spectator mask includes team nine");

        foreach (object[] arguments in new object[][] { [], ["all"], ["allies", "axis"], ["none"], ["spectator"] })
        {
            var result = rig.CallFn(0x00841d50, arguments);
            rig.Check(result.Error == null && result.Pushed == 1 && result.Value.StartsWith("object", StringComparison.Ordinal),
                "registered getaiarray returns one script array: " + result);
        }
        rig.CheckResult(rig.CallFn(0x00841d50, "bogus"),
            "error:'bogus' is an illegal team string. Must be allies, axis, team3, team4, team5, team6, team7, team8, none, or spectator.",
            "getaiarray preserves the authenticated team parameter error");
    }
}
