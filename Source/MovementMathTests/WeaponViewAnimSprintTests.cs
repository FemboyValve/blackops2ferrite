using Ferrite.Managed;
using T6.Game;

static class WeaponViewAnimSprintTests
{
    sealed class FakeDefs : IT6WeaponDefs
    {
        readonly T6WeaponVariantDef variant = new() { WeapDef = new T6WeaponDef { aimDownSight = false } };
        readonly Dictionary<int, string> anims = new();

        public FakeDefs(params (int Slot, string Name)[] slots)
        {
            foreach (var (slot, name) in slots)
                anims[slot] = name;
        }

        public T6WeaponVariantDef? VariantOrNull(uint weaponData) => variant;
        public T6WeaponAttachment? AttachmentOrNull(uint weaponData, uint field) => null;
        public T6WeaponAttachment DefaultAttachment { get; } = new();
        public T6WeaponAttachmentUnique? AttachmentUniqueOrNull(uint weaponData, int index) => null;
        public int SharedAmmoCap(int index) => 0;
        public bool HasGunModel(uint weaponData, int index) => false;
        public string? XAnimName(uint weaponData, int slot) => anims.TryGetValue(slot, out string? name) ? name : "";
        public IT6AttachmentTable AttachmentTable { get; } = new EmptyAttachmentTable();
        public int LastParsedWeaponIndex => 1;
        public int PlayerAnimTypeSniper => -1;
        public int PlayerAnimTypeSniperRearclip => -1;
    }

    sealed class EmptyAttachmentTable : IT6AttachmentTable
    {
        public int Count => 0;
        public bool IsValid(int index) => false;
        public int AttachmentIndex(int index) => 0;
        public int AttachmentPoint(int index) => 0;
        public ulong Compatible(int index) => 0;
        public string? AttachmentName(int attachment) => null;
    }

    sealed class FakeHost : IT6WeaponViewAnimHost
    {
        public sealed class ActiveSlot(int layer, bool looping, float duration, float playRate = 1f)
        {
            public readonly int Layer = layer;
            public readonly bool Looping = looping;
            public readonly float Duration = duration;
            public readonly float PlayRate = playRate;
            public float Time;
            public bool Finished;
            public readonly T6WeaponPresentation.SlotPlayback Playback = new(layer, default, 0f);
        }

        readonly Dictionary<int, (bool Looping, float Duration, float PlayRate)> clipMeta = new();
        readonly Dictionary<int, ActiveSlot> activeSlots = new();
        public int LastRightSlot = -1;
        public int CameraStopCount;
        public int CameraStartCount;

        public FakeHost()
        {
            clipMeta[1] = (true, 1.0f, 1f);     // idle
            clipMeta[2] = (true, 1.0f, 1f);     // empty_idle
            clipMeta[0x20] = (false, 0.2f, 1f); // sprint_in
            clipMeta[0x21] = (true, 0.6f, 1f);  // sprint_loop
            clipMeta[0x22] = (false, 0.25f, 1f);// sprint_out
            clipMeta[0x49] = (true, 0.6f, 1f);  // sprint_camera
        }

        public void SetClipMeta(int slot, bool looping, float duration, float playRate = 1f) =>
            clipMeta[slot] = (looping, duration, playRate);

        public bool IsSlotActive(int slot) => activeSlots.ContainsKey(slot);

        public void Advance(float dt)
        {
            foreach (ActiveSlot s in activeSlots.Values)
            {
                if (s.PlayRate <= 0f || s.Finished)
                    continue;
                if (s.Duration <= 0f)
                {
                    if (!s.Looping) s.Finished = true;
                }
                else
                {
                    s.Time += dt * s.PlayRate;
                    if (s.Looping)
                        s.Time %= s.Duration;
                    else if (s.Time >= s.Duration)
                    {
                        s.Time = s.Duration;
                        s.Finished = true;
                    }
                }
                s.Playback.Observe(s.Time, s.PlayRate, s.Duration, s.Looping, dt);
            }
        }

