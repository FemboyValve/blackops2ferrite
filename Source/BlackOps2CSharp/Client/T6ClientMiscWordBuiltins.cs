using System.Buffers.Binary;
using System.Numerics;
using System.Text;
using T6.Content.Gsc;
using T6.Content.Hks;
using T6.Content.Loader;
using T6.Content.LuiCod;

namespace T6.Game;

// Client script builtins that store a word of cg / centity state, the two sound playback controls and queries, and the
// viewmodel effect. Each stored word names its retail readers; a reader the port lacks is noted where the word is kept.
internal static class T6ClientMiscWordBuiltins
{
    internal static void Register()
    {
        // ===== t6mp 007c23f0 (body 00482330): CScr_ForceAmbientRoom =====
        // (localClientNum, enable[, room]) with at least two parameters: 005920d0 stores cg.ambientRoomOverride =
        // SND_HashName(room) when parameter 0 is 1 and a room is given, else 0. The second parameter is read and unused.
        GscNatives.Register(0x007c23f0, (GscBuiltinFunction)(instance =>
        {
            var world = T6ClientEntityQueryBuiltins.World(instance, 0x007c23f0);
            uint count = GscVm.Scr_GetNumParam(instance);
            if (count <= 1) return;
            bool enable = GscVm.Scr_GetInt(instance, 0) == 1;
            GscVm.Scr_GetInt(instance, 1);
            uint hash = count > 2 ? T6SndEmitterCommands.HashName(GscVm.Scr_GetString(instance, 2)) : 0;
            if (world.Engine.cgArray is { } cg) cg.ambientRoomOverride = enable ? hash : 0;
        }));
        // ===== t6mp 007c2480 (body 004823e0): CScr_ForceAmbientPackage =====
        // forceambientroom's twin on cg.ambientPackageOverride (CG_SoundAmbientCheckOverrides 0049f820 reads it).
        GscNatives.Register(0x007c2480, (GscBuiltinFunction)(instance =>
        {
            var world = T6ClientEntityQueryBuiltins.World(instance, 0x007c2480);
            uint count = GscVm.Scr_GetNumParam(instance);
            if (count <= 1) return;
            bool enable = GscVm.Scr_GetInt(instance, 0) == 1;
            GscVm.Scr_GetInt(instance, 1);
            uint hash = count > 2 ? T6SndEmitterCommands.HashName(GscVm.Scr_GetString(instance, 2)) : 0;
            if (world.Engine.cgArray is { } cg) cg.ambientPackageOverride = enable ? hash : 0;
        }));
        // ===== t6mp 0046c6c0 (body 00482950): CScr_SetForceNotSimple =====
        // cg_entities[entnum] flags378[1] |= 0x100.
        GscNatives.Register(0x0046c6c0, (GscBuiltinMethod)((instance, reference) =>
            Entity(instance, reference, 0x0046c6c0).CentityWords(reference.entnum).Flags37c |= 0x100));
        // ===== t6mp 007cf5b0 (body 00493c00): CScr_IsExtraCam =====
        // cg.cameraData.scriptExtraCam.entNum[camIndex] = the entity number; camIndex 0..3.
        GscNatives.Register(0x007cf5b0, (GscBuiltinMethod)((instance, reference) =>
        {
            var cg = Cgame(instance, 0x007cf5b0);
            int index = GscVm.Scr_GetInt(instance, 0);
            if (index is < 0 or >= 4) { GscVm.Scr_Error(instance, $"IsExtraCam: camIndex out of range: {index}", false); return; }
            cg.scriptExtraCamEntNum[index] = reference.entnum;
        }));
        // ===== t6mp 007cf510 (body 00493b40): CScr_SetMultiExtraCamActive =====
        GscNatives.Register(0x007cf510, (GscBuiltinMethod)((instance, reference) =>
            Cgame(instance, 0x007cf510).scriptExtraCamMultiCamRequest = GscVm.Scr_GetInt(instance, 0) != 0));
        // ===== t6mp 007ce630 (body 00492070): CScr_SetTeamFlagAsAway =====
        // (localClientNum, team, away): cg.alliesFlagAway / axisFlagAway (cg + 0x81f6c / + 0x81f70), then the forced CTF
        // carrier HUD update 0069b790(Com_LocalClient_GetControllerIndex(localClientNum), 1).
        GscNatives.Register(0x007ce630, (GscBuiltinFunction)(instance =>
        {
            var cg = Cgame(instance, 0x007ce630);
            if (!T6ClientEntityQueryBuiltins.LocalClient(instance)) return;
            int team = T6ClientObjectiveBuiltins.Team(instance, 1);
            int away = GscVm.Scr_GetInt(instance, 2);
            FlagAway(cg, team, away);
        }));
        // ===== t6mp 007cefd0 (body 00493250): CScr_SetFlagAsAway =====
        // On a flag entity that is valid (centity flags378 bit 2): the team is lerp.faction.teamAndOwnerIndex & 0xf.
        GscNatives.Register(0x007cefd0, (GscBuiltinMethod)((instance, reference) =>
        {
            var world = T6ClientEntityQueryBuiltins.World(instance, 0x007cefd0);
            if (reference.classnum != 0) { GscVm.Scr_Error(instance, "not an entity", false); return; }
            if (reference.client != 0) throw new GscTrapException(0x007cefd0, "setflagasaway has no local-client owner");
            byte[]? image = reference.entnum == world.ClientNum
                ? (world.PredictedEntityFlags & 2) != 0 ? world.PredictedEntityImage : null
                : world.FindPacketEntity(reference.entnum)?.Image;
            if (image == null) { GscVm.Scr_Error(instance, "SetFlagAsAway must be called on a valid entity", false); return; }
            var cg = world.Engine.cgArray ?? throw new GscTrapException(0x007cefd0, "setflagasaway has no cgame owner");
            if (!T6ClientEntityQueryBuiltins.LocalClient(instance)) return;
            int away = GscVm.Scr_GetInt(instance, 1);
            FlagAway(cg, BinaryPrimitives.ReadInt16LittleEndian(image.AsSpan(GL.entityState_s.lerp + GL.LerpEntityState.faction)) & 0xf, away);
        }));
        // ===== t6mp 007c9910 (body 0048b100): CScr_GetMovementType =====
        // The squared speed picks "" (not moving), walk (below 10000), run (below 28900) or sprint. The local player
        // (CG_GetLocalClientFromEntity): the predicted velocity. Any other entity: cg_entities[entnum]'s
        // (nextState.pos.trBase - prevState.pos.trBase) in x and y over the snapshot interval (at least 1 ms). 0
        // without two snapshots.
        GscNatives.Register(0x007c9910, (GscBuiltinMethod)((instance, reference) =>
        {
            var world = T6ClientEntityQueryBuiltins.World(instance, 0x007c9910);
            if (reference.client != 0) throw new GscTrapException(0x007c9910, "getmovementtype has no local-client owner");
            var cg = world.Engine.cgArray ?? throw new GscTrapException(0x007c9910, "getmovementtype has no cgame owner");
            float squared = 0.0f;
            bool local = world.LocalClientUiActive && cg.nextSnap != null && (cg.nextSnap.ps.otherFlags & 6) != 0 &&
                reference.entnum == cg.nextSnap.ps.clientNum;
            if (cg.snap != null && cg.nextSnap != null)
            {
                if (local)
                {
                    byte[] ps = world.PredictedPlayerState;
                    float x = BitConverter.ToSingle(ps, GL.playerState_s.velocity), y = BitConverter.ToSingle(ps, GL.playerState_s.velocity + 4),
                        z = BitConverter.ToSingle(ps, GL.playerState_s.velocity + 8);
                    squared = x * x + y * y + z * z;
                }
                else
                {
                    byte[] image = world.RequireEntity(reference.entnum).Image;
                    int trBase = GL.LerpEntityState.pos + GL.trajectory_t.trBase;
                    int milliseconds = unchecked(cg.nextSnap.serverTime - cg.snap.serverTime);
                    if (milliseconds <= 0) milliseconds = 1;
                    float scale = 1.0f / ((float)milliseconds * 0.001f);
                    float x = (BitConverter.ToSingle(image, GL.entityState_s.lerp + trBase) -
                        BitConverter.UInt32BitsToSingle(world.Motion.PreviousLerpWord(reference.entnum, trBase))) * scale;
                    float y = (BitConverter.ToSingle(image, GL.entityState_s.lerp + trBase + 4) -
                        BitConverter.UInt32BitsToSingle(world.Motion.PreviousLerpWord(reference.entnum, trBase + 4))) * scale;
                    float z = scale * 0.0f;
                    squared = y * y + x * x + z * z;
                }
            }
            var names = instance.scr_const!;
            GscVm.Scr_AddConstString(instance, 0.0f < squared ? squared < 10000.0f ? names["walk"]
                : 28900.0f <= squared ? names["sprint"] : names["run"] : names["_"]);
        }));
        // ===== t6mp 007cbe70 (body 0048ec30): CScr_GetAnimStateCategory =====
        // Only an actor (0x10) or actor corpse (0x12) may be asked; reads s_animStateCategories[s_animStateNames[state & ~0x100].category].
        GscNatives.Register(0x007cbe70, (GscBuiltinMethod)((instance, reference) =>
        {
            var world = T6ClientEntityQueryBuiltins.World(instance, 0x007cbe70);
            if (T6ClientEntityQueryBuiltins.Centity(instance, world, reference, 0x007cbe70) is not { } image) return;
            if (BinaryPrimitives.ReadInt16LittleEndian(image.AsSpan(GL.entityState_s.eType)) is not (0x10 or 0x12))
            {
                GscVm.Scr_Error(instance, "GetAnimStateCategory() can only be called on actors", false);
                return;
            }
            int state = BinaryPrimitives.ReadInt16LittleEndian(image.AsSpan(GL.entityState_s.un2)) & ~0x100;
            if ((uint)state < (uint)AnimStateCategoriesByState.Length && instance.scr_const is { } names)
            {
                ushort categoryConst = names[AnimStateCategoryNames[AnimStateCategoriesByState[state]]];
                if (categoryConst != 0)
                {
                    GscVm.Scr_AddString(instance, instance.sl.SL_ConvertToString(categoryConst));
                    return;
                }
            }
            GscVm.Scr_AddString(instance, "\0"u8);
        }));

        // ===== t6mp 007bf6d0 (body 0047c250): CScr_GetPlaybackTime =====
        // 0067e510: playedMs of the g_snd.playbacks record whose id is the parameter, 0 when none has it.
        GscNatives.Register(0x007bf6d0, (GscBuiltinFunction)(instance =>
        {
            var world = T6ClientEntityQueryBuiltins.World(instance, 0x007bf6d0);
            GscVm.Scr_AddInt(instance, world.SoundPlaybacks.PlayedMs(GscVm.Scr_GetInt(instance, 0)));
        }));
        // ===== t6mp 00605830 (body 0047c500): CScr_StopSound =====
        // 0043f770: with the sound system initialized, SND command 0x12 (SND_COMMAND_STOP_PLAYBACK) for the playback id,
        // consumed by SNDL_StopPlayback (server 007ca410, snd_local.cpp 965).
        GscNatives.Register(0x00605830, (GscBuiltinFunction)(instance =>
        {
            var world = T6ClientEntityQueryBuiltins.World(instance, 0x00605830);
            int id = GscVm.Scr_GetInt(instance, 0);
            world.AudioContext.Playback(0x0043f770)?.StopPlayback(id);
        }));
        // ===== t6mp 007bf530 (body 0047bf90): CScr_SetSoundVolume =====
        // (id, volume): a NaN / infinite volume is the script error; 00483fe0 queues SND command 0xe (playback
        // attenuation) when the sound system is initialized.
        GscNatives.Register(0x007bf530, (GscBuiltinFunction)(instance => PlaybackVolume(instance, 0x007bf530, 0x00483fe0, "setsoundvolume cannot be NAN.",
            static (control, id, value) => control.SetPlaybackAttenuation(id, value))));
        // ===== t6mp 007bf5f0 (body 0047c0d0): CScr_SetSoundVolumeRate =====
        // As setsoundvolume with SND command 0xf (playback attenuation rate, 0051dbb0).
        GscNatives.Register(0x007bf5f0, (GscBuiltinFunction)(instance => PlaybackVolume(instance, 0x007bf5f0, 0x0051dbb0, "setsoundvolumerate cannot be NAN.",
            static (control, id, value) => control.SetPlaybackAttenuationRate(id, value))));
        // ===== t6mp 007bf590 (body 0047c030): CScr_SetSoundPitch =====
        // (id, pitch): a NaN / infinite pitch is the script error; queues SND command 0x10 (playback pitch) when the sound
        // system is initialized.
        GscNatives.Register(0x007bf590, (GscBuiltinFunction)(instance => PlaybackVolume(instance, 0x007bf590, 0x0047c030, "setsoundpitch cannot be NAN.",
            static (control, id, value) => control.SetPlaybackPitch(id, value))));
        // ===== t6mp 007bf650 (body 0047c170): CScr_SetSoundPitchRate =====
        // As setsoundpitch with SND command 0x11 (playback pitch rate).
        GscNatives.Register(0x007bf650, (GscBuiltinFunction)(instance => PlaybackVolume(instance, 0x007bf650, 0x0047c170, "setsoundpitchrate cannot be NAN.",
            static (control, id, value) => control.SetPlaybackPitchRate(id, value))));

        // ===== t6mp 007cb6a0 (body 0048e110): CScr_PlayViewmodelFX =====
        // (localClientNum, effect, tag): CG_PlayBoltedEffect(cgs.fxs[effect], the view DObj handle 0x700 + localClientNum,
        // tag). Retail indexes cgs.fxs without a range test.
        GscNatives.Register(0x007cb6a0, (GscBuiltinFunction)(instance =>
        {
            var world = T6ClientEntityQueryBuiltins.World(instance, 0x007cb6a0);
            if (!T6ClientEntityQueryBuiltins.LocalClient(instance)) return;
            int effect = GscVm.Scr_GetInt(instance, 1);
            uint tag = GscVm.Scr_GetConstString(instance, 2);
            if (tag == 0) { GscVm.Scr_Error(instance, "PlayViewmodelFX(): unable to find viewmodel tag.\n", false); return; }
            if (effect is < 0 or >= 196)
                throw new GscTrapException(0x007cb6a0, $"playviewmodelfx effect {effect} reads past cgs.fxs[196]");
            var fx = world.ScriptFx;
            GscVm.Scr_AddInt(instance, fx.PlayOnTag(fx.Definition(effect), 0x700,
                Encoding.Latin1.GetString(instance.sl.SL_ConvertToString(tag)).TrimEnd('\0')));
        }));
        // ===== t6mp 004acc30 (body 00477730): CScr_BulletTracer =====
        // (start, end): Tracer_Spawn (00756550 / 0063d950) for the primary local client, no entity and weapon 0.
        GscNatives.Register(0x004acc30, (GscBuiltinFunction)(instance =>
        {
            var world = T6ClientEntityQueryBuiltins.World(instance, 0x004acc30);
            Span<float> start = stackalloc float[3], end = stackalloc float[3];
            GscVm.Scr_GetVector(instance, 0, start);
            GscVm.Scr_GetVector(instance, 1, end);
            world.SpawnBulletTracer(new(start[0], start[1], start[2]), new(end[0], end[1], end[2]));
        }));
    }

