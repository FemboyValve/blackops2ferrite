using System.Buffers.Binary;
using System.Numerics;
using System.Text;
using T6.Content;
using T6.Content.Gsc;
using T6.Content.Loader;
using T6.Content.LuiCod;

namespace T6.Game;

internal static class T6ClientAnimBuiltinTests
{
    // The client animation methods (T6ClientAnimBuiltins) over the map's real client animation trees and a real model:
    // cent->tree and its lifetime with the DObj (T6ClientScriptWorld.XAnim.cs), the setters' parameter rules and what
    // each leaves in the tree.
    [HudSuite("csc-anim-builtins")]
    static void Builtins(T6HudRig rig) { using var harness = new Harness(rig); harness.Builtins(); }

    // CG_UpdateEntInfo over the same trees: the per-frame step by cg.frametime, the notetracks it crosses and what
    // CG_ProcessClientNote makes of them.
    [HudSuite("csc-anim-update")]
    static void Update(T6HudRig rig) { using var harness = new Harness(rig); harness.Update(); }

    // The client trees of players and corpses: the face animations the client scripts play on them, and the events
    // that reach a whole player tree (CG_ResetPlayerEntity, the corpse's clone, a client leaving).
    [HudSuite("csc-anim-players")]
    static void Players(T6HudRig rig) { using var harness = new Harness(rig); harness.Players(); }

    // The pose a tree gives its DObj (T6ClientScriptWorld.CentAnimLocals), against the zone animation decoded on its
    // own (T6AnimExtractor) at whole frames.
    [HudSuite("csc-anim-pose")]
    static void Pose(T6HudRig rig) { using var harness = new Harness(rig); harness.Pose(); }

    // animscripted on a client script mover: the scripted tail of CScr_SetAnimInternal, CG_ScriptedAnimUpdate and the
    // pose CG_ProcessFakeEntity gives the mover from then on (T6ClientScriptedAnim.cs).
    [HudSuite("csc-anim-scripted")]
    static void Scripted(T6HudRig rig) { using var harness = new Harness(rig); harness.Scripted(); }

    // The map's client scripts loaded and started, with a DObj owner the suite answers for: the trophy system model
    // (the one that has the most bones of its deploy animation) on whichever entity the suite names.
    sealed class Harness : IDisposable
    {
        readonly T6HudRig rig;
        readonly GscInstance instance;
        readonly T6ClientScriptWorld world;
        readonly T6ClientScriptRuntime runtime;
        readonly Dictionary<int, uint[]> models = [];
        readonly LuiCodCgame? oldCg;
        readonly int oldFlags;
        readonly uint trophyTree, playerTree;
        readonly Anim deploy, spin, root, head, casual;
        readonly T6XAnims anims;
        readonly T6XAnimParts deployParts;
        readonly XAssetEntry trophy, other;
        readonly XMemory memory;
        readonly T6XAnimInfoPool pool;
        int bottomOfCall = -1;

        internal Harness(T6HudRig rig)
        {
            this.rig = rig;
            instance = rig.Game.clientInst;
            world = new T6ClientScriptWorld(rig.Game, rig.ClientEngine, () => {}, () => new(0, 0, false, false), () => 0);
            oldCg = rig.ClientEngine.cgArray;
            oldFlags = rig.ClientEngine.clientUIActiveFlags;
            rig.ClientEngine.cgArray = new LuiCodCgame { clientNum = 0 };
            rig.ClientEngine.clientUIActiveFlags = 1;
            runtime = new T6ClientScriptRuntime(instance, rig.Game.ClientScriptEnvironment, world, _ => 0);
            world.DObjs.BindExistence(owner => models.ContainsKey(owner.Entity));
            world.DObjs.BindModels(owner => models.GetValueOrDefault(owner.Entity));
            try
            {
                if (instance.canonicalStrings!.gCanonicalStringTableCount == 0) GscObjCompiler.Scr_ResetObjCompile(rig.Inst);
                runtime.Load(rig.Game.Database.LevelZone!.Name, "tdm");
                runtime.Start();
                instance.gScrVmPub.debugCode = true;
                trophyTree = world.FindAnimationTree("mp_trophy_system"); playerTree = world.FindAnimationTree("multiplayer");
                rig.Check(trophyTree != 0 && playerTree != 0, "the map's client scripts load the trophy system and multiplayer trees");
                deploy = new(world.FindScriptAnim(trophyTree, "o_trophy_deploy")); spin = new(world.FindScriptAnim(trophyTree, "o_trophy_spin"));
                root = new(trophyTree << 16);
                head = new(world.FindScriptAnim(playerTree, "head")); casual = new(world.FindScriptAnim(playerTree, "pf_casual_idle"));
                anims = world.ScriptAnims(trophyTree);
                deployParts = anims.Entries[deploy.Value & 0xffff].Parts!;
                var deployBones = deployParts.BoneNames.Select(name => Encoding.Latin1.GetString(rig.Game.sl.SL_ConvertToString(name))).ToHashSet();
                memory = rig.Game.Database.Memory;
                var bones = memory;
                string[] BoneNames(uint header) => Enumerable.Range(0, bones.U8(header + L.XModel.numBones)).Select(bone =>
                    rig.Game.Database.ScriptString(bones.U16(bones.U32(header + L.XModel.field5_0x8) + (uint)bone * 2))).ToArray();
                trophy = rig.Game.Database.AssetsOfType(XAssetType.XModel).Where(asset => asset.Name.Contains("trophy"))
                    .OrderByDescending(asset => BoneNames(asset.Header).Count(deployBones.Contains)).ThenBy(asset => asset.Name).First();
                other = rig.Game.Database.AssetsOfType(XAssetType.XModel).First(asset => asset.Header != trophy.Header && !asset.Name.Contains("trophy"));
                int matched = BoneNames(trophy.Header).Count(deployBones.Contains);
                rig.Check(matched > 1, $"a trophy system model carries the deploy animation's bones ({trophy.Name}: {matched} of {deployBones.Count})");
                pool = world.XAnimPool;
            }
            catch { Dispose(); throw; }
        }

        public void Dispose()
        {
            world.DObjs.Unbind();
            runtime.Dispose();
            world.ClearLevel();
            rig.ClientEngine.cgArray = oldCg;
            rig.ClientEngine.clientUIActiveFlags = oldFlags;
        }

