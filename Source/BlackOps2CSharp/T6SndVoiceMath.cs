using System.Buffers.Binary;

namespace T6.Game;

internal static class T6SndVoiceMath
{
    internal readonly record struct VolumeScales(float Sfx,float Music,float Voice,float Cinematic,float Master);
    // SND_GetBaseLevel0051d660. Caller owns actual faders, group/duck state and
    // game-state scales; no engine sound-level attenuation is substituted.
    internal static float BaseLevel(T6SndBank.Alias alias,float volumeSeed,float volumeStart,
        float groupScalar,float duck,float fade,float scriptFade,int category,VolumeScales scales)
    {
        if(alias.Parameters.Length!=44) throw new InvalidDataException("Sound volume requires the complete captured numeric alias tail.");
        ReadOnlySpan<byte> p=alias.Parameters.Span;
        ushort minimum=BinaryPrimitives.ReadUInt16LittleEndian(p.Slice(8,2));
        ushort maximum=BinaryPrimitives.ReadUInt16LittleEndian(p.Slice(10,2));
        float scale=BitConverter.UInt32BitsToSingle(0x37800080);
        float value=minimum*scale*(1f-volumeSeed)+maximum*scale*volumeSeed;
        value=value*volumeStart*groupScalar*duck;
        value=value*(fade*fade)*scriptFade;
        float? categoryScale=category switch{0 or 3=>scales.Sfx,1=>scales.Music,2=>scales.Voice,4=>scales.Cinematic,_=>null};
        if(categoryScale is float selected) value=(selected*selected)*value;
        value=(scales.Master*scales.Master)*value;
        if(value<BitConverter.UInt32BitsToSingle(0x37803e84)) value=0;
        float result=value-1f>=0 ? 1f : value;
        return -value>=0 ? 0f : result;
    }
    // Original SND_GetPitch0060c530. The pitch-shift flag is sticky voice state;
    // interpolation order, strict epsilon tests and float limits are source data.
    internal static float Pitch(T6SndBank.Alias alias,float pitchSeed,float timescale,
        float scriptPitch,float doppler,ref bool pitchShift)
    {
        if(alias.Parameters.Length!=44) throw new InvalidDataException("Sound pitch requires the complete captured numeric alias tail.");
        ReadOnlySpan<byte> p=alias.Parameters.Span;
        ushort minimum=BinaryPrimitives.ReadUInt16LittleEndian(p.Slice(12,2));
        ushort maximum=BinaryPrimitives.ReadUInt16LittleEndian(p.Slice(14,2));
        float scale=BitConverter.UInt32BitsToSingle(0x38000100);
        float value=minimum*scale*(1f-pitchSeed)+maximum*scale*pitchSeed;
        if((alias.Flags0&0x100)!=0) value=((timescale-1f)*.25f+1f)*value;
        value=scriptPitch*value;
        if((alias.Flags0&8)!=0) value=doppler+value;
        float difference=Math.Abs(value-1f),epsilon=BitConverter.UInt32BitsToSingle(0x37803e84);
        if(difference>epsilon) pitchShift=true;
        if(difference<epsilon) value=1f;
        float maximumPitch=BitConverter.UInt32BitsToSingle(0x3ff33333);
        float minimumPitch=BitConverter.UInt32BitsToSingle(0x3c23d70a);
        float output=value-maximumPitch>=0 ? maximumPitch : value;
        return minimumPitch-value>=0 ? minimumPitch : output;
    }
}
