using System.Text;
using T6.Content.Gsc;

namespace T6.Game;

// ============================================================================
// Client-side (CSC) vehicle builtins (t6mp addresses from csc-builtin-census):
//   0x0068f830  getwheelsurface      (CScrCmd_GetWheelSurface)
//   0x00556c80  iswheelsliding       (CScrCmd_IsWheelSliding)
//   0x007cbbb0  gethelidamagestate   (CScr_GetHeliDamageState)
//   0x0043f470  iswheelcolliding     (CScrCmd_IsWheelColliding)
//   0x004258f0  ispeelingout         (CScrCmd_IsVehiclePeelingOut)
//   0x007c0cb0  getmaxreversespeed   (CScrCmd_GetMaxReverseSpeed)
//   0x007c0af0  getmaxspeed          (CScrCmd_GetMaxSpeed)
//   0x006c6860  setstunned           (CScrCmd_SetStunned)
//   0x007c08f0  getthrottle          (CScrCmd_GetThrottle)
//   0x007c9ac0  isinsideheightlock   (CScr_IsInsideHeightLock)
// ============================================================================

internal static class T6ClientVehicleBuiltins
{
    public const uint AddrGetWheelSurface = 0x0068f830;
    public const uint AddrIsWheelSliding = 0x00556c80;
    public const uint AddrGetHeliDamageState = 0x007cbbb0;
    public const uint AddrIsWheelColliding = 0x0043f470;
    public const uint AddrIsPeelingOut = 0x004258f0;
    public const uint AddrGetMaxReverseSpeed = 0x007c0cb0;
    public const uint AddrGetMaxSpeed = 0x007c0af0;
    public const uint AddrSetStunned = 0x006c6860;
    public const uint AddrGetThrottle = 0x007c08f0;
    public const uint AddrIsInsideHeightLock = 0x007c9ac0;

    internal static void Register(T6ClientScriptHost _) => Register();

    internal static void Register()
    {
        RegisterMethod(AddrGetWheelSurface, GetWheelSurface);
        RegisterMethod(AddrIsWheelSliding, IsWheelSliding);
        RegisterMethod(AddrGetHeliDamageState, GetHeliDamageState);
        RegisterMethod(AddrIsWheelColliding, IsWheelColliding);
        RegisterMethod(AddrIsPeelingOut, IsPeelingOut);
        RegisterMethod(AddrGetMaxReverseSpeed, GetMaxReverseSpeed);
        RegisterMethod(AddrGetMaxSpeed, GetMaxSpeed);
        RegisterMethod(AddrSetStunned, SetStunned);
        RegisterMethod(AddrGetThrottle, GetThrottle);
        RegisterMethod(AddrIsInsideHeightLock, IsInsideHeightLock);
    }

    static void RegisterMethod(uint address, Action<GscInstance, T6ClientScriptWorld, byte[], scr_entref_t> handler) =>
        GscNatives.Register(address, (GscBuiltinMethod)((instance, reference) =>
        {
            var world = T6ClientEntityQueryBuiltins.World(instance, address);
            if (T6ClientEntityQueryBuiltins.Centity(instance, world, reference, address) is { } image)
                handler(instance, world, image, reference);
        }));

    // ===== t6mp 0068f830 (body 0047ec30): CScrCmd_GetWheelSurface =====
    static void GetWheelSurface(GscInstance instance, T6ClientScriptWorld world, byte[] image, scr_entref_t reference)
    {
        if (!T6ClientVehicle.IsVehicleEntityType(T6ClientVehicle.GetEntityType(image)))
        {
            GscVm.Scr_Error(instance, "GetWheelSurface not called on a vehicle.", false);
            return;
        }
        int wheel = ResolveWheelIndex(instance);
        if (wheel < 0) return;
        int surfType = world.Vehicles.TryGet(reference.entnum, out var state) ? state.WheelSurfType[wheel] : 0;
        GscVm.Scr_AddString(instance, Encoding.Latin1.GetBytes(T6ClientVehicle.SurfaceTypeName(surfType)));
    }