        internal void Builtins()
        {
            // 40: a missile (the trophy system), 41: a script mover, 42: a general entity without a DObj, 9: a player.
            Admit(100, (40, 4, 1), (41, 6, 1), (42, 0, 1), (9, 1, 1));
            models[40] = [trophy.Header]; models[41] = [trophy.Header]; models[9] = [trophy.Header];

            // ---- useanimtree / hasanimtree ----
            rig.CheckEqual(Error(() => Method(0x007c4f70, 9, (int)trophyTree)), "UseAnimTree: Can not be called on a player or an actor.", "useanimtree refuses a player");
            rig.CheckEqual(Error(() => MethodOf(0x007c4f70, new scr_entref_t(40, 1, 0), (int)trophyTree)), "not an entity", "a non-entity reference is the script error");
            rig.CheckEqual(Error(() => Method(0x007c4f70, 40, 99)), "bad anim tree", "an integer that is no loaded tree index");
            rig.CheckEqual(Error(() => Method(0x007c4f70, 40, "mp_trophy_system")), "type string is not an animtree", "#animtree is an integer value");
            rig.CheckEqual(Error(() => Method(0x007c4f70, 42, (int)trophyTree)), "Cannot set an animtree into an entity that has no model.", "useanimtree needs the DObj");
            rig.CheckEqual(Int(Method(0x007c4f70, 42, (int)trophyTree, 1)), 0, "useanimtree(tree, true) answers 0 without a DObj");
            rig.CheckEqual(Int(Method(0x007c50d0, 40)), 0, "hasanimtree before useanimtree");
            rig.CheckEqual(Error(() => Method(0x007c6050, 40, deploy)), "SetAnim*: Entity does not have an animtree.", "setanim before useanimtree");
            rig.CheckEqual(Error(() => Method(0x007c6050, 42, deploy)), "Client entity has no model or animtree.", "CScr_GetEntAnimTree without tree and DObj");
            rig.CheckEqual(Int(Method(0x007c4f70, 40, (int)trophyTree)), 1, "useanimtree answers 1");
            rig.CheckEqual(Int(Method(0x007c50d0, 40)), 1, "hasanimtree after useanimtree");
            var cent = world.ClientAnimDObj(40)!;
            var tree = cent.Tree!;
            rig.Check(ReferenceEquals(cent.Obj.Tree, tree) && tree.Inst == 1 && tree.Children == 0 && ReferenceEquals(tree.Anims, anims),
                "the new tree is cent->tree and the DObj's, over the script tree's XAnim_s, empty, with the client instance word");
            rig.CheckEqual(cent.Obj.NumBones, (int)memory.U8(trophy.Header + L.XModel.numBones), "the DObj carries the model's bones");

            // ---- setanim ----
            rig.CheckEqual(Error(() => Method(0x007c6050, 40)), "Not enough parameters.", "setanim without an animation");
            rig.CheckEqual(Error(() => Method(0x007c6050, 40, deploy, -1f)), "must set nonnegative weight", "negative weight");
            rig.CheckEqual(Error(() => Method(0x007c6050, 40, deploy, 1f, -1f)), "must set nonnegative goal time", "negative goal time");
            rig.CheckEqual(Error(() => Method(0x007c6050, 40, deploy, 1f, 0f, -1f)), "must set nonnegative rate", "negative rate");
            rig.CheckEqual(Error(() => Method(0x007c6050, 40, deploy, 1f, 0f, 1f, 1f)), "too many parameters", "a fifth parameter");
            rig.CheckEqual(tree.Children, (ushort)0, "a refused setanim leaves the tree empty");
            Method(0x007c6050, 40, deploy, 1f, 0f, 1f);
            var info = tree.GetInfo(deploy.Value & 0xffff)!;
            rig.Check(tree.Children != 0 && info.GoalWeight == 1f && info.Rate == 1f && info.NotifyName == 0 && info.AnimToModel != 0,
                "setanim(anim, 1, 0, 1) makes the root and the animation's info with its bone map");
            Method(0x007c6050, 40, spin);
            var spinInfo = tree.GetInfo(spin.Value & 0xffff)!;
            rig.Check(spinInfo.GoalWeight == 1f && spinInfo.GoalTime == 0.2f && spinInfo.Rate == 1f, "the defaults are weight 1, time 0.2, rate 1");
            rig.Check(tree.GetInfo(deploy.Value & 0xffff) != null, "setanim does not clear the sibling (it is no knob)");
            Method(0x007c60d0, 40, "deployed", deploy, 1f, 0f, 1f);
            info = tree.GetInfo(deploy.Value & 0xffff)!;
            rig.CheckEqual(Encoding.Latin1.GetString(rig.Game.sl.SL_ConvertToString(info.NotifyName)), "deployed", "setflaggedanim stores the notify name");
            rig.CheckEqual((int)info.NotifyType, 2, "a weighted flagged animation notifies the client (type 2)");
            rig.Check(Trap(() => Method(0x007c6150, 40, deploy, 1f, 0f, 1f))?.Contains("CG_AddPacketEntity") == true,
                "animscripted on a snapshot entity traps naming the packet entity pose owner");

            // ---- time ----
            Method(0x007c6780, 40, deploy, 0.5f);
            rig.CheckEqual(Float(Method(0x007c6520, 40, deploy)), 0.5f, "setanimtime / getanimtime");
            rig.CheckEqual(Error(() => Method(0x007c6780, 40, deploy, -0.5f)), "must be > 0", "setanimtime below 0");
            rig.CheckEqual(Error(() => Method(0x007c6780, 40, deploy, 1.5f)), "must be < 1", "setanimtime above 1");
            rig.CheckEqual(Error(() => Method(0x007c6780, 40, spin, 1f)), "cannot set time 1 on looping animation", "time 1 on a looping animation");
            rig.CheckEqual(Error(() => Method(0x007c6780, 40, root, 0.5f)), "not a timed animation", "setanimtime on an unsynchronised blend node");
            rig.CheckEqual(Error(() => Method(0x007c6520, 40, root)), "blended nonsynchronized animation has no concept of time", "getanimtime on the root");
            Method(0x007c6780, 41, deploy, 0.5f);
            rig.Check(world.ClientAnimDObj(41)!.Tree == null, "setanimtime without a tree does nothing");
            rig.CheckEqual(Float(Fn(0x00438560, deploy)), (float)((double)deployParts.NumFrames / deployParts.Framerate), "getanimlength is numframes / framerate");
            rig.Check(deployParts.Framerate > 0 && deployParts.NumFrames == 8, "the deploy animation's frames and rate come from the zone");
            rig.CheckEqual(Error(() => Fn(0x00438560, root)), "non-primitive animation has no concept of length", "getanimlength of a blend node");
            rig.Check(Trap(() => Method(0x007c6640, 40, deploy))?.Contains($"tree {trophyTree} of script user 1") == true,
                "getanimcurrframecount reads the second script user's trees, which the client scripts do not load");

            // ---- children ----
            rig.CheckEqual(Int(Method(0x007c63e0, 40, root)), 2, "animgetnumchildren of the root");
            rig.CheckEqual(Method(0x007c6250, 40, root, 1).u, spin.Value, "animgetchildat(root, 1) is the second animation of the tree");
            rig.CheckEqual(Method(0x007c6250, 40, root, 1).type, VarType.VAR_ANIMATION, "animgetchildat returns an animation");
            rig.CheckEqual(Error(() => Method(0x007c6250, 40, root, 2)), "must be a valid child index", "animgetchildat past the children");

            // ---- knobs and clears: a server entity takes client animations only ----
            rig.CheckEqual(Error(() => Method(0x007c57a0, 40, deploy, 1f, 0f, 1f)),
                "SetAnimKnob*: Attempting to play a non-client animation on an entity from the server.", "setanimknob of a non-client animation");
            rig.CheckEqual(Error(() => Method(0x007c57a0, 40, deploy, 1f, 0f)), 
                "SetAnimKnob*: Attempting to play a non-client animation on an entity from the server.", "the client test precedes the parameter count");
            rig.CheckEqual(Error(() => Method(0x007c57a0, 41, deploy, 1f, 0f, 1f)),
                "CScr_SetAnimKnobInternal called on an entity that doesn't have an anim tree", "setanimknob without a tree");
            rig.CheckEqual(Error(() => Method(0x007c5c30, 40, deploy, deploy)), "root anim is not an ancestor of the anim", "setanimknoball with the animation as its own root");
            rig.CheckEqual(Error(() => Method(0x007c5c30, 40, deploy, head)), "root anim is not in the same anim tree", "setanimknoball across trees");
            rig.CheckEqual(Error(() => Method(0x007c5c30, 40, deploy, root)),
                "SetAnimKnobAll*: Attempting to play a non-client animation on an entity from the server.", "setanimknoball of a non-client animation");
            rig.CheckEqual(Error(() => Method(0x007c5170, 40, deploy, 0f)),
                "ClearAnim: Attempting to clear a non-client animation on an entity from the server.", "clearanim of a non-client animation");
            rig.CheckEqual(Error(() => Method(0x007c52c0, 40, deploy, 0f)),
                "ClearAnimLimited: Attempting to clear a non-client animation on an entity from the server.", "clearanimlimited of a non-client animation");
            rig.CheckEqual(Error(() => Method(0x007c5170, 41, deploy, 0f)), "ClearAnim called on an entity that doesn't have an anim tree", "clearanim without a tree");

            // ---- rates ----
            rig.CheckEqual(Float(Method(0x007c69e0, 40)), 1f, "getentityanimrate outside Zombies");
            rig.CheckEqual(Error(() => Method(0x007c6920, 40, 2f)), "must be < 1", "setentityanimrate checks its rate");
            Method(0x007c6920, 40, 0.5f);
            Fn(0x007cdad0, (int)trophyTree);

            // ---- the tree lives as long as the DObj ----
            Method(0x007c4f70, 40, (int)trophyTree);
            rig.Check(!ReferenceEquals(world.ClientAnimDObj(40)!.Tree, tree) && tree.Children != 0, "a second useanimtree replaces cent->tree and leaves the old tree's infos");
            Method(0x007c6050, 40, deploy, 1f, 0f, 1f);
            int held = pool.FreeCount;
            models[40] = [other.Header];
            rig.CheckEqual(Int(Method(0x007c50d0, 40)), 0, "a DObj made again for another model has no tree (CG_SafeDObjFree freed it)");
            rig.Check(pool.FreeCount > held, "the freed tree returned its infos");
            Method(0x007c4f70, 40, (int)trophyTree);
            Method(0x007c6050, 40, deploy, 1f, 0f, 1f);
            Admit(150, (40, 4, 2), (41, 6, 1), (42, 0, 1), (9, 1, 1));
            rig.CheckEqual(Int(Method(0x007c50d0, 40)), 0, "another incarnation in the slot starts without a tree");
            Method(0x007c4f70, 40, (int)trophyTree);
            Admit(200, (41, 6, 1), (42, 0, 1), (9, 1, 1));
            models.Remove(40);
            world.ClientAnimDObj(41);
            rig.Check(world.HasCentAnim(40), "the record of an entity that left is held until its DObj is asked for");
            rig.Check(world.ClientAnimDObj(40) == null && !world.HasCentAnim(40), "an entity that left the snapshot loses DObj and tree");
            world.ClearLevel();
            rig.CheckEqual(pool.FreeCount, T6XAnimInfoPool.Capacity - 1, "the level's end frees every tree, the orphaned one included");
            rig.CheckEqual(pool.StringReferences, 0, "and every bone map");
        }

