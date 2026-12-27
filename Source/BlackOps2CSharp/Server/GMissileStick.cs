using System.Numerics;
using T6.Content.Gsc;

namespace T6.Game;

// ============================================================================
// A missile that ends attached to what it hit, from the t6mp image (the rebuilt server source, source_part08 / 34 / 125, is the map):
//
//   MapHitLocationToRagdollBoneName  t6mp 006a6520  the bone a hit location attaches to
//   G_DObjGetWorldTagPos             t6mp 0062c2a0  the world position of an entity's tag
//   AttachMissileToEntity            t6mp 00831a80  a blade (rotateType 1) is placed at the bone, facing along its flight
//   StickMissile                     t6mp 00831c30  a sticky grenade against a player / vehicle
//   AttachBoltGrenade                t6mp 00835080  the grenade an exploding bolt spawns is linked to what the bolt hit
//   createRetrieveableProjectile     t6mp 00832000  the "stationary" notify of a retrievable projectile (hatchet, ballistic knife)
//   the bolt impact                  t6mp 008364d4..008366c8 (inside MissileImpact 008351d0)
//
// t6mp 00602460 is the link the missile code calls: EntLinkTo_Internal (0086c590) and, when it linked, the child's axis and origin in
// the parent's space (G_CalcTagAxis). Actors are not ported: every actor arm is a loud trap at its t6mp address.
// ============================================================================

internal sealed partial class T6ServerGame
{
    const uint MissileDestructibleBounceCount = 0x288;   // missile union +0x5c: the bounces off destructibles (more than 4 are silent)
    const uint MissileTeamAndOwnerIndex = 0x7a;          // s.lerp.faction.teamAndOwnerIndex: owner client << 4 | team

    // ===== t6mp 006a6520: MapHitLocationToRagdollBoneName(hitLoc, boneName) =====
    // The jump table 006a6620 over hitLoc - 1; the torso middle (5) and the gun (19) have no bone. SL_FindLowercaseString (00576560)
    // answers 0 for a name no model interned.
    ushort MapHitLocationToRagdollBoneName(int hitLocation)
    {
        string? name = hitLocation switch
        {
            1 or 2 => "j_head",                                                                 // 006a6540
            3 => "j_neck",                                                                      // 006a6551
            4 => "j_spineupper",                                                                // 006a6562
            6 => "j_spinelower",                                                                // 006a6573
            7 => "j_elbow_ri",                                                                  // 006a6584
            8 => "j_elbow_le",                                                                  // 006a6595
            9 or 11 => "j_wrist_ri",                                                            // 006a65a6
            10 or 12 => "j_wrist_le",                                                           // 006a65b7
            13 => "j_knee_ri",                                                                  // 006a65c8
            14 => "j_knee_le",                                                                  // 006a65d9
            15 or 17 => "j_ankle_ri",                                                           // 006a65ea
            16 or 18 => "j_ankle_le",                                                           // 006a65fb
            20 => "tag_weapon_left",                                                            // 006a660c
            _ => null,                                                                          // 006a661b
        };
        return name == null ? (ushort)0 : FindBoneNameString(name);
    }

    readonly HashSet<string> modelBoneNames = new(StringComparer.Ordinal);

    /// <summary>SL_FindLowercaseString (t6mp 00576560) of a bone name. Retail has one string table: a loaded model's bone names are
    /// script strings, so the lookup finds every bone name any loaded model has. Here the zone loader's script strings are a table of
    /// their own (XAssetDatabase.ScriptStringHandle), so a name the VM's table lacks is looked for among the loaded models' bones and
    /// then given its VM handle (HitPartString, the handle the hit traces use for bone names).</summary>
    ushort FindBoneNameString(string name)
    {
        uint found = sl.SL_FindLowercaseString(Z(name));
        if (found != 0)
            return (ushort)found;
        if (!modelBoneNames.Contains(name))
        {
            bool loaded = false;
            foreach (var asset in Database.AssetsOfType(T6.Content.Loader.XAssetType.XModel))
            {
                if (Database.IsDefault(T6.Content.Loader.XAssetType.XModel, asset.Name))
                    continue;
                foreach (var bone in PoseSampler.Model(asset.Header).Bones)
                    if (bone.Name.Equals(name, StringComparison.Ordinal))
                    {
                        loaded = true;
                        break;
                    }
                if (loaded)
                    break;
            }
            if (!loaded)
                return 0;
            modelBoneNames.Add(name);
        }
        return HitPartString(name);
    }

