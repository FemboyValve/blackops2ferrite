using System.Buffers.Binary;
using System.Numerics;
using System.Text;
using T6.Content.Gsc;

namespace T6.Game;

internal static class T6ClientScriptEntityFields
{
    internal readonly record struct Field(string Name, uint Getter, uint Setter, int Ofs = 0, int Type = 0);
    internal readonly record struct Table(int Class, int Bits, Field[] Fields);
    // Paired t6mp.exe data: cent_fields00c6c7f8, actor00c6c948,
    // client00c6c92c (empty), sentient00c6c9d4 (empty), vehicle00c6c9f0.
    // Record size28; setter+20/getter+24. Managed GL images are packed;
    // native centity offsets must not be applied to the transported GL image.
    internal static readonly Table[] Tables =
    [
        new(0, 0, [new("origin",0,0x007bca00),new("angles",0,0x007bca30),
            new("weapon",0x007bc9d0,0x007bc830),new("targetname",0,0),
            new("type",0x007bc860,0x007bc830),new("model",0x007bca60,0x007bc830),
            new("eflags",0,0x007bc830),new("eflags2",0,0x007bc830),
            new("team",0x00621cc0,0x007bc830),new("name",0x0050aff0,0x007bc830)]),
        new(0,0x4000,[new("species",0x0055f650,0x007bc830),new("isdog",0x007c0810,0x007bc830),
            new("isbigdog",0x007c0880,0x007bc830),new("enemy",0x005559b0,0x007bc830)]),
        // Vehicle records (t6mp 00c6c9f0, t6zm 00c62ef0; same rows): the def member's offset and fieldtype for the def getter
        // 007bcbb0 (t6zm 007bc1c0), which reads record +8 / +0x10.
        new(0,0x8000,[new("vehicletype",0x007bcbb0,0x007bc830,0x000,4),new("vehicleclass",0x007bcc20,0x007bc830),
            new("treadfxnamearray",0x007bcc80,0x007bc830),new("exhaustfxname",0x007bcbb0,0x007bc830,0x338,20),
            new("oneexhaust",0x007bcbb0,0x007bc830,0x33c,0),new("shootshock",0x007bcbb0,0x007bc830,0x400,4),
            new("shootrumble",0x007bcbb0,0x007bc830,0x404,4),new("rumbletype",0x007bcbb0,0x007bc830,0x414,4),
            new("rumblescale",0x007bcbb0,0x007bc830,0x418,3),new("rumbleduration",0x007bcbb0,0x007bc830,0x41c,3),
            new("rumbleradius",0x007bcbb0,0x007bc830,0x420,3),new("rumblebasetime",0x007bcbb0,0x007bc830,0x424,3),
            new("rumbleadditionaltime",0x007bcbb0,0x007bc830,0x428,3),new("deathfxname",0x007bcbb0,0x007bc830,0x3c0,20),
            new("deathfxtag",0x007bcbb0,0x007bc830,0x3c4,5),new("deathfxsound",0x007bcbb0,0x007bc830,0x3c8,4),
            new("lightfxnamearray",0x006ecbd0,0x007bc830),new("lightfxtagarray",0x00489fa0,0x007bc830),
            new("friendlylightfxname",0x007bcbb0,0x007bc830,0x3e4,20),new("friendlylightfxtag",0x007bcbb0,0x007bc830,0x3e8,5),
            new("enemylightfxname",0x007bcbb0,0x007bc830,0x3ec,20),new("enemylightfxtag",0x007bcbb0,0x007bc830,0x3f0,5)])
    ];

    static Field? Resolve(T6ClientScriptWorld.Entity entity, uint @class, int offset)
    {
        if (@class != 0) throw new GscTrapException(0x007bc890,"Client dynamic entity fields require their admitted dynamic entity owner.");
        int type = BinaryPrimitives.ReadInt16LittleEndian(entity.Image.AsSpan(GL.entityState_s.eType));
        int bits = offset & 0xe000;
        if ((bits == 0x4000 && type is not (16 or 17 or 18)) ||
            (bits == 0x2000 && type is not (16 or 17 or 18 or 1 or 2)) ||
            (bits == 0x6000 && type is not (1 or 2)) ||
            (bits == 0x8000 && type is not (12 or 13 or 14 or 15))) return null;
        var table = Tables.FirstOrDefault(t => t.Bits == bits);
        int index = offset & 0x1fff;
        if (table.Fields == null || (uint)index >= table.Fields.Length)
            throw new InvalidDataException("Client entity field offset is outside its native table.");
        return table.Fields[index];
    }