        internal void Update()
        {
            var cg = rig.ClientEngine.cgArray!;
            var seen = new List<(int Entity, string Note, string Name, uint Type)>();
            world.ClientNoteObserver = (entity, note) => seen.Add((entity, Text(note.NotetrackName), Text(note.NotifyName), note.NotifyType));
            // 40: the trophy system (a missile); 41: a script mover with the same model; 43: a missile without a tree.
            Admit(100, (40, 4, 1), (41, 6, 1), (43, 4, 1));
            models[40] = [trophy.Header]; models[41] = [trophy.Header]; models[43] = [trophy.Header];
            cg.time = 100;
            world.UpdateEntInfo(runtime);
            Method(0x007c4f70, 40, (int)trophyTree);
            Method(0x007c60d0, 40, "deployed", deploy, 1f, 0f, 1f);
            Method(0x007c4f70, 41, (int)trophyTree);
            Method(0x007c6050, 41, spin, 1f, 0f, 1f);
            var tree = world.ClientAnimDObj(40)!.Tree!;
            var info = tree.GetInfo(deploy.Value & 0xffff)!;
            world.UpdateEntInfo(runtime);
            rig.CheckEqual(info.CurrentAnimTime, 0f, "a frame the cgame clock did not advance in steps nothing");
            rig.CheckEqual(info.Weight, 1f, "a goal time of 0 reaches the goal weight in the first step");
            cg.time = 150;
            world.UpdateEntInfo(runtime);
            float step = 50 * 0.001f * deployParts.Frequency;
            rig.CheckEqual(info.CurrentAnimTime, step, "the tree advances by cg.frametime * 0.001 * frequency at rate 1");
            cg.time = 120;
            world.UpdateEntInfo(runtime);
            rig.CheckEqual(info.CurrentAnimTime, step, "a clock that runs backwards is a frametime of 0");
            cg.time = 170;
            world.UpdateEntInfo(runtime);
            rig.CheckEqual(info.CurrentAnimTime, step + 50 * 0.001f * deployParts.Frequency, "the frame time is measured from the previous frame's clock");
            rig.Check(seen.All(note => note.Entity != 43), "an entity without a tree has no notetracks");
            // Run the deploy animation out: its notetracks arrive in order, each as (notify name, notetrack), the last "end".
            for (int frame = 0; frame < 400 && info.CurrentAnimTime < 1f; ++frame)
            {
                cg.time += 16;
                world.UpdateEntInfo(runtime);
            }
            rig.CheckEqual(info.CurrentAnimTime, 1f, "a nonlooping animation stops at 1");
            var deployed = seen.Where(note => note.Entity == 40).ToArray();
            rig.CheckEqual(string.Join(",", deployed.Select(note => note.Note)),
                string.Join(",", deployParts.Notify.Select(note => Text(note.Name))), "every notetrack of the animation is delivered once, in the asset's order");
            rig.Check(deployed.Length > 1 && deployed[0].Note.StartsWith("sndnt#") && deployed[^1].Note == "end" &&
                deployed.All(note => note.Name == "deployed" && note.Type == 0),
                "each carries the flagged animation's notify name in place of its notify type; a sound notetrack precedes \"end\"");
            cg.time += 16;
            world.UpdateEntInfo(runtime);
            var resting = seen.Where(note => note.Entity == 40).ToArray();
            rig.Check(resting.Length == deployed.Length + 1 && resting[^1].Note == "end",
                "an animation resting at 1 reports \"end\" again each frame (XAnimProcessClientNotify's oldTime == 1 arm)");
            var spinInfo = world.ClientAnimDObj(41)!.Tree!.GetInfo(spin.Value & 0xffff)!;
            float last = spinInfo.CurrentAnimTime;
            bool wrapped = false;
            for (int frame = 0; frame < 400 && !wrapped; ++frame)
            {
                cg.time += 16;
                world.UpdateEntInfo(runtime);
                wrapped = spinInfo.CurrentAnimTime < last;
                last = spinInfo.CurrentAnimTime;
            }
            rig.Check(wrapped && spinInfo.CycleCount > 0, "a looping animation wraps and counts its cycle");
            var spun = seen.Where(note => note.Entity == 41).ToArray();
            rig.Check(spun.Length != 0 && spun.All(note => note.Name.Length == 0 && note.Type == 2),
                "an unflagged animation's notetracks carry the client notify type and no name (they are read by name)");
            // The entity leaves the snapshot: CG_ShutdownEntity frees DObj and tree before the next step.
            int held = pool.FreeCount;
            Admit(cg.time + 50, (41, 6, 1), (43, 4, 1));
            cg.time += 50;
            models.Remove(40);
            world.UpdateEntInfo(runtime);
            rig.Check(!world.HasCentAnim(40) && pool.FreeCount > held, "the tree of an entity that left is freed by the next frame");
            // Another incarnation of the mover: its tree goes with the old DObj.
            Admit(cg.time + 50, (41, 6, 2), (43, 4, 1));
            cg.time += 50;
            world.UpdateEntInfo(runtime);
            rig.Check(!world.HasCentAnim(41), "a new incarnation does not inherit the tree");
            world.ClientNoteObserver = null;
        }

