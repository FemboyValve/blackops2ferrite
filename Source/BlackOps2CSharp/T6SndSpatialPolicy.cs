using System.Buffers.Binary;
using System.Numerics;

namespace T6.Game;

internal static class T6SndSpatialPolicy
{
    internal readonly record struct Speaker(uint Flag,float Angle);
    internal sealed record SpeakerConfig(uint Format,int Count,IReadOnlyList<Speaker> Speakers);
    internal readonly record struct Listener(Vector3 Origin,Vector3 Forward,bool Active);
    internal readonly record struct Lowest(float Priority,int Channel);
    static float F(uint bits)=>BitConverter.UInt32BitsToSingle(bits);
    // Preserve original scalar branch ordering including unordered float lanes.
    internal static float Clamp01(float value)
    {float upper=value-1>=0?1:value;return -value>=0?0:upper;}

    // Complete client005c0a30. Division is SSE float; interpolation is x87 under
    // CRT53-bit control, so its products/sum use double before the caller narrows.
    internal static float Curve(T6SndDriverCapture.Curve curve,float x)
    {
        if(curve.Points.Count!=8)throw new InvalidDataException("Source sound curve must retain all eight knots.");
        var p=curve.Points;
        if(p[0].X>=x)return p[0].Y;
        if(x>=p[7].X)return p[7].Y;
        int i=1;
        while(!(p[i].X>=x&&x>=p[i-1].X))if(++i==8)return 0;
        float fraction=(x-p[i-1].X)/(p[i].X-p[i-1].X);
        return (float)((1d-fraction)*p[i-1].Y+(double)p[i].Y*fraction);
    }
    internal static float Distance(T6SndDriverCapture.Curve near,T6SndDriverCapture.Curve far,float minimum,float maximum,float distance)
    {
        if(minimum>distance)return Curve(near,Clamp01(distance/minimum));
        return Curve(far,Clamp01((distance-minimum)/(maximum-minimum)));
    }

    static ReadOnlySpan<byte> Numeric(T6SndBank.Alias alias)
    {
        if(alias.Parameters.Length!=44)throw new InvalidDataException("Source alias numeric tail is incomplete.");
        return alias.Parameters.Span;
    }
    // Complete00603b20: threshold arithmetic is SSE; result interpolation x87.
    internal static float Priority(T6SndBank.Alias alias,float volume)
    {
        var p=Numeric(alias);float scale=F(0x3b808081),minimum=p[34]*scale,maximum=p[35]*scale;
        if(minimum>=volume)return p[38];
        if(volume>=maximum)return p[39];
        float fraction=maximum!=minimum?(volume-minimum)/(maximum-minimum):.5f;
        return (float)((1d-fraction)*p[38]+(double)p[39]*fraction);
    }
    // Complete00912f70 scalar semantics, first equal-priority lane wins.
    internal static Lowest LowestPriority(ReadOnlySpan<float> priorities,int start,int count)
    {
        if(start<0||count<0||start>priorities.Length-count)throw new ArgumentOutOfRangeException(nameof(count));
        float value=F(0x501502f9);int channel=-1;
        for(int i=start;i<start+count;++i)if(priorities[i]<value){value=priorities[i];channel=i;}
        return new(value,channel);
    }