    // s_animStateCategories[8] (t6mp 00bb63a8, ghidra_data_definitions.cpp 139486..139493).
    static readonly string[] AnimStateCategoryNames =
    [
        "init", "stop", "move", "combat", "pain", "death", "flashed", "traverse",
    ];

    // s_animStateNames[47].category (t6mp 00bb63c8, ghidra_data_image.cpp 153132..153144):
    // 0: idle (init); 1..13: move_* (move); 14..17: stop_* (stop); 18..26: pain_* (pain);
    // 27..30: death_* (death); 31: flashed (flashed); 32..39: combat_* (combat); 40..46: traverse_* (traverse).
    static readonly byte[] AnimStateCategoriesByState =
    [
        0,
        2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2,
        1, 1, 1, 1,
        4, 4, 4, 4, 4, 4, 4, 4, 4,
        5, 5, 5, 5,
        6,
        3, 3, 3, 3, 3, 3, 3, 3,
        7, 7, 7, 7, 7, 7, 7,
    ];

    // cg.alliesFlagAway / cg.axisFlagAway (LuiCodCgame.ctfFlagState), then the HUD's forced CTF carrier update.
    static void FlagAway(LuiCodCgame cg, int team, int away)
    {
        if (team == 1) cg.ctfFlagState[0] = away != 0 ? 1 : 0;
        else if (team == 2) cg.ctfFlagState[1] = away != 0 ? 1 : 0;
        LuiCod.CG_FlagAwayChanged(LuiCodSeam.Com_LocalClient_GetControllerIndex(0));
    }

