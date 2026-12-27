using System.Numerics;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    // G_PlayerEvent 00569090 in recovered g_active.cpp (client callback 005c5630).
    // The event projector invokes this once per emitted fire event, independently
    // of ClientEvents' authoritative bullet dispatch. Both share the real ps.
    void G_PlayerEvent(int clientNum, int eventType)
    {
        if (!(eventType is >= 0x20 and <= 0x23 || eventType == 0x38)) return;
        uint client = T6GameMemory.Client(clientNum);
        uint ent = T6GameMemory.Ent(clientNum);
        uint speedAddress = client + (uint)GC.AfterSess(GL.gclient_t.recoilSpeed);
        uint timeAddress = client + (uint)GC.AfterSess(GL.gclient_t.previousRecoilTime);
        uint ratioAddress = client + (uint)GC.AfterSess(GL.gclient_t.previousRecoilRatio);
        uint firingAddress = client + (uint)GC.AfterSess(GL.gclient_t.previouslyFiring);
        Vector2 gunSpeed = new(mem.F32(speedAddress), mem.F32(speedAddress + 4));
        Vector3 kickVelocity = Vector3.Zero;
        int previousTime = mem.I32(timeAddress);
        float previousRatio = mem.F32(ratioAddress);
        T6WeaponRecoil.Fire(WeaponDefs, LoadPlayerState(ent), ref gunSpeed, ref kickVelocity,
            ref previousTime, mem.U8(firingAddress) != 0, ref previousRatio, ref animHoldrand_, level_time);
        mem.F32(speedAddress) = gunSpeed.X;
        mem.F32(speedAddress + 4) = gunSpeed.Y;
        mem.I32(timeAddress) = previousTime;
        mem.F32(ratioAddress) = previousRatio;
        Bot_FireRecoil(clientNum, kickVelocity);
    }
}