    internal static void Get(T6ClientScriptWorld world,GscInstance instance,uint @class,int number,int localClient,int offset)
    {
        if (localClient != 0) throw new InvalidOperationException("No secondary local cgame script owner.");
        // A player slot no snapshot has admitted (the host's own player before it spawned, or a client that has not entered the world yet) is a zeroed cg_entities[] record in retail: its field reads
        // come back 0 / empty instead of trapping the client script (NOT RETAIL: one integer 0 stands for every field type).
        if ((uint)number < 18 && world.FindAdmittedEntity(number) is null && world.HasSnapshot)
        {
            GscVm.Scr_AddInt(instance, 0);
            return;
        }
        var entity = world.RequireEntity(number);
        if (Resolve(entity,@class,offset) is not { } field) return;
        byte[] image = entity.Image;
        int type = BinaryPrimitives.ReadInt16LittleEndian(image.AsSpan(GL.entityState_s.eType));
        int client = image[GL.entityState_s.clientNum];
        uint Word(int at) => BinaryPrimitives.ReadUInt32LittleEndian(image.AsSpan(at));
        string text;
        switch(field.Name)
        {
            // cent_fields (t6mp 00c6c7f8): origin is the vector at centity offset 0x2c, angles at 0x38, no getter:
            // Scr_GetGenericField reads cent->pose.origin / pose.angles, the pose at cg.time and not the snapshot's.
            case "origin": AddVector(instance,world.CentPose(number).Origin); return;
            case "angles": AddVector(instance,world.CentPose(number).Angles); return;
            case "eflags": GscVm.Scr_AddInt(instance,unchecked((int)Word(GL.entityState_s.lerp+GL.LerpEntityState.eFlags))); return;
            case "eflags2": GscVm.Scr_AddInt(instance,unchecked((int)Word(GL.entityState_s.lerp+GL.LerpEntityState.eFlags2))); return;
            case "targetname":
                uint targetname=BinaryPrimitives.ReadUInt16LittleEndian(image.AsSpan(GL.entityState_s.targetname));
                if(targetname!=0)GscVm.Scr_AddConstString(instance,targetname);return;
            case "weapon": text=T6BgWeaponsAttach.GetWeaponName(world.Game.WeaponDefs,Word(GL.entityState_s.weapon)); break;
            case "type": text=type switch {0=>"general",1=>"player",2=>"player_corpse",4=>"missile",6=>"scriptmover",11=>"turret",12=>"helicopter",13=>"plane",14=>"vehicle",16=>"actor",20=>"zbarrier",_=>"NA"}; break;
            case "model": text=GetModelName(world,number,image,type); break;
            case "name":
                if(type!=1){GscVm.Scr_AddUndefined(instance);return;}
                if((uint)client>=world.Engine.cgArray!.clientinfo.Length) throw new InvalidDataException("Client script player name has invalid client index.");
                text=Encoding.Latin1.GetString(world.Engine.cgArray.clientinfo[client].name);break;
            case "team":
                int team=type==1 && world.Engine.cgArray!.clientinfo[client].infoValid ? world.Engine.cgArray.clientinfo[client].team :
                    type==1?0:image[GL.entityState_s.lerp+GL.LerpEntityState.faction]&15;
                text=team switch {0=>"free",1=>"allies",2=>"axis",>=3 and <=8=>$"team{team}",9=>"spectator",_=>""};
                if(text.Length==0){GscVm.Scr_Error(instance,$"Unhandled team name {team}.\n",false);return;}
                GscVm.Scr_AddConstString(instance,instance.scr_const![text]);return;
            case "species":
                if(type is not(16 or 18)){GscVm.Scr_Error(instance,".species call on invalid ent type.",false);return;}
                text=Word(GL.entityState_s.lerp+GL.LerpEntityState.u) switch{0=>"dog",1=>"bigdog",2=>"zombie",3=>"zombie_dog",_=>"unknown"};break;
            case "isdog":
            case "isbigdog":
                if(type is not(16 or 18)){GscVm.Scr_Error(instance,$".{field.Name} called on ent that is not actor or corpse.",false);return;}
                uint species=Word(GL.entityState_s.lerp+GL.LerpEntityState.u);
                GscVm.Scr_AddInt(instance,field.Name=="isdog"?(species is 0 or 3?1:0):(species==1?1:0));return;
            case "enemy":
                int enemy=unchecked((int)Word(GL.entityState_s.lerp+GL.LerpEntityState.u+8));
                if((uint)enemy<0x3fe)
                {
                    var target=world.RequireEntity(enemy);
                    GscVm.Scr_AddEntity(instance,BinaryPrimitives.ReadInt32LittleEndian(target.Image.AsSpan(GL.entityState_s.number)));
                }
                return;
            case "vehicletype" or "vehicleclass" or "treadfxnamearray" or "exhaustfxname" or "oneexhaust" or "shootshock" or
                "shootrumble" or "rumbletype" or "rumblescale" or "rumbleduration" or "rumbleradius" or "rumblebasetime" or
                "rumbleadditionaltime" or "deathfxname" or "deathfxtag" or "deathfxsound" or "lightfxnamearray" or
                "lightfxtagarray" or "friendlylightfxname" or "friendlylightfxtag" or "enemylightfxname" or "enemylightfxtag":
                GetVehicleDefField(world,instance,image,type,field);return;
            default: throw new GscTrapException(field.Getter,$"Client field '{field.Name}' requires its admitted model/vehicle/dynamic entity owner.");
        }
        GscVm.Scr_AddString(instance,Encoding.Latin1.GetBytes(text));
    }

