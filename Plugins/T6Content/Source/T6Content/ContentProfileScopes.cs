// Interned scope ids for the per-frame profiler scopes: names are registered once here, so opening a scope is an
// id lookup-free array write (see Ferrite.Managed.Profiler). Add new scopes here by hand.
namespace T6.Content;

internal static class ContentProfileScopes
{
    internal static readonly Ferrite.Managed.ProfilerScopeId HudExpression = Ferrite.Managed.Profiler.Intern("hud.expression");
    internal static readonly Ferrite.Managed.ProfilerScopeId HudLegacyPaint = Ferrite.Managed.Profiler.Intern("hud.legacy.paint");
    internal static readonly Ferrite.Managed.ProfilerScopeId HudSnapshotsProcess = Ferrite.Managed.Profiler.Intern("hud.snapshots.process");
    internal static readonly Ferrite.Managed.ProfilerScopeId LuiCanvasReplay = Ferrite.Managed.Profiler.Intern("lui.canvas.replay");
    internal static readonly Ferrite.Managed.ProfilerScopeId LuiCaptureBegin = Ferrite.Managed.Profiler.Intern("lui.capture.begin");
    internal static readonly Ferrite.Managed.ProfilerScopeId LuiCaptureExecute = Ferrite.Managed.Profiler.Intern("lui.capture.execute");
    internal static readonly Ferrite.Managed.ProfilerScopeId LuiClientComFrame = Ferrite.Managed.Profiler.Intern("lui.client.com-frame");
    internal static readonly Ferrite.Managed.ProfilerScopeId LuiClientFirstSnapshot = Ferrite.Managed.Profiler.Intern("lui.client.first-snapshot");
    internal static readonly Ferrite.Managed.ProfilerScopeId LuiClientScreenField = Ferrite.Managed.Profiler.Intern("lui.client.screen-field");
    internal static readonly Ferrite.Managed.ProfilerScopeId LuiHksCollectGarbage = Ferrite.Managed.Profiler.Intern("lui.hks.collect-garbage");
    internal static readonly Ferrite.Managed.ProfilerScopeId LuiHksProcessEvents = Ferrite.Managed.Profiler.Intern("lui.hks.process-events");
    internal static readonly Ferrite.Managed.ProfilerScopeId LuiLayout = Ferrite.Managed.Profiler.Intern("lui.layout");
    internal static readonly Ferrite.Managed.ProfilerScopeId LuiLayoutWalk = Ferrite.Managed.Profiler.Intern("lui.layout.walk");
    internal static readonly Ferrite.Managed.ProfilerScopeId LuiRender = Ferrite.Managed.Profiler.Intern("lui.render");
    internal static readonly Ferrite.Managed.ProfilerScopeId LuiRunFrame = Ferrite.Managed.Profiler.Intern("lui.run-frame");
    internal static readonly Ferrite.Managed.ProfilerScopeId ViewportT6AssetPump = Ferrite.Managed.Profiler.Intern("viewport.t6.asset-pump");
    internal static readonly Ferrite.Managed.ProfilerScopeId ViewportT6ClientFrame = Ferrite.Managed.Profiler.Intern("viewport.t6.client-frame");
    internal static readonly Ferrite.Managed.ProfilerScopeId ViewportT6EnsureClient = Ferrite.Managed.Profiler.Intern("viewport.t6.ensure-client");
    internal static readonly Ferrite.Managed.ProfilerScopeId ViewportT6Paint = Ferrite.Managed.Profiler.Intern("viewport.t6.paint");
}
