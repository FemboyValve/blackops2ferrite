using T6.Content.Loader;
using static T6.Game.T6FxScheduling;

namespace T6.Game;

// Real FX handles live in the client piece pool used by rewind and Free().
// Tags/DObj generation are resolved by the production presentation owner, not
// by substituting an oriented effect when an authored bolt is unavailable.
internal sealed class T6ClientDestructibleStageEffects(XMemory zone, XMemory client, T6FxRuntime effects)
{
    internal void Break(T6ClientDestructibles.Instance instance, int piece, int stage,
        int time, Frame frame, T6FxBoltLifecycle.Binding? binding)
    {
        if (stage is < 0 or >= 5) throw new ArgumentOutOfRangeException(nameof(stage));
        uint authored = Piece(instance, piece) + (uint)(stage * L.DestructibleStage.Size);
        uint mutable = Mutable(instance, piece);
        int previous = unchecked((int)client.U32(mutable + 8));
        if (previous != 0) effects.ThroughWithEffect(previous);
        uint definition = zone.U32(authored + L.DestructibleStage.breakEffect);
        if (definition == 0) { client.W32(mutable + 8, 0); return; }
        int handle = binding is { } bolt ? effects.PlayBolted(definition, time, bolt)
            : effects.Play(definition, time, frame);
        if (binding is null) effects.ReleaseCallerReference(handle); // FX_PlayOrientedEffect, unlike burn's FX_SpawnOrientedEffect.
        client.W32(mutable + 8, unchecked((uint)handle));
    }

    internal void SetBurn(T6ClientDestructibles.Instance instance, int piece, int time, bool burning)
    {
        uint mutable = Mutable(instance, piece);
        int handle = unchecked((int)client.U32(mutable + 16));
        if (!burning)
        {
            if (handle != 0) effects.ThroughWithEffect(handle);
            client.W32(mutable + 16, 0); client.W32(mutable + 12, 0);
            return;
        }
        // CG_DestructibleSetBurn0072b6b0 does not restart later pieces once the
        // first burn timestamp has been admitted into this destructible.
        if (client.I32(instance.Address + 8) != 0) return;
        uint definition = zone.U32(Piece(instance, piece) + L.DestructiblePiece.burnEffect);
        if (effects.Inspect(handle) is null && definition != 0)
        {
            var transform = T6ClientDestructibleDObjs.Transform(instance.Origin, instance.Angles);
            var frame = new Frame(instance.Origin, System.Numerics.Quaternion.CreateFromRotationMatrix(transform));
            handle = effects.Play(definition, time, frame, owner: instance.Entity);
            client.W32(mutable + 16, unchecked((uint)handle));
        }
        client.W32(mutable + 12, unchecked((uint)time));
        client.W32(instance.Address + 8, unchecked((uint)time));
    }

    uint Piece(T6ClientDestructibles.Instance instance, int piece)
    {
        if ((uint)piece >= (uint)zone.I32(instance.Definition + L.DestructibleDef.numPieces))
            throw new ArgumentOutOfRangeException(nameof(piece));
        return zone.U32(instance.Definition + L.DestructibleDef.pieces) + (uint)(piece * L.DestructiblePiece.Size);
    }
    uint Mutable(T6ClientDestructibles.Instance instance, int piece)
    {
        _ = Piece(instance, piece);
        return client.U32(instance.Address + 4) + (uint)(piece * 24);
    }
}
