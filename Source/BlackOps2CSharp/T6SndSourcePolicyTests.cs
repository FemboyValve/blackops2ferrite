using System.Numerics;
using System.Text.Json;
using T6.Content.Loader;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    static string SoundPolicyFixture()
    {
        for(string? path=AppContext.BaseDirectory;path!=null;path=Path.GetDirectoryName(path))
        {
            string file=Path.Combine(path,"Tests","LaneHOracle","Data","sound_spatial_client.json");
            if(File.Exists(file))return file;
        }
        throw new FileNotFoundException("Original source sound transactions are not available.");
    }
    static T6SndDriverCapture.Curve SoundCurve(JsonElement input)=>new("fixture",1,
        Array.AsReadOnly(input.EnumerateArray().Select(p=>new Vector2(p[0].GetSingle(),p[1].GetSingle())).ToArray()));
    static Vector3 SoundVector(JsonElement input)=>new(input[0].GetSingle(),input[1].GetSingle(),input[2].GetSingle());
    static T6SndBank.Alias SoundAlias(byte[] parameters,uint flags=0,uint id=1)=>new("fixture",id,"","",id,"",flags,0,0,0,0,0,0,parameters);

    [HudSuite("authored-sound-driver-capture")]
    static void CheckSoundDriverCapture(T6HudRig rig)
    {
        var memory=new XMemory();memory.Map(0x1000,0x8000,"source driver fixture");
        memory.W32(0x1000,0x8000);System.Text.Encoding.Latin1.GetBytes("driver\0").CopyTo(memory.Span(0x8000,7));
        foreach(var row in new (int Count,int Pointer,uint Table,int Size)[]{(4,8,0x2000,80),(12,16,0x2100,100),(20,24,0x2200,60),
            (28,32,0x2300,36),(36,40,0x2400,36),(44,48,0x2500,240),(52,56,0x2700,60),(60,64,0x2800,100)})
        {memory.W32(0x1000+(uint)row.Count,1);memory.W32(0x1000+(uint)row.Pointer,row.Table);memory.Span(row.Table,row.Size).Clear();}
        memory.W32(0x2000+68,uint.MaxValue);System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(memory.Span(0x2000+78,2),32768);
        memory.W32(0x2400,0x11223344);memory.W32(0x2400+4,0x55667788);
        memory.W32(0x2100+36,BitConverter.SingleToUInt32Bits(.25f));memory.W32(0x2100+40,BitConverter.SingleToUInt32Bits(.75f));
        memory.W32(0x2500+36,0xabcdef01);
        var captured=T6SndDriverCapture.Capture(memory,0x1000);
        memory.Span(0x2000,0x700).Fill(0xa5);memory.Unmap(0x1000);
        rig.Check(captured.Name=="driver"&&captured.Groups[0].Mp==32768&&captured.Groups[0].ParentIndex==uint.MaxValue&&
            captured.Curves[0].Points[0]==new Vector2(.25f,.75f)&&captured.Contexts[0].Type==0x11223344&&captured.Contexts[0].Values[0]==0x55667788,
            "source complete driver groups/curves/numeric contexts survive provider mutation and zone retirement");
        rig.Check(System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(captured.Masters[0].Numeric.Span)==0xabcdef01,
            "source master DSP numeric tail remains immutable after zone retirement");
        bool rejected=false;
        var bad=new XMemory();bad.Map(0x1000,0x1000,"bad driver");bad.W32(0x1004,2);bad.W32(0x1008,0x1100);
        try{T6SndDriverCapture.Capture(bad,0x1000,new(Rows:1));}catch(InvalidDataException){rejected=true;}
        rig.Check(rejected,"excessive source audio driver table rejects before publication");
        foreach(var asset in rig.Game.Database.AssetsOfType(XAssetType.SndDriverGlobals))
        {
            var actual=T6SndDriverCapture.Capture(rig.Game.Database.Memory,asset.Header);
            rig.Check(actual.Name.Length!=0&&actual.Groups.Count>0&&actual.Curves.Count>0&&actual.Pans.Count>0,
                "actual registered source audio driver captures curves/pans/groups and DSP rows");
            Console.WriteLine($"SOUND_DRIVER_CAPTURE {actual.Name} groups={actual.Groups.Count} curves={actual.Curves.Count} pans={actual.Pans.Count} masters={actual.Masters.Count} futz={actual.Futzes.Count} contexts={actual.Contexts.Count}");
        }
    }

    [HudSuite("authored-sound-spatial-policy")]
    static void CheckSoundSpatialPolicy(T6HudRig rig)
    {
        using var document=JsonDocument.Parse(File.ReadAllText(SoundPolicyFixture()));var root=document.RootElement;
        void Exact(float actual,JsonElement expected,string name)=>rig.Check(BitConverter.SingleToUInt32Bits(actual)==expected.GetUInt32(),name);
        foreach(var row in root.GetProperty("Curves").EnumerateArray())
            Exact(T6SndSpatialPolicy.Curve(SoundCurve(row.GetProperty("Points")),row.GetProperty("X").GetSingle()),row.GetProperty("Output"),"complete original client curve x87 interpolation");
        foreach(var row in root.GetProperty("Distances").EnumerateArray())
            Exact(T6SndSpatialPolicy.Distance(SoundCurve(row.GetProperty("Near")),SoundCurve(row.GetProperty("Far")),
                row.GetProperty("Minimum").GetSingle(),row.GetProperty("Maximum").GetSingle(),row.GetProperty("Distance").GetSingle()),row.GetProperty("Output"),"complete original client near/far distance curve");
        foreach(var row in root.GetProperty("Priorities").EnumerateArray())
        {
            byte[] p=new byte[44];p[34]=row.GetProperty("Thresholds")[0].GetByte();p[35]=row.GetProperty("Thresholds")[1].GetByte();
            p[38]=row.GetProperty("Priorities")[0].GetByte();p[39]=row.GetProperty("Priorities")[1].GetByte();
            Exact(T6SndSpatialPolicy.Priority(SoundAlias(p),row.GetProperty("Volume").GetSingle()),row.GetProperty("Output"),"complete original client source priority");
        }
        foreach(var row in root.GetProperty("Lowest").EnumerateArray())
        {
            int start=row.GetProperty("Start").GetInt32();float[] input=new float[68];
            float[] values=row.GetProperty("Priorities").EnumerateArray().Select(v=>BitConverter.UInt32BitsToSingle(v.GetUInt32())).ToArray();values.CopyTo(input,start);
            var result=T6SndSpatialPolicy.LowestPriority(input,start,values.Length);
            Exact(result.Priority,row.GetProperty("Output"),"complete original stable source priority scan");
            rig.Check(unchecked((uint)result.Channel)==row.GetProperty("Channel").GetUInt32(),"original lowest source channel including unordered input");
        }
        foreach(var row in root.GetProperty("Authored").EnumerateArray())
        {
            var p=new T6SndDriverCapture.Pan("fixture",1,row.GetProperty("Front").GetSingle(),row.GetProperty("Back").GetSingle(),0,0,row.GetProperty("Left").GetSingle(),row.GetProperty("Right").GetSingle());
            float[] actual=T6SndSpatialPolicy.AuthoredStereo(p,row.GetProperty("Channels").GetInt32());int i=0;
            foreach(var expected in row.GetProperty("Output").EnumerateArray())Exact(actual[i++],expected,"complete original source authored stereo map");
        }
        var configs=root.GetProperty("Configs").EnumerateArray().Select(c=>new T6SndSpatialPolicy.SpeakerConfig(c.GetProperty("Format").GetUInt32(),c.GetProperty("Count").GetInt32(),
            Array.AsReadOnly(c.GetProperty("Speakers").EnumerateArray().Select(s=>new T6SndSpatialPolicy.Speaker(s.GetProperty("Flag").GetUInt32(),s.GetProperty("Angle").GetSingle())).ToArray()))).ToArray();
        foreach(var row in root.GetProperty("Spatial").EnumerateArray())
        {
            float[] actual=T6SndSpatialPolicy.Spatial(configs[row.GetProperty("Config").GetInt32()],SoundVector(row.GetProperty("Position")),
                SoundVector(row.GetProperty("Forward")),SoundVector(row.GetProperty("Listener")),row.GetProperty("Center").GetSingle(),row.GetProperty("Lfe").GetSingle(),row.GetProperty("Omni").GetSingle());
            int i=0;
            foreach(var expected in row.GetProperty("Output").EnumerateArray())
            {
                float want=BitConverter.UInt32BitsToSingle(expected.GetUInt32());float value=actual[i++];
                // Complete CRT sin/cos/atan2 outputs may differ by bounded ULPs
                // on .NET's math library; scalar non-trig kernels stay bit exact.
                uint a=BitConverter.SingleToUInt32Bits(value),b=expected.GetUInt32();long ulps=Math.Abs((long)a-b);
                rig.Check(float.IsFinite(value)&&(ulps<=4||MathF.Abs(value-want)<=0.0000001f),
                    $"original full spatial source pan {row.GetProperty("Config")} {row.GetProperty("Name")} channel{i-1}: {value:R} vs {want:R}");
            }
        }
        foreach(var row in root.GetProperty("Fixup").EnumerateArray())
        {
            int count=row.GetProperty("Count").GetInt32();float[] map=Enumerable.Range(1,count*2).Select(i=>(float)i).ToArray();
            T6SndSpatialPolicy.FixupStereo(map,count);int i=0;
            foreach(var expected in row.GetProperty("Output").EnumerateArray())Exact(map[i++],expected,"complete original stereo fixup all output widths");
        }
        foreach(var row in root.GetProperty("Faders").EnumerateArray())
        {
            var fader=new T6SndVoiceState.Fader(row.GetProperty("Value").GetSingle(),row.GetProperty("Goal").GetSingle(),row.GetProperty("Rate").GetSingle());
            fader.Update(row.GetProperty("Seconds").GetSingle());Exact(fader.Value,row.GetProperty("Output"),"complete original source fader update");
        }
        foreach(var row in root.GetProperty("ListenerPriority").EnumerateArray())
        {
            var positions=row.GetProperty("Positions");var active=row.GetProperty("Active");
            var listeners=Enumerable.Range(0,4).Select(i=>new T6SndSpatialPolicy.Listener(SoundVector(positions[i]),Vector3.UnitX,active[i].GetBoolean())).ToArray();
            Vector3 origin=SoundVector(row.GetProperty("Origin"));int count=row.GetProperty("Count").GetInt32();
            int nearest=T6SndSpatialPolicy.Nearest(listeners,count,origin,out float distance);
            rig.Check(unchecked((uint)nearest)==row.GetProperty("Nearest").GetUInt32(),"original listener selection preserves first equal and one-listener fastpath quirks");
            Exact(distance,row.GetProperty("Distance"),"original listener distance source float ordering");
            byte[] p=new byte[44];System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(p.AsSpan(16),10);
            System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(p.AsSpan(20),100);
            var alias=SoundAlias(p,row.GetProperty("Flags").GetUInt32()) with {Flags1=(1u<<2)|(2u<<8)};
            bool[] flat=new bool[64];flat[1]=row.GetProperty("Flat").GetBoolean();
            Exact(T6SndSpatialPolicy.PriorityVolume(alias,listeners,count,origin,flat,2),row.GetProperty("Volume"),"complete original client priority volume uses actual listener and curve-flat lanes");
        }
    }

    sealed class SoundOfflinePlayback : T6SndVoiceState.IPlayback
    {
        internal readonly Dictionary<ulong,(bool Active,ulong Frames,bool Paused)> Voices=[];
        internal bool Available=true,RejectStop;ulong next;
        public bool Start(T6SndVoiceState.Prepared request,out ulong voice)
        {voice=0;if(!Available)return false;voice=++next;Voices.Add(voice,(true,0,request.Paused||request.StartPaused));return true;}
        public bool Stop(ulong voice){if(RejectStop)return false;Voices.Remove(voice);return true;}
        public bool Pause(ulong voice,bool paused)
        {if(!Voices.TryGetValue(voice,out var state))return false;Voices[voice]=(state.Active,state.Frames,paused);return true;}
        public bool Progress(ulong voice,out bool active,out ulong frames)
        {bool found=Voices.TryGetValue(voice,out var state);active=state.Active;frames=state.Frames;return found;}
    }
    [HudSuite("authored-sound-voice-lifetime")]
    static void CheckSoundVoiceLifetime(T6HudRig rig)
    {
        T6SndVoiceState.Prepared Request(uint flags,int id,float priority=10,int frame=1,uint entity=1)
        {
            var unity=new T6SndVoiceState.Fader(1,1,0);
            return new(SoundAlias(new byte[44],flags,(uint)id),entity,default,100,frame,1,id,priority,0,false,false,0,0,1,0,unity,unity,unity,new(0,0,0));
        }
        using var document=JsonDocument.Parse(File.ReadAllText(SoundPolicyFixture()));
        foreach(var row in document.RootElement.GetProperty("FindVoice").EnumerateArray())
        {
            var backend=new SoundOfflinePlayback();var owner=new T6SndVoiceState(backend);uint flags=row.GetProperty("Flags").GetUInt32();
            foreach(var slot in row.GetProperty("Occupied").EnumerateArray())
            {
                int channel=slot.GetInt32();var admitted=owner.Start(Request(flags,channel+1),31);
                rig.Check(admitted.Status==T6SndVoiceState.Status.Completed&&admitted.Handle.Channel==channel,"source channel fill retains original lane order");
            }
            int actual=owner.FindVoice(SoundAlias(new byte[44],flags),row.GetProperty("Priority").GetSingle());
            rig.Check(unchecked((uint)actual)==row.GetProperty("Output").GetUInt32(),"complete original 10/58-lane free/deny admission");
            rig.Check(owner.Retire()==T6SndVoiceState.Status.Completed&&backend.Voices.Count==0,"every source lane releases explicit offline owned voice");
        }
        foreach(var row in document.RootElement.GetProperty("LimitGuards").EnumerateArray())
        {
            var backend=new SoundOfflinePlayback();var owner=new T6SndVoiceState(backend);
            if(row.GetProperty("Occupied").GetBoolean())owner.Start(Request(0,123,10,1,7),31);
            byte[] parameters=new byte[44];bool entityOnly=row.GetProperty("EntityOnly").GetBoolean();
            parameters[entityOnly?42:41]=(byte)row.GetProperty("Maximum").GetInt32();
            uint flags=(uint)row.GetProperty("Type").GetInt32()<<(entityOnly?27:25);
            var request=Request(flags,123,row.GetProperty("Incoming").GetSingle(),row.GetProperty("CurrentFrame").GetInt32(),7)
                with {Alias=SoundAlias(parameters,flags,123)};
            var result=owner.Start(request,31);
            rig.Check((result.Status==T6SndVoiceState.Status.Completed)==row.GetProperty("Accepted").GetBoolean(),
                $"complete original limit guard {row.GetProperty("Name")} includes unmodified original GetPlayingInfo");
            owner.Retire();
        }
        foreach(int type in new[]{1,2,3})
        {
            var backend=new SoundOfflinePlayback();var owner=new T6SndVoiceState(backend);
            var old=owner.Start(Request(0,123),31);
            byte[] parameters=new byte[44];parameters[41]=1;uint flags=(uint)type<<25;
            var replacementRequest=Request(flags,123,14,2) with {Alias=SoundAlias(parameters,flags,123)};
            var result=owner.Start(replacementRequest,31);
            rig.Check(result.Status==(type==2?T6SndVoiceState.Status.Rejected:T6SndVoiceState.Status.Completed),
                "original limit enum: one stops oldest, two rejects, three stops lower priority above strict boost");
            rig.Check(owner.Stop(old.Handle)==(type==2?T6SndVoiceState.Status.Completed:T6SndVoiceState.Status.Stale),
                "source limit replacement retains qualified cleanup and invalidates previous lane capability");
            owner.Retire();
        }
        var live=new SoundOfflinePlayback();var pool=new T6SndVoiceState(live);
        var handles=new List<T6SndVoiceState.Handle>();
        for(int i=0;i<68;++i)handles.Add(pool.Start(Request(i<10?0u:0x8000u,i+1),31).Handle);
        rig.Check(pool.Count==68&&live.Voices.Count==68,"source full 68-channel game owner independent of engine Source32 slots");
        var replacement=pool.Start(Request(0x8000,100,14),31);
        rig.Check(replacement.Status==T6SndVoiceState.Status.Completed&&replacement.Handle.Channel==10&&pool.Count==68,"strict source priority boost replaces earliest equal-priority lane");
        rig.Check(pool.Stop(handles[10])==T6SndVoiceState.Status.Stale,"reused source lane rejects prior voice incarnation");
        var foreign=new T6SndVoiceState(new SoundOfflinePlayback());
        rig.Check(foreign.Stop(replacement.Handle)==T6SndVoiceState.Status.Foreign,"foreign source sound world cannot stop another voice");
        rig.Check(pool.SetPause(replacement.Handle,true,0)==T6SndVoiceState.Status.Completed&&pool.SetPause(replacement.Handle,false,100)==T6SndVoiceState.Status.Completed,"source pause goes through explicit playback capability");
        live.RejectStop=true;
        rig.Check(pool.Retire()==T6SndVoiceState.Status.CleanupPending&&pool.Count==68,"failed source retirement retains every voice for retry");
        rig.Check(pool.Start(Request(0,200),31).Status==T6SndVoiceState.Status.Retired,"retiring sound world fences new source admission");
        live.RejectStop=false;
        rig.Check(pool.Retire()==T6SndVoiceState.Status.Completed&&pool.Count==0&&live.Voices.Count==0,"retirement retry releases all independent voice owners");
        rig.Check(pool.Stop(replacement.Handle)==T6SndVoiceState.Status.Retired,"retired source owner cannot reuse old handles");
        var unavailable=new T6SndVoiceState(new SoundOfflinePlayback{Available=false});
        rig.Check(unavailable.Start(Request(0,300),31).Status==T6SndVoiceState.Status.Unavailable&&unavailable.Count==0,"device-unavailable boundary cannot claim silent accepted source voice");
        var completionBackend=new SoundOfflinePlayback();var completion=new T6SndVoiceState(completionBackend);
        var ending=completion.Start(Request(0,301),31);completionBackend.Voices[1]=(false,256,false);
        rig.Check(completion.Update(ending.Handle,110,0,.01f,out ulong frames)==T6SndVoiceState.Status.Completed&&frames==256&&completion.Count==0&&completionBackend.Voices.Count==0,
            "natural source output-frame completion releases native capability and source lane");
    }

    [HudSuite("authored-sound-selected-census")]
    static void CheckSoundSelectedCensus(T6HudRig rig)
    {
        var census=T6SndWeaponCensus.Capture(rig.Game.Database);
        rig.Check(census.Weapons>0&&census.References.Count>0&&census.Variants.Count>0,"actual loaded weapon/unique-attachment/FX secondary alias closure is captured");
        int pcm=0,flac=0,unsupported=0;
        foreach(var payload in census.Variants.SelectMany(v=>v.Payloads).Distinct())
        {
            rig.Check(payload.EncodedMd5.Length==32&&payload.Bytes>0&&payload.Rate!=0&&payload.Channels!=0,"actual selected sound payload has owned checksum and complete source metadata");
            if(payload.Codec==T6SndBank.Codec.Pcm16)++pcm;else if(payload.Codec==T6SndBank.Codec.Flac16)++flac;else ++unsupported;
        }
        Console.WriteLine($"SOUND_SELECTED_CENSUS weapons={census.Weapons} references={census.References.Count} variants={census.Variants.Count} pcm={pcm} flac={flac} unsupported={unsupported} missingAliases={census.MissingAliases.Count} missingPayloads={census.MissingPayloads.Count} unavailableBanks={census.UnavailableBanks.Count}");
        foreach(string issue in census.MissingAliases)Console.WriteLine("SOUND_SELECTED_MISSING_ALIAS "+issue);
        foreach(string issue in census.MissingPayloads)Console.WriteLine("SOUND_SELECTED_MISSING_PAYLOAD "+issue);
        foreach(string issue in census.UnavailableBanks)Console.WriteLine("SOUND_SELECTED_UNAVAILABLE_BANK "+issue);
        if(Environment.GetEnvironmentVariable("T6_SOUND_SELECTED_CENSUS") is {Length:>0} output)
        {string full=Path.GetFullPath(output);Directory.CreateDirectory(Path.GetDirectoryName(full)!);File.WriteAllText(full,JsonSerializer.Serialize(census,new JsonSerializerOptions{WriteIndented=true}));}
        // Missing content is reported in the artifact; census ownership evidence
        // does not assert that unavailable audio is audible or silently resolved.
    }
}
