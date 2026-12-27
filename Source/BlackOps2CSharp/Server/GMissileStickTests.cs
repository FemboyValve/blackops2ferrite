using System.Numerics;
using T6.Content.Loader;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    /// <summary>The first authored model of the loaded zones that has every named bone (a player body).</summary>
    uint FindModelWithBones(params string[] bones)
    {
        foreach (var asset in Database.AssetsOfType(XAssetType.XModel))
        {
            if (Database.IsDefault(XAssetType.XModel, asset.Name))
                continue;
            var names = PoseSampler.Model(asset.Header).Bones.Select(b => b.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (bones.All(names.Contains))
                return asset.Header;
        }
        return 0;
    }

    uint SpawnTestMissile(uint weapon, uint owner, Vector3 origin, Vector3 velocity, byte handler)
    {
        uint missile = G_Spawn();
        mem.U16(missile + GE.s_eType) = 4;
        mem.U32(missile + (uint)GL.entityState_s.weapon) = weapon;
        mem.U8(missile + GE.handler) = handler;
        EntHandle_SetEnt(missile + GE.r_ownerNum, owner);
        EntHandle_SetEnt(missile + (uint)GL.gentity_t.parent, owner);
        uint ownerClient = mem.U32(owner + GE.client);
        mem.I32(missile + GrenadeTeam) = ownerClient == 0 ? 0 : mem.I32(ownerClient + GCH.ClientStateTeam);
        mem.U8(missile + GE.s_pos) = 1;
        mem.I32(missile + GE.s_pos + TrajectoryTime) = level_time;
        WriteVector(missile + GE.s_pos + TrajectoryBase, origin);
        WriteVector(missile + GE.s_pos + TrajectoryDelta, velocity);
        SetEntOrigin(missile, origin);
        return missile;
    }

    uint FindGrenadeOfWeapon(uint weapon, uint except)
    {
        for (int i = level_maxclients; i < level_num_entities; ++i)
        {
            uint e = T6GameMemory.Ent(i);
            if (e != except && mem.U8(e + GE.r_inuse) != 0 && mem.U16(e + GE.s_eType) == 4 && mem.U32(e + (uint)GL.entityState_s.weapon) == weapon)
                return e;
        }
        return 0;
    }

    string LinkTagName(uint ent)
    {
        uint info = mem.U32(ent + GL.gentity_t.tagInfo);
        ushort name = info == 0 ? (ushort)0 : mem.U16(info + TagName);
        return name == 0 ? "" : S(sl.SL_ConvertToString(name));
    }

    [HudSuite("missile-stick")]
    static void CheckMissileStick(T6HudRig rig)
    {
        using var isolation = rig.Isolate();
        var g = rig.Game;
        g.G_SetupWeaponDef();
        rig.RegisterServerDvars();
        g.CM_ClearWorldSectors([-4096, -4096, -4096], [4096, 4096, 4096]);                     // the rig does not run SV_SpawnServer
        uint world = T6GameMemory.Ent(T6GameMemory.ENTITYNUM_WORLD);                           // SP_worldspawn (0053ca50) does this in a level
        g.mem.I32(world + GE.s_number) = T6GameMemory.ENTITYNUM_WORLD;
        g.mem.U8(world + GE.r_inuse) = 1;
        g.level_time = 5000;
        g.LevelI32(GL.level_locals_t.previousTime) = 4950;
        rig.ConnectPlayer(0, 1);
        rig.ConnectPlayer(1, 2);
        rig.ConnectPlayer(2, 1);
        uint shooter = T6GameMemory.Ent(0), enemy = T6GameMemory.Ent(1), mate = T6GameMemory.Ent(2);
        foreach (int n in new[] { 0, 1, 2 })
            g.mem.U32(T6GameMemory.Ent(n) + GE.client) = T6GameMemory.Client(n);
        uint enemyClient = T6GameMemory.Client(1);
        Vector3 air = new(1644.5f, 1414.72f, 300f);
        g.SetEntOrigin(enemy, air + new Vector3(100, 0, 0));
        g.G_SetAngle(enemy, [0, 30, 0]);

        // ---- the body: every bone the hit-location table names (t6mp 006a6520) ----
        uint body = g.FindModelWithBones("j_head", "j_neck", "j_spineupper", "j_spinelower", "j_elbow_ri", "j_elbow_le", "j_wrist_ri",
            "j_wrist_le", "j_knee_ri", "j_knee_le", "j_ankle_ri", "j_ankle_le");
        rig.Check(body != 0, "the mounted zones hold a player body with the ragdoll attach bones");
        if (body == 0)
            return;
        g.G_SetModel(enemy, g.ZoneString(g.Database.Memory.U32(body)));
        g.UpdatePlayerModel(enemy);
        string[] expectedBones = ["", "j_head", "j_head", "j_neck", "j_spineupper", "", "j_spinelower", "j_elbow_ri", "j_elbow_le", "j_wrist_ri",
            "j_wrist_le", "j_wrist_ri", "j_wrist_le", "j_knee_ri", "j_knee_le", "j_ankle_ri", "j_ankle_le", "j_ankle_ri", "j_ankle_le", "", "tag_weapon_left", ""];
        for (int hitLocation = 0; hitLocation < expectedBones.Length; ++hitLocation)
        {
            if (hitLocation == 20)
                continue;                                                                       // tag_weapon_left is interned only by a shield model
            ushort bone = g.MapHitLocationToRagdollBoneName(hitLocation);
            rig.CheckEqual(bone == 0 ? "" : S(g.sl.SL_ConvertToString(bone)), expectedBones[hitLocation],
                $"client006a6520 jump table: hit location {hitLocation}");
        }

        // ---- G_DObjGetWorldTagPos (0062c2a0) is the translation row of the world tag matrix ----
        ushort head = g.MapHitLocationToRagdollBoneName(1), knee = g.MapHitLocationToRagdollBoneName(13);
        Span<float> matrix = stackalloc float[12];
        rig.Check(g.G_DObjGetWorldTagMatrix(enemy, head, matrix) && g.G_DObjGetWorldTagPos(enemy, head, out Vector3 headPos)
            && headPos == new Vector3(matrix[9], matrix[10], matrix[11]), "world tag position equals the world tag matrix origin row bit for bit");
        rig.Check(!g.G_DObjGetWorldTagPos(shooter, head, out _), "an entity without the bone answers false");
        g.G_DObjGetWorldTagPos(enemy, head, out headPos);
        g.G_DObjGetWorldTagPos(enemy, knee, out Vector3 kneePos);

        // ---- StickMissile (00831c30) ----
        uint semtex = g.G_GetWeaponForFullName("sticky_grenade_mp");
        T6WeaponDef semtexDef = g.WeaponDefs.Def(semtex);
        Console.WriteLine($"sticky_grenade_mp: stickiness {semtexDef.stickiness} timedDetonation {semtexDef.timedDetonation} rotateType {semtexDef.rotateType} projExplosion {semtexDef.projExplosion} impactExplode {semtexDef.bProjImpactExplode}");
        var trace = new T6MissileTrace { HitType = 1, HitId = 1, Normal = new Vector3(-1, 0, 0), Fraction = .5f, PartGroup = 1 };
        var impactOnly = new T6WeaponDef { stickiness = 1, timedDetonation = false };
        var timed = new T6WeaponDef { stickiness = 1, timedDetonation = true };
        Vector3 velocity = new(300, 400, -50);

        uint grenade = g.SpawnTestMissile(semtex, shooter, air, velocity, 0xa);
        rig.CheckEqual(g.StickMissile(grenade, T6GameMemory.Ent(0x3fe), timed, trace, 0, velocity), 0, "the world never sticks in StickMissile");
        rig.CheckEqual(g.mem.I32(grenade + GE.flags) & 0x1000, 0, "a refused stick leaves the missile flags");
        rig.CheckEqual(g.StickMissile(grenade, mate, impactOnly, trace, 1, velocity), 0, "an impact grenade does not stick to a team mate");
        rig.CheckEqual(g.mem.U32(grenade + GL.gentity_t.tagInfo), 0u, "the refused team mate is not linked");
        rig.CheckEqual(g.StickMissile(grenade, mate, timed, trace, 1, velocity), 1, "a timed grenade sticks to a team mate");
        rig.Check(g.mem.U32(grenade + GL.gentity_t.tagInfo) == 0 && g.mem.U8(grenade + GE.s_pos) == 0 && (g.mem.I32(grenade + GE.flags) & 0x1000) != 0,
            "a player without a model refuses the bone link, yet the grenade is stuck: stopped and flagged (the link result is not read)");
        g.G_FreeEntity(grenade);

        grenade = g.SpawnTestMissile(semtex, shooter, air, velocity, 0xa);
        rig.CheckEqual(g.StickMissile(grenade, enemy, impactOnly, trace, 1, velocity), 1, "an impact grenade sticks to an enemy");
        uint info = g.mem.U32(grenade + GL.gentity_t.tagInfo);
        rig.Check(info != 0 && g.mem.U32(info + TagParent) == enemy, "the stuck grenade is linked to the player");
        rig.CheckEqual(g.LinkTagName(grenade), "j_head", "the link names the hit location's bone");
        rig.Check(info != 0 && g.mem.I32(info + TagIndex) == g.SV_DObjGetBoneIndex(enemy, head), "the link holds the bone's index");
        rig.CheckEqual(g.mem.I32(grenade + GE.flags) & 0x1000, 0x1000, "sticking sets the missile's linked flag 0x1000");
        rig.CheckEqual(g.mem.U8(grenade + GE.s_pos), (byte)0, "sticking stops the trajectory");
        rig.Check(g.EntOrigin(grenade) == air, "a grenade that is not a blade keeps its origin");
        // The link keeps the grenade's world pose: G_GeneralLink reproduces it from the stored tag-space axis.
        g.G_GeneralLink(grenade);
        rig.Check(Vector3.Distance(g.EntOrigin(grenade), air) < .01f, "the tag-space offset reproduces the stuck world origin");
        g.G_SetOrigin(enemy, [air.X + 100, air.Y + 50, air.Z]);
        g.G_GeneralLink(grenade);
        rig.Check(Vector3.Distance(g.EntOrigin(grenade), air + new Vector3(0, 50, 0)) < .01f, "the stuck grenade follows the player");
        g.G_SetOrigin(enemy, [air.X + 100, air.Y, air.Z]);
        g.G_FreeEntity(grenade);

        // A hit through the riot shield (0x14): only stickiness 1 takes the player arm.
        grenade = g.SpawnTestMissile(semtex, shooter, air, velocity, 0xa);
        rig.CheckEqual(g.StickMissile(grenade, enemy, new T6WeaponDef { stickiness = 2, timedDetonation = true }, trace, 0x14, velocity), 0,
            "a shield hit with stickiness 2 falls to the non-client arm and does not stick");
        g.G_FreeEntity(grenade);

        // A dead player (pm_type 10) with a corpse: the missile is linked to the corpse entity.
        uint corpse = g.G_Spawn();
        g.G_SetModel(corpse, g.ZoneString(g.Database.Memory.U32(body)));
        g.G_DObjUpdate(corpse);
        g.SetEntOrigin(corpse, air + new Vector3(0, 200, 0));
        int corpseNumber = g.mem.I32(corpse + GE.s_number);
        g.mem.I32(enemyClient + (uint)GL.playerState_s.pm_type) = 10;
        g.mem.I32(enemyClient + (uint)GL.playerState_s.corpseIndex) = 2;
        g.playerCorpses[2].Entity = corpseNumber;
        grenade = g.SpawnTestMissile(semtex, shooter, air, velocity, 0xa);
        rig.CheckEqual(g.StickMissile(grenade, enemy, timed, trace, 13, velocity), 1, "a grenade sticks to a dead player");
        info = g.mem.U32(grenade + GL.gentity_t.tagInfo);
        rig.Check(info != 0 && g.mem.U32(info + TagParent) == corpse && g.LinkTagName(grenade) == "j_knee_ri",
            "the dead player's corpse entity is the link parent at the hit bone");
        g.G_FreeEntity(grenade);
        g.playerCorpses[2].Entity = -1;
        grenade = g.SpawnTestMissile(semtex, shooter, air, velocity, 0xa);
        rig.CheckEqual(g.StickMissile(grenade, enemy, timed, trace, 13, velocity), 1, "a dead player without a corpse still sticks");
        info = g.mem.U32(grenade + GL.gentity_t.tagInfo);
        rig.Check(info != 0 && g.mem.U32(info + TagParent) == enemy, "without a corpse entity the player entity is the link parent");
        g.G_FreeEntity(grenade);
        g.mem.I32(enemyClient + (uint)GL.playerState_s.pm_type) = 0;

        // ---- AttachMissileToEntity (00831a80): a blade is placed behind the bone, facing along its flight ----
        uint hatchet = g.G_GetWeaponForFullName("hatchet_mp");
        T6WeaponDef hatchetDef = g.WeaponDefs.Def(hatchet);
        Console.WriteLine($"hatchet_mp: stickiness {hatchetDef.stickiness} rotateType {hatchetDef.rotateType} retrievable {hatchetDef.bRetrievable} dieOnRespawn {hatchetDef.bDieOnRespawn} projExplosion {hatchetDef.projExplosion} impactExplode {hatchetDef.bProjImpactExplode} timed {hatchetDef.timedDetonation}");
        rig.CheckEqual(hatchetDef.rotateType, 1, "the authored hatchet is a blade (rotateType 1)");
        float horizontal = MathF.Sqrt(300f * 300f + 400f * 400f);
        Vector3 direction = new(300f * (1f / horizontal), 400f * (1f / horizontal), 0);
        foreach (var (hitLocation, bonePos, scale) in new[] { (1, headPos, 5.0f), (13, kneePos, 2.0f) })
        {
            uint blade = g.SpawnTestMissile(hatchet, shooter, air, velocity, 0xa);
            g.G_SetAngle(blade, [10, 20, 30]);
            g.AttachMissileToEntity(blade, 1, g.MapHitLocationToRagdollBoneName(hitLocation), hitLocation, velocity);
            Vector3 expected = new(-direction.X * scale + bonePos.X, -direction.Y * scale + bonePos.Y, -direction.Z * scale + bonePos.Z);
            rig.Check(g.EntOrigin(blade) == expected, $"a blade sits {scale} units behind the bone of hit location {hitLocation}");
            rig.Check(g.mem.F32(blade + GE.r_currentAngles) == 0 && g.mem.F32(blade + GE.r_currentAngles + 8) == 0
                && g.mem.F32(blade + GE.r_currentAngles + 4) == T6PmoveShared.VecToYaw(direction.Y, direction.X)
                && g.mem.F32(blade + GE.s_apos + TrajectoryBase + 4) == g.mem.F32(blade + GE.r_currentAngles + 4),
                "the blade faces along its horizontal flight (vectoyaw) with no pitch or roll");
            rig.CheckEqual(g.mem.U8(blade + GE.s_pos), (byte)0, "G_SetOrigin stops the placed blade");
            g.G_FreeEntity(blade);
        }
        {
            uint blade = g.SpawnTestMissile(hatchet, shooter, air, velocity, 0xa);
            g.AttachMissileToEntity(blade, 1, head, 0, velocity);
            rig.Check(g.EntOrigin(blade) == air && g.mem.F32(blade + GE.r_currentAngles + 4) == T6PmoveShared.VecToYaw(direction.Y, direction.X),
                "hit location 0 turns the blade but leaves its origin");
            g.AttachMissileToEntity(blade, 0x3ff, head, 1, velocity);
            g.AttachMissileToEntity(blade, 1, 0, 1, velocity);
            rig.Check(g.EntOrigin(blade) == air, "no entity or no bone leaves the blade alone");
            g.G_FreeEntity(blade);
            uint round = g.SpawnTestMissile(semtex, shooter, air, velocity, 0xa);
            g.G_SetAngle(round, [10, 20, 30]);
            g.AttachMissileToEntity(round, 1, head, 1, velocity);
            rig.Check(g.EntOrigin(round) == air && g.mem.F32(round + GE.r_currentAngles + 4) == 20, "a weapon that is not a blade is not moved or turned");
            g.G_FreeEntity(round);
        }

        // ---- the bolt impact (008364d4..008366c8) through MissileImpact ----
        uint crossbow = g.G_GetWeaponForFullName("crossbow_mp");
        T6WeaponDef crossbowDef = g.WeaponDefs.Def(crossbow);
        Console.WriteLine($"crossbow_mp: projExplosion {crossbowDef.projExplosion} impactExplode {crossbowDef.bProjImpactExplode} spawned '{crossbowDef.szSpawnedGrenadeWeaponName}' damage {crossbowDef.damage[0]} retrievable {crossbowDef.bRetrievable} dieOnRespawn {crossbowDef.bDieOnRespawn} stickiness {crossbowDef.stickiness} weapType {crossbowDef.weapType}");
        rig.CheckEqual(crossbowDef.projExplosion, 9, "the authored crossbow fires a bolt (projExplosion 9)");
        rig.Check(!string.IsNullOrEmpty(crossbowDef.szSpawnedGrenadeWeaponName), "the authored crossbow bolt spawns a grenade weapon");
        uint boltGrenadeWeapon = g.G_GetWeaponForFullName(crossbowDef.szSpawnedGrenadeWeaponName!);
        T6WeaponDef boltGrenadeDef = g.WeaponDefs.Def(boltGrenadeWeapon);
        Console.WriteLine($"{crossbowDef.szSpawnedGrenadeWeaponName}: fuse {boltGrenadeDef.fuseTime} rotateType {boltGrenadeDef.rotateType} timed {boltGrenadeDef.timedDetonation} stickiness {boltGrenadeDef.stickiness}");
        Vector3 boltVelocity = new(4000, 0, 0), boltDir = new(1, 0, 0);

        // The world (entity 1022): the grenade is linked to it at the hit point.
        {
            uint bolt = g.SpawnTestMissile(crossbow, shooter, air, boltVelocity, 0xc);
            int boltNumber = g.mem.I32(bolt + GE.s_number);
            var hit = new T6MissileTrace { HitType = 1, HitId = 0x3fe, Normal = new Vector3(-1, 0, 0), Fraction = .5f, Sflags = 0x100000 };
            Vector3 endpos = air + new Vector3(10, 0, 0);
            g.MissileImpact(bolt, hit, boltDir, endpos);
            int sequence = g.mem.U16(bolt + (uint)GL.entityState_s.eventSequence);
            rig.Check(sequence > 0 && g.mem.U8(bolt + (uint)GL.entityState_s.events + (uint)((sequence - 1) & 3)) == 0xde,
                "the bolt queues its impact event 0xde");
            rig.CheckEqual(g.mem.U32(bolt + (uint)GL.entityState_s.eventParms + (uint)((sequence - 1) & 3) * 4), (uint)DirToByte(hit.Normal),
                "the bolt event carries the surface normal's direction byte");
            rig.CheckEqual(g.mem.U16(bolt + (uint)GL.entityState_s.groundEntityNum), (ushort)0x3fe, "the bolt names the world as what it hit");
            rig.CheckEqual(g.mem.I32(bolt + GE.freeAfterEvent), 1, "the spent bolt frees itself after its event");
            rig.Check(g.EntOrigin(bolt) == endpos && g.mem.U8(bolt + GE.s_pos) == 0, "the spent bolt rests at the hit point");
            uint spawned = g.FindGrenadeOfWeapon(boltGrenadeWeapon, bolt);
            rig.Check(spawned != 0, "an exploding bolt fires its spawned grenade weapon");
            if (spawned != 0)
            {
                info = g.mem.U32(spawned + GL.gentity_t.tagInfo);
                rig.Check(info != 0 && g.mem.U32(info + TagParent) == T6GameMemory.Ent(0x3fe) && g.mem.I32(info + TagIndex) == -1,
                    "the bolt grenade is linked to the world entity");
                rig.CheckEqual(g.mem.I32(spawned + GE.flags) & 0x1000, 0x1000, "the bolt grenade carries the linked flag");
                rig.CheckEqual(g.mem.U8(spawned + GE.s_pos), (byte)0, "the bolt grenade does not fly");
                rig.Check(g.EntOrigin(spawned) == endpos, "the bolt grenade sits at the hit point");
                rig.Check(g.mem.F32(spawned + MissileSurfaceNormal) == -1 && g.mem.F32(spawned + MissileSurfaceNormal + 4) == 0
                    && g.mem.F32(spawned + MissileSurfaceNormal + 8) == 0, "the bolt grenade remembers the surface normal");
                rig.CheckEqual(g.mem.I32(spawned + GE.nextthink), g.level_time + boltGrenadeDef.fuseTime, "the bolt grenade runs its own weapon's fuse");
                rig.CheckEqual(g.mem.U16(spawned + MissileTeamAndOwnerIndex), (ushort)((0 << 4) | 1), "teamAndOwnerIndex is owner client << 4 | team");
                rig.CheckEqual(g.mem.U16(spawned + (uint)GL.gentity_t.parent), g.mem.U16(bolt + (uint)GL.gentity_t.parent), "the bolt's shooter owns the grenade");
                g.G_FreeEntity(spawned);
            }
            g.G_FreeEntity(bolt);
        }

        // A player: linked at the hit location's bone; the event names the player and the hit location.
        {
            g.mem.U8(enemy + GE.takedamage) = 0;                                                // the damage path is not this suite's subject
            uint bolt = g.SpawnTestMissile(crossbow, shooter, air, boltVelocity, 0xc);
            var hit = new T6MissileTrace { HitType = 1, HitId = 1, Normal = new Vector3(-1, 0, 0), Fraction = .5f, PartGroup = 4 };
            Vector3 endpos = air + new Vector3(90, 0, 40);
            g.MissileImpact(bolt, hit, boltDir, endpos);
            rig.CheckEqual(g.mem.U16(bolt + (uint)GL.entityState_s.groundEntityNum), (ushort)1, "the bolt names the player it hit");
            rig.CheckEqual(g.mem.U16(bolt + (uint)GL.entityState_s.index), (ushort)4, "the bolt carries the hit location in its index");
            uint spawned = g.FindGrenadeOfWeapon(boltGrenadeWeapon, bolt);
            rig.Check(spawned != 0 && g.mem.U32(spawned + GL.gentity_t.tagInfo) != 0
                && g.mem.U32(g.mem.U32(spawned + GL.gentity_t.tagInfo) + TagParent) == enemy && g.LinkTagName(spawned) == "j_spineupper",
                "the bolt grenade is linked to the player's upper spine");
            if (spawned != 0)
            {
                rig.CheckEqual(g.mem.U16(spawned + MissileTeamAndOwnerIndex), (ushort)1, "the bolt grenade carries its thrower's team");
                g.G_FreeEntity(spawned);
            }
            g.G_FreeEntity(bolt);

            // A dead player with a corpse: the event names the corpse entity; the grenade links to the player entity (AttachBoltGrenade
            // has no corpse arm).
            g.mem.I32(enemyClient + (uint)GL.playerState_s.pm_type) = 10;
            g.playerCorpses[2].Entity = corpseNumber;
            bolt = g.SpawnTestMissile(crossbow, shooter, air, boltVelocity, 0xc);
            g.MissileImpact(bolt, hit, boltDir, endpos);
            rig.CheckEqual(g.mem.U16(bolt + (uint)GL.entityState_s.groundEntityNum), (ushort)corpseNumber, "a dead player's bolt names his corpse entity");
            spawned = g.FindGrenadeOfWeapon(boltGrenadeWeapon, bolt);
            rig.Check(spawned != 0 && g.mem.U32(g.mem.U32(spawned + GL.gentity_t.tagInfo) + TagParent) == enemy,
                "AttachBoltGrenade links to the player entity even when he is dead");
            if (spawned != 0)
                g.G_FreeEntity(spawned);
            g.G_FreeEntity(bolt);
            g.playerCorpses[2].Entity = -1;
            g.mem.I32(enemyClient + (uint)GL.playerState_s.pm_type) = 0;
        }

        // Entity 0 without a client is the one target an exploding bolt does not arm on (008364f3..008364ff).
        {
            uint savedClient = g.mem.U32(shooter + GE.client);
            g.mem.U32(shooter + GE.client) = 0;
            g.mem.U8(shooter + GE.takedamage) = 0;
            uint bolt = g.SpawnTestMissile(crossbow, enemy, air, boltVelocity, 0xc);
            var hit = new T6MissileTrace { HitType = 1, HitId = 0, Normal = new Vector3(-1, 0, 0), Fraction = .5f };
            g.MissileImpact(bolt, hit, boltDir, air);
            rig.CheckEqual(g.FindGrenadeOfWeapon(boltGrenadeWeapon, bolt), 0u, "entity 0 without a client does not arm the exploding bolt");
            int sequence = g.mem.U16(bolt + (uint)GL.entityState_s.eventSequence);
            rig.Check(sequence > 0 && g.mem.U8(bolt + (uint)GL.entityState_s.events + (uint)((sequence - 1) & 3)) == 0xde, "it still queues event 0xde");
            g.G_FreeEntity(bolt);
            g.mem.U32(shooter + GE.client) = savedClient;
        }

        // ---- createRetrieveableProjectile (00832000) through MissileImpact: no "death", the projectile stays for its event ----
        uint ballistic = g.G_GetWeaponForFullName("knife_ballistic_mp");
        T6WeaponDef ballisticDef = g.WeaponDefs.Def(ballistic);
        Console.WriteLine($"knife_ballistic_mp: projExplosion {ballisticDef.projExplosion} impactExplode {ballisticDef.bProjImpactExplode} retrievable {ballisticDef.bRetrievable} dieOnRespawn {ballisticDef.bDieOnRespawn} stickiness {ballisticDef.stickiness} spawned '{ballisticDef.szSpawnedGrenadeWeaponName}' rotateType {ballisticDef.rotateType} damage {ballisticDef.damage[0]}");
        rig.Check(ballisticDef.bRetrievable, "the authored ballistic knife is retrievable");
        {
            uint knife = g.SpawnTestMissile(ballistic, shooter, air, boltVelocity, 0xc);
            var hit = new T6MissileTrace { HitType = 1, HitId = 0x3fe, Normal = new Vector3(-1, 0, 0), Fraction = .5f, Sflags = 0x100000 };
            Vector3 endpos = air + new Vector3(10, 0, 0);
            g.MissileImpact(knife, hit, boltDir, endpos);
            rig.Check(g.mem.U8(knife + GE.r_inuse) != 0 && g.mem.I32(knife + GE.freeAfterEvent) == 1 && g.EntOrigin(knife) == endpos,
                "a retrievable projectile completes its impact (stationary notify) and rests at the hit point");
            g.G_FreeEntity(knife);
            knife = g.SpawnTestMissile(ballistic, shooter, air, boltVelocity, 0xc);
            g.mem.I32(enemyClient + (uint)GL.playerState_s.pm_type) = 10;
            g.playerCorpses[2].Entity = corpseNumber;
            g.CreateRetrieveableProjectile(knife, enemy, new T6WeaponDef { stickiness = 1 }, hit, 13, boltDir, endpos);
            g.playerCorpses[2].Entity = -1;
            bool trapped = false;
            try { g.CreateRetrieveableProjectile(knife, enemy, new T6WeaponDef { stickiness = 1 }, hit, 13, boltDir, endpos); }
            catch (T6GameTrap error) when (error.Address == 0x00832047) { trapped = true; }
            rig.Check(trapped, "a dead player without a corpse is retail's out-of-table entity read, a named trap");
            g.CreateRetrieveableProjectile(knife, enemy, new T6WeaponDef { stickiness = 0 }, hit, 13, boltDir, endpos);
            g.mem.I32(enemyClient + (uint)GL.playerState_s.pm_type) = 0;
            g.G_FreeEntity(knife);
        }

        // ---- a grenade bouncing off a destructible: five notified bounces, then silence (00835799..008359d7) ----
        {
            uint prop = g.G_Spawn();
            g.mem.U32(prop + (uint)GL.gentity_t.destructible) = 1;                              // only tested for null by the bounce code
            uint frag = g.G_GetWeaponForFullName("frag_grenade_mp");
            uint bouncer = g.SpawnTestMissile(frag, shooter, air, velocity, 0xa);
            var hit = new T6MissileTrace { HitType = 1, HitId = g.mem.I32(prop + GE.s_number), Normal = new Vector3(0, 0, 1), Fraction = .5f, Sflags = 0x100000 };
            T6WeaponDef fragDef = g.WeaponDefs.Def(frag);
            for (int bounce = 0; bounce < 7; ++bounce)
                rig.CheckEqual(g.GrenadeBounceNotifies(bouncer, prop, fragDef, hit, air, hit.HitId, 0, velocity), bounce < 5,
                    $"destructible bounce {bounce + 1} {(bounce < 5 ? "is notified" : "is silent")}");
            rig.CheckEqual(g.mem.I32(bouncer + MissileDestructibleBounceCount), 5, "the destructible bounce count stops at five");
            g.mem.U32(prop + (uint)GL.gentity_t.destructible) = 0;
            g.G_FreeEntity(bouncer);
            g.G_FreeEntity(prop);
        }
        g.G_FreeEntity(corpse);
    }
}
