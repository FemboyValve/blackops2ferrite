using System.Buffers.Binary;
using System.Numerics;

namespace T6.Game;

// Source channel/lifetime policy. The playback capability must implement the
// authored source processing contract; a dry-only neutral voice is insufficient.
internal sealed class T6SndVoiceState
{
    internal enum Status { Completed,Rejected,Unavailable,Foreign,Stale,Retired,CleanupPending }
    internal readonly record struct Handle(long Owner,long Incarnation,int Channel,int PlaybackId);
    internal readonly record struct Result(Status Status,Handle Handle=default);
    internal sealed record Prepared(T6SndBank.Alias Alias,uint Entity,Vector3 Origin,
        int Time,int Frame,int LoopTime,int PlaybackId,float Priority,int Delay,
        bool Paused,bool StartPaused,float VolumeSeed,float PitchSeed,float GroupScalar,
        int Category,Fader Fade,Fader ScriptFade,Fader ScriptPitch,Fader Doppler);
    internal struct Fader(float value,float goal,float rate)
    {
        internal float Value=value,Goal=goal,Rate=rate;
        // Complete client0048e470; zero/negative rate snaps to goal.
        internal void Update(float seconds)
        {
            float delta=Goal-Value,direction=delta>=0?1:-1;
            float change=Rate*seconds,maximum=MathF.Abs(delta);
            if(maximum-change<0)change=maximum;
            float next=change*direction+Value;Value=-Rate>=0?Goal:next;
        }
    }
    internal interface IPlayback
    {
        // Admission includes real sample, source buses/filters, wet/reverb and
        // pitch processing. Unavailable never means accepted silent fallback.
        bool Start(Prepared request,out ulong voice);
        bool Stop(ulong voice);
        bool Pause(ulong voice,bool paused);
        bool Progress(ulong voice,out bool active,out ulong renderedFrames);
    }
    sealed class Voice(Prepared request,ulong native,long incarnation)
    {
        internal readonly Prepared Request=request;
        internal readonly ulong Native=native;
        internal readonly long Incarnation=incarnation;
        internal float Priority=request.Priority;
        internal int StartTime=unchecked(request.Time+request.Delay),Delay=request.Delay,LoopTime=request.LoopTime;
        internal bool Paused=request.Paused,StartPaused=request.StartPaused,Cleanup;
        internal ulong RenderedFrames;
        internal Fader Fade=request.Fade,ScriptFade=request.ScriptFade,ScriptPitch=request.ScriptPitch,Doppler=request.Doppler;
    }
    static long nextOwner;
    readonly long owner=Interlocked.Increment(ref nextOwner);
    readonly IPlayback playback;
    readonly Voice?[] voices=new Voice[68];
    long nextIncarnation;
    bool retiring,retired;
    internal int Count=>voices.Count(x=>x!=null);
    internal T6SndVoiceState(IPlayback playback)=>this.playback=playback??throw new ArgumentNullException(nameof(playback));