    // ===== t6mp 0062c2a0: G_DObjGetWorldTagPos(ent, tagName, pos) =====
    // False (pos untouched) without the bone; else the bone's model-space translation through the entity's axis and origin
    // (MatrixTransformVector43 005f0230: (x * m0 + y * m3) + z * m6, + m9).
    bool G_DObjGetWorldTagPos(uint ent, ushort tagName, out Vector3 pos)
    {
        pos = default;
        int index = SV_DObjGetBoneIndex(ent, tagName);                                          // 0062c2b0 00678630
        if (index < 0)
            return false;                                                                       // 0062c2bc
        Vector3 t = ServerDObjBoneSample(ent, index).Translation;                               // 0062c2c0 00573d70, 0062c2c6 00495650 (+0x10)
        Span<float> axis = stackalloc float[9];
        GscBuiltinsCommon.AnglesToAxis(ReadVec(ent + GE.r_currentAngles), axis);                // 0062c2ec 004d01f0
        float ox = mem.F32(ent + GE.r_currentOrigin), oy = mem.F32(ent + GE.r_currentOrigin + 4), oz = mem.F32(ent + GE.r_currentOrigin + 8);
        float x = axis[3] * t.Y + t.X * axis[0];                                                // 005f0238..005f024e
        x += axis[6] * t.Z;
        x += ox;
        float y = axis[1] * t.X + axis[4] * t.Y;                                                // 005f0269..005f027c
        y += axis[7] * t.Z;
        y += oy;
        float z = axis[2] * t.X + axis[5] * t.Y;                                                // 005f0298..005f02ab
        z += axis[8] * t.Z;
        z += oz;
        pos = new Vector3(x, y, z);
        return true;
    }

    /// <summary>t6mp 00602460: EntLinkTo_Internal (0086c590) and, when it linked, the child's axis and origin in the parent's space.</summary>
    bool MissileLinkTo(uint ent, uint parent, ushort tagName)
    {
        if (!G_EntLinkTo(ent, parent, tagName))
            return false;                                                                       // 00602484
        G_CalcTagAxis(ent, false);                                                              // 0060248e..006024fb
        return true;
    }

    /// <summary>g_scr_data.playerCorpseInfo[ps.corpseIndex].entnum of a client (t6mp table 0242afdc, 0x820 each).</summary>
    int PlayerCorpseEntnum(uint client)
    {
        int index = mem.I32(client + (uint)GL.playerState_s.corpseIndex);
        if ((uint)index >= (uint)playerCorpses.Length)
            throw Trap(0x00831c90, $"playerCorpseInfo: the client's corpse index {index} is outside the four corpse records (retail reads past the table)");
        return playerCorpses[index].Entity;
    }

