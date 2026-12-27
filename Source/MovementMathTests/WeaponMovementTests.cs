using System.IO.Compression;
using System.Numerics;
using System.Text.Json;
using T6.Game;

/// <summary>
/// Weapon-enabled movement against the retail client (t6mp.exe): the vectors in WeaponMovementOracle/Data/weaponmovement.json.gz were
/// computed by the isolated routines PM_GetMaxSpeed (0x009446f0), PM_CmdScale_Walk (0x00944170), PM_CmdScaleForStance (0x00943e60) and
/// BG_CalcBob (0x009426e0) in unicorn (WeaponMovementOracle/wm_oracle.py) over random player states, usercmds, weapon definitions, attachment
/// lists (including the empty-slot termination), perks (the zombie sprint floor and speed dvars), ADS, diagonal / back / strafe input,
/// walking, sprinting, swimming and the stance lerp. Every float is compared bit for bit (NaNs compare as NaNs).
/// </summary>
static class WeaponMovementTests
{
    static float F(uint bits) => BitConverter.UInt32BitsToSingle(bits);
    static uint B(float f) => BitConverter.SingleToUInt32Bits(f);
    static bool Same(float actual, uint expectedBits) => B(actual) == expectedBits || (float.IsNaN(actual) && float.IsNaN(F(expectedBits)));

    /// <summary>bg_weaponVariantDefs / the attachment table of the oracle's image, as the movement code's narrow definition surface.</summary>
    sealed class OracleDefs : IT6MoveWeaponDefs
    {
        readonly Dictionary<uint, T6MoveWeaponDef> weapons = [];
        readonly Dictionary<uint, T6MoveWeaponAttachment> attachments = [];
        readonly T6MoveWeaponAttachment defaultAttachment;

        public OracleDefs(JsonElement root)
        {
            foreach (JsonElement w in root.GetProperty("weapons").EnumerateArray())
            {
                // [idx, moveSpeedScale, adsMoveSpeedScale, bayonet, useAsMelee, perks0, perks1, duckedSprintCycle, sprintCycle, dtpCycle]
                weapons[w[0].GetUInt32()] = new T6MoveWeaponDef(F(w[1].GetUInt32()), F(w[2].GetUInt32()), 1.0f, 0, false,
                    w[3].GetInt32() != 0, w[4].GetInt32() != 0, false, w[5].GetUInt32(), w[6].GetUInt32())
                {
                    DuckedSprintCycleScale = F(w[7].GetUInt32()),
                    SprintCycleScale = F(w[8].GetUInt32()),
                    DtpCycleScale = F(w[9].GetUInt32()),
                };
            }
            foreach (JsonElement a in root.GetProperty("attachments").EnumerateArray())
            {
                // [index, adsMoveSpeedScale, perks0, perks1, useAsMelee]
                attachments[a[0].GetUInt32()] = new T6MoveWeaponAttachment(a[2].GetUInt32(), a[3].GetUInt32(), F(a[1].GetUInt32()))
                {
                    UseAsMelee = a[4].GetInt32() != 0,
                };
            }
            defaultAttachment = new T6MoveWeaponAttachment(0, 0, F(root.GetProperty("defaultAttachmentAds").GetUInt32()));
        }

        public T6MoveWeaponDef WeaponDef(uint weaponData) => weapons[weaponData & 0xff];
        public T6MoveWeaponAttachment WeaponAttachment(uint weaponData, uint index) =>
            attachments.TryGetValue(index, out var attachment) ? attachment : new T6MoveWeaponAttachment { IsNull = true };
        public T6MoveWeaponAttachment DefaultWeaponAttachment() => defaultAttachment;
    }

    /// <summary>A world with no geometry; only the weapon-definition questions are answered.</summary>
    sealed class OracleWorld(IT6MoveWeaponDefs defs) : IT6PmoveWorld
    {
        public T6Trace HandlerTrace(Vector3 start, Vector3 mins, Vector3 maxs, Vector3 end, int passEntityNum, uint contentMask) => throw new InvalidOperationException();
        public T6Trace TracePointWorld(Vector3 start, Vector3 end, uint contentMask) => throw new InvalidOperationException();
        public T6Trace TracePointToEntity(Vector3 start, Vector3 end, int entityNum) => throw new InvalidOperationException();
        public bool IsEntWalkable(T6Pmove pm, int entityNum) => throw new InvalidOperationException();
        public bool GetWaterForce(Vector3 point, out Vector3 direction, out float force) => throw new InvalidOperationException();
        public IT6MantleAnims? MantleAnims => null;
        public T6MoveWeaponDef WeaponDef(uint weaponData) => defs.WeaponDef(weaponData);
        public T6MoveWeaponAttachment WeaponAttachment(uint weaponData, uint index) => defs.WeaponAttachment(weaponData, index);
        public T6MoveWeaponAttachment DefaultWeaponAttachment() => defs.DefaultWeaponAttachment();
        public int AmmoInClip(T6PlayerState ps, uint weaponData) => throw new InvalidOperationException();
    }

    public static void Run(string dataPath)
    {
        T6ArithmeticImage saved = T6Arithmetic.Image;
        try
        {
            T6Arithmetic.Image = T6ArithmeticImage.Client;
            Replay(dataPath);
        }
        finally
        {
            T6Arithmetic.Image = saved;
        }
    }

