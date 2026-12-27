using System.Reflection;
using System.Security.Cryptography;
using T6.Content.Loader;

namespace T6.Game;

// Read-only selected-content inventory. A census lists all matching source bank
// candidates; it does not invent the running SND bank-precedence cache.
internal static class T6SndWeaponCensus
{
    internal sealed record Reference(string Weapon,string Field,string Alias);
    internal sealed record Payload(string Bank,string Lane,uint AssetId,int Channels,uint Rate,uint Frames,
        byte Looping,byte Format,T6SndBank.Codec Codec,string EncodedMd5,long Bytes);
    internal sealed record Variant(string Bank,string List,string Name,uint AssetId,uint Flags0,uint Flags1,
        uint Duck,uint Futz,string Secondary,IReadOnlyList<Payload> Payloads);
    internal sealed record Census(IReadOnlyList<Reference> References,IReadOnlyList<Variant> Variants,
        IReadOnlyList<string> MissingAliases,IReadOnlyList<string> UnavailableBanks,
        IReadOnlyList<string> MissingPayloads,int Weapons);

    internal static Census Capture(XAssetDatabase database)
    {
        var memory=database.Memory;
        var references=new List<Reference>();var roots=new HashSet<uint>();int weaponCount=0;
        string Text(uint pointer)=>pointer==0?"":memory.CString(pointer);
        void Add(string weapon,string field,string alias){if(alias.Length!=0)references.Add(new(weapon,field,alias));}
        // Loader-owned XString fields, not numeric fields inferred by scanning
        // words that happen to resemble pointers.
        var fields=typeof(L.WeaponDef).GetFields(BindingFlags.Public|BindingFlags.Static)
            .Where(f=>f.FieldType==typeof(int)&&f.Name.Contains("Sound",StringComparison.Ordinal)&&
                f.Name is not ("bounceSound" or "notetrackSoundMapKeys" or "notetrackSoundMapValues")).ToArray();
        var effects=typeof(L.WeaponDef).GetFields(BindingFlags.Public|BindingFlags.Static)
            .Where(f=>f.FieldType==typeof(int)&&f.Name.EndsWith("Effect",StringComparison.Ordinal)).ToArray();
        foreach(var asset in database.AssetsOfType(XAssetType.Weapon))
        {
            uint header=asset.Header,definition=memory.U32(header+L.WeaponVariantDef.weapDef);
            if(definition==0)continue;++weaponCount;
            string weapon=Text(memory.U32(header+L.WeaponVariantDef.szInternalName));
            foreach(var field in fields)Add(weapon,field.Name,Text(memory.U32(definition+(uint)(int)field.GetRawConstantValue()!)));
            uint bounce=memory.U32(definition+L.WeaponDef.bounceSound);
            if(bounce!=0)for(uint i=0;i<32;++i)Add(weapon,$"bounceSound[{i}]",Text(memory.U32(bounce+i*4)));
            uint notetracks=memory.U32(definition+L.WeaponDef.notetrackSoundMapValues);
            if(notetracks!=0)for(uint i=0;i<20;++i)Add(weapon,$"notetrackSoundMapValues[{i}]",database.ScriptString(memory.U16(notetracks+i*2)));
            foreach(var field in effects)
            {
                uint effect=memory.U32(definition+(uint)(int)field.GetRawConstantValue()!);
                if(effect!=0)roots.Add(effect);
            }
        }
        // Unique attachments carry separate authored fire/killcam overrides.
        // Include every loaded candidate rather than assuming the base weapon
        // name identifies its currently selected attachment rows.
        foreach(var asset in database.AssetsOfType(XAssetType.AttachmentUnique))
        {
            uint header=asset.Header;string name="attachment:"+Text(memory.U32(header+L.WeaponAttachmentUnique.szInternalName));
            foreach(var field in typeof(L.WeaponAttachmentUnique).GetFields(BindingFlags.Public|BindingFlags.Static))
            {
                if(field.FieldType!=typeof(int))continue;
                uint offset=(uint)(int)field.GetRawConstantValue()!;
                if(field.Name.Contains("Sound",StringComparison.Ordinal))Add(name,field.Name,Text(memory.U32(header+offset)));
                if(field.Name.EndsWith("Effect",StringComparison.Ordinal))
                {uint effect=memory.U32(header+offset);if(effect!=0)roots.Add(effect);}
            }
        }
        if(roots.Count!=0)
        {
            var graph=T6FxGraph.Capture(memory,roots.ToArray());
            foreach(var effect in graph.Effects.Values)
                foreach(var element in effect.Elements)
                {
                    Add("FX:"+effect.Name,$"elem[{element.Index}].spawnSound",element.SpawnSound);
                    foreach(var alias in element.SoundVisuals)Add("FX:"+effect.Name,$"elem[{element.Index}].sound",alias);
                }
        }
        var metadata=database.AssetsOfType(XAssetType.Sound).Select(a=>(a.Header,Bank:T6SndBank.Capture(memory,a.Header,new HashSet<uint>()))).ToArray();
        var selected=references.Select(x=>x.Alias).ToHashSet(StringComparer.Ordinal);
        var queue=new Queue<string>(selected);var missingAliases=new List<string>();
        while(queue.TryDequeue(out string? name))
        {
            bool found=false;
            foreach(var (_,bank) in metadata)
                foreach(var list in bank.Aliases)
                    if(list.Name==name)
                    {
                        found=true;
                        foreach(var alias in list.Variants)
                            if(alias.Secondary.Length!=0&&selected.Add(alias.Secondary))queue.Enqueue(alias.Secondary);
                    }
            if(!found)missingAliases.Add(name);
            if(selected.Count>65536)throw new InvalidDataException("Source secondary sound closure exceeds captured alias budget.");
        }
        var variants=new List<Variant>();var unavailable=new List<string>();var missingPayloads=new List<string>();
        foreach(var (header,initial) in metadata)
        {
            var lists=initial.Aliases.Where(x=>selected.Contains(x.Name)).ToArray();
            var ids=lists.SelectMany(x=>x.Variants).Where(x=>x.AssetId!=0).Select(x=>x.AssetId).ToHashSet();
            if(ids.Count==0)continue;
            var bank=T6SndBank.Capture(memory,header,ids);
            var payloads=new List<Payload>();
            void Payload(string lane,T6SndBank.Sample sample)=>payloads.Add(new(bank.Name,lane,sample.Entry.Id,sample.Entry.Channels,
                sample.Entry.Rate,sample.Entry.Frames,sample.Entry.Looping,sample.Entry.Format,sample.Codec,
                Convert.ToHexString(MD5.HashData(sample.Bytes.Span)).ToLowerInvariant(),sample.Bytes.Length));
            foreach(var sample in bank.InlineSamples.Values)Payload("resident",sample);
            foreach(var request in new[]{bank.Loaded,bank.Streamed})
            {
                if(request==null)continue;
                try
                {
                    var external=T6SndBank.CaptureExternal(database,request,ids);
                    if(!external.LinkAuthenticated)throw new InvalidDataException("Selected sound census requires actual source bank link authentication.");
                    foreach(var sample in external.Samples.Values)Payload(request.Streamed?"streamed":"loaded",sample);
                }
                catch(FileNotFoundException){unavailable.Add(request.Filename);}
                catch(DirectoryNotFoundException){unavailable.Add(request.Filename);}
            }
            foreach(var list in lists)
                foreach(var alias in list.Variants)
                {
                    var captured=Array.AsReadOnly(payloads.Where(p=>p.AssetId==alias.AssetId).ToArray());
                    variants.Add(new(bank.Name,list.Name,alias.Name,alias.AssetId,alias.Flags0,alias.Flags1,alias.Duck,alias.FutzPatch,alias.Secondary,captured));
                    if(alias.AssetId!=0&&captured.Count==0)missingPayloads.Add($"{bank.Name}/{list.Name}/{alias.AssetId:x8}");
                }
        }
        return new(references.AsReadOnly(),variants.AsReadOnly(),missingAliases.AsReadOnly(),unavailable.AsReadOnly(),missingPayloads.AsReadOnly(),weaponCount);
    }
}