    // ===== t6mp 00831a80: AttachMissileToEntity(missile, entnum, boneName, hitLocation, velocity) (esi = missile, eax = entnum) =====
    // Only a blade (rotateType 1: the hatchet) is moved: it faces along its horizontal flight and sits behind the bone it hit, 5 units
    // for the head / neck, 2 for the limbs, 7.5 for the torso.
    void AttachMissileToEntity(uint missile, int entnum, ushort boneName, int hitLocation, Vector3 velocity)
    {
        if ((uint)entnum > 0x3ff || entnum == 0x3ff || boneName == 0)
            return;                                                                             // 00831a90..00831aa4
        if (WeaponDefs.Def(mem.U32(missile + (uint)GL.entityState_s.weapon)).rotateType != 1)
            return;                                                                             // 00831ac1
        bool found = G_DObjGetWorldTagPos(T6GameMemory.Ent(entnum), boneName, out Vector3 tagPos);   // 00831ae1 0062c2a0
        // 00831ae6..00831b09: Vec3Normalize (004299a0) of the horizontal velocity.
        float dx = velocity.X, dy = velocity.Y, dz = 0.0f;
        float inverse = T6PmoveShared.InverseLength((dx * dx + dy * dy) + dz * dz, out _);
        dx *= inverse;
        dy *= inverse;
        dz *= inverse;
        mem.F32(missile + GE.r_currentAngles) = 0.0f;                                           // 00831b18..00831b28
        mem.F32(missile + GE.r_currentAngles + 4) = 0.0f;
        mem.F32(missile + GE.r_currentAngles + 8) = 0.0f;
        mem.F32(missile + GE.r_currentAngles + 4) = T6PmoveShared.VecToYaw(dy, dx);             // 00831b30 005d9310
        uint apos = missile + GE.s_apos;
        mem.F32(apos + TrajectoryBase) = mem.F32(missile + GE.r_currentAngles);                 // 00831b3b..00831b5a
        mem.F32(apos + TrajectoryBase + 4) = mem.F32(missile + GE.r_currentAngles + 4);
        mem.F32(apos + TrajectoryBase + 8) = mem.F32(missile + GE.r_currentAngles + 8);
        if (hitLocation == 0)
            return;                                                                             // 00831b5d
        if (!found)
            throw Trap(0x00831ae1, "AttachMissileToEntity: the entity has no such bone (retail places the blade from an uninitialised local)");
        float scale = hitLocation switch
        {
            >= 1 and <= 3 => 5.0f,                                                              // 00831bae [c11124]
            >= 7 and <= 18 => 2.0f,                                                             // 00831bb8 [d30a00]
            _ => 7.5f,                                                                          // 00831bc2 [c4cd8c]
        };
        G_SetOrigin(missile, [-dx * scale + tagPos.X, -dy * scale + tagPos.Y, -dz * scale + tagPos.Z]);   // 00831b80..00831c00 006c4420
    }