        internal void Players()
        {
            var cg = rig.ClientEngine.cgArray!;
            var seen = new List<(int Entity, string Note, string Name)>();
            world.ClientNoteObserver = (entity, note) => seen.Add((entity, Text(note.NotetrackName), Text(note.NotifyName)));
            Anim Face(string name) => new(world.FindScriptAnim(playerTree, name));
            Anim alert = Face("pf_alert_idle"), pain = Face("pf_pain"), death = Face("pf_death");
            // 9 and 10: players (clients 9 and 10); 0 is the local client.
            AdmitClients(100, [9, 10], new Ent(9, 1, 1, 0, 9), new Ent(10, 1, 1, 0, 10));
            cg.time = 100;
            models[9] = [trophy.Header];
            world.UpdateEntInfo(runtime);

            // ---- the face animations: client knobs on the player's tree ----
            rig.CheckEqual(Int(Method(0x007c50d0, 10)), 0, "a player centity that has had no DObj has no tree yet");
            rig.CheckEqual(Error(() => Method(0x007c57a0, 10, casual, 1f, 0.1f, 1f)), "Client entity has no model or animtree.",
                "a player without a DObj and without a tree is the script error");
            rig.CheckEqual(Error(() => Method(0x007c6050, 9, casual)), "SetAnim*: Can not be called on a player or an actor.", "setanim refuses a player");
            rig.CheckEqual(Error(() => Method(0x007c4f70, 9, (int)playerTree)), "UseAnimTree: Can not be called on a player or an actor.", "useanimtree refuses a player");
            Method(0x007c57a0, 9, casual, 1f, 0.1f, 1f);
            rig.CheckEqual(Int(Method(0x007c50d0, 9)), 1, "the player's DObj carries the client's tree, and cent->tree is that tree");
            var tree = world.ClientAnimDObj(9)!.Tree!;
            rig.Check(ReferenceEquals(tree.Anims, world.ScriptAnims(playerTree)) && ReferenceEquals(world.ClientAnimDObj(9)!.Obj.Tree, tree),
                "the tree is over the multiplayer XAnim_s");
            var casualInfo = tree.GetInfo(casual.Value & 0xffff)!;
            var headInfo = tree.GetInfo(head.Value & 0xffff)!;
            rig.Check(casualInfo.GoalWeight == 1f && casualInfo.GoalTime == 0.1f && headInfo.GoalWeight == 1f,
                "setanimknob(anim, 1, 0.1, 1) plays the face animation under its head group");
            Method(0x007c6190, 9, "face", pain, 1f, 0.1f, 1f);
            var painInfo = tree.GetInfo(pain.Value & 0xffff)!;
            rig.Check(painInfo.GoalWeight == 1f && casualInfo.GoalWeight == 0f && Text(painInfo.NotifyName) == "face",
                "setflaggedanimknob takes the knob: the sibling's goal weight drops to 0");
            for (int frame = 0; frame < 400 && painInfo.CurrentAnimTime < 1f; ++frame)
            {
                cg.time += 16;
                world.UpdateEntInfo(runtime);
            }
            rig.Check(seen.Count != 0 && seen.All(note => note.Entity == 9 && note.Name == "face") && seen[^1].Note == "end",
                "the player's tree is stepped with the packet entities and its flagged notetracks are delivered");
            rig.Check(tree.GetInfo(casual.Value & 0xffff) == null, "an animation blended out to 0 is freed");
            rig.CheckEqual(Float(Fn(0x00438560, pain)), (float)((double)painInfo.Parts!.NumFrames / painInfo.Parts.Framerate), "getanimlength of a face animation");
            Method(0x007c5170, 9, pain, 0f);
            rig.CheckEqual(painInfo.GoalWeight, 0f, "clearanim of a client animation on a server entity");
            Method(0x007c57a0, 9, alert, 1f, 0f, 1f);

            // ---- a player's tree outlives its DObj ----
            models.Remove(9);
            Method(0x007c57a0, 9, casual, 1f, 0f, 1f);
            rig.Check(tree.GetInfo(casual.Value & 0xffff) == null, "setanimknob without a DObj does nothing");
            rig.CheckEqual(Int(Method(0x007c50d0, 9)), 1, "and the player centity keeps its tree (CG_SafeDObjFree leaves the first 0x12 alone)");
            rig.Check(tree.GetInfo(alert.Value & 0xffff) != null, "the tree keeps what it played");
            models[9] = [other.Header];
            Method(0x007c57a0, 9, casual, 1f, 0f, 1f);
            rig.Check(ReferenceEquals(world.ClientAnimDObj(9)!.Tree, tree) && tree.GetInfo(casual.Value & 0xffff) != null,
                "a DObj made again takes the same tree (DObjCreate rebuilds its bone maps)");

            // ---- a corpse clones its player's tree ----
            int before = seen.Count;
            AdmitClients(cg.time += 50, [9, 10], new Ent(9, 1, 1, 0, 9), new Ent(10, 1, 1, 0, 10), new Ent(20, 2, 1, 0x10, 9));
            models[20] = [other.Header];
            rig.CheckEqual(Int(Method(0x007c50d0, 20)), 0, "a corpse has no cent->tree");
            var corpse = world.ClientAnimDObj(20)!.Obj.Tree!;
            rig.Check(!ReferenceEquals(corpse, tree) && corpse.GetInfo(casual.Value & 0xffff) is { GoalWeight: 1f },
                "ResetEntity_Internal clones the player's tree into the corpse's");
            Method(0x007c57a0, 20, death, 1f, 0f, 1f);
            rig.Check(corpse.GetInfo(death.Value & 0xffff) is { GoalWeight: 1f } && tree.GetInfo(death.Value & 0xffff) == null,
                "setanimknob on the corpse plays on the corpse's own tree");

            // ---- CG_ResetPlayerEntity: a player that enters the snapshot again starts with a cleared tree ----
            AdmitClients(cg.time += 50, [9, 10], new Ent(10, 1, 1, 0, 10));
            world.UpdateEntInfo(runtime);
            rig.Check(tree.GetInfo(casual.Value & 0xffff) is { GoalWeight: 1f }, "leaving the snapshot does not touch the client's tree");
            AdmitClients(cg.time += 50, [9, 10], new Ent(9, 1, 1, 0, 9), new Ent(10, 1, 1, 0, 10));
            var rootInfo = tree.Pool[tree.Children];
            rig.Check(tree.GetInfo(casual.Value & 0xffff) is { GoalWeight: 1f } && rootInfo.GoalWeight == 1f && rootInfo.Weight == 0f && rootInfo.GoalTime == 0f,
                "the new entity's reset clears the root at once and the body setters bring it back; the separate head group keeps playing");
            world.UpdateEntInfo(runtime);
            rig.CheckEqual(rootInfo.Weight, 1f, "the root is back at full weight after the next step");
            AdmitClients(cg.time += 50, [9, 10], new Ent(9, 1, 1, 0x40000, 9), new Ent(10, 1, 1, 0, 10));
            rig.Check(tree.GetInfo(casual.Value & 0xffff) is { GoalWeight: 1f }, "an entity that stays is not reset");
            world.ResetPlayerAnim(9, false, 0);
            world.ResetPlayerAnim(9, true, 0x40000);
            rig.CheckEqual(rootInfo.Weight, 1f, "a reset without resetAnimation (the teleport bit) or with eFlags 0x40000 leaves the tree alone");
            world.ResetPlayerAnim(9, true, 0);
            rig.Check(rootInfo.Weight == 0f && rootInfo.GoalWeight == 1f, "the local client's ResetEntity resets its tree the same way");

            // ---- a client that leaves loses its tree's instances ----
            Method(0x007c57a0, 9, casual, 1f, 0f, 1f);
            AdmitClients(cg.time += 50, [10], new Ent(9, 1, 1, 0, 9), new Ent(10, 1, 1, 0, 10));
            rig.CheckEqual(tree.Children, (ushort)0, "the tree of a client the snapshot no longer lists is emptied");
            world.ClientNoteObserver = null;
            world.ClearLevel();
            rig.CheckEqual(pool.FreeCount, T6XAnimInfoPool.Capacity - 1, "the level's end frees the player and corpse trees");
            rig.CheckEqual(pool.StringReferences, 0, "and their bone maps");
        }

