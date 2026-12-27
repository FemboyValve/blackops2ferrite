using System.Numerics;

namespace T6.Content;

// The T6 animation layer's PORT to Ferrite's skeletal-mesh SDK (Docs/T6ModelAnimScope.md sections 7 and 8).
//
//   T6 anim logic (script evaluation, weapon slots, xanim tree)  --uses-->  IT6AnimDriver  <--implemented by--  the SDK adapter
//
// Everything above the interface is T6 behaviour (headless, testable with T6RecordingAnimDriver); everything below it is
// engine mechanics. The shape mirrors the generic SDK requested of the engine (UE: USkeletalMeshComponent +
// UAnimInstance): play named sequences with weight / rate / bone mask, read and write bone and socket transforms, attach to
// bones, receive notifies. Names are the T6 names (bones, clips, tags); the engine never interprets them.

/// <summary>A running animation (UE montage / anim node handle).</summary>
public readonly record struct T6AnimHandle(int Id)
{
    public bool IsValid => Id != 0;
}

/// <summary>How a sequence is played (UE <c>AnimMontageInstance</c> / layered blend node settings).</summary>
public readonly record struct T6AnimPlay
{
    /// <summary>Blend weight in [0, 1]; the driver blends playing sequences per bone by weight (XAnimCalc).</summary>
    public float Weight { get; init; } = 1f;
    /// <summary>Playback rate (XAnim goal rate); 1 is the clip's framerate.</summary>
    public float Rate { get; init; } = 1f;
    /// <summary>Start time as a fraction of the clip (XAnimSetTime).</summary>
    public float StartTime { get; init; }
    public bool Loop { get; init; }
    /// <summary>Seconds to ramp the weight in (XAnimSetGoalWeight blend time); 0 is immediate.</summary>
    public float BlendIn { get; init; }
    /// <summary>XANIM_ADDITIVE: applied on top of the pose instead of blended into it.</summary>
    public bool Additive { get; init; }

    public T6AnimPlay()
    {
    }
}

/// <summary>A notetrack event of a playing sequence.</summary>
public readonly record struct T6AnimNotifyEvent(T6AnimHandle Handle, string Clip, string Notify, float Time);

/// <summary>
/// One skinned model instance (a DObj model in retail terms). All transforms are in the instance's component space unless
/// stated; T6 axes (+X forward, +Y left, +Z up) and units.
/// </summary>
public interface IT6AnimDriver
{
    /// <summary>The instance's model identity and its animation bank (<c>T6ContentPlugin.SkeletalIdentity(model, set)</c>).</summary>
    string Model { get; }

    /// <summary>Starts a clip of the instance's bank; unknown clip names throw (a loud trap, never a silent no-op).</summary>
    T6AnimHandle Play(string clip, T6AnimPlay play);

    /// <summary>Ramps the weight to zero over <paramref name="blendOut"/> seconds, then removes the sequence.</summary>
    void Stop(T6AnimHandle handle, float blendOut);

    void SetWeight(T6AnimHandle handle, float weight, float blendTime);

    void SetRate(T6AnimHandle handle, float rate);

    void SetTime(T6AnimHandle handle, float fraction);

    /// <summary>Whether the sequence reached its end (XAnimHasFinished).</summary>
    bool HasFinished(T6AnimHandle handle);

    /// <summary>The bone or tag transform after the current pose evaluation (DObjGetBoneIndex + the DObj pose).</summary>
    bool TryGetBoneTransform(string bone, out Matrix4x4 componentSpace);

    /// <summary>Replaces a bone's evaluated transform (its descendants follow); weight blends with the evaluated one.</summary>
    void SetBoneOverride(string bone, Matrix4x4 componentSpace, float weight);

    void ClearBoneOverrides();

    /// <summary>
    /// Attaches <paramref name="child"/> at a bone of this instance (retail DObjModel_s.boneName / parentModel) with the
    /// DObjModel_s trans / rot offset; a null bone with <paramref name="meld"/> shares this skeleton by bone name
    /// (CalcSkelDuplicateBones).
    /// </summary>
    void Attach(IT6AnimDriver child, string? bone, Matrix4x4 relative, bool meld);

    /// <summary>Notetracks of the playing sequences, in time order, including loop wraps and the clip end.</summary>
    event Action<T6AnimNotifyEvent> Notify;
}