    // ===== t6mp 00831c30: StickMissile(ent, other, weapDef, trace, hitLocation, velocity) (eax = ent, edi = other, edx = weapDef) =====
    // 1 when the missile stuck to the entity it hit. The world never sticks here (BounceMissile rests a sticky grenade on it); a player
    // (not a team mate of an impact grenade) and a vehicle are linked to. A stick through a riot shield (hitLocation 0x14) also notifies
    // "stuck_to_shield" (owner, shield bearer).
    int StickMissile(uint ent, uint other, T6WeaponDef def, T6MissileTrace trace, int hitLocation, Vector3 velocity)
    {
        uint client = mem.U32(other + GE.client);
        int stuck;
        if (client != 0 && !(hitLocation == 0x14 && def.stickiness != 1))                       // 00831c44..00831c5a
        {
            int team = mem.I32(client + GCH.ClientStateTeam);
            if (team == mem.I32(ent + GrenadeTeam) && !def.timedDetonation && team != 0)
                return 0;                                                                       // 00831c60..00831c83: a thrower's team mate
            int entnum = mem.I32(other + GE.s_number);                                          // 00831c84
            if (mem.I32(client + (uint)GL.playerState_s.pm_type) == 10)
            {
                int corpse = PlayerCorpseEntnum(client);                                        // 00831c90..00831c9c
                if (corpse >= 0)
                    entnum = corpse;                                                            // 00831ca6
            }
            mem.I32(ent + GE.flags) |= 0x1000;                                                  // 00831cac
            ushort bone = MapHitLocationToRagdollBoneName(hitLocation);                         // 00831cc4 006a6520
            AttachMissileToEntity(ent, entnum, bone, hitLocation, velocity);                    // 00831cda 00831a80
            uint parent = mem.I32(mem.U32(other + GE.client) + (uint)GL.playerState_s.pm_type) == 10
                ? T6GameMemory.Ent(entnum) : other;                                             // 00831cdf..00831d06
            MissileLinkTo(ent, parent, bone);                                                   // 00831d08 00602460
            mem.U8(ent + GE.s_pos) = 0;                                                         // 00831d13
            Scr_AddEntity(other);                                                               // 00831d17 006a4790
            GscVm.Scr_NotifyNum(inst, mem.I32(ent + GE.s_number), 0, scr_const["stuck_to_player"], 1);   // 00831d27 00415b40
            stuck = 1;
        }
        else if (mem.U32(other + (uint)GL.gentity_t.actor) != 0)
        {
            // source_part125.cpp 005aa270 (t6mp 00831d34): sticking a missile to an actor.
            uint sentient = mem.U32(other + (uint)GL.gentity_t.sentient);
            if (sentient != 0)
            {
                int team = mem.I32(sentient + 4);
                if (team == mem.I32(ent + GrenadeTeam) && !def.timedDetonation && team != 0)
                    return 0;
            }
            mem.I32(ent + GE.flags) |= 0x1000;
            ushort bone = MapHitLocationToRagdollBoneName(hitLocation);
            int otherNum = mem.I32(other + GE.s_number);
            AttachMissileToEntity(ent, otherNum, bone, hitLocation, velocity);
            bool linked = (trace.PartName != 0 && MissileLinkTo(ent, other, trace.PartName))
                || (bone != 0 && MissileLinkTo(ent, other, bone));
            if (!linked)
            {
                ushort kneeTag = (ushort)sl.SL_FindLowercaseString(B("j_knee_ri"));
                if ((uint)otherNum < 0x400 && otherNum != 0x3ff && kneeTag != 0 && def.rotateType == 1 &&
                    G_DObjGetWorldTagPos(other, kneeTag, out Vector3 tagPos))
                {
                    Vector3 horiz = new(velocity.X, velocity.Y, 0.0f);
                    float len = horiz.Length();
                    if (len > 0.0f)
                        horiz /= len;
                    Span<float> angles = stackalloc float[3];
                    GscVmMath.vectoangles([horiz.X, horiz.Y, 0.0f], angles);
                    float yaw = angles[1];
                    mem.F32(ent + GE.r_currentAngles) = 0.0f;
                    mem.F32(ent + GE.r_currentAngles + 4) = yaw;
                    mem.F32(ent + GE.r_currentAngles + 8) = 0.0f;
                    mem.F32(ent + GE.s_apos + TrajectoryBase) = 0.0f;
                    mem.F32(ent + GE.s_apos + TrajectoryBase + 4) = yaw;
                    mem.F32(ent + GE.s_apos + TrajectoryBase + 8) = 0.0f;
                    Vector3 origin = tagPos - horiz * 2.0f;                                     // DCONSTcg_hudLegacySplitscreenScale = 2.0
                    G_SetOrigin(ent, [origin.X, origin.Y, origin.Z]);
                }
                MissileLinkTo(ent, other, kneeTag);
            }
            mem.U8(ent + GE.s_pos) = 0;
            stuck = 1;
        }
        else if (mem.U32(other + (uint)GL.gentity_t.vehicle) == 0 || def.stickiness == 5)
            stuck = 0;                                                                          // 00831f3b..00831f4a: the world, or flesh-only stickiness
        else
        {
            mem.I32(ent + GE.flags) |= 0x1000;                                                  // 00831f4c
            if (!MissileLinkTo(ent, other, trace.PartName))                                     // 00831f5d
                MissileLinkTo(ent, other, 0);                                                   // 00831f6c
            mem.U8(ent + GE.s_pos) = 0;                                                         // 00831f74
            stuck = 1;
        }
        if (hitLocation == 0x14 && stuck != 0)
        {
            ushort owner = mem.U16(ent + GE.r_ownerNum);
            if (owner != 0)
                Scr_AddEntity(T6GameMemory.Ent(owner - 1));                                     // 00831f9e
            else
                GscVm.Scr_AddUndefined(inst);
            Scr_AddEntity(other);                                                               // 00831fa6
            GscVm.Scr_NotifyNum(inst, mem.I32(ent + GE.s_number), 0, scr_const["stuck_to_shield"], 2);   // 00831fb6
        }
        return stuck;
    }