    // The queued command reaches SNDL_SetPlaybackAttenuation / SNDL_SetPlaybackPitch (server 007ca290 / 007ca320) or the
    // SND_CommandProcess rate cases (server 007cdcbc / 007cdcec) through the playback owner.
    static void PlaybackVolume(GscInstance instance, uint address, uint publisher, string error,
        Action<IT6SndPlaybackControl, int, float> command)
    {
        var world = T6ClientEntityQueryBuiltins.World(instance, address);
        float value = (float)GscVm.Scr_GetFloat(instance, 1);
        uint bits = BitConverter.SingleToUInt32Bits(value);
        if ((bits & 0x7f800000) == 0x7f800000) { GscVm.Scr_ParamError(instance, 0, error); return; }
        int id = GscVm.Scr_GetInt(instance, 0);
        if (world.AudioContext.Playback(publisher) is { } control) command(control, id, value);
    }

    static LuiCodCgame Cgame(GscInstance instance, uint address) =>
        T6ClientEntityQueryBuiltins.World(instance, address).Engine.cgArray ??
        throw new GscTrapException(address, "client state builtin has no cgame owner");

    // cg_entities[entnum] of a method that indexes the centity array directly (no class or predicted-entity test).
    static T6ClientScriptWorld Entity(GscInstance instance, scr_entref_t reference, uint address)
    {
        var world = T6ClientEntityQueryBuiltins.World(instance, address);
        if (reference.client != 0) throw new GscTrapException(address, "Client entity method has no local-client owner.");
        world.RequireEntity(reference.entnum);
        return world;
    }
}