        internal void Pose()
        {
            var cg = rig.ClientEngine.cgArray!;
            var zone = rig.Game.Database.LevelZone!;
            Admit(100, (41, 6, 1), (40, 4, 1));
            cg.time = 100;
            models[41] = [trophy.Header]; models[40] = [trophy.Header];
            uint[] dobj = [trophy.Header];
            rig.Check(world.CentAnimLocals(41, 1, 6, dobj) == null, "an entity without a record keeps its model's pose");
            Method(0x007c4f70, 41, (int)trophyTree);
            rig.Check(world.CentAnimLocals(41, 1, 6, dobj) == null, "an empty tree poses nothing");
            Method(0x007c6050, 41, deploy, 1f, 0f, 1f);
            world.UpdateEntInfo(runtime);
            var skeleton = T6SkeletalExtractor.Extract(zone, trophy.Header);
            var clip = T6AnimExtractor.Extract(zone, rig.Game.Database.Find(XAssetType.XAnimParts, "o_trophy_deploy")!.Header, skeleton);
            var sampler = new T6PlayerPoseSampler(rig.Game.Database, rig.ClientEngine.Weapons);
            var rest = sampler.BaseLocals(trophy.Header);
            rig.Check(clip.Tracks.Count > 1 && clip.FrameCount == deployParts.NumFrames + 1, "the decoded clip has the animation's frames and several bones of the model");
            float worstRotation = 0, worstTranslation = 0, moved = 0;
            int compared = 0;
            foreach (int frame in new[] { 0, 3, deployParts.NumFrames })
            {
                Method(0x007c6780, 41, deploy, (float)frame / deployParts.NumFrames);
                var locals = world.CentAnimLocals(41, 1, 6, dobj)!;
                rig.Check(locals.Length == 1 && locals[0].Length == skeleton.Bones.Count, "one local per bone of each model");
                var expected = rest.ToArray();
                foreach (var track in clip.Tracks) expected[track.Bone] = track.Samples[frame];
                for (int bone = 0; bone < expected.Length; ++bone, ++compared)
                {
                    var got = System.Numerics.Quaternion.Normalize(locals[0][bone].Rotation);
                    var want = System.Numerics.Quaternion.Normalize(expected[bone].Rotation);
                    worstRotation = MathF.Max(worstRotation, 1 - MathF.Abs(System.Numerics.Quaternion.Dot(got, want)));
                    worstTranslation = MathF.Max(worstTranslation, (locals[0][bone].Translation - expected[bone].Translation).Length());
                    moved = MathF.Max(moved, 1 - MathF.Abs(System.Numerics.Quaternion.Dot(want, System.Numerics.Quaternion.Normalize(rest[bone].Rotation))) +
                        (expected[bone].Translation - rest[bone].Translation).Length());
                }
            }
            rig.Check(moved > 0.01f, $"the deploy animation moves the model away from its own pose ({moved})");
            rig.Check(worstRotation < 1e-5f && worstTranslation < 1e-3f,
                $"DObjCalcAnim's locals are the decoded animation's at whole frames, the model's own for the other bones ({compared} bones, rotation {worstRotation}, translation {worstTranslation})");
            // A missile takes the same pose through its presentation's hook; another DObj is not this record's.
            Method(0x007c4f70, 40, (int)trophyTree);
            Method(0x007c6050, 40, deploy, 1f, 0f, 1f);
            rig.Check(world.CentAnimLocals(40, 1, 4, dobj) is { Length: 1 }, "the missile's tree poses its DObj");
            rig.Check(world.CentAnimLocals(40, 1, 4, [other.Header]) == null && !world.HasCentAnim(40),
                "a DObj made for another model list has no tree: the record of the freed one goes");
            rig.Check(world.CentAnimLocals(41, 2, 6, dobj) == null && !world.HasCentAnim(41), "nor has another incarnation");
            // The owner's model query poses the scene, which can make the entity's record before ClientAnimDObj does
            // (an actor's, in the full client): the record made meanwhile is the one returned, not added a second time.
            Admit(100, (41, 6, 1), (40, 4, 1), (44, 4, 1));
            models[44] = [trophy.Header];
            bool reentered = false;
            world.DObjs.BindModels(owner =>
            {
                if (owner.Entity == 44 && !reentered) { reentered = true; world.ClientAnimDObj(44); }
                return models.GetValueOrDefault(owner.Entity);
            });
            T6ClientScriptWorld.CentAnim? made = null;
            string? failure = Error(() => made = world.ClientAnimDObj(44));
            world.DObjs.BindModels(owner => models.GetValueOrDefault(owner.Entity));
            rig.Check(failure == null && made != null && ReferenceEquals(made, world.ClientAnimDObj(44)),
                $"a record made while the owner answered the model query is reused ({failure})");
            models.Remove(44);
        }