/// <summary>
/// The weapon-slot rules that are evidenced without playerState (CG_CreateWeaponViewModelXAnim 004b..., StartWeaponAnim):
/// a slot is a clip name from <c>WeaponVariantDef.szXAnims</c>; an empty slot plays slot <see cref="T6WeaponAnimFile.Idle"/>.
/// The playerState-driven choice of the slot (WeaponRunXModelAnims 004b6890: weapAnim, perks, intro shots, dual wield) is NOT
/// transcribed here: it belongs with the weapon lane (G5a) and is a loud trap until then.
/// </summary>
public static class T6WeaponAnimSlots
{
    /// <summary>The clip name of a slot: the slot's own, else the idle slot's, else null (the weapon has no animation).</summary>
    public static string? ClipFor(IReadOnlyList<string?> szXAnims, T6WeaponAnimFile slot)
    {
        ArgumentNullException.ThrowIfNull(szXAnims);
        if (szXAnims.Count != T6WeaponAnimFiles.Count)
            throw new ArgumentException($"szXAnims has {szXAnims.Count} entries, weapAnimFiles_t has {T6WeaponAnimFiles.Count}", nameof(szXAnims));
        if (slot is < T6WeaponAnimFile.Idle or >= (T6WeaponAnimFile)T6WeaponAnimFiles.Count)
            throw new ArgumentOutOfRangeException(nameof(slot), slot, "not a weapon animation file slot");
        string? name = szXAnims[(int)slot];
        if (!string.IsNullOrEmpty(name))
            return name;
        string? idle = szXAnims[(int)T6WeaponAnimFile.Idle];
        return string.IsNullOrEmpty(idle) ? null : idle;
    }

    /// <summary>Plays a slot on a driver (StartWeaponAnim minus the playerState policy): the clip, restarted at 0.</summary>
    public static T6AnimHandle Play(IT6AnimDriver driver, IReadOnlyList<string?> szXAnims, T6WeaponAnimFile slot, T6AnimPlay play)
    {
        ArgumentNullException.ThrowIfNull(driver);
        string clip = ClipFor(szXAnims, slot) ?? throw new InvalidOperationException($"weapon animation slot {slot} and idle are both empty");
        return driver.Play(clip, play);
    }
}

/// <summary>A driver that records calls (tests of everything above the SDK; also the stand-in until the SDK lands).</summary>
public sealed class T6RecordingAnimDriver(string model) : IT6AnimDriver
{
    int nextId_ = 1;

    public string Model { get; } = model;
    public List<string> Calls { get; } = [];
    public HashSet<string> KnownClips { get; } = new(StringComparer.OrdinalIgnoreCase);

    public event Action<T6AnimNotifyEvent>? Notify;

    public T6AnimHandle Play(string clip, T6AnimPlay play)
    {
        if (KnownClips.Count != 0 && !KnownClips.Contains(clip))
            throw new KeyNotFoundException($"'{Model}' has no animation '{clip}'");
        Calls.Add($"play {clip} w={play.Weight} r={play.Rate} loop={play.Loop} add={play.Additive}");
        return new T6AnimHandle(nextId_++);
    }

    public void Stop(T6AnimHandle handle, float blendOut) => Calls.Add($"stop {handle.Id} {blendOut}");

    public void SetWeight(T6AnimHandle handle, float weight, float blendTime) => Calls.Add($"weight {handle.Id} {weight} {blendTime}");

    public void SetRate(T6AnimHandle handle, float rate) => Calls.Add($"rate {handle.Id} {rate}");

    public void SetTime(T6AnimHandle handle, float fraction) => Calls.Add($"time {handle.Id} {fraction}");

    public bool HasFinished(T6AnimHandle handle) => false;

    public bool TryGetBoneTransform(string bone, out Matrix4x4 componentSpace)
    {
        componentSpace = Matrix4x4.Identity;
        return false;
    }

    public void SetBoneOverride(string bone, Matrix4x4 componentSpace, float weight) => Calls.Add($"override {bone} {weight}");

    public void ClearBoneOverrides() => Calls.Add("clear overrides");

    public void Attach(IT6AnimDriver child, string? bone, Matrix4x4 relative, bool meld) =>
        Calls.Add($"attach {child.Model} bone={bone ?? "-"} meld={meld}");

    /// <summary>Raises a notify as the SDK would.</summary>
    public void Raise(T6AnimNotifyEvent notify) => Notify?.Invoke(notify);
}
