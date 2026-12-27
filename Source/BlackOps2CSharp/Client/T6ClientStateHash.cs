using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace T6.Game;

/// <summary>
/// DIAGNOSTIC (not retail): the client-state fingerprint of a deterministic benchmark run, the client half of
/// <see cref="T6MatchStateHash"/>. Off unless the combat fixture is on (T6ProfileCombatView owns the only instance).
///
/// Definition v1. Fed once per client frame, from combat start only (WalkingCharacter.combatStarted), at the end of WalkingCharacter.CalcCamera, after remotePlayers.Render and the FX
/// publication. Four component streams, every word folded in order with <see cref="Mix(ulong, uint)"/> (floats as their bits):
///   view: cg.time, cg.snap and cg.nextSnap serverTime, cg.frameInterpolation bits, the prediction's snapshot server time,
///         the final view origin, rotation (pitch, yaw, roll) and field of view after view.CalcCamera;
///   fx:   the FX runtime (T6FxRuntime.StateHash): live effect count, then per live effect (order independent) id, seed,
///         element and trail counts, then the latest publication: time, element count, per element frame in publication
///         order the effect id, header, definition, sequence, begin, life, seed and origin, and the trail count;
///   rng:  HksCrt's rand state (the UI and FX stream), the client CSC random stream, and the cgame holdrand (00d631f8,
///         advanced by the client mixer lights; moved here from the server fingerprint);
///   pose: the remote players (T6RemotePlayerPresentation.PoseStateHash): per player (order independent) slot, generation,
///         entity type and per model the pose version, the published placement and every bone override (bone, space,
///         the 16 matrix floats as bits, weight).
/// A window is <see cref="WindowFrames"/> fed frames (10 s of game time at the fixed 1/60 step). At each window end the
/// four streams are combined into the window hash, appended to the running chain and restarted. <see cref="Current"/> is
/// the running fingerprint (closed windows plus the open window so far), so two runs compare at every probe second.
/// Deliberately not hashed: audio (voices, mixer, sound state), online/party state, UI wall clocks, profiler data, the
/// network/transport layer's timing, and any wall-clock-derived value (the profile clock is hashed through cg.time only).
/// Allocation free per frame.
/// </summary>
internal sealed class T6ClientStateHash
{
    internal const int Version = 1;
    /// <summary>600 hashed frames = 10 s of game time at the fixed 1/60 benchmark step. Frame based on purpose: the hash is only
    /// fed from combat start, once per camera frame; the engine's configured step is not plumbed to the client hash, so a
    /// deterministic-dt option with another step makes the window shorter or longer in game time (still comparable run to run).</summary>
    internal const int WindowFrames = 600;

    ulong chain, view, fx, rng, pose;
    int framesInWindow, liveEffects, elements;
    internal int Frames { get; private set; }
    internal int Windows { get; private set; }

    // ---- hashing primitives (static: the FX runtime and the presentation fold their own state with them) ----