        internal void Scripted()
        {
            var cg = rig.ClientEngine.cgArray!;
            var engine = rig.ClientEngine;
            // 41: a snapshot script mover the client entities link to.
            Admit(100, (41, 6, 1));
            cg.time = 100;
            world.UpdateEntInfo(runtime);
            // The trophy system model as a registered game model.
            int index = Enumerable.Range(1, 0x1ff).First(n => engine.gameState.Get(0x436 + n).Length == 0);
            engine.gameState.Modified(0x436 + index, Encoding.Latin1.GetBytes(trophy.Name));
            try
            {
                // ---- the math ----
                Span<float> matrix = stackalloc float[12];
                GscBuiltinsCommon.AnglesToAxis([0f, 90f, 0f], matrix);
                matrix[9] = 10; matrix[10] = 20; matrix[11] = 30;
                float half = MathF.Sqrt(0.5f);
                T6ClientScriptWorld.LocalToWorldOriginAndAngles(matrix, [1f, 0f, 0f], [0f, 0f, half, half], out var localOrigin, out var localAngles);
                rig.Check((localOrigin - new Vector3(10, 21, 30)).Length() < 1e-4f && MathF.Abs(localAngles.Y - 180f) < 1e-3f && MathF.Abs(localAngles.X) < 1e-3f,
                    $"LocalToWorldOriginAndAngles carries a delta through the start matrix ({localOrigin}, {localAngles})");
                Vector3 point = default, error = new(3, 0, 0);
                T6ClientScriptWorld.ReduceOriginError(ref point, ref error, 50);
                rig.Check(MathF.Abs(point.X - 2.75f) < 0.01f && point.X == error.X && point.Y == 0,
                    $"a small origin error shrinks by frametime * 0.005 of its length ({point.X})");
                point = default; error = new(20, 0, 0);
                T6ClientScriptWorld.ReduceOriginError(ref point, ref error, 50);
                rig.Check(point == new Vector3(20, 0, 0) && error == default, "an origin error of 10 units or more is shown once more and dropped");
                Vector3 turn = new(350, 0, 5), turnError = new(30, -30, 10);
                T6ClientScriptWorld.ReduceAnglesError(ref turn, ref turnError, 50);
                rig.Check((turn - new Vector3(2, 348, 15)).Length() < 1e-3f && turnError == new Vector3(12, -12, 0),
                    $"an angle error closes at 360 degrees a second, the angle kept in [0, 360) ({turn}, {turnError})");

                // ---- animscripted ----
                int mover = Spawn(10, 20, 30);
                var entity = world.FakeEntities.FindEntity(mover)!;
                var cent = world.RequireClientCent(mover);
                Method(0x007c2ab0, mover, trophy.Name);
                models[mover] = [trophy.Header];
                rig.Check(world.HasClientDObj(mover), "the client script mover holds a DObj");
                rig.CheckEqual(Int(Method(0x007c4f70, mover, (int)trophyTree)), 1, "useanimtree on a client script mover");
                BinaryPrimitives.WriteSingleLittleEndian(entity.Image.AsSpan(GL.entityState_s.lerp + GL.LerpEntityState.apos + GL.trajectory_t.trBase + 4), 90f);
                world.ProcessClientScriptEntities(runtime);
                rig.Check(cent.Scripted == null && entity.Origin == new Vector3(10, 20, 30) && entity.Angles == new Vector3(0, 90, 0), "a mover without animScriptedAnim is posed by its trajectories");
                Method(0x007c6150, mover, deploy, 1f, 0f, 1f);
                ushort anim = (ushort)(deploy.Value & 0xffff);
                var image = entity.Image;
                int lerp = GL.entityState_s.lerp;
                rig.Check(cent.PrevAnimScriptedAnim == anim && BinaryPrimitives.ReadUInt16LittleEndian(image.AsSpan(lerp + GL.LerpEntityState.u + 0x10)) == anim,
                    "animscripted writes the animation into prevState and nextState animScriptedAnim");
                rig.Check(ReadVector(image, lerp + GL.LerpEntityState.pos + GL.trajectory_t.trDelta) == new Vector3(10, 20, 30) &&
                    ReadVector(image, lerp + GL.LerpEntityState.apos + GL.trajectory_t.trDelta) == new Vector3(0, 90, 0),
                    "and the pose the entity holds into the two trDelta");
                var tree = world.ClientAnimDObj(mover)!.Tree!;
                rig.Check(tree.GetInfo(anim) is { GoalWeight: 1f }, "the animation plays in the entity's tree");
                rig.Check(cent.Scripted == null, "the scripted state is CG_ScriptedAnimUpdate's, not the builtin's");
                // The pose moved 3 units before the first scripted frame: the step is the origin error.
                entity.Origin = new(13, 20, 30);
                // A moveto the scripted mover never follows.
                BinaryPrimitives.WriteSingleLittleEndian(image.AsSpan(lerp + GL.LerpEntityState.pos + GL.trajectory_t.trBase), 500f);
                cg.time = 150;
                world.UpdateEntInfo(runtime);
                world.ProcessClientScriptEntities(runtime);
                var scripted = cent.Scripted;
                rig.Check(scripted is { Started: true } && scripted.Anim == anim && (cent.Flags1 & 2) != 0, "the first frame makes the canimscripted_t and sets the error bit");
                if (scripted == null) return;
                rig.Check(scripted.Axis.AsSpan(0, 9).SequenceEqual(matrix[..9]) && scripted.Axis[9] == 10 && scripted.Axis[10] == 20 && scripted.Axis[11] == 30,
                    "its matrix is the trDelta pose");
                Span<float> rot = stackalloc float[4], trans = stackalloc float[3];
                T6XAnimCalc.XAnimCalcAbsDelta(world.ClientAnimDObj(mover)!.Obj, anim, rot, trans);
                T6ClientScriptWorld.LocalToWorldOriginAndAngles(scripted.Axis, trans, rot, out var want, out var wantAngles);
                rig.Check(MathF.Abs(entity.Origin.X - (want.X + 2.75f)) < 0.01f && MathF.Abs(entity.Origin.Y - want.Y) < 1e-4f && MathF.Abs(entity.Origin.Z - want.Z) < 1e-4f,
                    $"the pose is the animation's absolute delta through the matrix plus the reduced error ({entity.Origin} for {want})");
                rig.Check(MathF.Abs(cent.OriginError.X - 2.75f) < 0.01f, $"the origin error is what the frame left of it ({cent.OriginError.X})");
                rig.Check(MathF.Abs(T6Angles.AngleSubtractFloat(entity.Angles.Y, wantAngles.Y)) < 1e-3f, $"the angles are the delta's through the matrix ({entity.Angles.Y}, {wantAngles.Y})");
                for (int frame = 0; frame < 200; ++frame)
                {
                    cg.time += 16;
                    world.UpdateEntInfo(runtime);
                    world.ProcessClientScriptEntities(runtime);
                }
                T6XAnimCalc.XAnimCalcAbsDelta(world.ClientAnimDObj(mover)!.Obj, anim, rot, trans);
                T6ClientScriptWorld.LocalToWorldOriginAndAngles(scripted.Axis, trans, rot, out want, out _);
                rig.Check(cent.OriginError == default && (entity.Origin - want).Length() < 1e-3f,
                    $"the error runs out and the mover rests on the animation's pose, off its trajectory ({entity.Origin})");
                // The same animation again keeps the matrix; another one takes the pose of the call.
                entity.Origin = new(40, 50, 60);
                Method(0x007c6150, mover, deploy, 1f, 0f, 1f);
                world.ProcessClientScriptEntities(runtime);
                rig.Check(ReferenceEquals(cent.Scripted, scripted) && scripted.Axis[9] == 10, "animscripted of the animation already scripted keeps the start matrix");
                entity.Origin = new(40, 50, 60);
                Method(0x007c6170, mover, "spun", spin, 1f, 0f, 1f);
                world.ProcessClientScriptEntities(runtime);
                rig.Check(scripted.Anim == (ushort)(spin.Value & 0xffff) && scripted.Axis[9] == 40 && scripted.Axis[10] == 50 && scripted.Axis[11] == 60,
                    "animflaggedscripted of another animation takes the pose of the call as the new matrix");
                rig.CheckEqual(Text(tree.GetInfo(spin.Value & 0xffff)!.NotifyName), "spun", "and stores the notify name");

                // ---- linked: the animation plays in the parent's space ----
                int child = Spawn(100, 0, 0);
                var childEntity = world.FakeEntities.FindEntity(child)!;
                var childCent = world.RequireClientCent(child);
                Method(0x007c2ab0, child, trophy.Name);
                models[child] = [trophy.Header];
                Method(0x007c4f70, child, (int)trophyTree);
                Method(0x007c6cb0, child, new scr_entref_t(41, 0, 0));
                rig.Check(childCent.Link is { LinkEnt: 41 } && childCent.Link.Axis[9] == 100, "linkto keeps the offset to the parent");
                Method(0x007c6150, child, deploy, 1f, 0f, 1f);
                world.ProcessClientScriptEntities(runtime);
                Span<float> identity = stackalloc float[12];
                identity[0] = identity[4] = identity[8] = 1;
                rig.Check(childCent.Scripted != null && childCent.Link!.Axis.AsSpan().SequenceEqual(identity), "a scripted linked mover's link matrix becomes the identity");
                T6XAnimCalc.XAnimCalcAbsDelta(world.ClientAnimDObj(child)!.Obj, anim, rot, trans);
                var parent = world.FindPacketEntity(41)!;
                Span<float> parentAxis = stackalloc float[12];
                GscBuiltinsCommon.AnglesToAxis([parent.Angles.X, parent.Angles.Y, parent.Angles.Z], parentAxis);
                parentAxis[9] = parent.Origin.X; parentAxis[10] = parent.Origin.Y; parentAxis[11] = parent.Origin.Z;
                T6ClientScriptWorld.LocalToWorldOriginAndAngles(parentAxis, trans, rot, out want, out _);
                rig.Check((childEntity.Origin - want).Length() < 1e-3f, $"it is posed at the animation's delta in the parent's matrix ({childEntity.Origin} for {want})");

                // ---- without a tree on the DObj the pose is left alone ----
                int bare = Spawn(7, 8, 9);
                world.SetAnimScripted(bare, anim, 0x007c6150);
                world.ProcessClientScriptEntities(runtime);
                rig.Check(world.RequireClientCent(bare).Scripted != null && world.FakeEntities.FindEntity(bare)!.Origin == new Vector3(7, 8, 9),
                    "CG_CalcEntityScriptedAnimTransform leaves the pose of an entity without a DObj tree");

                // ---- a snapshot entity ----
                models[41] = [trophy.Header];
                Method(0x007c4f70, 41, (int)trophyTree);
                rig.Check(Trap(() => Method(0x007c6150, 41, deploy, 1f, 0f, 1f))?.Contains("CG_AddPacketEntity") == true,
                    "animscripted on a snapshot entity traps naming the packet entity pose owner");

                // What the map's own client scripts animate (clientscripts/mp/_fxanim.csc).
                uint props = world.FindAnimationTree("fxanim_props");
                rig.Check(props != 0, "the map loads the fxanim_props tree: " + (props == 0 ? "" : string.Join(", ", world.ScriptAnimNames(props))));
            }
            finally
            {
                engine.gameState.Modified(0x436 + index, []);
            }
        }