        void ClearLayer(int layer)
        {
            foreach (int key in activeSlots.Where(kv => kv.Value.Layer == layer).Select(kv => kv.Key).ToArray())
                activeSlots.Remove(key);
        }

        public bool XAnimHasFinished(int slot) =>
            !activeSlots.TryGetValue(slot, out ActiveSlot? s) ||
            s.Playback.IsFinished(s.Finished, s.Time, s.PlayRate, s.Duration, s.Looping);

        public void StartWeaponAnim(uint weapon, int slot, float transitionTime, bool newPlayerstate)
        {
            int layer = slot is >= 0x4e and <= 0x54 ? 1 : 0;
            if (layer == 0)
            {
                StopCameraAnim();
                LastRightSlot = slot;
            }
            ClearLayer(layer);
            if (clipMeta.TryGetValue(slot, out var meta))
                activeSlots[slot] = new ActiveSlot(layer, meta.Looping, meta.Duration, meta.PlayRate);
        }

        public void StartCameraAnim(uint weapon, int slot)
        {
            CameraStartCount++;
            ClearLayer(3);
            if (clipMeta.TryGetValue(slot, out var meta))
                activeSlots[slot] = new ActiveSlot(3, meta.Looping, meta.Duration, meta.PlayRate);
        }

        public void StopCameraAnim()
        {
            CameraStopCount++;
            ClearLayer(3);
        }

        public void PlayAdsAnim(float weaponPosFrac, uint weapon, int animIndex, bool isAltScope) { }
        public int Irand(int min, int max) => min;
        public bool AnyLeftHandAnimActive() => activeSlots.Values.Any(s => s.Layer == 1);
        public bool PredictedEntityFlag(int mask) => false;
        public bool SimulateFireAnimsEnabled => false;
        public bool InKillCam => false;
        public uint PrevViewmodelWeapon { get; set; }
        public bool WeaponForcedSelect { set { } }
        public uint SessionMode => 0;
        public float PerkWeapSwitchMultiplier => 1f;
        public bool MantleDoAnim(T6PlayerState ps) => false;
        public void Print(string text) { }
    }