internal sealed partial class T6ClientScriptWorld
{
    // A centity word client scripts set that no cgame owner in the port reads yet: Flags37c is centity flags378[1].
    // setforcenotsimple sets 0x100; its reader is CG_ScriptMover (recovered 00435b80, source_part24.cpp 1276: the model
    // is not drawn through the simple (static) path).
    // It is kept per entity number for the life of this world (one level); retail also clears it when it zeroes the
    // centity (CG_Free of a client script entity, a new packet incarnation), which no reader here can observe yet.
    internal sealed class CentityWordState { internal uint Flags37c; }
    readonly Dictionary<int, CentityWordState> centityWords = [];
    internal CentityWordState CentityWords(int number)
    {
        if (!centityWords.TryGetValue(number, out var words)) centityWords[number] = words = new();
        return words;
    }

    // ===== t6mp 00756550 / 0063d950: Tracer_Spawn + CG_AllocLocalEntity (00448100, 128-entry ring) =====
    // Stores the active LE_MOVING_TRACER (2) local entities spawned by CScr_BulletTracer (weapon 0, instigator null).
    internal const int LocalEntityMovingTracer = 2;
    internal const int MaxClientLocalEntities = 128;

    internal sealed class ClientLocalEntity
    {
        internal int LeType;
        internal int EndTime;
        internal byte TrType;
        internal int TrTime;
        internal Vector3 TrBase;
        internal Vector3 TrDelta;
        internal float ClipDist;
        internal bool IsClientEmitter;
        internal float Length;
        internal float Width;
        internal float ScrewDist;
        internal float ScrewRadius;
        internal uint Material;
        internal float FadeTime;
        internal float FadeScale;
        internal float TexRepeatRate;
        internal readonly uint[] Colors = new uint[5];
    }