    // ===== t6mp 00835080: AttachBoltGrenade(ent, hitEnt, trace, hitLocation) (esi = ent, edi = hitEnt) =====
    // The grenade an exploding bolt spawned stops where the bolt hit and is linked to the entity: a player at the hit location's bone
    // ("stuck_to_player" on the grenade), a vehicle at the part hit, anything else (the world included) at its origin. The entity is
    // notified "grenade_stuck" (grenade) and the grenade "stationary" (its origin, the surface normal).
    void AttachBoltGrenade(uint ent, uint hitEnt, T6MissileTrace trace, int hitLocation)
    {
        ushort parent = mem.U16(ent + (uint)GL.gentity_t.parent);
        mem.I32(ent + GE.flags) |= 0x1000;                                                      // 00835088
        mem.U8(ent + GE.s_pos) = 0;                                                             // 00835099
        int ownerIndex = 0;
        if (parent != 0)
        {
            uint parentClient = mem.U32(T6GameMemory.Ent(parent - 1) + GE.client);              // 008350a2..008350a8
            if (parentClient != 0)
                ownerIndex = T6GameMemory.ClientNum(parentClient);                              // 008350b2..008350c9
        }
        mem.U16(ent + MissileTeamAndOwnerIndex) = (ushort)((ownerIndex << 4) | mem.U16(ent + GrenadeTeam));   // 008350cb..008350d5
        if (mem.U32(hitEnt + GE.client) != 0)
        {
            MissileLinkTo(ent, hitEnt, MapHitLocationToRagdollBoneName(hitLocation));           // 008350f0 006a6520, 008350fc 00602460
            Scr_AddEntity(hitEnt);                                                              // 00835104 006a4790
            GscVm.Scr_NotifyNum(inst, mem.I32(ent + GE.s_number), 0, scr_const["stuck_to_player"], 1);   // 00835114
        }
        else if (mem.U32(hitEnt + (uint)GL.gentity_t.actor) != 0)
        {
            // source_part08.cpp 005a9f30 (t6mp 0083511e): non-dog actors link to the hit location's ragdoll bone; dogs link to root 0.
            uint actor = mem.U32(hitEnt + (uint)GL.gentity_t.actor);
            int species = mem.I32(actor + 0xc);                                                 // 0=dog, 1=bigdog, 2=zombie, 3=zombie_dog
            ushort tag = species is 0 or 1 or 3 ? (ushort)0 : MapHitLocationToRagdollBoneName(hitLocation);
            MissileLinkTo(ent, hitEnt, tag);
        }
        else if (mem.U32(hitEnt + (uint)GL.gentity_t.vehicle) == 0 || !MissileLinkTo(ent, hitEnt, trace.PartName))   // 0083515c..0083517a
            MissileLinkTo(ent, hitEnt, 0);                                                      // 00835180
        Scr_AddEntity(ent);                                                                     // 00835189 00441310
        GscVm.Scr_NotifyNum(inst, mem.I32(hitEnt + GE.s_number), 0, scr_const["grenade_stuck"], 1);   // 00835199
        GscVm.Scr_AddVector(inst, [trace.Normal.X, trace.Normal.Y, trace.Normal.Z]);            // 008351a5 0052c450
        GscVm.Scr_AddVector(inst, ReadVec(ent + GE.r_currentOrigin));                           // 008351b3
        GscVm.Scr_NotifyNum(inst, mem.I32(ent + GE.s_number), 0, scr_const["stationary"], 2);   // 008351c3
    }