    public static void Run()
    {
        int checks = 0;
        void Check(string label, bool condition)
        {
            ++checks;
            if (!condition) throw new Exception($"WeaponViewAnimSprintTests: {label}");
        }

        static T6PlayerState MakePs(int weapAnim)
        {
            var ps = new T6PlayerState { WeaponData = 1, WeapAnim = weapAnim };
            ps.HeldWeapons[0] = new T6HeldWeapon { Weapon = 1 };
            ps.AmmoInClip[0] = 30;
            return ps;
        }

        // 1. Normal sprint lifecycle: sprint_in -> sprint_loop -> sprint_out -> idle.
        {
            var defs = new FakeDefs((1, "idle"), (2, "empty_idle"), (0x20, "sprint_in"), (0x21, "sprint_loop"),
                (0x22, "sprint_out"), (0x49, "sprint_cam"));
            var host = new FakeHost();
            var anims = new T6WeaponViewAnims(defs, host);
            var info = new T6ViewModelInfo();
            var ps = MakePs(0x1d);

            anims.Run(ps, info, true, (_, _) => false);
            Check("sprint_in starts slot 0x20", host.LastRightSlot == 0x20 && host.IsSlotActive(0x20));

            ps.WeapAnim = 0x1e;
            anims.Run(ps, info, false, (_, _) => false);
            Check("sprint_loop starts slot 0x21 and camera 0x49", host.LastRightSlot == 0x21 && host.IsSlotActive(0x21) && host.IsSlotActive(0x49));

            ps.WeapAnim = 0x1f;
            anims.Run(ps, info, false, (_, _) => false);
            Check("sprint_out replaces sprint_loop and stops camera 0x49",
                host.LastRightSlot == 0x22 && host.IsSlotActive(0x22) && !host.IsSlotActive(0x21) && !host.IsSlotActive(0x49));

            ps.WeapAnim = 0x400; // idle (low bit 0)
            anims.Run(ps, info, false, (_, _) => false);
            Check("idle waits while sprint_out is still playing", host.LastRightSlot == 0x22 && info.Hand[0].PrevAnim == -1);

            host.Advance(0.30f);
            anims.Run(ps, info, false, (_, _) => false);
            Check("idle plays once sprint_out finishes", host.LastRightSlot == 1 && host.IsSlotActive(1) && !host.IsSlotActive(0x22));
        }

        // 2. Skipped sprint_out (e.g., interrupted directly to idle or expired between rendered frames):
        //    looping sprint_loop + sprint_camera must NOT keep idle stuck forever.
        {
            var defs = new FakeDefs((1, "idle"), (2, "empty_idle"), (0x20, "sprint_in"), (0x21, "sprint_loop"),
                (0x22, "sprint_out"), (0x49, "sprint_cam"));
            var host = new FakeHost();
            var anims = new T6WeaponViewAnims(defs, host);
            var info = new T6ViewModelInfo();
            var ps = MakePs(0x1e);

            anims.Run(ps, info, true, (_, _) => false);
            Check("direct sprint_loop active", host.IsSlotActive(0x21) && host.IsSlotActive(0x49));

            ps.WeapAnim = 0x400; // jump straight to idle
            host.Advance(0.2f);
            anims.Run(ps, info, false, (_, _) => false);
            Check("before loop wrap, idle waits", host.LastRightSlot == 0x21);

            host.Advance(0.5f); // wraps 0.6s sprint_loop and sprint_cam
            anims.Run(ps, info, false, (_, _) => false);
            Check("after loop wrap, idle takes over and clears sprint_loop + sprint_cam",
                host.LastRightSlot == 1 && host.IsSlotActive(1) && !host.IsSlotActive(0x21) && !host.IsSlotActive(0x49));
        }

        // 3. Weapon missing sprint_out clip: 0x1f stops camera, then idle exits sprint_loop after wrap.
        {
            var defs = new FakeDefs((1, "idle"), (2, "empty_idle"), (0x20, "sprint_in"), (0x21, "sprint_loop"),
                (0x49, "sprint_cam"));
            var host = new FakeHost();
            var anims = new T6WeaponViewAnims(defs, host);
            var info = new T6ViewModelInfo();
            var ps = MakePs(0x1e);

            anims.Run(ps, info, true, (_, _) => false);
            ps.WeapAnim = 0x1f;
            anims.Run(ps, info, false, (_, _) => false);
            Check("missing sprint_out still stops camera anim", !host.IsSlotActive(0x49));

            ps.WeapAnim = 0x400;
            host.Advance(0.65f);
            anims.Run(ps, info, false, (_, _) => false);
            Check("missing sprint_out still transitions to idle once sprint_loop wraps",
                host.LastRightSlot == 1 && !host.IsSlotActive(0x21));
        }

        // 4. Zero-rate sprint_out (e.g. sprintOutTime == 0) must not block idle.
        {
            var defs = new FakeDefs((1, "idle"), (2, "empty_idle"), (0x20, "sprint_in"), (0x21, "sprint_loop"),
                (0x22, "sprint_out"));
            var host = new FakeHost();
            host.SetClipMeta(0x22, looping: false, duration: 0.25f, playRate: 0f);
            var anims = new T6WeaponViewAnims(defs, host);
            var info = new T6ViewModelInfo();
            var ps = MakePs(0x1f);

            anims.Run(ps, info, true, (_, _) => false);
            ps.WeapAnim = 0x400;
            anims.Run(ps, info, false, (_, _) => false);
            Check("zero-rate sprint_out immediately counts as finished", host.LastRightSlot == 1);
        }

        // 5. SlotPlayback loop-wrap edge cases: single-frame hitch > duration and zero-duration looping clip.
        {
            var hitch = new T6WeaponPresentation.SlotPlayback(0, default, 0.1f);
            hitch.Observe(0.15f, playRate: 1f, clipDuration: 0.5f, looping: true, deltaSeconds: 0.55);
            Check("large single-frame hitch marks looping clip wrapped", hitch.IsFinished(false, 0.15f, 1f, 0.5f, true));

            var zeroDur = new T6WeaponPresentation.SlotPlayback(0, default, 0f);
            Check("zero-duration looping clip counts as finished", zeroDur.IsFinished(false, 0f, 1f, 0f, true));

            var engineLooped = new T6WeaponPresentation.SlotPlayback(0, default, 0.1f);
            engineLooped.MarkEngineLooped();
            Check("engine Looped notify marks looping clip finished", engineLooped.IsFinished(false, 0.1f, 1f, 0.6f, true));

            var engineEnded = new T6WeaponPresentation.SlotPlayback(0, default, 0.1f);
            engineEnded.MarkEngineEnded();
            Check("engine Ended notify marks non-looping clip finished", engineEnded.IsFinished(false, 0.1f, 1f, 0.6f, false));
        }

        // 6. T6EngineAnimationFeatures: biped foot placement topology detection & LOD role mapping.
        {
            Check("entity type 1 maps to RemotePlayer LOD role",
                T6EngineAnimationFeatures.RoleForEntityType(1) == T6AnimationLodRole.RemotePlayer);
            Check("entity type 2 maps to Corpse LOD role",
                T6EngineAnimationFeatures.RoleForEntityType(2) == T6AnimationLodRole.Corpse);
            Check("entity type 4 maps to ItemOrMissile LOD role",
                T6EngineAnimationFeatures.RoleForEntityType(4) == T6AnimationLodRole.ItemOrMissile);
            Check("entity type 6 maps to WorldProp LOD role",
                T6EngineAnimationFeatures.RoleForEntityType(6) == T6AnimationLodRole.WorldProp);

            static SkeletalBone Bone(int i, string name, int parent) =>
                new(i, name, parent, System.Numerics.Vector3.Zero, System.Numerics.Quaternion.Identity);

            SkeletalBone[] validBiped =
            [
                Bone(0, "j_mainroot", -1),
                Bone(1, "pelvis", 0),
                Bone(2, "j_hip_le", 1),
                Bone(3, "j_knee_le", 2),
                Bone(4, "j_ankle_le", 3),
                Bone(5, "j_hip_ri", 1),
                Bone(6, "j_knee_ri", 5),
                Bone(7, "j_ankle_ri", 6),
            ];
            var settings = T6EngineAnimationFeatures.TryBuildBipedFootPlacement(validBiped);
            Check("valid BO2 biped skeleton builds FootPlacementSettings",
                settings is not null && settings.PelvisBone == "pelvis" && settings.Feet.Length == 2 &&
                settings.Feet[0].ThighBone == "j_hip_le" && settings.Feet[0].FootBone == "j_ankle_le" &&
                settings.Feet[1].ThighBone == "j_hip_ri" && settings.Feet[1].FootBone == "j_ankle_ri");

            SkeletalBone[] brokenChain =
            [
                Bone(0, "j_mainroot", -1),
                Bone(1, "pelvis", 0),
                Bone(2, "j_hip_le", 1),
                Bone(3, "j_knee_le", 2),
                Bone(4, "j_ankle_le", 2), // skips knee
                Bone(5, "j_hip_ri", 1),
                Bone(6, "j_knee_ri", 5),
                Bone(7, "j_ankle_ri", 6),
            ];
            Check("broken leg chain is rejected for FootPlacementSettings",
                T6EngineAnimationFeatures.TryBuildBipedFootPlacement(brokenChain) is null);

            SkeletalBone[] weaponSkeleton =
            [
                Bone(0, "tag_weapon", -1),
                Bone(1, "j_gun", 0),
                Bone(2, "tag_flash", 1),
            ];
            Check("non-biped weapon skeleton returns null FootPlacementSettings",
                T6EngineAnimationFeatures.TryBuildBipedFootPlacement(weaponSkeleton) is null);
        }

        Console.WriteLine($"Weapon view anim sprint: PASS ({checks} checks).");
    }
}
