using System.Buffers.Binary;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    [HudSuite("authored-sound-voice-math")]
    static void CheckAuthoredSoundVoiceMath(T6HudRig rig)
    {
        foreach(var f in new (ushort Min,ushort Max,float Seed,float Start,float Group,float Duck,float Fade,float Script,int Category,T6SndVoiceMath.VolumeScales Scales,uint Bits)[]{
            (65535,65535,0,1,1,1,1,1,0,new(1,1,1,1,1),0x3f800000),
            (16384,49152,.25f,.75f,.8f,.6f,.5f,.9f,0,new(1,1,1,1,1),0x3cf8d5f7),
            (65535,65535,0,1,1,1,1,1,0,new(.5f,.6f,.7f,.8f,.9f),0x3e4f5c28),
            (65535,65535,0,1,1,1,1,1,1,new(.5f,.6f,.7f,.8f,.9f),0x3e954c98),
            (65535,65535,0,1,1,1,1,1,2,new(.5f,.6f,.7f,.8f,.9f),0x3ecb3679),
            (65535,65535,0,1,1,1,1,1,3,new(.5f,.6f,.7f,.8f,.9f),0x3e4f5c28),
            (65535,65535,0,1,1,1,1,1,4,new(.5f,.6f,.7f,.8f,.9f),0x3f04b5dd),
            (65535,65535,0,1,1,1,1,1,5,new(.5f,.6f,.7f,.8f,.9f),0x3f4f5c28),
            (1,1,0,1,1,1,1,1,0,new(1,1,1,1,1),0),
            (2,2,0,1,1,1,1,1,0,new(1,1,1,1,1),0x38000080),
            (65535,65535,0,2,2,2,1,1,0,new(1,1,1,1,1),0x3f800000),
            (65535,65535,0,-1,1,1,1,1,0,new(1,1,1,1,1),0)})
        {
            byte[] numeric=new byte[44];
            BinaryPrimitives.WriteUInt16LittleEndian(numeric.AsSpan(8,2),f.Min);
            BinaryPrimitives.WriteUInt16LittleEndian(numeric.AsSpan(10,2),f.Max);
            var alias=new T6SndBank.Alias("volume",1,"","",1,"",0,0,0,0,0,0,0,numeric);
            float value=T6SndVoiceMath.BaseLevel(alias,f.Seed,f.Start,f.Group,f.Duck,f.Fade,f.Script,f.Category,f.Scales);
            rig.Check(BitConverter.SingleToUInt32Bits(value)==f.Bits,
                "unchanged0051d660 literal authored volume/fader/category/duck/master fixture");
        }
        foreach(var f in new (ushort Min,ushort Max,float Seed,uint Flags,float Time,float Script,float Doppler,bool Initial,uint Bits,bool Shift)[]{
            (32767,32767,0,0,1,1,0,false,0x3f800000,false),
            (16384,32767,.25f,0,1,1,0,false,0x3f2000c0,true),
            (32767,32767,.75f,0x100,.5f,1,0,false,0x3f600000,true),
            (16384,32767,.25f,8,1,.75f,.125f,false,0x3f180090,true),
            (65535,65535,.5f,0,1,1,0,false,0x3ff33333,true),
            (0,0,.5f,0,1,1,0,false,0x3c23d70a,true),
            (32767,32767,.5f,0,1,1.00001f,0,false,0x3f800000,false),
            (32767,32767,.5f,0,1,1,0,true,0x3f800000,true)})
        {
            byte[] numeric=new byte[44];
            BinaryPrimitives.WriteUInt16LittleEndian(numeric.AsSpan(12,2),f.Min);
            BinaryPrimitives.WriteUInt16LittleEndian(numeric.AsSpan(14,2),f.Max);
            var alias=new T6SndBank.Alias("pitch",1,"","",1,"",f.Flags,0,0,0,0,0,0,numeric);
            bool shift=f.Initial;
            float value=T6SndVoiceMath.Pitch(alias,f.Seed,f.Time,f.Script,f.Doppler,ref shift);
            rig.Check(BitConverter.SingleToUInt32Bits(value)==f.Bits && shift==f.Shift,
                "unchanged0060c530 literal float pitch and sticky shift fixture");
        }
        var malformed=new T6SndBank.Alias("bad",1,"","",1,"",0,0,0,0,0,0,0,ReadOnlyMemory<byte>.Empty);
        bool state=false,rejected=false;
        try{T6SndVoiceMath.Pitch(malformed,0,1,1,0,ref state);}catch(InvalidDataException){rejected=true;}
        rig.Check(rejected && !state,"incomplete numeric capture cannot invent authored pitch endpoints");
    }
}