        int Spawn(float x, float y, float z)
        {
            var value = Fn(0x007c0480, 0, new[] { x, y, z }, "script_model");
            rig.CheckEqual(value.type, VarType.VAR_POINTER, "spawn returns an entity");
            return instance.gScrVarGlob.objectVariableValue[value.u].u_f_next;
        }

        static Vector3 ReadVector(byte[] image, int offset) => new(BitConverter.ToSingle(image, offset),
            BitConverter.ToSingle(image, offset + 4), BitConverter.ToSingle(image, offset + 8));

        string Text(uint handle) => handle == 0 ? "" : Encoding.Latin1.GetString(rig.Game.sl.SL_ConvertToString(handle));

        void Admit(int serverTime, params Ent[] states) => AdmitClients(serverTime, [], states);

        void AdmitClients(int serverTime, int[] clients, params Ent[] states)
        {
            using var data = new MemoryStream();
            using (var writer = new BinaryWriter(data, Encoding.UTF8, true))
            {
                writer.Write(1); writer.Write(states.Length);
                foreach (var state in states)
                {
                    byte[] image = new byte[GL.entityState_s.Size];
                    BinaryPrimitives.WriteInt32LittleEndian(image.AsSpan(GL.entityState_s.number), state.Slot);
                    BinaryPrimitives.WriteUInt16LittleEndian(image.AsSpan(GL.entityState_s.eType), (ushort)state.Type);
                    BinaryPrimitives.WriteUInt16LittleEndian(image.AsSpan(GL.entityState_s.lerp + GL.LerpEntityState.useCount), (ushort)state.Generation);
                    BinaryPrimitives.WriteUInt32LittleEndian(image.AsSpan(GL.entityState_s.lerp + GL.LerpEntityState.eFlags), state.Flags);
                    image[GL.entityState_s.clientNum] = (byte)state.Client;
                    writer.Write(state.Slot); writer.Write(state.Generation); writer.Write(image.Length); writer.Write(image);
                }
            }
            world.AdmitSnapshot(new() { ServerTime = serverTime, PlayerState = new byte[GL.playerState_s.Size],
                MatchState = new byte[GL.MatchState.Size], ClientStates = clients.Select(client =>
                {
                    byte[] state = new byte[GL.clientState_s.Size];
                    BinaryPrimitives.WriteInt32LittleEndian(state.AsSpan(GL.clientState_s.clientIndex), client);
                    return state;
                }).ToArray(),
                Extensions = new Dictionary<string, byte[]> { [T6ServerGame.MovementEntityStateExtension] = data.ToArray() } }, _ => null);
        }