    // ===== 00475650 / t6mp 007bca60: CScr_GetModel =====
    static string GetModelName(T6ClientScriptWorld world,int number,byte[] image,int type)
    {
        static string GameModelName(T6ClientScriptWorld w,int index)
        {
            if((uint)index>=512)return "NA";
            var bytes=w.Engine.gameState.Get(0x436+index);
            return bytes.Length!=0?Encoding.Latin1.GetString(bytes):"NA";
        }
        switch(type)
        {
            case 1:
            {
                int entNum=BinaryPrimitives.ReadInt32LittleEndian(image.AsSpan(GL.entityState_s.number));
                if((uint)entNum<18)
                {
                    int modelIndex=world.Game.ServerImage is{} serverImage?serverImage.Memory.U16(T6GameMemory.Ent(entNum)+0x16c):0;
                    if(modelIndex!=0)return GameModelName(world,modelIndex);
                }
                return "NA";
            }
            case 6:
                if(BinaryPrimitives.ReadInt32LittleEndian(image.AsSpan(GL.entityState_s.solid))!=0xffffff)
                {
                    if(T6ClientDestructibleCensus.IsDestructible(image))
                    {
                        uint modelHeader=world.ClientDestructibleModelHeader(number);
                        if(modelHeader!=0)
                        {
                            uint namePtr=world.Game.Database.Memory.U32(modelHeader);
                            if(namePtr!=0)
                            {
                                string dname=world.Game.Database.Memory.CString(namePtr);
                                return dname.Length!=0?dname:"NA";
                            }
                        }
                    }
                    return GameModelName(world,BinaryPrimitives.ReadUInt16LittleEndian(image.AsSpan(GL.entityState_s.index)));
                }
                return "NA";
            case 12:
            case 14:
            case 15:
                return GameModelName(world,BinaryPrimitives.ReadInt32LittleEndian(image.AsSpan(GL.entityState_s.un3)));
            case 16:
            case 18:
                return GameModelName(world,BinaryPrimitives.ReadUInt16LittleEndian(image.AsSpan(GL.entityState_s.index)));
            default:
                return "NA";
        }
    }