    static ReadOnlySpan<byte> Numeric(T6SndBank.Alias alias)
    {
        if(alias.Parameters.Length!=44)throw new InvalidDataException("Source sound admission needs complete authored parameters.");
        return alias.Parameters.Span;
    }
    // Complete0040a0b0 selection, including strict priority boost and first slot.
    internal int FindVoice(T6SndBank.Alias alias,float priority)
    {
        Span<bool> used=stackalloc bool[68];Span<float> values=stackalloc float[68];
        for(int i=0;i<voices.Length;++i){used[i]=voices[i]!=null;values[i]=voices[i]?.Priority??0;}
        return T6SndSpatialPolicy.FindFreeVoice(alias.Flags0,priority,used,values).Index;
    }
    Status StopIndex(int index)
    {
        var voice=voices[index];if(voice==null)return Status.Stale;
        voice.Cleanup=true;
        if(!playback.Stop(voice.Native))return Status.CleanupPending;
        voices[index]=null;return Status.Completed;
    }
    // Source GetPlayingInfo/SND_Limit ordering. A same-entity request in the
    // current source frame rejects even before the authored count check.
    Status Limit(T6SndBank.Alias alias,uint entity,int frame,float priority,int type,int maximum,bool entityOnly)
    {
        if(type==0)return Status.Completed;
        int count=0,oldest=-1,oldestTime=int.MaxValue,lowest=-1;float lowestPriority=1000000;
        for(int i=0;i<voices.Length;++i)
        {
            var v=voices[i];if(v==null||v.Request.Alias.Id!=alias.Id||entityOnly&&v.Request.Entity!=entity)continue;
            if(entityOnly&&v.Request.Frame==frame)return Status.Rejected;
            ++count;
            if(v.StartTime<oldestTime){oldestTime=v.StartTime;oldest=i;}
            if(v.Priority<lowestPriority){lowestPriority=v.Priority;lowest=i;}
        }
        if(count<maximum)return Status.Completed;
        if(type==2)return Status.Rejected;
        if(type==1)return oldest>=0?StopIndex(oldest):Status.Completed;
        if(type==3)return lowest>=0&&priority>lowestPriority+3?StopIndex(lowest):Status.Rejected;
        throw new InvalidDataException("Source alias has invalid limit policy.");
    }
    internal Result Start(Prepared request,int announcerGroup)
    {
        if(retiring||retired)return new(Status.Retired);
        var p=Numeric(request.Alias);
        if(request.Alias.Id==0||request.PlaybackId<=0)throw new InvalidDataException("Source audio requires an authored alias identity and actual playback counter.");
        Status result=Limit(request.Alias,request.Entity,request.Frame,request.Priority,
            (int)(request.Alias.Flags0>>25&3),p[41],false);
        if(result!=Status.Completed)return new(result);
        result=Limit(request.Alias,request.Entity,request.Frame,request.Priority,
            (int)(request.Alias.Flags0>>27&3),p[42],true);
        if(result!=Status.Completed)return new(result);
        if((request.Alias.Flags0&0x200)!=0)
            for(int i=0;i<voices.Length;++i)
                if(voices[i] is { } v&&v.Request.Entity==request.Entity&&(v.Request.Alias.Flags0&0x200)!=0)
                {result=StopIndex(i);if(result!=Status.Completed)return new(result);}
        if((int)(request.Alias.Flags0>>17&31)==announcerGroup&&voices.Any(v=>v!=null&&(int)(v.Request.Alias.Flags0>>17&31)==announcerGroup))
            return new(Status.Rejected);
        int index=FindVoice(request.Alias,request.Priority);if(index<0)return new(Status.Rejected);
        if(voices[index]!=null){result=StopIndex(index);if(result!=Status.Completed)return new(result);}
        // Native admission failure leaves the source lane genuinely unoccupied.
        // Source random/probability consumption occurs before this boundary.
        if(!playback.Start(request,out ulong native))return new(Status.Unavailable);
        if(native==0)throw new InvalidOperationException("Playback accepted no owned voice capability.");
        long incarnation=checked(++nextIncarnation);voices[index]=new(request,native,incarnation);
        return new(Status.Completed,new(owner,incarnation,index,request.PlaybackId));
    }
    Status Resolve(Handle handle,out Voice? voice)
    {
        voice=null;if(handle.Owner!=owner)return Status.Foreign;
        if(retired)return Status.Retired;
        if(handle.Channel<0||handle.Channel>=voices.Length)return Status.Stale;
        var value=voices[handle.Channel];
        if(value==null||value.Incarnation!=handle.Incarnation||value.Request.PlaybackId!=handle.PlaybackId)return Status.Stale;
        voice=value;return Status.Completed;
    }
    internal Status Stop(Handle handle)
    {Status status=Resolve(handle,out _);return status==Status.Completed?StopIndex(handle.Channel):status;}
    internal Status SetPause(Handle handle,bool paused,int pauseDuration)
    {
        Status status=Resolve(handle,out var voice);if(status!=Status.Completed)return status;
        if(voice!.Cleanup)return Status.CleanupPending;
        if(voice.Paused==paused)return Status.Completed;
        if(!playback.Pause(voice.Native,paused))return Status.Unavailable;
        if(!paused)voice.StartTime=unchecked(voice.StartTime+pauseDuration);
        voice.Paused=paused;return Status.Completed;
    }
    internal Status Update(Handle handle,int time,int pauseTime,float seconds,out ulong renderedFrames)
    {
        renderedFrames=0;Status status=Resolve(handle,out var voice);if(status!=Status.Completed)return status;
        if(voice!.Cleanup)return Status.CleanupPending;
        if(!playback.Progress(voice.Native,out bool active,out ulong frames))return Status.Unavailable;
        voice.RenderedFrames=frames;renderedFrames=frames;
        if(!active)return StopIndex(handle.Channel);
        if(voice.Delay!=0&&pauseTime==0)voice.Delay=Math.Max(unchecked(voice.StartTime-time),0);
        if(seconds>0&&voice.Delay<1)
        {
            voice.Fade.Update(seconds);
            float epsilon=BitConverter.UInt32BitsToSingle(0x37803e84);
            if(voice.Fade.Value<epsilon&&voice.Fade.Goal<epsilon)return StopIndex(handle.Channel);
        }
        // Source script fades are updated independently of the admission fade.
        voice.ScriptFade.Update(seconds);voice.ScriptPitch.Update(seconds);
        return Status.Completed;
    }
    internal Status RefreshLoop(Handle handle,int loopTime,float priority)
    {
        Status status=Resolve(handle,out var voice);if(status!=Status.Completed)return status;
        if((voice!.Request.Alias.Flags0&1)==0)throw new InvalidOperationException("Only source looping aliases have loop admission time.");
        voice.LoopTime=loopTime;voice.Priority=priority;return Status.Completed;
    }
    // Actual loop-expiry predicates must come from SND_ContinueLoopingSound /
    // SND_UpdateVoicesPosition; this class never guesses an expiry timeout.
    internal Status Retire()
    {
        if(retired)return Status.Completed;retiring=true;Status result=Status.Completed;
        for(int i=0;i<voices.Length;++i)if(voices[i]!=null&&StopIndex(i)!=Status.Completed)result=Status.CleanupPending;
        if(result==Status.Completed)retired=true;
        return result;
    }
}