    /// <summary>One order-sensitive 64-bit fold (splitmix64 finaliser over the state plus the word).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static ulong Mix(ulong h, ulong word)
    {
        h += word + 0x9E3779B97F4A7C15UL;
        h = (h ^ (h >> 30)) * 0xBF58476D1CE4E5B9UL;
        h = (h ^ (h >> 27)) * 0x94D049BB133111EBUL;
        return h ^ (h >> 31);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static ulong Mix(ulong h, uint word) => Mix(h, (ulong)word);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static ulong Mix(ulong h, int word) => Mix(h, (ulong)(uint)word);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static ulong Mix(ulong h, float word) => Mix(h, (ulong)BitConverter.SingleToUInt32Bits(word));
    /// <summary>Two 32-bit words in one fold (one splitmix round instead of two).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static ulong MixPair(ulong h, uint low, uint high) => Mix(h, (ulong)low | (ulong)high << 32);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static ulong Mix(ulong h, Vector3 v) =>
        Mix(MixPair(h, BitConverter.SingleToUInt32Bits(v.X), BitConverter.SingleToUInt32Bits(v.Y)), v.Z);

    /// <summary>The 16 matrix words as 8 pairs over four independent lanes (instruction level parallelism), combined in order.</summary>
    internal static ulong Mix(ulong h, in Matrix4x4 matrix)
    {
        var w = MemoryMarshal.Cast<Matrix4x4, ulong>(MemoryMarshal.CreateReadOnlySpan(ref Unsafe.AsRef(in matrix), 1));
        ulong l0 = Mix(h, w[0]), l1 = Mix(h + 1, w[1]), l2 = Mix(h + 2, w[2]), l3 = Mix(h + 3, w[3]);
        l0 = Mix(l0, w[4]); l1 = Mix(l1, w[5]); l2 = Mix(l2, w[6]); l3 = Mix(l3, w[7]);
        return Mix(Mix(Mix(Mix(h, l0), l1), l2), l3);
    }

    /// <summary>The cgame, snapshot and view words of one frame.</summary>
    internal static ulong ViewWords(T6.Content.LuiCod.LuiCodCgame? cg, int predictionSnapshotTime, Vector3 origin,
        float pitch, float yaw, float roll, float fieldOfView)
    {
        ulong h = Mix(0, cg is null ? 0 : 1);
        if (cg is not null)
        {
            h = Mix(h, cg.time);
            h = Mix(h, cg.snap?.serverTime ?? int.MinValue);
            h = Mix(h, cg.nextSnap?.serverTime ?? int.MinValue);
            h = Mix(h, cg.frameInterpolation);
        }
        h = Mix(h, predictionSnapshotTime);
        h = Mix(h, origin);
        h = Mix(h, pitch); h = Mix(h, yaw); h = Mix(h, roll);
        return Mix(h, fieldOfView);
    }

    /// <summary>The RNG stream words: HksCrt (thread static, so call on the owner thread), the CSC stream, the cgame holdrand.</summary>
    internal static ulong RngWords(uint cgameHoldrand) =>
        Mix(Mix(Mix(0, T6.Content.Hks.HksCrt.State), T6.Content.Gsc.GscBuiltinsCommon.ClientRandomState), cgameHoldrand);

    // ---- the per-frame feed ----

    /// <summary>Folds one client frame. Returns true when it closed a window (read it with <see cref="WindowLine"/>).</summary>
    internal bool Frame(ulong viewWords, ulong fxWords, ulong rngWords, ulong poseWords, int liveEffects, int elements)
    {
        ++Frames; ++framesInWindow;
        view = Mix(view, viewWords); fx = Mix(fx, fxWords); rng = Mix(rng, rngWords); pose = Mix(pose, poseWords);
        this.liveEffects = liveEffects; this.elements = elements;
        if (framesInWindow < WindowFrames) return false;
        // Close the window: its components move to the "closed" fields (for WindowLine) and the next window starts empty.
        closedHash = Combine(); closedView = view; closedFx = fx; closedRng = rng; closedPose = pose; closedFrames = framesInWindow;
        chain = Mix(chain, closedHash);
        ++Windows;
        view = fx = rng = pose = 0;
        framesInWindow = 0;
        return true;
    }

    ulong closedHash, closedView, closedFx, closedRng, closedPose;
    int closedFrames;

    ulong Combine() => Mix(Mix(Mix(Mix(Mix(Mix(0, Windows), (uint)framesInWindow), view), fx), rng), pose);

    /// <summary>The line the bench logs when a window closes; call right after <see cref="Frame"/> returned true.</summary>
    internal string WindowLine() => string.Create(System.Globalization.CultureInfo.InvariantCulture,
        $"profile combat: client-window index={Windows - 1} frames={closedFrames} hash={closedHash:x16} view={closedView:x16} fx={closedFx:x16} " +
        $"rng={closedRng:x16} pose={closedPose:x16} effects={liveEffects} elements={elements} chain={chain:x16}");

    /// <summary>The fingerprint of every client frame so far (16 hex digits; the hash goes on).</summary>
    internal string Current() => Mix(Mix(chain, Combine()), (uint)Frames).ToString("x16", System.Globalization.CultureInfo.InvariantCulture);
}