    // The cgame vehicle field getters (cent field class 0x8000). Each reads bg_vehicleDefs[nextState.un2 byte 2]
    // (t6mp 006cf140: cent +0x26e, the packed image's un2 + 2; then 0044f950), the bg registry the listen server shares.
    // t6zm twins (capstone, instruction-identical once addresses are masked): 007bc1c0, 007bc230, 007bc290, 00547eb0,
    // 004b1dc0.
    static void GetVehicleDefField(T6ClientScriptWorld world,GscInstance instance,byte[] image,int type,Field field)
    {
        IT6ClientGame game=world.Game;
        var z=game.Database.Memory;
        uint Def()=>game.VehicleDefs.Def(image[GL.entityState_s.un2+2]);
        bool vehicle=type is 14 or 12 or 13 or 15;
        switch(field.Getter)
        {
            case 0x007bcbb0:
                // VehicleCScr_GetVehicleDefField: ".%s can only be used on vehicles." (00c66a9c), then Scr_GetGenericField
                // (004b6e30) over the def with the record's type / offset and whichbits 0.
                if(!vehicle){GscVm.Scr_Error(instance,$".{field.Name} can only be used on vehicles.",false);return;}
                game.VehicleDef_GetGenericField(instance,Def(),(fieldtype_t)field.Type,field.Ofs,field.Name);return;
            case 0x007bcc20:
            {
                // CScr_GetVehicleClass: s_vehicleClassNames (010495bc)[(short)def->type (+4)] through Scr_AddString.
                if(!vehicle){GscVm.Scr_Error(instance,".vehicleclass can only be used on vehicles.",false);return;}
                short vehicleClass=z.I16(Def()+T6.Content.Loader.L.VehicleDef.type);
                if((uint)vehicleClass>=(uint)T6ServerGame.s_vehicleClassNames.Length)
                    throw new GscTrapException(0x007bcc5f,$"vehicleclass: VehicleDef.type {vehicleClass} is outside the class name table");
                GscVm.Scr_AddString(instance,Encoding.Latin1.GetBytes(T6ServerGame.s_vehicleClassNames[vehicleClass]));return;
            }
            case 0x007bcc80:
            {
                // CScr_GetVehicleTreadFxArray: ".treadfxnamearray can only be used on vehicles." (00c0d56c); Scr_MakeArray
                // (0049e5e0), then each non-null treadFx effect's name (Scr_AddString 0048f350) keyed by its surface's
                // scr_const (Scr_AddArrayStringIndexed 006b3090), in the server getter's (00606b50) order.
                if(!vehicle){GscVm.Scr_Error(instance,".treadfxnamearray can only be used on vehicles.",false);return;}
                uint def=Def();
                GscVm.Scr_MakeArray(instance);
                foreach(var(offset,key) in T6ServerGame.s_vehicleTreadFxKeys)
                {
                    uint fx=z.U32(def+(uint)offset);
                    if(fx==0)continue;
                    GscVm.Scr_AddString(instance,Encoding.Latin1.GetBytes(z.CString(z.U32(fx))));
                    GscVm.Scr_AddArrayStringIndexed(instance,instance.scr_const![key]);
                }
                return;
            }
            case 0x006ecbd0:
            {
                // lightfxnamearray (no eType check): Scr_MakeArray, then each non-null lightFx[4] (+0x3cc) name appended
                // (Scr_AddArray 00502320).
                uint def=Def();
                GscVm.Scr_MakeArray(instance);
                for(uint i=0;i<4;++i)
                {
                    uint fx=z.U32(def+(uint)T6.Content.Loader.L.VehicleDef.lightFx+i*4);
                    if(fx==0)continue;
                    GscVm.Scr_AddString(instance,Encoding.Latin1.GetBytes(z.CString(z.U32(fx))));
                    GscVm.Scr_AddArray(instance);
                }
                return;
            }
            case 0x00489fa0:
            {
                // lightfxtagarray (no eType check): Scr_MakeArray, then each non-zero lightFxTag[4] (+0x3dc, script
                // strings) appended (0066b740, Scr_AddArray).
                uint def=Def();
                GscVm.Scr_MakeArray(instance);
                for(uint i=0;i<4;++i)
                {
                    ushort tag=z.U16(def+(uint)T6.Content.Loader.L.VehicleDef.lightFxTag+i*2);
                    if(tag==0)continue;
                    GscVm.Scr_AddString(instance,Encoding.Latin1.GetBytes(game.Database.ScriptString(tag)));
                    GscVm.Scr_AddArray(instance);
                }
                return;
            }
            default: throw new GscTrapException(field.Getter,$"Client vehicle field '{field.Name}' getter is not ported.");
        }
    }

