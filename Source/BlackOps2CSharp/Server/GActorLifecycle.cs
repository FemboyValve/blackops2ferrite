using System.Buffers.Binary;
using System.Security.Cryptography;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    // ZM232a798:32 per-actor contexts,0x4f4 bytes each. This is independent
    // of the actor record and owns no foreign image pointers.
    readonly Dictionary<uint, byte[]> actorFinishContexts = [];

    void Actor_InitializeFinishContext(uint actor)
    {
        var context = new byte[0x4f4];
        BinaryPrimitives.WriteInt32LittleEndian(context, 1);
        actorFinishContexts[actor] = context;
    }

    void Actor_RetireFinishContext(uint actor)
    {
        Actor_RetireThinkContext(actor);
        actorFinishContexts.Remove(actor);
    }

    // ZM005fbe50: typeindex is set before authored Main; the per-actor context
    // is initialized after the real entity thread returns and releases its ref.
    void Actor_FinishSpawning(uint actor)
    {
        uint entity = mem.U32(actor + 4);
        string classname = S(sl.SL_ConvertToString(mem.U16(entity + GE.classname)));
        if (!classname.StartsWith("actor_", StringComparison.Ordinal) ||
            !actorTypeIndices.TryGetValue(classname[6..], out byte type) ||
            !actorTypeScripts.TryGetValue(classname[6..], out var scripts))
            throw Trap(0x005fbe50, $"Actor_FinishSpawning: authored type '{classname}' has no precached script owner");
        mem.U16(entity + 0x6a) = type;
        ExecEntThreadAndFree(mem.I32(entity + GE.s_number), scripts.Main);
        Actor_InitializeFinishContext(actor);
        // Native004f9830 is exactly trType==1. DObj contents/bounds use the
        // existing full model owner, including attached collision geometry.
        if (mem.I32(entity + 0x58) != 1) return;
        mem.F32(actor + 0x53c) = 0f;
        mem.U8(entity + GE.r_svFlags) = (byte)((mem.U8(entity + GE.r_svFlags) & ~2) | 4);
        G_AddDObjContentsAndBounds(entity);
    }

    uint Actor_InitAnimationCallback(uint actor)
    {
        // Actual845bd0 installs species2 descriptor23ff4c8; +90 is its
        // zm_init record23ff558. Actual845c80 installs species3 descriptor
        //24001d0; +90 is zm_dog_init2400260. Both contain the real Main handle.
        return mem.I32(actor + 0xc) switch
        {
            2 => g_scr_data.zombieAnim[2],
            3 => g_scr_data.zombieDogAnim[2],
            _ => throw Trap(0x006eda20, "Actor_InitAnimScript: species descriptor is not ported")
        };
    }

    // ZM006eda20. This subowner remains behind the active-spawn guard until
    // perception, handler2 Think and published actor retirement are coherent.
    void Actor_InitAnimScript(uint actor)
    {
        int species = mem.I32(actor + 0xc), state = mem.I32(actor + 0x10);
        if (species != 2 || state != 1)
            throw Trap(0x006eda20, $"Actor_InitAnimScript: species{species}/state{state} Start is not ported");
        uint callback = Actor_InitAnimationCallback(actor);
        if (callback == 0)
            throw Trap(0x006eda20, "Actor_InitAnimScript: authored species initialization script was not loaded");
        uint entity = mem.U32(actor + 4);
        ExecEntThreadAndFree(mem.I32(entity + GE.s_number), callback);
        // Read state again after authored init, matching retail dispatch order.
        if (mem.I32(actor + 0xc) != 2 || mem.I32(actor + 0x10) != 1)
            throw Trap(0x006eda20, "Actor_InitAnimScript: authored initialization changed to an unported species/state Start");
        Actor_ZombieExposedStart(actor);
        mem.I32(entity + GE.nextthink) = level_time == 0 ? 50 : level_time;
        mem.U8(entity + GE.handler) = 2;
    }

    // Actual d663e4[2]=c7caa8; its state1 Start slot is00586660.
    void Actor_ZombieExposedStart(uint actor)
    {
        if (mem.I32(actor + 0x198) != 0)
        {
            mem.U16(actor + 0x229) = 0x101;
            mem.I32(actor + 0x22c) = level_time;
            mem.I32(actor + 0x230) = 500;
        }
        mem.I32(actor + 0xa08) = 0;
        //0057ddd0 stores the substate at the current state stack depth.
        uint depth = mem.U32(actor + 0x40);
        mem.I32(actor + 0x28 + depth * 4) = 100;
    }

    [HudSuite("zombies-actor-lifecycle")]
    static void ZombiesActorLifecycleRegression(T6HudRig rig)
    {
        using var isolation = rig.Isolate();
        var game = rig.Game;
        game.G_InitActors();
        uint actor = game.Actor_Alloc();
        int savedTime = game.level_time;
        game.level_time = 1234;
        try
        {
            for (int scripted = 0; scripted < 2; ++scripted)
            {
                for (uint i = 0; i < ActorSize; ++i) game.mem.U8(actor + i) = unchecked((byte)(i * 17 + 3));
                game.mem.I32(actor + 0x198) = scripted;
                game.mem.I32(actor + 0x40) = 2;
                game.Actor_ZombieExposedStart(actor);
                string hash = Convert.ToHexString(SHA256.HashData(game.mem.Bytes(actor, ActorSize)));
                rig.CheckEqual(hash, scripted == 0 ? "32BCE4E4E97F0491F83F567F5CEF84911DDA28C38AD2A1B9F67F38385D31E80C" :
                    "6238F59E4A3265708E0F62C427A3E7221F42BC560BCE145A43BF7B07A04C4889",
                    $"complete exposed Start record matches unchanged retail bytes (scripted goal{scripted})");
            }
            game.Actor_InitializeFinishContext(actor);
            var context = game.actorFinishContexts[actor];
            rig.Check(context.Length == 0x4f4 && BinaryPrimitives.ReadInt32LittleEndian(context) == 1 &&
                context.AsSpan(4).IndexOfAnyExcept((byte)0) < 0,
                "finish context retains exact0x4f4-byte clear and first word1");
            game.Actor_RetireFinishContext(actor);
            rig.Check(!game.actorFinishContexts.ContainsKey(actor), "finish context retires independently of native addresses");
        }
        finally
        {
            game.level_time = savedTime;
            game.mem.Clear(actor, ActorSize);
            game.G_InitActors();
        }
    }
}