    static void Replay(string dataPath)
    {
        using var file = File.OpenRead(dataPath);
        using var gzip = new GZipStream(file, CompressionMode.Decompress);
        using var doc = JsonDocument.Parse(gzip);
        JsonElement root = doc.RootElement;
        var defs = new OracleDefs(root);
        var host = new T6PmoveHost(new OracleWorld(defs), new T6MovementDvars());
        var footstepDvars = new T6FootstepDvars();

        int checks = 0, failures = 0;
        var byKind = new Dictionary<string, int>();
        void Expect(string kind, bool ok, Func<string> message)
        {
            ++checks;
            if (ok)
                return;
            ++failures;
            byKind[kind] = byKind.GetValueOrDefault(kind) + 1;
            if (byKind[kind] <= 6)
                Console.WriteLine($"  weaponMovement {kind}: {message()}");
        }

        foreach (JsonElement c in root.GetProperty("cases").EnumerateArray())
        {
            var ps = new T6PlayerState
            {
                WeaponData = c.GetProperty("wd").GetUInt32(),
                PmFlags = c.GetProperty("flags").GetUInt32(),
                WeapFlags = c.GetProperty("weapflags").GetUInt32(),
                Weaponstate = c.GetProperty("weaponstate").GetInt32(),
                OffHandWeaponData = c.GetProperty("offhand").GetUInt32(),
                MeleeWeaponData = c.GetProperty("melee").GetUInt32(),
                Speed = c.GetProperty("speed").GetInt32(),
                MoveSpeedScaleMultiplier = F(c.GetProperty("mult").GetUInt32()),
                Leanf = F(c.GetProperty("leanf").GetUInt32()),
                FWeaponPosFrac = F(c.GetProperty("weapposfrac").GetUInt32()),
                Waterlevel = c.GetProperty("waterlevel").GetInt32(),
                ViewHeightTarget = c.GetProperty("viewheight").GetInt32(),
                ViewHeightLerpTime = c.GetProperty("lerptime").GetInt32(),
                ViewHeightLerpTarget = c.GetProperty("lerptarget").GetInt32(),
                ViewHeightLerpDown = c.GetProperty("lerpdown").GetInt32(),
                Perks0 = c.GetProperty("perks0").GetUInt32(),
                Perks1 = c.GetProperty("perks1").GetUInt32(),
            };
            var pm = new T6Pmove { Ps = ps, Dvars = host.Dvars, SessionModeState = c.GetProperty("session").GetUInt32() };
            pm.Cmd.ServerTime = c.GetProperty("servertime").GetInt32();
            pm.Cmd.Forwardmove = (sbyte)c.GetProperty("forward").GetInt32();
            pm.Cmd.Rightmove = (sbyte)c.GetProperty("right").GetInt32();
            host.Dvars.PlayerStrafeSpeedScale = footstepDvars.PlayerStrafeSpeedScale = F(c.GetProperty("strafe").GetUInt32());
            host.Dvars.PlayerBackSpeedScale = footstepDvars.PlayerBackSpeedScale = F(c.GetProperty("back").GetUInt32());
            host.Dvars.PlayerZombieSprintSpeedScale = F(c.GetProperty("zmsprint").GetUInt32());
            host.Dvars.PlayerZombieSpeedScale = F(c.GetProperty("zmspeed").GetUInt32());
            host.Dvars.PlayerStandingViewHeight = c.GetProperty("standing").GetInt32();
            string what = $"weapon {ps.WeaponData:x} flags {ps.PmFlags:x} cmd ({pm.Cmd.Forwardmove},{pm.Cmd.Rightmove}) session {pm.SessionModeState:x}";

            float stance = T6PmoveWalk.CmdScaleForStance(pm);
            Expect("PM_CmdScaleForStance", Same(stance, c.GetProperty("stance").GetUInt32()),
                () => $"{what}: port {stance}, retail {F(c.GetProperty("stance").GetUInt32())}");

            float maxSpeed = T6Footsteps.GetMaxSpeed(pm, c.GetProperty("walking").GetInt32(), c.GetProperty("sprinting").GetInt32(),
                footstepDvars, defs);
            Expect("PM_GetMaxSpeed", Same(maxSpeed, c.GetProperty("maxSpeed").GetUInt32()),
                () => $"{what} walking {c.GetProperty("walking")} sprinting {c.GetProperty("sprinting")}: port {maxSpeed}, retail {F(c.GetProperty("maxSpeed").GetUInt32())}");

            float walkScale = T6PmoveWalk.CmdScaleWalk(pm, pm.Cmd, host);
            Expect("PM_CmdScale_Walk", Same(walkScale, c.GetProperty("cmdScale").GetUInt32()),
                () => $"{what}: port {walkScale}, retail {F(c.GetProperty("cmdScale").GetUInt32())}");

            var pml = new T6Pml { Msec = c.GetProperty("msec").GetInt32() };
            int bob = T6Footsteps.CalcBob(pm, pml, c.GetProperty("old").GetInt32(), F(c.GetProperty("bobmove").GetUInt32()), defs);
            Expect("BG_CalcBob", bob == c.GetProperty("calcBob").GetInt32(),
                () => $"{what} msec {pml.Msec} old {c.GetProperty("old")}: port {bob}, retail {c.GetProperty("calcBob")}");
        }

        Console.WriteLine($"weaponMovement: {checks} checks, {failures} failures");
        if (failures != 0)
            throw new Exception($"weapon movement: {failures} vectors differ from the retail client");
    }
}