    internal static bool Set(T6ClientScriptWorld world,GscInstance instance,uint @class,int number,int localClient,int offset)
    {
        if(localClient!=0)throw new InvalidOperationException("No secondary local cgame script owner.");
        var entity=world.RequireEntity(number);
        if(Resolve(entity,@class,offset) is not{} field)return false;
        if(field.Setter==0x007bc830){GscVm.Scr_Error(instance,$"centity field {field.Name} is read-only",false);return true;}
        if(field.Name=="targetname")
        {
            world.Game.sl.Scr_SetString(ref entity.OwnedTargetName,GscVm.Scr_GetConstString(instance,0));
            BinaryPrimitives.WriteUInt16LittleEndian(entity.Image.AsSpan(GL.entityState_s.targetname),entity.OwnedTargetName);entity.Touch();return true;
        }
        if(field.Name is not("origin" or "angles"))throw new GscTrapException(field.Setter,"Client field setter has no cgame owner.");
        float[] vector=new float[3];GscVm.Scr_GetVector(instance,0,vector);
        int trajectory=GL.entityState_s.lerp+(field.Name=="origin"?GL.LerpEntityState.pos:GL.LerpEntityState.apos);
        entity.Image.AsSpan(trajectory,GL.trajectory_t.Size).Clear();
        for(int n=0;n<3;++n)BitConverter.TryWriteBytes(entity.Image.AsSpan(trajectory+GL.trajectory_t.trBase+n*4),vector[n]);
        if(field.Name=="origin")entity.Origin=new(vector[0],vector[1],vector[2]);else entity.Angles=new(vector[0],vector[1],vector[2]);
        entity.Touch();
        // The packet centity's pose takes the value too (CScr_SetOrigin 00475530, CScr_SetAngles).
        world.CompletedEntityPoses.ScriptWrote(number,entity.Image,field.Name=="origin"?entity.Origin:null,field.Name=="origin"?null:entity.Angles);
        return true;
    }

    static void AddVector(GscInstance instance,Vector3 value)=>GscVm.Scr_AddVector(instance,new float[]{value.X,value.Y,value.Z});

    internal static string ConstructMessageString(T6ClientScriptWorld world,GscInstance instance,int first,int last,string context,uint limit)
    {
        var result=new List<byte>();
        for(int index=first;index<=last;++index)
        {
            uint parameter=(uint)index;bool plain=true;byte[] text;
            int type=GscVm.Scr_GetType(instance,parameter);
            if(type==3)
            {
                text=GscVm.Scr_GetIString(instance,parameter).ToArray();plain=false;
                if(text.Length>1 && text.Any(c=>!(c<128 && char.IsAsciiLetterOrDigit((char)c)) && c!='_'))
                    GscVm.Scr_ParamError(instance,parameter,$"Illegal localized string reference: {Encoding.Latin1.GetString(text)} must contain only alpha-numeric characters and underscores");
            }
            else if(type==1 && GscVm.Scr_GetPointerType(instance,parameter)==0x14)
            {
                var entityRef=GscVm.Scr_GetEntityRef(instance,parameter);
                if(entityRef.classnum!=0 || entityRef.client!=0)GscVm.Scr_ParamError(instance,parameter,"Entity is not a player");
                var entity=world.RequireEntity(entityRef.entnum);
                if(BinaryPrimitives.ReadInt16LittleEndian(entity.Image.AsSpan(GL.entityState_s.eType))!=1)
                    GscVm.Scr_ParamError(instance,parameter,"Entity is not a player");
                int client=entity.Image[GL.entityState_s.clientNum];
                var info=world.Engine.cgArray!.clientinfo[client];
                string name=Encoding.Latin1.GetString(info.name),clan=Encoding.Latin1.GetString(info.clanAbbrev);
                text=Encoding.Latin1.GetBytes((clan.Length==0?name:$"[{clan}]{name}")+"^7");
            }
            else
            {
                text=GscVm.Scr_GetString(instance,parameter).ToArray();
                foreach(byte value in text)
                    if(value is 0x14 or 0x15 or 0x16)GscVm.Scr_ParamError(instance,parameter,$"bad escape character ({value}) present in string");
                if(text.Any(value=>value<128 && char.IsAsciiLetter((char)value)) &&
                    T6.Content.LuiCod.Dvars.Dvar_GetBool(world.Game.Dvars.Dvar_FindVar("loc_warnings")) &&
                    T6.Content.LuiCod.Dvars.Dvar_GetBool(world.Game.Dvars.Dvar_FindVar("loc_warningsAsErrors")))
                    GscSys.Com_Error(7,$"non-localized {context} strings are not allowed to have letters in them: \"{Encoding.Latin1.GetString(text)}\"");
            }
            if((uint)(result.Count+text.Length+1)>=limit)GscVm.Scr_ParamError(instance,parameter,$"{context} is too long. Max length is {limit}\n");
            if(plain){if(text.Length!=0)result.Add(0x15);}else if(result.Count!=0)result.Add(0x14);
            foreach(byte value in text)result.Add(value is 0x14 or 0x15 or 0x16?(byte)'.':value);
        }
        return Encoding.Latin1.GetString(result.ToArray());
    }
}
