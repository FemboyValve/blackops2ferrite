using System.Globalization;
using System.Text;
using T6.Content.Gsc;
using T6.Content.Loader;
using static T6.Content.Gsc.VarType;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    static float[] QueryNotetrackArray(T6HudRig rig, uint animation, string name)
    {
        var inst = rig.Inst; var vm = inst.gScrVmPub; int bottom = vm.top;
        uint text = inst.sl.SL_GetString([.. Encoding.Latin1.GetBytes(name), 0], 0, 0xe);
        inst.vmValues[++vm.top] = new VariableValue(VAR_STRING, text);
        inst.vmValues[++vm.top] = new VariableValue(VAR_ANIMATION, animation);
        vm.outparamcount = 2; vm.inparamcount = 0;
        try
        {
            GscNatives.Function(0x008480c0)(inst);
            uint array = inst.vmValues[vm.top].u;
            rig.Check(inst.vmValues[vm.top].type == VAR_POINTER &&
                (inst.gScrVarGlob.objectVariableValue[array].w & 0x7f) == VAR_ARRAY,
                "getnotetracktimes pushes a VM array");
            int size = (int)inst.gScrVarGlob.objectVariableValue[array].u_f_next;
            var result = new float[size];
            for (uint i = 0; i < size; ++i)
            {
                uint child = GscVariable.FindVariable(inst, array, (i + 0xff800000u) & 0xffffff);
                ref var value = ref inst.gScrVarGlob.childVariableValue[child];
                rig.Check(value.type == VAR_FLOAT, "notetrack array elements retain float VM type");
                result[i] = BitConverter.UInt32BitsToSingle(value.u);
            }
            return result;
        }
        finally
        {
            if (vm.outparamcount != 0) GscVm.Scr_ClearOutParams(inst);
            while (vm.top > bottom)
            {
                GscVariable.RemoveRefToValue(inst, inst.vmValues[vm.top].type, inst.vmValues[vm.top].u);
                --vm.top;
            }
            vm.inparamcount = 0;
        }
    }

    [HudSuite("animation-queries")]
    static void AnimationQueryChecks(T6HudRig rig)
    {
        using var isolation = rig.Isolate(); var g = rig.Game;
        var oldRunning = g.inst.com_sv_running; uint oldCount = g.inst.gScrAnimPub.xanim_num[1];
        var oldTree = g.playerAnimTree_; var oldLookup = g.playerAnimTrees_.ToArray();
        try
        {
            g.inst.com_sv_running = () => true; g.G_SetupWeaponDef();
            bool began = g.inst.gScrAnimPub.animtrees == 0;
            if (began) GscAnimTree.Scr_BeginLoadAnimTrees(g.inst, 1);
            g.LoadPlayerAnimationTree(); uint tree = g.inst.gScrAnimPub.animTreeIndex;
            if (began) GscAnimTree.Scr_EndLoadAnimTrees(g.inst);
            var entries = g.playerAnimTree_!.Entries;
            int group = Array.FindIndex(entries, n => n is { IsLeaf: false });
            rig.Check(group >= 0, "actual compiled tree includes a nonprimitive group");
            if (group >= 0) rig.CheckResult(rig.CallFn(0x00848010, new T6HudRig.AnimationArg(tree << 16 | (uint)group)),
                "error:non-primitive animation has no concept of length", "source group length rejection");
            rig.CheckResult(rig.CallFn(0x00848010, 1), "error:type int is not an anim", "length validates VAR_ANIMATION");
            rig.CheckResult(rig.CallFn(0x008480c0, 1, "start_ragdoll"), "error:type int is not an anim", "notetrack times validate VAR_ANIMATION");
            bool exercised = false; var z = g.Database.Memory;
            for (int i = 1; i < entries.Length; ++i)
            {
                if (entries[i] is not { IsLeaf: true } node) continue;
                var asset = g.Database.Find(XAssetType.XAnimParts, node.Name);
                if (asset == null || asset.IsDefault) continue;
                uint parts = asset.Header, notify = z.U32(parts + L.XAnimParts.notify);
                byte count = z.U8(parts + L.XAnimParts.notifyCount);
                if (notify == 0 || count < 3) continue;
                uint animation = tree << 16 | (uint)i;
                var arg = new T6HudRig.AnimationArg(animation);
                float length = z.U16(parts + L.XAnimParts.numframes) / z.F32(parts + L.XAnimParts.framerate);
                rig.CheckResult(rig.CallFn(0x00848010, arg), "float:" + length.ToString("R", CultureInfo.InvariantCulture),
                    "actual authored clip length uses frame count divided by frame rate");
                rig.CheckEqual(QueryNotetrackArray(rig, animation, "definitely_absent_notetrack").Length, 0,
                    "absent notetrack returns a defined empty array");
                byte[] saved = z.Span(notify, 24).ToArray();
                ushort name = z.U16(notify + L.XAnimNotifyInfo.name);
                string text = g.Database.ScriptString(name);
                try
                {
                    z.Span(parts + L.XAnimParts.notifyCount, 1)[0] = 3;
                    float[] times = [.75f, .125f, .75f];
                    for (uint j = 0; j < 3; ++j)
                    {
                        uint at = notify + j * L.XAnimNotifyInfo.Size;
                        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(z.Span(at, 2), name);
                        z.W32(at + L.XAnimNotifyInfo.time, BitConverter.SingleToUInt32Bits(times[j]));
                    }
                    rig.Check(QueryNotetrackArray(rig, animation, text).SequenceEqual(times),
                        "source array preserves authored order and repeated matches without sorting or deduplication");
                    z.Span(parts + L.XAnimParts.notifyCount, 1)[0] = 0;
                    rig.CheckEqual(QueryNotetrackArray(rig, animation, text).Length, 0, "zero notify count returns empty array");
                    z.Span(parts + L.XAnimParts.notifyCount, 1)[0] = 3; z.W32(parts + L.XAnimParts.notify, 0);
                    rig.CheckEqual(QueryNotetrackArray(rig, animation, text).Length, 0, "null notify pointer returns empty array");
                }
                finally
                {
                    saved.CopyTo(z.Span(notify, 24));
                    z.Span(parts + L.XAnimParts.notifyCount, 1)[0] = count;
                    z.W32(parts + L.XAnimParts.notify, notify);
                }
                exercised = true; break;
            }
            rig.Check(exercised, "actual admitted clip and controlled metadata boundaries exercised");
        }
        finally
        {
            g.inst.com_sv_running = oldRunning; g.inst.gScrAnimPub.xanim_num[1] = oldCount;
            oldLookup.CopyTo(g.playerAnimTrees_, 0); g.playerAnimTree_ = oldTree;
        }
    }
}
