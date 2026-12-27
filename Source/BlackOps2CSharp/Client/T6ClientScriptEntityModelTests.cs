using System.Buffers.Binary;
using System.Numerics;
using System.Text;
using T6.Content;
using T6.Content.Gsc;
using T6.Content.Loader;

namespace T6.Game;

internal static partial class T6ClientScriptEntityTests
{
    // setmodel on a client script mover, the DObj it keeps (hasdobj) and its description in the received model scene.
    [HudSuite("csc-client-entity-models")]
    static void Models(T6HudRig rig)
    {
        using var f = new Fixture(rig);
        var world = f.World;
        f.Admit();
        var engine = rig.ClientEngine;
        // A registered game model: the first the gamestate holds, else one of the database's under a free index.
        int index = Enumerable.Range(1, 0x1ff).FirstOrDefault(n => engine.gameState.Get(0x436 + n).Length != 0);
        byte[]? restore = null;
        if (index == 0)
        {
            index = 7;
            restore = [];
            engine.gameState.Modified(0x436 + index, Encoding.Latin1.GetBytes(rig.Game.Database.AssetsOfType(XAssetType.XModel).First().Name));
        }
        string model = engine.gameState.GetString(0x436 + index);
        try
        {
            rig.CheckEqual(world.ClientModelIndex(model.ToUpperInvariant()), index, "CG_GetModelIndex finds a registered model without case");
            rig.CheckEqual(world.ClientModelIndex("no_such_model_xyz"), -1, "CG_GetModelIndex of an unregistered model is -1");

            int plain = f.Spawn(0, 0, 0), mover = f.Spawn(10, 20, 30, "script_model");
            rig.Check(Terminal(() => f.On(0x007c2ab0, plain, model)).Contains("SetModel can only be called on a script mover\n"), "setmodel needs a script mover (terminal)");
            rig.Check(Terminal(() => f.On(0x007c2ab0, mover, "no_such_model_xyz")).Contains("model 'no_such_model_xyz' not precached\n"), "setmodel of an unregistered model (terminal)");
            rig.Check(!world.HasClientDObj(mover), "a client script mover without a model has no DObj");
            f.On(0x007c2ab0, mover, model);
            var entity = world.FakeEntities.FindEntity(mover)!;
            rig.CheckEqual((int)BinaryPrimitives.ReadInt16LittleEndian(entity.Image.AsSpan(GL.entityState_s.index)), index, "setmodel writes the game model index");
            rig.Check(world.HasClientDObj(mover), "setmodel creates the DObj at once (CG_ScriptMover_GetDObj)");
            rig.CheckEqual(unchecked((int)f.On(0x0043add0, mover, 0).u), 1, "hasdobj answers for the client script mover");
            rig.Check(world.FindCGameModelEntity(mover) == entity, "the model scene resolves the client entity");

            var descriptions = world.CaptureReceivedModels(_ => [], _ => true, _ => throw new InvalidOperationException("a client entity is posed by its mover update"));
            var description = descriptions.SingleOrDefault(d => d.Entity == mover);
            rig.Check(description != null, "the received model scene describes the client script mover");
            if (description != null)
            {
                rig.CheckEqual(description.Models.Length, 1, "one model");
                rig.CheckEqual(description.Models[0].Header, rig.Game.Database.Find(XAssetType.XModel, model)!.Header, "the description carries the registered XModel");
                rig.Check(description.Origin == new Vector3(10, 20, 30) && description.Type == 6 && description.Generation == entity.Generation,
                    "the description is the client entity's pose, type and incarnation");
                rig.Check(description.Visible, "a visible client mover is drawn");
            }
            // Hidden: the DObj stays, the description is not visible.
            T6ClientDObjBuiltins.SetHidden(entity.Image, true); entity.Touch();
            f.Runtime.Frame();
            rig.Check(world.HasClientDObj(mover), "a hidden mover keeps its DObj (CG_ScriptMover returns before CG_ScriptMover_GetDObj)");
            rig.Check(!world.CaptureReceivedModels(_ => [], _ => true, _ => default).Single(d => d.Entity == mover).Visible, "a hidden client mover is not drawn");
            T6ClientDObjBuiltins.SetHidden(entity.Image, false); entity.Touch();
            // "" clears the index; the DObj goes with the next frame's CG_ScriptMover_GetDObj.
            f.On(0x007c2ab0, mover, "");
            rig.CheckEqual((int)BinaryPrimitives.ReadInt16LittleEndian(entity.Image.AsSpan(GL.entityState_s.index)), 0, "setmodel(\"\") clears the model index");
            rig.Check(world.HasClientDObj(mover), "setmodel(\"\") does not touch the DObj itself");
            f.Runtime.Frame();
            rig.Check(!world.HasClientDObj(mover), "the next frame frees the DObj of a mover without a model");
            rig.Check(world.CaptureReceivedModels(_ => [], _ => true, _ => default).All(d => d.Entity != mover), "and the scene no longer describes it");
            // A freed entity has no DObj.
            f.On(0x007c2ab0, mover, model);
            f.On(0x007c2a10, mover);
            rig.Check(!world.HasClientDObj(mover), "a freed client entity has no DObj");
        }
        finally
        {
            if (restore != null) engine.gameState.Modified(0x436 + index, restore);
        }
    }

    // A terminal script error is Com_Error(ERR_SCRIPT + 1): its text, "" when the call raised none.
    static string Terminal(Action call)
    {
        try { call(); }
        catch (GscComErrorException e) { return e.Text; }
        return "";
    }
}
