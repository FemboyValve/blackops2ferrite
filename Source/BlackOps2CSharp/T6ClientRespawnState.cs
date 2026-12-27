using System.Buffers.Binary;
using System.Numerics;

namespace T6.Game;

// The direct cg_t stores in CG_Respawn0045c3d0. Subsystem calls (stance,
// offhand, fullscreen, third-person/FOV and script notifications) are separate
// source owners, dispatched by the connected lifecycle consumer in source order.
internal sealed class T6ClientRespawnState
{
    internal sealed class SavedPlayer
    {
        internal int CommandTime;
        internal Vector3 Origin, ViewAngles;
        internal uint OtherFlags;
        internal int DamageEvent, PredictableSequence, UnpredictableSequence;
        internal readonly int[] PredictableEvents = new int[4], UnpredictableEvents = new int[4];
        internal void Clear()
        {
            CommandTime = DamageEvent = PredictableSequence = UnpredictableSequence = 0;
            Origin = ViewAngles = Vector3.Zero; OtherFlags = 0;
            Array.Clear(PredictableEvents); Array.Clear(UnpredictableEvents);
        }
        internal void Save(ReadOnlySpan<byte> image)
        {
            Validate(image);
            CommandTime = I32(image, GL.playerState_s.commandTime);
            Origin = V3(image, GL.playerState_s.origin); ViewAngles = V3(image, GL.playerState_s.viewangles);
            OtherFlags = U32(image, GL.playerState_s.otherFlags);
            DamageEvent = I32(image, GL.playerState_s.damageEvent);
            PredictableSequence = BinaryPrimitives.ReadUInt16LittleEndian(image[GL.playerState_s.predictableEventSequence..]);
            UnpredictableSequence = BinaryPrimitives.ReadUInt16LittleEndian(image[GL.playerState_s.unpredictableEventSequence..]);
            for (int i = 0; i < 4; ++i)
            {
                PredictableEvents[i] = I32(image, GL.playerState_s.predictableEvents + i * 4);
                UnpredictableEvents[i] = I32(image, GL.playerState_s.unpredictableEvents + i * 4);
            }
        }
    }
    internal readonly SavedPlayer Saved = new();
    internal int WeaponSelectTime, CursorHintIcon, CursorHintTime, ProneBlockedEndTime;
    internal uint EquippedOffHand, PreviousViewmodelWeapon;
    internal Vector3 RecoilAngles, RecoilSpeed, SwayViewAngles, SwayAngles, SwayOffset, KickAngles, KickAngularVelocity;
    internal float DamageFlash, HeightToCeiling;
    internal int AdsViewErrorDone, WaterDropCount, AirburstMarkDistance, PlayerVehicleEntity;
    internal float WarCurrentMomentumProgress, WarDesiredMomentumProgress;
    internal bool AlternateAimAssist, FlashLight;
    internal readonly byte[] PlayerEntity = new byte[0x30], ViewDamage = new byte[0x60], CameraShake = new byte[0x90];
    byte[] predictedImage = new byte[GL.playerState_s.Size];
    internal ReadOnlyMemory<byte> PredictedImage => predictedImage;

    // Source calls Save/Clear BEFORE replacing predictedPlayerState. Both images
    // are actual complete source images, never synthesized from a partial PS.
    internal void ResetDirect(T6CgView view, T6PlayerState snapshot, ReadOnlySpan<byte> snapshotImage,
        ReadOnlySpan<byte> previousPredictionImage, int mode, int time)
    {
        Validate(snapshotImage);
        if (mode != 0) Validate(previousPredictionImage);
        if (mode == 0) Saved.Clear(); else Saved.Save(previousPredictionImage);
        view.OldTrans.CopyFrom(Saved);
        predictedImage = snapshotImage.ToArray(); view.Predicted = snapshot.Clone();
        WeaponSelectTime = time; EquippedOffHand = snapshot.OffHandWeaponData;
        PreviousViewmodelWeapon = 0; CursorHintIcon = CursorHintTime = ProneBlockedEndTime = 0;
        RecoilAngles = RecoilSpeed = SwayViewAngles = SwayAngles = SwayOffset = KickAngles = KickAngularVelocity = Vector3.Zero;
        view.WeaponRecoilAngles=view.WeaponRecoilSpeed=view.WeaponSwayViewAngles=view.WeaponSwayAngles=view.WeaponSwayOrigin=Vector3.Zero;
        view.WeaponBaseOrigin=view.WeaponBaseAngles=Vector3.Zero;
        // CG_Respawn clears playerEntity and these recoil/sway vectors. The
        // separate damageKickAngles, weaponIdleTime, reset flag and shellshock
        // fields have no direct reset stores and retain their existing owners.
        view.Xyspeed = 0; Array.Clear(PlayerEntity);
        view.DamageTime = 0; view.VDmgPitch = view.VDmgRoll = DamageFlash = 0;
        view.VDmgFlash=0;Array.Clear(view.ViewDamage);
        Array.Clear(ViewDamage); Array.Clear(CameraShake);
        view.PredictedError = Vector3.Zero; AdsViewErrorDone = 0;
        WarCurrentMomentumProgress = WarDesiredMomentumProgress; WaterDropCount = 0;
        view.FLastIdleFactor = 0; HeightToCeiling = float.MaxValue;
        view.CameraKickAngles=view.CameraKickVelocity=System.Numerics.Vector3.Zero;
        AlternateAimAssist = FlashLight = false; PlayerVehicleEntity = 0x3ff; AirburstMarkDistance = 0;
        // No weaponSelect, event-stream generation, global FX reset, step/land
        // history, exposure initialization or view origin writes occur here.
    }
    static void Validate(ReadOnlySpan<byte> image)
    {
        if (image.Length != GL.playerState_s.Size)
            throw new InvalidDataException("CG_Respawn requires an owned complete source playerState image.");
    }
    static int I32(ReadOnlySpan<byte> image, int offset) => BinaryPrimitives.ReadInt32LittleEndian(image[offset..]);
    static uint U32(ReadOnlySpan<byte> image, int offset) => BinaryPrimitives.ReadUInt32LittleEndian(image[offset..]);
    static float F32(ReadOnlySpan<byte> image, int offset) => BitConverter.Int32BitsToSingle(I32(image, offset));
    static Vector3 V3(ReadOnlySpan<byte> image, int offset) => new(F32(image, offset), F32(image, offset + 4), F32(image, offset + 8));
}
