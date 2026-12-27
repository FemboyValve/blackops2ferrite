using System.Numerics;
using T6.Content.LuiCod;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    [HudSuite("client-fog")]
    static void ClientFog(T6HudRig rig)
    {
        var fog = new T6ClientFog();
        rig.Check(fog.Current == default && fog.Index == 0,
            "paired native R_InitFog clears the complete default owner");
        const string text = "10 .125 .25 12 .25 .5 .75 250 2 .125 .25 .5 1 0 0 15 45 .9";
        fog.Parse(System.Text.Encoding.ASCII.GetBytes(text),1000);
        float[] expected = [10,8,12,4,.25f,.5f,.75f,2,.125f,.25f,.5f,1,0,0,15,45,.9f];
        rig.Check(fog.GetSettings().SequenceEqual(expected),
            "paired native complete17float draw-side getter uses exact game record");
        var frame = fog.Update(1025);
        rig.Check(frame.Color == new Vector4(.5f,1,1.5f,.9f) && frame.SunColor == new Vector4(.25f,.5f,1,.9f) &&
            frame.Start == 0 && frame.Finish == 0,
            "native zero-density current snaps and premultiplies RGB with actual source opacity");
        rig.Check(fog.GetSettings().SequenceEqual(expected),
            "frame premultiplication never replaces the game's getter record");
        var output = fog.FrameConstants(1025,new(0,0,20));
        rig.Check(output.FogColor == frame.Color && output.SunFogColor == frame.SunColor &&
            output.FogConsts.Z == 1.25f && output.FogConsts2.X > 0,
            "actual fog shader publication uses source density/start and frame colors");
        fog.Parse("40 .25 .5 24 .75 .25 .5 100 1 .5 .25 .125 0 1 0 30 60 .5"u8,1100);
        var blended = fog.Update(1150);
        rig.Check(blended.FogStart == 25 && blended.Density == .1875f && blended.BaseHeight == 18 &&
            blended.Start == 0 && blended.Finish == 0 &&
            MathF.Abs(blended.SunDirection.Length() - 1) < 0.000001f,
            "native partial transition retains timestamps and normalizes blended sun direction");
        fog.Parse("200"u8,1200);
        var currentBefore = fog.Current;
        var disabled = fog.FrameConstants(1250,new(1,2,3));
        rig.Check(disabled.FogColor == default && disabled.SunFogColor == default &&
            disabled.FogConsts == default && disabled.FogConsts2 == default && fog.Current != currentBefore,
            "native index0 disables backend even while its current record continues transition");
        var quoted = new T6ClientFog();
        quoted.Parse("/* source parser */ \"10\" .125 .25 12 .25 .5 .75 0 2 .125 .25 .5 1 0 0 15 45 .9"u8,0);
        rig.Check(quoted.GetSettings().SequenceEqual(expected),
            "fog configstrings use the shared source comment/quote tokenizer");
        bool rejected = false;
        try { fog.FrameConstants(1250,Vector3.Zero,1); }
        catch (T6.Content.Hks.HksTrapException) { rejected = true; }
        rig.Check(rejected,"authored world fog cannot silently substitute scripted fog");
        // Unchanged original R_SetFrameFog with its actual CRT math callees.
        // Every shader component is captured in fog_frame_client_oracle.py.
        foreach (var (density,height,end,fogBits,fog2Bits,sunBits) in new[]
        {
            (0f,.25f,45f,new uint[] {0,0,0,0},0u,new uint[] {0xc02ed9eb,0x407746ea,0,0}),
            (.125f,.25f,45f,new uint[] {0xc0bfba14,0xc10aa123,0x40700000,0xbe317218},0x3b23d70au,new uint[] {0xc02ed9eb,0x407746ea,0,0}),
            (.125f,-.25f,45f,new uint[] {0xc04e0210,0xc1480000,0x40700000,0x3e317218},0x3d23d70au,new uint[] {0xc02ed9eb,0x407746ea,0,0}),
            (.125f,.25f,15f,new uint[] {0xc0bfba14,0xc10aa123,0x40700000,0xbe317218},0x3b23d70au,new uint[] {0xcb13637a,0x4b189680,0,0}),
        })
        {
            var settings = new T6ClientFog.Settings(0,0,new(.5f,1,1.5f,.9f),30,density,height,12,
                new(.25f,.5f,1,.9f),Vector3.UnitX,15,end,12.5f);
            var constants = T6ClientFog.BuildFrameConstants(settings,new(0,0,20));
            bool Near(float value,uint bits)
            {
                float wanted = BitConverter.UInt32BitsToSingle(bits);
                return MathF.Abs(value-wanted) <= MathF.Max(0.0000001f,MathF.Abs(wanted)*0.000002f);
            }
            bool VectorNear(Vector4 value,uint[] bits) => Near(value.X,bits[0]) && Near(value.Y,bits[1]) &&
                Near(value.Z,bits[2]) && Near(value.W,bits[3]);
            rig.Check(constants.FogColor == settings.Color && constants.SunFogColor == settings.SunColor &&
                constants.SunFogDirection == new Vector4(1,0,0,0) && VectorNear(constants.FogConsts,fogBits) &&
                Near(constants.FogConsts2.X,fog2Bits) && constants.FogConsts2.Y == 0 && constants.FogConsts2.Z == 0 &&
                constants.FogConsts2.W == 0 && VectorNear(constants.SunFog,sunBits),
                "paired original24component shader fog constants including real transcendental math");
        }
        Func<float[]>? old = rig.Game.RendererFogSettings;
        try
        {
            rig.Game.RendererFogSettings = quoted.GetSettings;
            var result = rig.CallFn(0x00854cb0);
            rig.Check(!result.Failed && result.Pushed == 1 && result.Value.StartsWith("object",StringComparison.Ordinal),
                "actual getfogsettings builtin publishes the captured draw-side17float array");
        }
        finally { rig.Game.RendererFogSettings = old; }
    }
}
