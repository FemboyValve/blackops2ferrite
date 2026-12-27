using System.Numerics;

namespace T6.Game;

/// <summary>
/// Faithful port of cg_laser.cpp (CG_LaserAdd 00447f50, CG_LaserDraw 00447cb0, CG_AddCore 00447b70,
/// CG_LaserDrawAll 00447f70): viewmodel and world entity laser sight beams (ATTACHMENT_STEADYAIM / weapon.laserSight).
/// </summary>
internal sealed class T6ClientLaser
{
    public const int MaxQueuedLasers = 0x60;              // 96 (cg_laser.cpp 00447f50)
    public const float DefaultLaserRange = 1500.0f;       // __real_44bb8000
    public const float DefaultLaserRangePlayer = 1500.0f;
    public const float DefaultLaserRadius = 0.8f;
    public const float DefaultLaserFlarePct = 0.2f;
    public const float DefaultLaserAlpha = 1.0f;
    public const float ActorDefaultFovCos = 0.25f;

    internal enum LaserOwner
    {
        Player = 0,
        NonPlayer = 1,
    }

    internal readonly record struct LaserBeam(
        Vector3 Begin,
        Vector3 End,
        float Radius,
        float FlareRadius,
        float Alpha,
        bool HitSurface,
        bool UseAlternateSide);

    internal readonly record struct LaserDvars(
        float Range,
        float RangePlayer,
        float Radius,
        float FlarePct,
        float Alpha,
        bool FadeAds)
    {
        public static LaserDvars Default => new(DefaultLaserRange, DefaultLaserRangePlayer, DefaultLaserRadius,
            DefaultLaserFlarePct, DefaultLaserAlpha, true);
    }

    readonly ushort[] queuedEntnums = new ushort[MaxQueuedLasers];
    int queuedCount;

    internal int QueuedCount => queuedCount;
    internal ReadOnlySpan<ushort> QueuedEntities => queuedEntnums.AsSpan(0, queuedCount);

    /// <summary>CG_LaserAdd (00447f50): queues an entity for CG_LaserDrawAll (max 96 per frame).</summary>
    internal void Add(int entnum)
    {
        if (queuedCount < MaxQueuedLasers)
            queuedEntnums[queuedCount++] = (ushort)entnum;
    }

    internal void ClearQueue() => queuedCount = 0;

    /// <summary>
    /// CG_LaserDraw (00447cb0) + CG_AddCore (00447b70): resolves tag_laser (fallback tag_flash), applies EMP gate
    /// (otherFlags >> 6 &amp; 1), ADS fade (laserFadeADS), viewmodel offset side check, traces along tag forward axis,
    /// and returns the beam geometry (or null when suppressed or no tag exists).
    /// </summary>
    internal static LaserBeam? ComputeBeam(IT6WeaponDefs defs, uint weapon, uint otherFlags, float adsFrac,
        Vector3 viewerPos, LaserOwner owner, in LaserDvars dvars,
        Func<string, (bool Found, Vector3 Origin, Vector3 Forward, Vector3 Right, Vector3 Up)> getWorldTag,
        Func<Vector3, Vector3, (bool Hit, float Fraction)> trace)
    {
        // Retail 00447cb0: EMP (otherFlags bit 6) suppresses all lasers.
        if (((otherFlags >> 6) & 1u) != 0) return null;

        var tag = getWorldTag("tag_laser");
        if (!tag.Found) tag = getWorldTag("tag_flash");
        if (!tag.Found) return null;

        float alpha = dvars.Alpha;
        if (dvars.FadeAds)
            alpha *= Math.Clamp(1.0f - adsFrac, 0.0f, 1.0f);
        if (alpha <= 0.0f) return null;

        bool alternateSide = false;
        if (owner == LaserOwner.Player && (weapon & 0xff) != 0)
        {
            foreach (var attachment in T6BgWeapons.Attachments(defs, weapon))
            {
                if (attachment is null) break;
                if (!attachment.laserSight) continue;
                var unique = defs.AttachmentUniqueOrNull(weapon, attachment.attachmentType);
                if (unique is not null)
                {
                    // Retail 00447e2c..00447ea0: compare squared distance from viewerPos to tag origin vs offset-adjusted origin.
                    float negY = -unique.viewModelOffsets.Y;
                    float negZ = -unique.viewModelOffsets.Z;
                    Vector3 shifted = tag.Origin + tag.Right * negY + tag.Up * negZ;
                    alternateSide = Vector3.DistanceSquared(tag.Origin, viewerPos) > Vector3.DistanceSquared(shifted, viewerPos);
                }
                break;
            }
        }

        float range = owner == LaserOwner.Player ? dvars.RangePlayer : dvars.Range;
        Vector3 end = tag.Origin + tag.Forward * range;
        var hit = trace(tag.Origin, end);
        float frac = hit.Hit ? Math.Clamp(hit.Fraction, 0.0f, 1.0f) : 1.0f;
        Vector3 hitPos = tag.Origin + (end - tag.Origin) * frac;

        // CG_AddCore (00447b70): flare widens proportionally with distance from viewer.
        float distFromViewer = Vector3.Distance(viewerPos, hitPos);
        float flareRadius = (dvars.FlarePct * distFromViewer * ActorDefaultFovCos + 1.0f) * dvars.Radius;
        return new LaserBeam(tag.Origin, hitPos, dvars.Radius, flareRadius, alpha, hit.Hit, alternateSide);
    }
}
