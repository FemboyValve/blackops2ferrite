using T6.Content.Gsc;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    [HudSuite("corpse-animation")]
    static void CorpseAnimationChecks(T6HudRig rig)
    {
        using var isolation = rig.Isolate();
        var g = rig.Game;
        uint oldCount = g.inst.gScrAnimPub.xanim_num[1];
        var oldTree = g.playerAnimTree_;
        var oldRunning = g.inst.com_sv_running;
        var oldLookup = g.playerAnimTrees_.ToArray();
        try
        {
            g.inst.com_sv_running = () => true;
            g.G_SetupWeaponDef();
            bool began = g.inst.gScrAnimPub.animtrees == 0;
            if (began) GscAnimTree.Scr_BeginLoadAnimTrees(g.inst, 1);
            g.LoadPlayerAnimationTree();
            var tree = g.playerAnimTree_!;
            uint index = g.inst.gScrAnimPub.animTreeIndex;
            rig.Check(tree.Tree.Animations.Any(), "corpse tree owns actual authored multiplayer ATR topology");
            rig.Check(index != 0 && ReferenceEquals(g.playerAnimTrees_[index], tree), "player tree uses actual server-user script index");
            if (began) GscAnimTree.Scr_EndLoadAnimTrees(g.inst);
            uint ent = T6GameMemory.Ent(18);
            g.mem.I32(ent + GE.s_number) = 18;
            g.mem.I16(ent + GE.s_eType) = 2;
            g.playerCorpses[0].Entity = 18; g.playerCorpses[0].Tree = tree;
            foreach (ushort state in new ushort[] { 0, 1, 0x400, 0x401, 0xffff })
            {
                g.mem.U16(ent + GL.entityState_s.un2) = state;
                uint expected = ((index << 16) | state) & 0xfffffbffu;
                rig.CheckResult(rig.CallMethod(0x005c4590, new(18)), $"type12:{expected:x8}", "getcorpseanim returns actual VAR_ANIMATION tree/index union");
            }
            uint duplicate = g.inst.gScrAnimPub.xanim_num[1] + 1;
            g.playerAnimTrees_[duplicate] = tree;
            g.inst.gScrAnimPub.xanim_num[1] = duplicate;
            g.mem.U16(ent + GL.entityState_s.un2) = 0x401;
            rig.CheckResult(rig.CallMethod(0x005c4590, new(18)), $"type12:{((duplicate << 16) | 1):x8}", "reverse lookup chooses highest matching tree identity");
            g.playerAnimTrees_[duplicate] = null;
            g.playerAnimTrees_[index] = null;
            rig.CheckResult(rig.CallMethod(0x005c4590, new(18)), "type12:00000001", "source reverse search returns tree index0 only for an actual unmatched identity");
            g.playerAnimTrees_[index] = tree;
            g.playerCorpses[0].Entity = 19;
            rig.CheckResult(rig.CallMethod(0x005c4590, new(18)), $"type12:{((index << 16) | 1):x8}", "missing corpse record follows source slot0 fallback");
            g.mem.I16(ent + GE.s_eType) = 1;
            rig.CheckResult(rig.CallMethod(0x005c4590, new(18)), "error:Only valid on player corpses", "getcorpseanim rejects live player entity");
        }
        finally
        {
            g.inst.com_sv_running = oldRunning;
            g.inst.gScrAnimPub.xanim_num[1] = oldCount;
            oldLookup.CopyTo(g.playerAnimTrees_, 0); g.playerAnimTree_ = oldTree;
            foreach (var corpse in g.playerCorpses) { corpse.Entity = -1; corpse.Tree = null; }
        }
    }
}