    // ===== t6mp 00556c80 (body 0047ede0): CScrCmd_IsWheelSliding =====
    static void IsWheelSliding(GscInstance instance, T6ClientScriptWorld world, byte[] image, scr_entref_t reference)
    {
        if (!T6ClientVehicle.IsWheeledVehicleEntityType(T6ClientVehicle.GetEntityType(image)))
        {
            GscVm.Scr_Error(instance, "IsWheelSliding not called on a wheeled vehicle.", false);
            return;
        }
        int wheel = ResolveWheelIndex(instance);
        if (wheel < 0) return;
        bool sliding = world.Vehicles.TryGet(reference.entnum, out var state)
            && state.HasNitrous
            && state.WheelSliding[wheel];
        GscVm.Scr_AddInt(instance, sliding ? 1 : 0);
    }

    // ===== t6mp 007cbbb0 (body 0048e930): CScr_GetHeliDamageState =====
    static void GetHeliDamageState(GscInstance instance, T6ClientScriptWorld world, byte[] image, scr_entref_t reference)
    {
        if (!T6ClientVehicle.IsHelicopterEntityType(T6ClientVehicle.GetEntityType(image)))
        {
            GscVm.Scr_Error(instance, "GetHeliDamageState() can only be called on helicopters", false);
            return;
        }
        GscVm.Scr_AddInt(instance, T6ClientVehicle.ReadHeliDamageState(image));
    }

    // ===== t6mp 0043f470 (body 0047ef60): CScrCmd_IsWheelColliding =====
    static void IsWheelColliding(GscInstance instance, T6ClientScriptWorld world, byte[] image, scr_entref_t reference)
    {
        if (!T6ClientVehicle.IsWheeledVehicleEntityType(T6ClientVehicle.GetEntityType(image)))
        {
            GscVm.Scr_Error(instance, "IsWheelColliding not called on a wheeled vehicle.", false);
            return;
        }
        int wheel = ResolveWheelIndex(instance);
        if (wheel < 0) return;
        bool colliding = world.Vehicles.TryGet(reference.entnum, out var state)
            && state.HasNitrous
            && state.WheelColliding[wheel];
        GscVm.Scr_AddInt(instance, colliding ? 1 : 0);
    }

    // ===== t6mp 004258f0 (body 0047f700): CScrCmd_IsVehiclePeelingOut =====
    static void IsPeelingOut(GscInstance instance, T6ClientScriptWorld world, byte[] image, scr_entref_t reference)
    {
        if (!T6ClientVehicle.IsWheeledVehicleEntityType(T6ClientVehicle.GetEntityType(image)))
        {
            GscVm.Scr_Error(instance, "IsPeelingOut not called on a wheeled vehicle.", false);
            return;
        }
        bool peeling = false;
        if (world.Vehicles.TryGet(reference.entnum, out var state) && state.HasNitrous
            && T6ClientVehicle.TryGetVehicleDef(world.Game, image, out uint def))
        {
            peeling = T6ClientVehicle.IsPeelingOut(world.Game, state, def);
        }
        GscVm.Scr_AddInt(instance, peeling ? 1 : 0);
    }

    // ===== t6mp 007c0cb0 (body 0047e6b0): CScrCmd_GetMaxReverseSpeed =====
    static void GetMaxReverseSpeed(GscInstance instance, T6ClientScriptWorld world, byte[] image, scr_entref_t reference)
    {
        if (!T6ClientVehicle.IsVehicleEntityType(T6ClientVehicle.GetEntityType(image)))
        {
            GscVm.Scr_Error(instance, "GetMaxReverseSpeed not called on a vehicle.", false);
            return;
        }
        uint def = T6ClientVehicle.RequireVehicleDef(world.Game, image, AddrGetMaxReverseSpeed, "getmaxreversespeed");
        GscVm.Scr_AddFloat(instance, T6ClientVehicle.ReadMaxReverseSpeed(world.Game, def));
    }