    // ===== t6mp 008364d4..008366c8: the bolt impact of MissileImpact (explosion type 9) =====
    // The bolt's impact event 0xde carries what it hit (groundEntityNum: the entity, or the corpse of a dead player) and where (index:
    // the hit location, or a vehicle's part). A bolt with a spawned grenade weapon (the explosive bolt) that hit an entity other than
    // entity 0 fires that grenade at the hit point with its own fuse, attached to what the bolt hit.
    void MissileBoltImpact(uint ent, uint other, T6WeaponDef def, Vector3 normal, T6MissileTrace trace, int hitLocation, int hitEntId,
        Vector3 dir, Vector3 endpos, ref uint eventEnt)
    {
        uint client = mem.U32(other + GE.client);
        bool exploding = !string.IsNullOrEmpty(def.szSpawnedGrenadeWeaponName)
            && (mem.I32(other + GE.s_number) != 0 || client != 0);                              // 008364df..0083650b
        ushort boneName = 0;                                                                    // 0083651e
        int entnum = hitEntId;                                                                  // 00836529
        if (client != 0)
        {
            boneName = MapHitLocationToRagdollBoneName(hitLocation);                            // 0083653f 006a6520
            if (mem.I32(client + (uint)GL.playerState_s.pm_type) == 10)
            {
                int corpse = PlayerCorpseEntnum(client);                                        // 0083655a..00836566
                if (corpse >= 0)
                    entnum = corpse;                                                            // 00836570
            }
            if (hitLocation != 0)
                mem.U16(ent + (uint)GL.entityState_s.index) = (ushort)hitLocation;              // 00836578
        }
        else if (mem.U32(other + (uint)GL.gentity_t.actor) != 0)
        {
            // source_part86.cpp 005abe75 (t6mp 00836581): bolt hit an AI entity.
            boneName = MapHitLocationToRagdollBoneName(hitLocation);
            if (hitLocation != 0)
                mem.U16(ent + (uint)GL.entityState_s.index) = (ushort)hitLocation;
        }
        else if (mem.U32(other + (uint)GL.gentity_t.vehicle) != 0)
        {
            boneName = trace.PartName;                                                          // 008365c7
            if (hitLocation != 0)
                mem.U16(ent + (uint)GL.entityState_s.index) = boneName;                         // 008365d4
        }
        mem.U16(ent + (uint)GL.entityState_s.groundEntityNum) = (ushort)entnum;                 // 008365e1
        G_AddEvent(ent, 0xde, DirToByte(normal));                                               // 008365e8..008365f7 005ce0f0
        if (!exploding)
            return;                                                                             // 00836607
        uint spawned = G_GetWeaponForFullName(def.szSpawnedGrenadeWeaponName!);                 // 0083661b / 0083662f 006f80f0
        T6WeaponDef spawnedDef = WeaponDefs.Def(spawned);                                       // 00836621 005846f0
        ushort parent = mem.U16(ent + (uint)GL.gentity_t.parent);
        if (parent == 0)
            return;                                                                             // 00836634: no valid parent entity to own the spawned grenade
        uint grenade = G_FireGrenade(T6GameMemory.Ent(parent - 1), [endpos.X, endpos.Y, endpos.Z], [dir.X, dir.Y, dir.Z], spawned, 0, false,
            spawnedDef.fuseTime);                                                               // 00836664 005ed5b0
        mem.F32(grenade + MissileSurfaceNormal) = trace.Normal.X;                               // 00836677..008366a0
        mem.F32(grenade + MissileSurfaceNormal + 4) = trace.Normal.Y;
        mem.F32(grenade + MissileSurfaceNormal + 8) = trace.Normal.Z;
        eventEnt = grenade;                                                                     // 00836699
        uint aposDelta = ent + GE.s_apos + TrajectoryDelta;                                     // 0083667b: the bolt's angular velocity
        AttachMissileToEntity(grenade, entnum, boneName, hitLocation,
            new Vector3(mem.F32(aposDelta), mem.F32(aposDelta + 4), mem.F32(aposDelta + 8)));   // 008366ae 00831a80
        AttachBoltGrenade(grenade, other, trace, hitLocation);                                  // 008366c3 00835080
    }