    readonly List<ClientLocalEntity> activeLocalEntities = [];
    internal IReadOnlyList<ClientLocalEntity> ActiveLocalEntities => activeLocalEntities;

    internal void SpawnBulletTracer(Vector3 start, Vector3 end)
    {
        float dx = end.X - start.X, dy = end.Y - start.Y, dz = end.Z - start.Z;
        float dist = MathF.Sqrt(dy * dy + dx * dx + dz * dz);
        float denom = 0.0f <= -dist ? 1.0f : dist;
        float invDist = 1.0f / denom;
        if (5.0f >= dist) return; // originCorrection (00ad3ca8) = 5.0f

        int tracerType = 0; // TRACERTYPE_LASER
        uint material = 0;
        float speed = 1000.0f, beamLength = 0f, beamWidth = 0f, screwRadius = 0f, screwDist = 0f;
        float fadeTime = 0f, fadeScale = 0f, texRepeatRate = 0f;
        Span<uint> packedColors = stackalloc uint[5];

        var tracerAsset = game.Database.Find(XAssetType.Tracer, "defaulttracer");
        if (tracerAsset != null && tracerAsset.Header != 0)
        {
            var mem = game.Database.Memory;
            uint def = tracerAsset.Header;
            tracerType = mem.I32(def + L.TracerDef.type);
            material = mem.U32(def + L.TracerDef.material);
            speed = mem.F32(def + L.TracerDef.speed);
            beamLength = mem.F32(def + L.TracerDef.beamLength);
            beamWidth = mem.F32(def + L.TracerDef.beamWidth);
            screwRadius = mem.F32(def + L.TracerDef.screwRadius);
            screwDist = mem.F32(def + L.TracerDef.screwDist);
            fadeTime = mem.F32(def + L.TracerDef.fadeTime);
            fadeScale = mem.F32(def + L.TracerDef.fadeScale);
            texRepeatRate = mem.F32(def + L.TracerDef.texRepeatRate);
            for (int i = 0; i < 5; ++i)
            {
                uint c = def + L.TracerDef.colors + (uint)(i * 16);
                packedColors[i] = PackVertexColor(mem.F32(c), mem.F32(c + 4), mem.F32(c + 8), mem.F32(c + 12));
            }
        }

        // CG_AllocLocalEntity: 128-entry ring; evicts the oldest active local entity when full.
        if (activeLocalEntities.Count >= MaxClientLocalEntities)
            activeLocalEntities.RemoveAt(0);
        var le = new ClientLocalEntity
        {
            LeType = LocalEntityMovingTracer,
            ClipDist = dist,
            IsClientEmitter = false,
            Length = beamLength,
            Width = beamWidth,
            ScrewDist = screwDist,
            ScrewRadius = screwRadius,
            Material = material,
            TrType = 3, // TR_LINEAR
            TrBase = start,
        };
        for (int i = 0; i < 5; ++i) le.Colors[i] = packedColors[i];

        var cg = engine.cgArray;
        int frametime = cg?.frametime ?? 0;
        int jitter = frametime == 0 ? 0 : (HksCrt.rand() % frametime) / 2;
        int trTime = (cg?.time ?? 0) - jitter;
        float durationMs, velScale;
        if (tracerType == 0) // TRACERTYPE_LASER
        {
            velScale = speed;
            durationMs = speed != 0f ? (dist * 1000.0f) / speed : 0f;
            le.FadeTime = 0f;
            le.FadeScale = 0f;
            le.TexRepeatRate = 0f;
        }
        else // TRACERTYPE_SMOKE
        {
            le.FadeTime = fadeTime;
            le.FadeScale = fadeScale;
            le.TexRepeatRate = texRepeatRate;
            durationMs = fadeTime * 1000.0f;
            velScale = 0.1f; // MINIMUM_Z_NEAR_DEPTHHACK (00ab63ac)
        }
        le.TrTime = trTime;
        le.EndTime = (int)durationMs + trTime;
        le.TrDelta = new(dx * invDist * velScale, dy * invDist * velScale, dz * invDist * velScale);
        activeLocalEntities.Add(le);
    }

    static uint PackVertexColor(float r, float g, float b, float a)
    {
        static byte ToByte(float v) => (byte)Math.Clamp((int)(v * 255.0f), 0, 255);
        return (uint)(ToByte(r) | (ToByte(g) << 8) | (ToByte(b) << 16) | (ToByte(a) << 24));
    }
}
