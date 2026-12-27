using System.Numerics;

namespace T6.Game;

internal static class GDObjHitTraceTests
{
    // Source-equation boundary vectors of DObjTraceline's six-plane narrow phase. These deliberately
    // distinguish a miss between posed parts from a hit on the surrounding entity capsule.
    [HudSuite("dobj-bounds")]
    static void BoneBounds(T6HudRig rig)
    {
        rig.CheckEqual(T6ServerGame.InheritedRootClassification(0, [0xff], [0xff], [64], Array.Empty<ushort>()),
            (ushort)0, "unparented body root with inherit priority handles the model/tag sentinels before array access");
        rig.CheckEqual(T6ServerGame.InheritedRootClassification(1, [0xff,1], [0xff,0], [2,1], new ushort[] {1,4}),
            (ushort)4, "attached model root inherits the body attachment bone classification");
        rig.CheckEqual(T6ServerGame.InheritedRootClassification(2, [0xff,0,1], [0xff,0,1], [2,2,1], new ushort[] {1,4,4,8}),
            (ushort)8, "nested model root inherits the flattened parent-model bone classification");
        // Collision triangle x=0, with barycentric coordinates y/z (one-sided +X normal).
        Vector4 plane = new(1,0,0,0), svec = new(0,1,0,0), tvec = new(0,0,1,0);
        rig.CheckEqual(T6ServerGame.ShieldCollisionTriangle(new(1,.25f,.25f),new(-1,.25f,.25f),plane,svec,tvec,out float meshFraction),true,"shield authored triangle confirms a front-face hit");
        rig.CheckEqual(meshFraction,.4375f,"shield triangle confirmation applies native entry epsilon");
        rig.CheckEqual(T6ServerGame.ShieldCollisionTriangle(new(-1,.25f,.25f),new(1,.25f,.25f),plane,svec,tvec,out _),false,"shield collision triangle rejects back-face crossing");
        rig.CheckEqual(T6ServerGame.ShieldCollisionTriangle(new(1,.75f,.75f),new(-1,.75f,.75f),plane,svec,tvec,out _),false,"bone box crossing outside authored triangle is rejected");
        rig.CheckEqual(T6ServerGame.ShieldCollisionTriangle(new(1,-.002f,.25f),new(-1,-.002f,.25f),plane,svec,tvec,out _),false,"shield barycentric lower tolerance rejects outside edge");
        rig.CheckEqual(T6ServerGame.ShieldCollisionTriangle(new(1,-.0005f,.25f),new(-1,-.0005f,.25f),plane,svec,tvec,out _),true,"shield barycentric retail tolerance accepts near edge");
        rig.CheckEqual(T6ServerGame.ShieldCollisionTriangle(new(1,.25f,.25f),new(-1,.25f,.25f),plane,svec,tvec,out _,.4f),false,"nearer world fraction rejects model collision behind it");
        rig.CheckEqual(T6ServerGame.ShieldCollisionTriangle(new(1,.25f,.25f),new(-1,.25f,.25f),plane,svec,tvec,out _,.4375f),false,"equal model collision fraction retains the earlier hit");
        Vector3 min=new(-2,-1,-3), max=new(2,1,3);
        bool Hit(Vector3 a,Vector3 b,float limit,out float f,out Vector3 n) =>
            T6ServerGame.TraceBoneBox(a,b,min,max,limit,out f,out n);
        rig.CheckEqual(Hit(new(-4,0,0),new(4,0,0),1,out float fraction,out Vector3 normal),true,"bone box entry from negative X");
        rig.CheckEqual(fraction,.25f,"negative X entry fraction");
        rig.CheckEqual(normal,-Vector3.UnitX,"negative X outward normal");
        rig.CheckEqual(Hit(new(4,0,0),new(-4,0,0),1,out fraction,out normal),true,"bone box entry from positive X");
        rig.CheckEqual(fraction,.25f,"positive X entry fraction");
        rig.CheckEqual(normal,Vector3.UnitX,"positive X outward normal");
        rig.CheckEqual(Hit(new(-4,1.01f,0),new(4,1.01f,0),1,out _,out _),false,"segment outside a part remains a miss");
        rig.CheckEqual(Hit(new(-4,0,3.01f),new(4,0,3.01f),1,out _,out _),false,"segment above a part remains a miss");
        rig.CheckEqual(Hit(new(-4,0,0),new(4,0,0),.2f,out _,out _),false,"nearer world hit occludes this bone");
        rig.CheckEqual(Hit(new(-4,0,0),new(4,0,0),.25f,out _,out _),false,"equal world fraction retains the earlier hit");
        rig.CheckEqual(Hit(new(-4,0,0),new(4,0,0),.3f,out fraction,out _),true,"bone before world replaces it");
        rig.CheckEqual(fraction,.25f,"world-clipped bone entry fraction");
        rig.CheckEqual(Hit(new(1,0,0),new(.5f,0,0),1,out fraction,out normal),true,"inside part moving toward centre is a zero-fraction hit");
        rig.CheckEqual(fraction,0f,"inside inward fraction");
        rig.CheckEqual(normal,Vector3.UnitX,"inside inward normal");
        rig.CheckEqual(Hit(new(.5f,0,0),new(1,0,0),1,out _,out _),false,"inside part moving away from centre is ignored");
        rig.CheckEqual(Hit(new(1,0,0),new(-4,0,0),1,out _,out _),false,"inside segment ending outside is ignored by the recovered branch");
    }
}