    // ===== t6mp 00832000: createRetrieveableProjectile(ent, other, weapDef, trace, hitLocation, dir, endpos) =====
    // (eax = weapDef, edx = hitLocation, edi = other.) A retrievable or die-on-respawn projectile is not notified "death": it is
    // notified "stationary" with the hit point, the surface normal, the angles of its flight, its owner, the entity it stuck in (a
    // sticky weapon: the player or his corpse, or any entity but the world) and that entity's bone name.
    void CreateRetrieveableProjectile(uint ent, uint other, T6WeaponDef def, T6MissileTrace trace, int hitLocation, Vector3 dir, Vector3 endpos)
    {
        uint target = 0;                                                                        // 00832009
        ushort boneName = 0;                                                                    // 0083200b
        if (def.stickiness != 0)
        {
            boneName = MapHitLocationToRagdollBoneName(hitLocation);                            // 00832021 006a6520
            uint client = mem.U32(other + GE.client);
            if (client != 0)
            {
                target = other;                                                                 // 00832037
                if (mem.I32(client + (uint)GL.playerState_s.pm_type) == 10)
                {
                    int corpse = PlayerCorpseEntnum(client);                                    // 0083203b..00832047
                    target = corpse >= 0 ? T6GameMemory.Ent(corpse) : 0;                        // 0083204d..00832054
                }
            }
            else if (mem.U32(other + (uint)GL.gentity_t.actor) != 0)
            {
                // source_part34.cpp 005aa6f0 (t6mp 0083205c): AI entity hit (non-bigdog falls back to j_knee_ri when the bone is absent).
                uint ai = mem.U32(other + (uint)GL.gentity_t.actor);
                if (mem.I32(ai + 0xc) == 1)
                {
                    if (mem.I32(other + GE.s_number) != 0x3fe)
                        target = other;
                }
                else
                {
                    target = other;
                    if (SV_DObjGetBoneIndex(other, boneName) < 0)
                        boneName = FindBoneNameString("j_knee_ri");
                }
            }
            else if (mem.I32(other + GE.s_number) != 0x3fe)
                target = other;                                                                 // 00832098..008320a0
        }
        if (boneName != 0)
            GscVm.Scr_AddConstString(inst, boneName);                                           // 008320ad 0066b740
        else
            AddString("");                                                                      // 008320bb 0048f350
        if (target != 0 && mem.U8(target + GE.r_inuse) != 0)
            Scr_AddEntity(target);                                                              // 008320d3
        else
            GscVm.Scr_AddUndefined(inst);                                                       // 008320df 004099d0
        ushort owner = mem.U16(ent + GE.r_ownerNum);
        if (owner != 0)
            Scr_AddEntity(T6GameMemory.Ent(owner - 1));                                         // 00832102
        else
            GscVm.Scr_AddUndefined(inst);                                                       // 0083210e
        Vector3 angles = T6GrenadeMath.VecToAngles(dir);                                        // 00832120 005cd2a0
        GscVm.Scr_AddVector(inst, [angles.X, angles.Y, angles.Z]);                              // 0083212c
        GscVm.Scr_AddVector(inst, [trace.Normal.X, trace.Normal.Y, trace.Normal.Z]);            // 00832138
        GscVm.Scr_AddVector(inst, [endpos.X, endpos.Y, endpos.Z]);                              // 00832144
        GscVm.Scr_NotifyNum(inst, mem.I32(ent + GE.s_number), 0, scr_const["stationary"], 6);   // 00832154
    }
}