    // g_snd.voice holds 0x44 lanes (SND_LimitVoice/SNDL_RemoveBank loop bound).
    internal const int VoiceCount=68;
    // DCONSTsnd_playing_priority_boost (3.0f in the retail data image): a playing
    // voice is only stolen by a request more than this far above it.
    internal const float PlayingPriorityBoost=3f;
    // SND_FindFreeVoice (t6mp 007c1130) lane split: aliases whose flags0 bits 15-16
    // are 1 use lanes 10..67, every other alias uses lanes 0..9.
    internal static (int Start,int Count) VoiceRange(uint flags0)=>(flags0&0x18000)==0x8000?(10,0x3a):(0,10);
    internal readonly record struct FreeVoice(int Index,bool Steal);
    // Complete SND_FindFreeVoice (007c1130) after its priority computation: the first
    // unused lane of the alias range; otherwise Snd_GetLowestPriority (007c1030) over
    // that range, stolen only when lowest + boost < priority (strict, so NaN refuses).
    // Index -1 means the request does not play and no lane is touched.
    internal static FreeVoice FindFreeVoice(uint flags0,float priority,ReadOnlySpan<bool> used,ReadOnlySpan<float> priorities)
    {
        if(used.Length<VoiceCount||priorities.Length<VoiceCount)throw new ArgumentException("Source voice table requires all 68 lanes.");
        var (start,count)=VoiceRange(flags0);
        for(int i=start;i<start+count;++i)if(!used[i])return new(i,false);
        var lowest=LowestPriority(priorities,start,count);
        return lowest.Priority+PlayingPriorityBoost<priority&&lowest.Channel>=0?new(lowest.Channel,true):new(-1,false);
    }
    // SND_UpdateVoice (007c3640) tail at 007c3b55..: the playing voice's globalPriority
    // is the alias priority at its current priority volume, halved
    // (DCONSThud_flash_period_offhand, 0.5f) while both the dry and the wet level are
    // below 1.52879e-05 (__real_37803e84) and the alias has no start delay.
    internal static float PlayingPriority(T6SndBank.Alias alias,float priorityVolume,float dryLevel,float wetLevel)
    {
        float priority=Priority(alias,priorityVolume),epsilon=F(0x37803e84);
        if(dryLevel<epsilon&&wetLevel<epsilon&&BinaryPrimitives.ReadUInt16LittleEndian(Numeric(alias)[2..])==0)
            priority*=.5f;
        return priority;
    }
    internal static int Nearest(IReadOnlyList<Listener> listeners,int activeListenerCount,Vector3 origin,out float distanceSquared)
    {
        if(listeners.Count!=4||activeListenerCount<0||activeListenerCount>4)
            throw new InvalidDataException("Source listener capture requires all four lanes and actual active count.");
        int index=-1;distanceSquared=float.MaxValue;
        if(activeListenerCount==1)
        {
            Vector3 delta=listeners[0].Origin-origin;
            distanceSquared=delta.Y*delta.Y+delta.X*delta.X+delta.Z*delta.Z;
            return 0;
        }
        for(int i=0;i<listeners.Count;++i)
        {
            if(!listeners[i].Active)continue;
            Vector3 delta=listeners[i].Origin-origin;
            float d=delta.Y*delta.Y+delta.X*delta.X+delta.Z*delta.Z;
            if(d<distanceSquared){distanceSquared=d;index=i;}
        }
        if(index<0)throw new InvalidOperationException("Spatial source voice requires a retained active listener.");
        return index;
    }
    // 00912e70 uses the actual curve-flat flags and distance scale; callers
    // supply both from the registered source sound-state owner.
    internal static float PriorityVolume(T6SndBank.Alias alias,IReadOnlyList<Listener> listeners,int activeListenerCount,
        Vector3 origin,ReadOnlySpan<bool> curveFlat,float distanceScale)
    {
        if((alias.Flags0&2)==0)return 0;
        var p=Numeric(alias);int volume=(int)(alias.Flags1>>2&63),reverb=(int)(alias.Flags1>>8&63);
        if(volume>=curveFlat.Length||reverb>=curveFlat.Length)throw new InvalidDataException("Source curve-flat flags are not captured.");
        Nearest(listeners,activeListenerCount,origin,out float distanceSquared);
        float radius=BinaryPrimitives.ReadUInt16LittleEndian(p[20..])*distanceScale;
        if(curveFlat[volume]||curveFlat[reverb])radius=BinaryPrimitives.ReadUInt16LittleEndian(p[16..])*distanceScale;
        return 1-Clamp01(MathF.Sqrt(distanceSquared)/radius);
    }

