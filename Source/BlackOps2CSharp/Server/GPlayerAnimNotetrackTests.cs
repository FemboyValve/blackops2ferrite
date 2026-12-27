using T6.Content;
using T6.Content.Gsc;
using T6.Content.Loader;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    [HudSuite("animation-notetrack")]
    static void AnimationNotetrackChecks(T6HudRig rig)
    {
        var compiled = T6PlayerAnimEntries.Build(T6AnimTree.Parse(
            "main { ordinary { a b } additive : additive { c } d }", "index-fixture"));
        rig.CheckEqual(string.Join(",", compiled.Select(n => n?.Name ?? "root")),
            "root,main,ordinary,d,additive,a,b,c", "source direct-child allocation and additive second pass");
        var annotated = T6AnimTree.Parse("main { clip [turn=90, speed=-1.5] }", "options-fixture");
        rig.CheckEqual(annotated.Animations.Count(), 1, "operator options never create synthetic tree leaves");
        rig.CheckEqual(annotated.FindAnimation("clip")!.OperatorOptions["turn"], 90f, "source numeric operator option retained");
        rig.CheckEqual(annotated.FindAnimation("clip")!.OperatorOptions["speed"], -1.5f, "source negative operator option retained");
        bool malformed = false;
        try { _ = T6AnimTree.Parse("clip [turn=nope]", "invalid-options"); } catch (InvalidDataException) { malformed = true; }
        rig.Check(malformed, "non-numeric operator option follows source rejection");
        var pruned = T6PlayerAnimEntries.Build(T6AnimTree.Parse("main { kept : complete { a b } omitted { c } d }", "prune-fixture"),
            new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "main", "kept", "d" }, false);
        rig.CheckEqual(string.Join(",", pruned.Select(n => n?.Name ?? "root")), "root,main,kept,d,a,b",
            "source referenced complete subtree kept and unused branch pruned");
        var emptyGroup = T6PlayerAnimEntries.Build(T6AnimTree.Parse("empty {}", "empty-group"),
            new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "empty" }, false);
        rig.Check(emptyGroup.Length == 2 && emptyGroup[1]!.IsLeaf,
            "actual client markerless empty referenced group becomes XAnimCreate leaf");
        var repeated = new T6AnimScriptData(); repeated.Animations.Add(new("g1")); repeated.Animations.Add(new("g2"));
        T6PlayerAnimEntries.Finalize(repeated, T6AnimTree.Parse("main { g1 : complete { a } g2 : complete { a } }", "unrequested-duplicate"));
        rig.CheckEqual(repeated.Animations.Count(a => a.Name == "unused" && a.Flags == 0x2000), 3,
            "source repeated unrequested nodes admitted as unused metadata");
        bool duplicate = false;
        try
        {
            var requested = new T6AnimScriptData(); requested.Animations.Add(new("a"));
            T6PlayerAnimEntries.Finalize(requested, T6AnimTree.Parse("main { g1 { a } g2 { a } }", "requested-duplicate"));
        }
        catch (ArgumentException) { duplicate = true; }
        rig.Check(duplicate, "source requested animation duplicate rejected instead of choosing a definition");
        var data = new T6AnimScriptData(); data.Animations.Add(new("b")); data.Animations.Add(new("d"));
        var command = new T6AnimScriptCommand(); command.BodyPart[0] = 1; command.BodyPart[1] = 2;
        command.AnimIndex[0] = 0; command.AnimIndex[1] = 1;
        var item = new T6AnimScriptItem(); item.Commands.Add(command); data.ScriptEvents[1].Items.Add(item);
        T6PlayerAnimEntries.Finalize(data, T6AnimTree.Parse("main { ordinary { a b } additive : additive { c } d }", "index-fixture"));
        rig.CheckEqual(command.AnimIndex[0], (short)4, "first collected command animation remapped to admitted compiled leaf4");
        rig.CheckEqual(command.AnimIndex[1], (short)3, "second body animation remapped to direct leaf3");
        rig.CheckEqual(data.Animations[4].Name, "b", "presentation and pmove share compiled player animation indices");
        using var isolation = rig.Isolate();
        var g = rig.Game;
        var oldRunning = g.inst.com_sv_running; uint oldCount = g.inst.gScrAnimPub.xanim_num[1];
        var oldTree = g.playerAnimTree_; var oldLookup = g.playerAnimTrees_.ToArray();
        try
        {
            g.inst.com_sv_running = () => true; g.G_SetupWeaponDef();
            bool began = g.inst.gScrAnimPub.animtrees == 0;
            if (began) GscAnimTree.Scr_BeginLoadAnimTrees(g.inst, 1);
            g.LoadPlayerAnimationTree(); uint treeIndex = g.inst.gScrAnimPub.animTreeIndex;
            if (began) GscAnimTree.Scr_EndLoadAnimTrees(g.inst);
            var entries = g.playerAnimTree_!.Entries;
            bool found = false, boundaries = false;
            for (int i = 1; i < entries.Length; ++i)
            {
                if (entries[i] is not { IsLeaf: true } node) continue;
                var part = g.Database.Find(XAssetType.XAnimParts, node.Name);
                if (part == null || part.IsDefault) continue;
                var z = g.Database.Memory;
                uint notify = z.U32(part.Header + L.XAnimParts.notify);
                int count = z.U8(part.Header + L.XAnimParts.notifyCount);
                var anim = new T6HudRig.AnimationArg((treeIndex << 16) | (uint)i);
                if (!found && notify != 0 && count != 0)
                {
                    string name = g.Database.ScriptString(z.U16(notify + L.XAnimNotifyInfo.name));
                    rig.CheckResult(rig.CallFn(0x00848070, anim, name), "int:1", "actual authored leaf notetrack found");
                    rig.CheckResult(rig.CallFn(0x00848070, anim, "definitely_absent_notetrack"), "int:0", "different actual notetrack name rejected");
                    found = true;
                    // Raid's loaded corpus has4319 real clips, all with at least
                    // one notify. Exercise the source's empty metadata gates at
                    // a controlled VM boundary on this real admitted leaf.
                    uint countAddress = part.Header + L.XAnimParts.notifyCount;
                    uint notifyAddress = part.Header + L.XAnimParts.notify;
                    byte originalCount = z.U8(countAddress);
                    try
                    {
                        z.Span(countAddress, 1)[0] = 0;
                        rig.CheckResult(rig.CallFn(0x00848070, anim, name), "int:0",
                            "controlled VM clip boundary zero-count/non-null-notify returns0");
                        z.Span(countAddress, 1)[0] = originalCount;
                        z.W32(notifyAddress, 0);
                        rig.CheckResult(rig.CallFn(0x00848070, anim, name), "int:0",
                            "controlled VM clip boundary nonzero-count/null-notify returns0");
                        boundaries = true;
                    }
                    finally
                    {
                        z.Span(countAddress, 1)[0] = originalCount;
                        z.W32(notifyAddress, notify);
                    }
                    rig.CheckResult(rig.CallFn(0x00848070, anim, name), "int:1",
                        "real clip metadata restored after controlled empty boundaries");
                }
                if (found && boundaries) break;
            }
            rig.Check(found && boundaries, "actual admitted leaf and controlled empty metadata gates both exercised");
            rig.CheckResult(rig.CallFn(0x00848070, 1, "death"), "error:type int is not an anim", "VAR_ANIMATION type validation follows Scr_GetAnim");
        }
        finally
        {
            g.inst.com_sv_running = oldRunning; g.inst.gScrAnimPub.xanim_num[1] = oldCount;
            oldLookup.CopyTo(g.playerAnimTrees_, 0); g.playerAnimTree_ = oldTree;
        }
    }
}
