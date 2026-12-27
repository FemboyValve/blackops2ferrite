namespace T6.Game;

internal sealed partial class T6ServerGame
{
    sealed record PlayerFxCase(string Name, uint Flags, string[] Expected)
    {
        internal bool Draw = true, View = true, Dual, Alternate;
        internal uint Other;
        internal int Third, Right = 6, Left = 6, Threshold, InitialRight, InitialLeft;
        internal int FinalRight, FinalLeft, Charge;
        internal int FireType;
        internal uint ChargeWeapon = 7;
        internal uint? FinalFlags;
    }

    // These captured inputs/outputs are paired one-for-one with unchanged
    // client CG_AddPlayerWeaponFx00479e30 in player_weapon_fx_client_oracle.py.
    [HudSuite("player-weapon-fx-policy")]
    static void CheckPlayerWeaponFxPolicy(T6HudRig rig)
    {
        PlayerFxCase[] cases =
        [
            new("hidden draw clears transient bits", 0xff, []) { Draw = false },
            new("hidden local world lane", 0xff, []) { View = false, Other = 2 },
            new("right view flash and brass", 0x34, ["flash:1792:7:tag_flash:1", "brass:5:7:tag_brass:0:1"]) { FinalRight = 1 },
            new("coalesced dual view firing", 0x6c, ["flash:1792:7:tag_flash:1", "flash:1792:7:tag_flash1:1",
                "brass:5:7:tag_brass:0:0", "brass:5:7:tag_brass1:1:0"])
                { Dual = true, Left = 0x28, FinalRight = 1, FinalLeft = 1 },
            new("dual view state suppresses flashes", 0x0c, [])
                { Dual = true, Right = 0, Left = 0, FinalRight = 1, FinalLeft = 1 },
            new("dual view interrupted right flag", 4, ["flash:1792:7:tag_flash:1"])
                { Dual = true, Right = 0x32, Left = 0, FinalRight = 1 },
            new("world alternate tag and left ordering", 0x0c,
                ["touch", "flash:5:7:tag_flash1:0", "flash:5:7:tag_flash_alt:0"])
                { View = false, Dual = true, Alternate = true },
            new("world left requires dual", 8, ["touch"]) { View = false },
            new("cooldown strict greater counts", 0, ["cooldown:1792:7:tag_flash"])
                { Right = 0, Threshold = 3, InitialRight = 4, InitialLeft = 3 },
            new("firing state retains cooldown counts", 0, [])
                { Threshold = 3, InitialRight = 4, InitialLeft = 5, FinalRight = 4, FinalLeft = 5 },
            new("third person admits local world", 4, ["touch", "flash:5:7:tag_flash:0"])
                { View = false, Other = 2, Third = 1 },
            new("charged null selection preserves flags", 0x34, ["charge:2"])
                { FireType = T6FireType.WEAPON_FIRETYPE_CHARGESHOT, Charge = 2, ChargeWeapon = 0, FinalFlags = 0x34 },
        ];
        foreach (var c in cases)
        {
            var frame = new T6PlayerWeaponFx.Frame(0, 5, 7, 7, c.View, c.Draw,
                c.Other, 5, c.Third, new(c.Right, c.Left, c.Charge));
            var pending = new T6PlayerWeaponFx.Pending { Flags = c.Flags };
            var counters = new T6PlayerWeaponFx.Counters { Right = c.InitialRight, Left = c.InitialLeft };
            var requests = new List<string>();
            bool terminal = T6PlayerWeaponFx.Consume(frame, ref pending, counters,
                _ => new(c.FireType, c.Dual, c.Threshold, c.Alternate),
                request => requests.Add(PlayerFxSignature(request)), (_, charge) =>
                { requests.Add($"charge:{charge}"); return c.ChargeWeapon; });
            rig.Check(requests.SequenceEqual(c.Expected), $"paired native weapon FX order/arguments: {c.Name}");
            rig.Check(pending.Flags == (c.FinalFlags ?? (c.Flags & 0xffffff83)),
                $"paired native terminal flag mask: {c.Name}");
            rig.Check(counters.Right == c.FinalRight && counters.Left == c.FinalLeft,
                $"paired native continuous counters: {c.Name}");
            rig.Check(terminal == !c.FinalFlags.HasValue, $"paired native terminal admission: {c.Name}");
        }

        // Failures at the real owner boundary must preserve transient flags.
        var chargeFrame = new T6PlayerWeaponFx.Frame(0, 5, 7, 7, true, true, 0, 5, 0, new(6, 6, 2));
        var retained = new T6PlayerWeaponFx.Pending { Flags = 0x34 };
        bool trapped = false;
        try
        {
            T6PlayerWeaponFx.Consume(chargeFrame, ref retained, new(),
                _ => new(T6FireType.WEAPON_FIRETYPE_CHARGESHOT, false, 0, false), _ => { });
        }
        catch (T6WeaponTrap) { trapped = true; }
        rig.Check(trapped && retained.Flags == 0x34, "charged FX retains flags when actual selection authority is absent");
        retained = new() { Flags = 0x34 };
        bool failedOwner = false;
        try
        {
            T6PlayerWeaponFx.Consume(chargeFrame, ref retained, new(),
                _ => new(default, false, 0, false), _ => throw new InvalidOperationException("captured missing effect owner"));
        }
        catch (InvalidOperationException) { failedOwner = true; }
        rig.Check(failedOwner && retained.Flags == 0x34, "failed effect owner cannot consume source transient flags");
    }