    // Complete authored mono/stereo output maps. Other output widths are source
    // mixer buses and use Spatial; no fake stereo downmix is substituted.
    internal static float[] AuthoredStereo(T6SndDriverCapture.Pan pan,int inputs)
    {
        if(inputs==1){float amplitude=Clamp01(pan.Back+pan.Front);return [pan.Left*amplitude,pan.Right*amplitude];}
        if(inputs==2){float amplitude=(pan.Back+pan.Front)*.5f;return [pan.Left*amplitude,0,0,pan.Right*amplitude];}
        throw new InvalidDataException("Source authored stereo map requires mono or stereo input.");
    }
    // Complete006a76b0, retained source row-major map for 2/6/8 outputs.
    internal static void FixupStereo(Span<float> map,int outputCount)
    {
        if(outputCount is not (2 or 6 or 8)||map.Length<2*outputCount)throw new ArgumentException("Source stereo pan requires two complete output rows.");
        map[outputCount+1]=map[1];map[outputCount]=0;map[1]=0;
        if(outputCount>5){map[outputCount+4]=map[4];map[4]=0;map[outputCount+5]=0;}
        if(outputCount==8){map[outputCount+7]=map[7];map[outputCount+6]=0;map[7]=0;}
    }
    static float Wrap(float value)
    {
        if(!float.IsFinite(value)||MathF.Abs(value)>100000)throw new InvalidDataException("Source speaker angle is not bounded finite data.");
        float tau=F(0x40c90fdb);while(value>=tau)value-=tau;while(value<0)value+=tau;return value;
    }
    static (float Left,float Right) Stereo(float angle,float boost)
    {
        float rear=Wrap(angle),quarter=F(0x3f490fdb),back=F(0x40afede0),volume;
        // The retail OR is retained, even though its ordered finite interval
        // makes the authored rear branch unreachable.
        if(rear>quarter||back>rear)volume=1;
        else{float a=rear-quarter,b=back-rear;volume=(a-b>=0?b:a)*F(0x3ed94cae)*F(0x3e99999a)+F(0x3e0f5c29);}
        float mapped=Wrap(angle+F(0x3fc90fdb));if(mapped>F(0x40490fdb))mapped=F(0x40c90fdb)-mapped;
        float phase=Clamp01(mapped*F(0x3ea2f983))*F(0x3fc90fdb);
        float left=Clamp01(MathF.Cos(phase)),right=Clamp01(MathF.Sin(phase));
        return (Clamp01(left*volume+boost),Clamp01(right*volume+boost));
    }
    static void Directional(IReadOnlyList<Speaker> speakers,float angle,float center,Span<float> levels)
    {
        int count=speakers.Count;
        if(count==1)
        {
            float a=Wrap(angle),quarter=F(0x3f490fdb),back=F(0x40afede0);
            if(a>quarter||back>a)levels[0]=1;
            else{float x=a-quarter,y=back-a;levels[0]=(x-y>=0?y:x)*F(0x3ed94cae)*F(0x3e99999a)+F(0x3e0f5c29);}
            return;
        }
        if(count==2){var pair=Stereo(angle,center);levels[0]=pair.Left;levels[1]=pair.Right;return;}
        int left=-1,right=-1;float target=Wrap(angle);
        for(int i=0;i<count;++i)
        {
            int j=(i+1)%count;float a=Wrap(speakers[i].Angle),b=Wrap(speakers[j].Angle);
            bool inside=b<=a?target>=a||target<=b:target>=a&&target<=b;
            if(inside){left=i;right=j;break;}
        }
        if(left<0)throw new InvalidDataException("Source speaker angle table has no enclosing segment.");
        float range=Wrap(speakers[right].Angle-speakers[left].Angle);
        float fraction=Clamp01(Wrap(angle-speakers[left].Angle)/range)*F(0x3fc90fdb);
        levels[left]=Clamp01(MathF.Cos(fraction));levels[right]=Clamp01(MathF.Sin(fraction));
    }
    // Complete005b3140 client signature includes a distinct LFE send argument
    // omitted by the server reading signature. Native source caller passes0.
    internal static float[] Spatial(SpeakerConfig config,Vector3 position,Vector3 forward,Vector3 listener,
        float center,float lfe,float omni)
    {
        if(config.Count<1||config.Count>8||config.Speakers.Count<1||config.Speakers.Count>7)
            throw new InvalidDataException("Source speaker configuration exceeds pan storage.");
        Span<float> levels=stackalloc float[8];levels.Clear();float dx=position.X-listener.X,dy=position.Y-listener.Y;
        float square=dy*dy+dx*dx,angle=0,near=1;
        if(square>F(0x37803e84))
        {
            angle=Wrap((float)Math.Atan2(dx,dy)-(float)Math.Atan2(forward.X,forward.Y));
            near=1-Clamp01(MathF.Sqrt(square)*.1f);
        }
        if(near!=1)Directional(config.Speakers,angle,center,levels);
        float uniform=(float)Math.Sqrt(1d/config.Count),sum=0;
        // SIMD-unrolled original accumulates 0,1,2,3 in index order, retaining
        // the source per-product float rounding rather than Vector dot/FMA.
        for(int i=0;i<config.Speakers.Count;++i){levels[i]=(1-near)*levels[i]+uniform*near;sum=levels[i]*levels[i]+sum;}
        float norm=Clamp01(MathF.Sqrt(sum));
        for(int i=0;i<config.Speakers.Count;++i)levels[i]=(1-omni)*levels[i]+norm*omni;
        float[] output=new float[config.Count];
        for(int i=0;i<output.Length;++i)
        {
            if((config.Format&(1u<<i))==0)continue;
            int speaker=-1;for(int j=0;j<config.Speakers.Count;++j)if(config.Speakers[j].Flag==(1u<<i)){speaker=j;break;}
            float value=speaker<0?0:levels[speaker];
            if(i==2&&center-value>=0)value=center;else if(i==3)value=lfe;
            output[i]=value;
        }
        return output;
    }
}
