using System.Buffers.Binary;
using System.Numerics;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    [HudSuite("client-respawn-state")]
    static void CheckClientRespawnState(T6HudRig rig)
    {
        var snapshot = new T6PlayerState { OffHandWeaponData = 0x12345678, Origin = new(7,8,9) };
        var old = new byte[GL.playerState_s.Size]; var next = new byte[GL.playerState_s.Size];
        static void I(byte[] image, int offset, int value) => BinaryPrimitives.WriteInt32LittleEndian(image.AsSpan(offset), value);
        static void F(byte[] image, int offset, float value) => I(image, offset, BitConverter.SingleToInt32Bits(value));
        I(old, GL.playerState_s.commandTime, 654321);
        for (int i = 0; i < 3; ++i) { F(old, GL.playerState_s.origin + 4*i, i+1); F(old, GL.playerState_s.viewangles + 4*i, i+4); }
        I(old, GL.playerState_s.otherFlags, 0x12345678); I(old, GL.playerState_s.damageEvent, 77);
        BinaryPrimitives.WriteUInt16LittleEndian(old.AsSpan(GL.playerState_s.predictableEventSequence), 65530);
        BinaryPrimitives.WriteUInt16LittleEndian(old.AsSpan(GL.playerState_s.unpredictableEventSequence), 253);
        for (int i=0;i<4;++i) { I(old, GL.playerState_s.predictableEvents+4*i, 100+i); I(old, GL.playerState_s.unpredictableEvents+4*i, 200+i); }
        I(next, GL.playerState_s.offHandWeapon, 0x12345678);
        foreach (int mode in new[] { 0, 1, 7 })
        {
            var view = new T6CgView { DamageTime = 5, VDmgPitch = 6, VDmgRoll = 7, Xyspeed = 9,
                PredictedError = Vector3.One, FLastIdleFactor = 10, StepViewStart = 123, LandTime = 456,
                Vieworg = new(9,8,7), OldTrans = { PredictableEventSequence = 19 } };
            var state = new T6ClientRespawnState { PreviousViewmodelWeapon = 9, WarDesiredMomentumProgress = .5714286f,
                RecoilAngles = Vector3.One, SwayAngles = Vector3.One, KickAngles = Vector3.One,
                DamageFlash = 4, PlayerVehicleEntity = 7, AlternateAimAssist = true, FlashLight = true };
            view.WeaponBaseAngles=view.WeaponBaseOrigin=view.WeaponRecoilAngles=view.WeaponRecoilSpeed=
                view.WeaponSwayAngles=view.WeaponSwayOrigin=view.WeaponSwayViewAngles=Vector3.One;
            view.CameraKickAngles=view.CameraKickVelocity=Vector3.One;
            view.DamageKickAngles=new(7,8,9);view.WeaponIdleTime=987;view.ResetWeaponStateFlag=true;
            view.ShellShockStart=123;view.ShellShockDuration=456;view.ShellShockParameters=new byte[0x204];
            view.VDmgFlash=11;view.VDmgTime=999;view.ViewDamage[0]=new(){Time=7,Duration=9,Yaw=11};
            Array.Fill(state.PlayerEntity, (byte)0xa5); Array.Fill(state.ViewDamage, (byte)0xa5); Array.Fill(state.CameraShake, (byte)0xa5);
            state.ResetDirect(view, snapshot, next, old, mode, 123456);
            rig.Check(state.WeaponSelectTime == 123456 && state.EquippedOffHand == 0x12345678 &&
                state.PreviousViewmodelWeapon == 0, "original0045c3d0 source weapon direct resets without weaponSelect mutation");
            rig.Check(state.RecoilAngles == Vector3.Zero && state.SwayAngles == Vector3.Zero && state.KickAngles == Vector3.Zero &&
                view.Xyspeed == 0 && view.PredictedError == Vector3.Zero && view.DamageTime == 0 &&
                view.VDmgPitch == 0 && view.VDmgRoll == 0 && state.DamageFlash == 0, "original direct view resets");
            rig.Check(state.PlayerEntity.All(x=>x==0) && state.ViewDamage.All(x=>x==0) && state.CameraShake.All(x=>x==0),
                "original three source-owned reset regions");
            rig.Check(view.WeaponBaseAngles==Vector3.Zero&&view.WeaponBaseOrigin==Vector3.Zero&&view.WeaponRecoilAngles==Vector3.Zero&&
                view.WeaponRecoilSpeed==Vector3.Zero&&view.WeaponSwayAngles==Vector3.Zero&&view.WeaponSwayOrigin==Vector3.Zero&&view.WeaponSwayViewAngles==Vector3.Zero&&
                view.CameraKickAngles==Vector3.Zero&&view.CameraKickVelocity==Vector3.Zero&&view.VDmgFlash==0&&view.ViewDamage[0].Time==0,
                "real typed weapon/camera motion and feedback rings consume exact native direct reset stores");
            rig.Check(view.DamageKickAngles==new Vector3(7,8,9)&&view.WeaponIdleTime==987&&view.ResetWeaponStateFlag&&view.VDmgTime==999&&
                view.ShellShockStart==123&&view.ShellShockDuration==456&&view.ShellShockParameters is {Length:0x204},
                "source direct reset retains separately-owned damage output idle clock reset flag damage expiry and shellshock state");
            rig.Check(state.HeightToCeiling == float.MaxValue && state.PlayerVehicleEntity == 0x3ff &&
                state.WarCurrentMomentumProgress == state.WarDesiredMomentumProgress && !state.AlternateAimAssist && !state.FlashLight,
                "original source sentinel and momentum preservation");
            rig.Check(state.Saved.CommandTime == (mode == 0 ? 0 : 654321) && state.Saved.Origin == (mode == 0 ? Vector3.Zero : new(1,2,3)) &&
                state.Saved.ViewAngles == (mode == 0 ? Vector3.Zero : new(4,5,6)), "original mode-selected save before new prediction copy");
            rig.Check(state.Saved.PredictableSequence == (mode == 0 ? 0 : 65530) &&
                state.Saved.UnpredictableSequence == (mode == 0 ? 0 : 253) &&
                state.Saved.PredictableEvents[3] == (mode == 0 ? 0 : 103) && state.Saved.UnpredictableEvents[3] == (mode == 0 ? 0 : 203),
                "actual ushort sequences and both event rings remain separately owned");
            rig.Check(view.StepViewStart == 123 && view.LandTime == 456 && view.Vieworg == new Vector3(9,8,7),
                "respawn must preserve source step land and retained refdef origin");
            snapshot.Origin = Vector3.Zero;
            rig.Check(view.Predicted.Origin != snapshot.Origin, "respawn prediction copy is retained independently");
            snapshot.Origin = new(7,8,9);
        }
        var retained = new T6ClientRespawnState(); var retainedView = new T6CgView();
        retained.ResetDirect(retainedView, snapshot, next, old, 1, 1);
        old.AsSpan().Clear(); next.AsSpan().Fill(0xff);
        rig.Check(retained.Saved.Origin == new Vector3(1,2,3) && retained.PredictedImage.Span[0] == 0,
            "both source images survive mutable producer buffers");
        bool rejected=false;
        try { retained.ResetDirect(retainedView, snapshot, [], [], 0, 2); } catch (InvalidDataException) { rejected=true; }
        rig.Check(rejected && retained.WeaponSelectTime == 1, "invalid respawn image rejects before mutating retained state");
    }
}