    static string PlayerFxSignature(T6PlayerWeaponFx.Request r) => r.Kind switch
    {
        T6PlayerWeaponFx.Kind.TouchWeaponBones => "touch",
        T6PlayerWeaponFx.Kind.Flash => $"flash:{r.Entity}:{r.Weapon}:{r.Tag}:{(r.ViewModel ? 1 : 0)}",
        T6PlayerWeaponFx.Kind.Cooldown => $"cooldown:{r.Entity}:{r.Weapon}:{r.Tag}",
        T6PlayerWeaponFx.Kind.Brass => $"brass:{r.Entity}:{r.Weapon}:{r.Tag}:{(r.Left ? 1 : 0)}:{(r.LastShot ? 1 : 0)}",
        _ => throw new InvalidOperationException("Unknown source player weapon FX request"),
    };

    [HudSuite("player-weapon-fx-events")]
    static void CheckPlayerWeaponFxEvents(T6HudRig rig)
    {
        using var isolation = rig.Isolate();
        rig.Game.G_SetupWeaponDef();
        uint weapon = rig.Game.G_GetWeaponForFullName("mp7_mp");
        var receiver = new T6ClientWeaponEvents(rig.Game.WeaponDefs, 0);
        var ps = new T6PlayerState { ClientNum = 0, WeaponData = weapon };
        receiver.Prediction(ps);
        ps.PredictableEvents[0] = 0x21;
        ps.PredictableEventSequence = 1;
        receiver.Prediction(ps);
        uint flags = receiver.PendingFlags(0);
        rig.Check(flags == 0x34, "actual MP7 predicted last shot publishes flash/brass/last draw flags");
        var frame = new T6PlayerWeaponFx.Frame(0, 0, weapon, weapon, true, true,
            0, 0, 0, new T6PlayerWeaponFx.Player(6, 6, 0));
        var requests = new List<T6PlayerWeaponFx.Request>();
        var counters = new T6PlayerWeaponFx.Counters();
        rig.Check(!receiver.ConsumeWeaponDraw(frame, 1, counters, requests.Add) &&
            requests.Count == 0 && receiver.PendingFlags(0) == flags,
            "stale render generation cannot consume current predicted weapon events");
        rig.Check(receiver.ConsumeWeaponDraw(frame, 0, counters, requests.Add) &&
            requests.Count == 2 && requests[0].Kind == T6PlayerWeaponFx.Kind.Flash &&
            requests[1].Kind == T6PlayerWeaponFx.Kind.Brass && requests[1].LastShot &&
            requests[0].Weapon == weapon && requests[1].Weapon == weapon,
            "actual event owner feeds ordered authored-weapon flash/brass requests into draw policy");
        rig.Check(receiver.PendingFlags(0) == 0 && counters.Right == 1,
            "actual event owner applies native terminal mask and preserves continuous-fire owner count");
        requests.Clear();
        receiver.ConsumeWeaponDraw(frame, 0, counters, requests.Add);
        rig.Check(requests.Count == 0 && counters.Right == 1,
            "repeated presentation does not replay consumed transient events during source firing state");
        receiver.Reset();
        rig.Check(!receiver.ConsumeWeaponDraw(frame, 0, counters, requests.Add) && requests.Count == 0,
            "reset retires pending draw owner so an old pose cannot emit effects");
    }
}
