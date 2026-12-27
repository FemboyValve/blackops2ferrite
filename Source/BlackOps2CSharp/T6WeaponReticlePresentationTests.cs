using System.Numerics;
using System.Text.Json;

namespace T6.Game;

internal static class T6WeaponReticlePresentationTests
{
    static string Fixture()
    {
        if (Environment.GetEnvironmentVariable("T6_WEAPON_RETICLE_ORACLE") is {Length:>0} path) return path;
        for (string? directory=AppContext.BaseDirectory;directory!=null;directory=Path.GetDirectoryName(directory))
        {
            string candidate=Path.Combine(directory,"Tests","ViewOracle","weapon_reticle_client_original.json");
            if (File.Exists(candidate)) return candidate;
        }
        throw new FileNotFoundException("Missing unchanged client weapon_reticle_client_original.json");
    }
    static void Same(T6HudRig rig,float actual,float expected,string name) =>
        rig.Check(BitConverter.SingleToInt32Bits(actual)==BitConverter.SingleToInt32Bits(expected),
            $"original scope {name}: {actual:R} vs {expected:R}");
    [HudSuite("weapon-reticle-client")]
    static void OriginalClientReplay(T6HudRig rig)
    {
        using var document=JsonDocument.Parse(File.ReadAllText(Fixture()));
        var root=document.RootElement;
        foreach(var row in root.GetProperty("selection").EnumerateArray())
            rig.CheckEqual(T6WeaponReticlePresentation.SelectOverlay(row.GetProperty("lowResolution").GetBoolean(),
                row.GetProperty("low").GetUInt32(),row.GetProperty("normal").GetUInt32(),
                row.GetProperty("infrared").GetBoolean(),row.GetProperty("emp").GetBoolean(),
                row.GetProperty("empMaterial").GetUInt32()),row.GetProperty("result").GetUInt32(),
                "original007e2450 selected lowres/normal/IR EMP authored handle");
        foreach(var row in root.GetProperty("zoom").EnumerateArray())
        {
            bool active=T6WeaponReticlePresentation.Zoom(row.GetProperty("reticle").GetInt32()!=0 ||
                row.GetProperty("normal").GetUInt32()!=0,row.GetProperty("position").GetSingle(),
                row.GetProperty("fraction").GetSingle(),out float zoom);
            rig.Check(active==row.GetProperty("active").GetBoolean(),"original0043f390 zoom admission");
            Same(rig,zoom,row.GetProperty("result").GetSingle(),"zoom fraction");
        }
        foreach(var row in root.GetProperty("draw").EnumerateArray())
        {
            var plan=T6WeaponReticlePresentation.Draw(row.GetProperty("material").GetUInt32(),
                row.GetProperty("migration").GetBoolean(),row.GetProperty("width").GetSingle(),
                row.GetProperty("height").GetSingle(),row.GetProperty("dual").GetBoolean(),new(13,-7),
                new(1,1,1,row.GetProperty("alpha").GetSingle()),
                new(Vector2.One,new(640,480),Vector2.Zero,1),new(640,480),new(0,0,640,480),
                row.GetProperty("generic").GetBoolean());
            var expected=row.GetProperty("quads");
            rig.CheckEqual(plan.Quads.Count,expected.GetArrayLength(),"original0079cf40 quad count");
            for(int i=0;i<Math.Min(plan.Quads.Count,expected.GetArrayLength());++i)
            {
                var quad=plan.Quads[i];var bounds=expected[i].GetProperty("bounds");var uv=expected[i].GetProperty("uv");
                Same(rig,quad.Bounds.X,bounds[0].GetSingle(),"quad x");Same(rig,quad.Bounds.Y,bounds[1].GetSingle(),"quad y");
                Same(rig,quad.Bounds.Width,bounds[2].GetSingle(),"quad width");Same(rig,quad.Bounds.Height,bounds[3].GetSingle(),"quad height");
                Same(rig,quad.UV.X,uv[0].GetSingle(),"s0");Same(rig,quad.UV.Y,uv[1].GetSingle(),"t0");
                Same(rig,quad.UV.Z,uv[2].GetSingle(),"s1");Same(rig,quad.UV.W,uv[3].GetSingle(),"t1");
                rig.CheckEqual(quad.Material,expected[i].GetProperty("material").GetUInt32(),"authored border material");
            }
            rig.Check(plan.EnableGeneric==row.GetProperty("genericEnabled").GetBoolean(),"original generic ADS enable");
            rig.Check(plan.SceneScissor.HasValue==row.GetProperty("scissorEnabled").GetBoolean(),"original0079ce30 scene scissor admission");
            if(plan.SceneScissor is {} scissor)
            {
                var value=row.GetProperty("scissor");
                rig.Check(scissor.X==value[0].GetInt32() && scissor.Y==value[1].GetInt32() &&
                    scissor.Width==value[2].GetInt32() && scissor.Height==value[3].GetInt32(),"original scene scissor clip");
            }
            if(plan.GenericBounds is {} generic)
            {
                var value=row.GetProperty("genericParams");
                Same(rig,generic.X,value[0].GetSingle(),"generic x");Same(rig,generic.Y,value[1].GetSingle(),"generic y");
                Same(rig,generic.Width,value[2].GetSingle(),"generic width");Same(rig,generic.Height,value[3].GetSingle(),"generic height");
            }
        }
        rig.Check(T6WeaponReticlePresentation.LowResolution(false,480) && !T6WeaponReticlePresentation.LowResolution(false,481) &&
            !T6WeaponReticlePresentation.LowResolution(true,240),"original00657f00 lowres viewport and shoutcaster gate");
    }
}