        VariableValue Fn(uint address, params object[] arguments) => Call(address, null, arguments);
        VariableValue Method(uint address, int entity, params object[] arguments) => Call(address, new scr_entref_t((ushort)entity, 0, 0), arguments);
        VariableValue MethodOf(uint address, scr_entref_t reference, params object[] arguments) => Call(address, reference, arguments);

        string? Error(Action call)
        {
            instance.gScrVarPub.error_message = null;
            try { call(); }
            catch (GscScriptErrorException) { string? text = instance.gScrVarPub.error_message; Reset(); return text; }
            return null;
        }

        string? Trap(Action call)
        {
            try { call(); }
            catch (GscTrapException trap) { Reset(); return trap.Message; }
            return null;
        }

        void Reset()
        {
            var vm = instance.gScrVmPub;
            if (vm.outparamcount != 0) GscVm.Scr_ClearOutParams(instance);
            while (bottomOfCall >= 0 && vm.top > bottomOfCall)
            {
                var value = instance.vmValues[vm.top--];
                GscVariable.RemoveRefToValue(instance, value.type, value.u);
            }
            vm.inparamcount = 0; instance.gScrVarPub.error_message = null;
        }

        VariableValue Call(uint address, scr_entref_t? reference, object[] arguments)
        {
            Reset();
            var vm = instance.gScrVmPub;
            bottomOfCall = vm.top;
            for (int index = arguments.Length - 1; index >= 0; --index)
                switch (arguments[index])
                {
                    case string text: GscVm.Scr_AddString(instance, Encoding.Latin1.GetBytes(text + "\0")); break;
                    case float number: GscVm.Scr_AddFloat(instance, number); break;
                    case float[] vector: GscVm.Scr_AddVector(instance, vector); break;
                    case scr_entref_t entity: GscVm.Scr_AddObject(instance, GscVariable.Scr_GetEntityId(instance, entity.entnum, 0, 0)); break;
                    case Anim anim: GscVm.Scr_AddAnim(instance, anim.Value); break;
                    default: GscVm.Scr_AddInt(instance, (int)arguments[index]); break;
                }
            vm.outparamcount = vm.inparamcount; vm.inparamcount = 0;
            if (reference is { } self) GscNatives.Method(address)(instance, self);
            else GscNatives.Function(address)(instance);
            return vm.inparamcount == 0 ? default : instance.vmValues[vm.top];
        }

        int Int(VariableValue value)
        {
            rig.CheckEqual(value.type, VarType.VAR_INTEGER, "the builtin returns an integer");
            return unchecked((int)value.u);
        }
        float Float(VariableValue value)
        {
            rig.CheckEqual(value.type, VarType.VAR_FLOAT, "the builtin returns a float");
            return BitConverter.UInt32BitsToSingle(value.u);
        }
    }

    sealed record Anim(uint Value);
    readonly record struct Ent(int Slot, int Type, int Generation, uint Flags = 0, int Client = 0)
    {
        public static implicit operator Ent((int Slot, int Type, int Generation) state) => new(state.Slot, state.Type, state.Generation);
    }
}

internal sealed partial class T6ClientScriptWorld
{
    // The script value of an animation: tree index << 16 | animation index.
    internal uint FindScriptAnim(uint tree, string name)
    {
        var nodes = animationTrees[tree];
        for (int index = 1; index < nodes.Length; ++index)
            if (nodes[index]!.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) return tree << 16 | (uint)index;
        throw new InvalidDataException($"Client animation '{name}' is not in tree {tree}.");
    }
    internal bool HasCentAnim(int number) => centAnims.ContainsKey(number);
    internal IEnumerable<string> ScriptAnimNames(uint tree) => animationTrees[tree].Skip(1).Select(node => node!.Name);
}