    // ===== t6mp 007c0af0 (body 0047e4b0): CScrCmd_GetMaxSpeed =====
    static void GetMaxSpeed(GscInstance instance, T6ClientScriptWorld world, byte[] image, scr_entref_t reference)
    {
        if (!T6ClientVehicle.IsVehicleEntityType(T6ClientVehicle.GetEntityType(image)))
        {
            GscVm.Scr_Error(instance, "GetMaxSpeed not called on a vehicle.", false);
            return;
        }
        uint def = T6ClientVehicle.RequireVehicleDef(world.Game, image, AddrGetMaxSpeed, "getmaxspeed");
        GscVm.Scr_AddFloat(instance, T6ClientVehicle.ReadMaxSpeed(world.Game, def));
    }

    // ===== t6mp 006c6860 (body 0047f330): CScrCmd_SetStunned =====
    static void SetStunned(GscInstance instance, T6ClientScriptWorld world, byte[] image, scr_entref_t reference)
    {
        if (!T6ClientVehicle.IsVehicleEntityType(T6ClientVehicle.GetEntityType(image)))
        {
            // Retail copy-pasted the GetMaxReverseSpeed error message in CScrCmd_SetStunned.
            GscVm.Scr_Error(instance, "GetMaxReverseSpeed not called on a vehicle.", false);
            return;
        }
        if (!world.Vehicles.TryGet(reference.entnum, out var state))
        {
            if (!T6ClientVehicle.TryGetVehicleDef(world.Game, image, out uint def)
                || !T6ClientVehicle.IsNitrousDef(world.Game, def))
                return;
            state = world.Vehicles.GetOrCreate(reference.entnum);
            state.HasNitrous = true;
        }
        if (!state.HasNitrous) return;
        int stunned = GscVm.Scr_GetInt(instance, 0);
        if (stunned != 0) state.NitrousFlags |= T6ClientVehicle.NitrousFlagStunned;
        else state.NitrousFlags &= ~T6ClientVehicle.NitrousFlagStunned;
    }

    // ===== t6mp 007c08f0 (body 0047e2b0): CScrCmd_GetThrottle =====
    static void GetThrottle(GscInstance instance, T6ClientScriptWorld world, byte[] image, scr_entref_t reference)
    {
        if (!T6ClientVehicle.IsVehicleEntityType(T6ClientVehicle.GetEntityType(image)))
        {
            GscVm.Scr_Error(instance, "GetThrottle not called on a vehicle.", false);
            return;
        }
        float value = world.Vehicles.TryGet(reference.entnum, out var state) && state.HasNitrous
            ? state.Throttle
            : T6ClientVehicle.ReadUnpackedThrottle(image);
        GscVm.Scr_AddFloat(instance, value);
    }

    // ===== t6mp 007c9ac0 (body 0048b290): CScr_IsInsideHeightLock =====
    static void IsInsideHeightLock(GscInstance instance, T6ClientScriptWorld world, byte[] image, scr_entref_t reference)
    {
        var origin = world.CentPose(reference.entnum).Origin;
        GscVm.Scr_AddInt(instance, T6ClientVehicle.IsInsideHeightLock(world.Game, origin) ? 1 : 0);
    }

    static int ResolveWheelIndex(GscInstance instance)
    {
        uint wheelName = GscVm.Scr_GetConstString(instance, 0);
        var c = instance.scr_const!;
        if (wheelName == c["front_left"]) return 0;
        if (wheelName == c["front_right"]) return 1;
        if (wheelName == c["back_left"]) return 2;
        if (wheelName == c["back_right"]) return 3;
        if (wheelName == c["middle_left"]) return 4;
        if (wheelName == c["middle_right"]) return 5;
        GscVm.Scr_Error(instance,
            "Bad wheel name. Valid wheel names are: [front_left, front_right, back_left, back_right, middle_left, middle_right]\n",
            false);
        return -1;
    }
}
