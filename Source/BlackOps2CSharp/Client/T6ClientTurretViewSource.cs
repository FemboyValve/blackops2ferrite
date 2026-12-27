using System.Buffers.Binary;
using System.Numerics;

namespace T6.Game;

// The cgame data of the turret camera (T6ClientTurretView.cs) over the client entity owner: the predicted player state's
// view lock, the view-locked centity's nextState and its client DObj's tag_player (CG_CalcTurretViewValues 007d63f0:
// Com_GetClientDObj 005d2590, CG_DObjGetWorldTagPos 00664930 with scr_const.tag_player).
internal sealed partial class T6ClientScriptWorld
{
    TurretViewSourceOfWorld? turretViewSource;

    /// <summary>The source a view's T6ClientTurretView reads this world through.</summary>
    internal IT6TurretViewSource TurretViewSource => turretViewSource ??= new(this);

    sealed class TurretViewSourceOfWorld(T6ClientScriptWorld world) : IT6TurretViewSource
    {
        public int Viewlocked => BinaryPrimitives.ReadInt32LittleEndian(world.PredictedPlayerState.AsSpan(GL.playerState_s.viewlocked));

        // 007d6415: movsx esi, word ptr [cg + 0x4851c].
        public int ViewlockedEntNum => BinaryPrimitives.ReadInt16LittleEndian(world.PredictedPlayerState.AsSpan(GL.playerState_s.viewlocked_entNum));

        public byte[]? NextState(int entity) => world.FindPacketEntity(entity)?.Image;

        public bool TagPlayer(int entity, out bool hasDObj, out Vector3 position)
        {
            position = default;
            hasDObj = world.FindPacketEntity(entity) is not null && world.HasClientDObj(entity);
            if (!hasDObj)
                return false;
            if (!world.DObjs.TryTag(new(entity, world.RequireEntity(entity).Generation, false, "tag_player", world.ClientTime), out var pose))
                return false;
            position = pose.Origin;
            return true;
        }
    }
}
