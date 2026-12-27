using System.Numerics;
using T6.Content.Gsc;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    // item_ent_t[2] in gentity_t.field36_0x22c: ammo, clip ammo, weapon.
    const uint ItemStorage = 0x22c;

    int FreeDropCueIndex()
    {
        int count=Math.Clamp(DvarInt("g_maxDroppedWeapons"),1,32), chosen=-1;
        float farthest=-1f;
        for(int i=0;i<count;++i)
        {
            uint cue=T6GameMemory.Level(GL.level_locals_t.droppedWeaponCue)+(uint)i*4;
            ushort number=mem.U16(cue);
            if(number==0 || mem.U8(T6GameMemory.Ent(number-1)+GE.r_inuse)==0) return i;
            uint ent=T6GameMemory.Ent(number-1);
            if((mem.U32(ent+GE.flags)&0x2000000)!=0 || WeaponDefs.Def(mem.U32(ent+ItemStorage+8)).avoidDropCleanup) continue;
            float nearest=float.MaxValue;
            for(int p=0;p<level_maxclients;++p)
                if(mem.I32(T6GameMemory.Client(p)+GC.sess_connected)==CON_CONNECTED && mem.I32(T6GameMemory.Client(p)+GC.sess_sessionState)==0)
                    nearest=Math.Min(nearest,Vector3.DistanceSquared(EntOrigin(ent),EntOrigin(T6GameMemory.Ent(p))));
            if(nearest>farthest) { farthest=nearest;chosen=i; }
        }
        if(chosen<0) chosen=0;
        uint selected=T6GameMemory.Level(GL.level_locals_t.droppedWeaponCue)+(uint)chosen*4;
        ushort old=mem.U16(selected);
        if(old!=0 && mem.U8(T6GameMemory.Ent(old-1)+GE.r_inuse)!=0) G_FreeEntity(T6GameMemory.Ent(old-1));
        mem.Clear(selected,4); return chosen;
    }

    // LaunchItem 0059a590, ordinary dropped world model (rigid-body trajectory type 10 remains a separate physics gate).
    uint LaunchItem(uint weapon,Vector3 origin,Vector3 angles,Vector3 velocity,int owner)
    {
        int cue=FreeDropCueIndex(); uint ent=G_Spawn();
        EntHandle_SetEnt(T6GameMemory.Level(GL.level_locals_t.droppedWeaponCue)+(uint)cue*4,ent);
        mem.I16(ent+GL.entityState_s.eType)=3;mem.U32(ent+GL.entityState_s.weapon)=weapon;
        sl.Scr_SetString(ref mem.U16(ent+GE.classname),sl.SL_GetString_(Z("weapon_"+T6BgWeaponsAttach.GetWeaponName(WeaponDefs,weapon)),1));
        mem.U32(ent+ItemStorage+8)=weapon;
        ItemVector(ent+GE.r_mins,new(-1f));ItemVector(ent+GE.r_maxs,new(1f));mem.U32(ent+GE.r_contents)=0x407c0108;
        if(owner<level_maxclients) mem.U8(ent+GL.entityState_s.clientNum)=(byte)owner;
        var def=WeaponDefs.Def(weapon); byte model=0;
        if(def.bUseDroppedModelAsStowed && def.worldModel!=0 && Database.Memory.U32(def.worldModel+4)!=0 && (int)def.weapClass is not 5 and not 12) model=1;
        uint header=def.worldModel==0?0:Database.Memory.U32(def.worldModel+(uint)model*4);
        if(header!=0) G_SetModel(ent,ZoneString(Database.Memory.U32(header)));
        G_DObjUpdate(ent);mem.U8(ent+GE.handler)=0x13;
        G_SetOrigin(ent,[origin.X,origin.Y,origin.Z]);
        uint tr=ent+GE.s_pos;mem.U8(tr)=6;mem.I32(tr+4)=level_time;ItemVector(tr+24,new((int)velocity.X,(int)velocity.Y,(int)velocity.Z));
        ItemVector(ent+GE.r_currentAngles,angles);ItemVector(ent+GE.s_apos+12,angles);
        mem.U32(ent+GE.flags)=0x10;mem.I32(ent+GE.nextthink)=level_time+1000;
        SV_LinkEntity(ent);return ent;
    }

    uint ThrowDownWeapon(uint ent,uint weapon,string tag)
    {
        if(WeaponDefs.Def(weapon).inventoryType==T6InventoryType.WEAPINVENTORY_ALTMODE) weapon=T6BgWeapons.GetAltWeapon(WeaponDefs,weapon);
        if((weapon&0xff)==0) return 0;
        var ps=LoadPlayerState(ent);var defs=WeaponDefs;var dvars=WeaponDvarsLive();
        if(!T6BgWeaponsPs.PlayerHasWeapon(ps,weapon)) return 0;
        int clip=T6BgWeaponsAmmo.GetAmmoInClip(defs,ps,weapon),pool=T6BgWeaponsAmmo.GetAmmoNotInClip(defs,ps,weapon);
        int transferable=Math.Max(0,pool-T6BgWeaponsAmmo.GetAmmoPlayerMax(defs,dvars,ps,weapon,weapon));
        if(clip+transferable==0 || defs.Def(weapon).bClipOnly && clip==0)
        { T6BgWeaponsPs.TakePlayerWeapon(defs,ps,weapon);StorePlayerState(ent,ps);return 0; }
        float RandomSigned() { animHoldrand_=unchecked(animHoldrand_*0x343fd+0x269ec3);return (animHoldrand_>>17)*(1f/32768f)*2f-1f; }
        float z=RandomSigned();float x=RandomSigned();float y=RandomSigned();
        Vector3 angles=ItemVector(ent+GE.r_currentAngles);angles.X=angles.Z=0;
        T6View.AngleVectors(angles,out var forward,out _,out _);
        Vector3 origin=EntOrigin(ent);origin.Z+=(mem.F32(ent+GE.r_maxs+8)-mem.F32(ent+GE.r_mins+8))*.5f;
        uint dropped=LaunchItem(weapon,origin,angles,forward*10f+new Vector3(x*100f,y*100f,z*5f+10f),ps.ClientNum);
        mem.U32(dropped+GL.entityState_s.renderOptions)=T6BgWeaponsPs.GetHeldWeapon(ps,weapon)?.Options??0;
        uint transfer=weapon;
        for(uint i=0;i<2;++i)
        {
            if((transfer&0xff)==0) break;
            uint data=dropped+ItemStorage+i*12;
            mem.U32(data+8)=transfer;
            mem.I32(data)=Math.Max(0,T6BgWeaponsAmmo.GetAmmoNotInClip(defs,ps,transfer)-T6BgWeaponsAmmo.GetAmmoPlayerMax(defs,dvars,ps,transfer,transfer));
            mem.I32(data+4)=T6BgWeaponsAmmo.GetAmmoInClip(defs,ps,transfer);
            transfer=T6BgWeapons.IsDualWield(defs,transfer)?T6BgWeapons.GetDualWieldWeapon(defs,transfer):T6BgWeapons.GetAltWeapon(defs,transfer);
        }
        var dobj=Com_GetServerDObj(ps.ClientNum);
        if(dobj is not null && tag.Length!=0)
        {
            var bones=PoseSampler.Model(dobj.Models[0]).Bones;int bone=bones.FindIndex(b=>b.Name.Equals(tag,StringComparison.OrdinalIgnoreCase));
            if(bone>=0)
            {
                UpdatePlayerPose(ent,dobj);var pose=dobj.Playback[0].Pose[bone];
                T6View.AngleVectors(ItemVector(ent+GE.r_currentAngles),out var f,out var r,out var up);
                Vector3 target=EntOrigin(ent)+f*pose.Translation.X-r*pose.Translation.Y+up*pose.Translation.Z;
                Vector3 center=EntOrigin(ent)+(ItemVector(ent+GE.r_mins)+ItemVector(ent+GE.r_maxs))*.5f;
                var trace=GTraceWorld.HandlerTrace(center,ItemVector(dropped+GE.r_mins),ItemVector(dropped+GE.r_maxs),target,ps.ClientNum,0x491);
                Vector3 at=center+(target-center)*trace.Fraction;ItemVector(dropped+GE.r_currentOrigin,at);ItemVector(dropped+GE.s_pos+12,at);
            }
        }
        T6BgWeaponsPs.TakePlayerWeapon(defs,ps,weapon);StorePlayerState(ent,ps);return dropped;
    }

    void RegisterDroppedItemBuiltins()
    {
        Method(0x00855db0,(g,entref)=>g.ScrCmd_ItemWeaponSetAmmo(entref));
        Method(0x00823060,(g,entref)=>
        {
            uint ent=g.PlayerOfEntref(entref),weapon=g.G_GetWeaponForFullName(g.ParamString(0));
            if((weapon&0xff)==0) GscVm.Scr_Error(g.inst,$"Could not drop Item '{g.ParamString(0)}' does not exist or has not been pre-cached.",false);
            string tag=GscVm.Scr_GetNumParam(g.inst)<2?"tag_weapon_right":g.ParamString(1).ToLowerInvariant();
            uint dropped=g.ThrowDownWeapon(ent,weapon,tag);
            if(dropped==0) GscVm.Scr_AddUndefined(g.inst);else g.Scr_AddEntity(dropped);
        });
        Method(0x00823170,(g,entref)=>
        {
            uint ent=g.PlayerOfEntref(entref),weapon=g.G_GetWeaponForFullName(g.ParamString(0));
            if((weapon&0xff)==0)GscVm.Scr_Error(g.inst,$"Scavenger Item '{g.ParamString(0)}' does not exist or has not been pre-cached.",false);
            float Draw(){g.animHoldrand_=unchecked(g.animHoldrand_*0x343fd+0x269ec3);return (g.animHoldrand_>>17)*(1f/32768f)*2f-1f;}
            float z=Draw(),x=Draw(),y=Draw();
            Vector3 angles=g.ItemVector(ent+GE.r_currentAngles);angles.X=angles.Z=0;
            T6View.AngleVectors(angles,out var forward,out _,out _);
            Vector3 at=g.EntOrigin(ent);at.Z+=(g.mem.F32(ent+GE.r_maxs+8)-g.mem.F32(ent+GE.r_mins+8))*.5f;
            uint dropped=g.LaunchItem(weapon,at,angles,forward*10f+new Vector3(x*100f,y*100f,z*5f+10f),g.mem.I32(ent+GE.s_number));
            g.mem.U32(dropped+GE.s_lerp+GL.LerpEntityState.eFlags2)|=0x800000;g.Scr_AddEntity(dropped);
        });
    }

    // Client00855db0: item_ent_t[2], first parameter is clip, second is pool.
    // The source error text says 0..2 although only cell0 and cell1 are admitted.
    void ScrCmd_ItemWeaponSetAmmo(scr_entref_t entref)
    {
        uint ent=EntityOfEntref(entref);
        if(mem.I16(ent+GL.entityState_s.eType)!=3)
            GscVm.Scr_Error(inst,"Entity is not an item.",false);
        int clip=GscVm.Scr_GetInt(inst,0);
        if(clip<0)GscVm.Scr_ParamError(inst,0,"Ammo count must not be negative");
        int pool=GscVm.Scr_GetInt(inst,1);
        if(pool<0)GscVm.Scr_ParamError(inst,1,"Ammo count must not be negative");
        int index=GscVm.Scr_GetNumParam(inst)>2?GscVm.Scr_GetInt(inst,2):0;
        if(index<0 || index>=2)GscVm.Scr_ParamError(inst,2,"Value out of range.  Allowed values: 0 to 2");
        uint cell=ent+ItemStorage+(uint)index*12;
        uint weapon=mem.U32(cell+8);
        if(weapon==0 || (weapon&0xff)==0)return;
        clip=Math.Min(clip,T6BgWeaponsAmmo.GetClipSize(WeaponDefs,WeaponDvarsLive(),weapon));
        mem.I32(cell)=pool;mem.I32(cell+4)=clip;
    }

    // Add_Ammo 005993a0: cap the pool/clip and shared ammo after adding; returns actual ammunition accepted.
    int ItemAddAmmo(T6PlayerState ps,uint weapon,int amount,bool fill)
    {
        var defs=WeaponDefs;var dvars=WeaponDvarsLive();var def=defs.Def(weapon);
        if(!T6BgWeaponsPs.PlayerHasWeapon(ps,weapon) && !T6BgWeaponsPs.PlayerHasCompatibleWeapon(defs,ps,weapon) && (int)def.offhandClass!=1) return 0;
        int before=T6BgWeaponsAmmo.GetAmmoNotInClip(defs,ps,weapon)+T6BgWeaponsAmmo.GetAmmoInClip(defs,ps,weapon);
        int maximum=T6BgWeaponsAmmo.GetAmmoPlayerMax(defs,dvars,ps,weapon,0);
        T6BgWeaponsAmmo.AddAmmoToPool(defs,ps,weapon,amount);
        if(def.bClipOnly) G_GivePlayerWeapon(ps,weapon,0,0);
        if(fill || def.bClipOnly)
        {
            int transfer=Math.Min(T6BgWeaponsAmmo.GetClipSize(defs,dvars,weapon)-T6BgWeaponsAmmo.GetAmmoInClip(defs,ps,weapon),T6BgWeaponsAmmo.GetAmmoNotInClip(defs,ps,weapon));
            if(transfer!=0){T6BgWeaponsAmmo.AddAmmoToPool(defs,ps,weapon,-transfer);T6BgWeaponsAmmo.AddAmmoToClip(defs,ps,weapon,transfer);}
        }
        T6BgWeaponsAmmo.SetAmmoInPool(defs,ps,weapon,def.bClipOnly?0:Math.Min(maximum,T6BgWeaponsAmmo.GetAmmoNotInClip(defs,ps,weapon)));
        if(T6BgWeaponsAmmo.GetAmmoInClip(defs,ps,weapon)>T6BgWeaponsAmmo.GetClipSize(defs,dvars,weapon))
            T6BgWeaponsAmmo.SetAmmoInClip(defs,ps,weapon,T6BgWeaponsAmmo.GetClipSize(defs,dvars,weapon));
        if(def.iSharedAmmoCapIndex>=0)
        {
            int excess=T6BgWeaponsAmmo.GetMaxPickupableAmmo(defs,dvars,ps,weapon);
            if(excess<0){if(def.bClipOnly)T6BgWeaponsAmmo.AddAmmoToClip(defs,ps,weapon,excess);else T6BgWeaponsAmmo.AddAmmoToPool(defs,ps,weapon,excess);}
        }
        return T6BgWeaponsAmmo.GetAmmoNotInClip(defs,ps,weapon)+T6BgWeaponsAmmo.GetAmmoInClip(defs,ps,weapon)-before;
    }

    bool ItemCanBeGrabbed(uint item,uint player,bool touched)
    {
        var ps=LoadPlayerState(player);uint weapon=mem.U32(item+GL.entityState_s.weapon);
        if((ps.WeapFlags&0x80)!=0 || mem.U8(item+GL.entityState_s.clientNum)==ps.ClientNum) return false;
        bool Can(uint w)
        {
            if((w&0xff)==0)return false;
            var def=WeaponDefs.Def(w);
            if(ps.PmType is 7 or 8 && (int)def.weapClass!=5)return false;
            int secondary=mem.I32(mem.U32(player+GE.client)+GL.playerState_s.offhandSecondary);
            if((int)def.offhandClass==3 && secondary!=1 || (int)def.offhandClass==2 && secondary!=0)return false;
            if(mem.I16(item+GE.s_eType)==4 && def.bThrowBack && DvarBoolOrFalse("throwback_enabled"))return true;
            if(!touched)return !T6BgWeaponsPs.PlayerHasWeapon(ps,w);
            uint pool=T6BgWeaponsAmmo.GetWeaponForAmmoPool(WeaponDefs,w);
            bool room=string.IsNullOrEmpty(WeaponDefs.Variant(w).szAmmoName) || ps.HeldWeapons.Any(h=>
                (h.Weapon&0xff)!=0 && (T6BgWeaponsAmmo.GetWeaponForAmmoPool(WeaponDefs,h.Weapon)&0xff)==(pool&0xff)
                && T6BgWeaponsAmmo.GetMaxPickupableAmmo(WeaponDefs,WeaponDvarsLive(),ps,h.Weapon)>0);
            if((mem.U32(item+GE.s_lerp+GL.LerpEntityState.eFlags2)&0x800000)!=0 && BG_HasPerk(ps,0x35))return true;
            return room && ((int)def.offhandClass==1 || T6BgWeaponsPs.PlayerHasWeapon(ps,w) || T6BgWeaponsPs.PlayerHasCompatibleWeapon(WeaponDefs,ps,w));
        }
        return Can(weapon)||Can(T6BgWeapons.GetAltWeapon(WeaponDefs,weapon));
    }

    // Touch_Item 0059a200 / WeaponPickup 00599fc0. `touched=false` is the explicit use/grab lane.
    void Touch_Item(uint item,uint player,bool touched)
    {
        uint client=mem.U32(player+GE.client);
        if(client==0 || mem.I32(player+GE.health)<=0 || LevelI32(GL.level_locals_t.clientIsSpawning)!=0 || !ItemCanBeGrabbed(item,player,touched))return;
        var ps=LoadPlayerState(player);uint weapon=mem.U32(item+GL.entityState_s.weapon);var def=WeaponDefs.Def(weapon);
        if(ps.Weaponstate is >29 and <35 || mem.I32(client+(uint)GC.AfterSess(GL.gclient_t.lastStand))==1)return;
        if(touched && (mem.U32(item+GE.s_lerp+GL.LerpEntityState.eFlags2)&0x800000)!=0 && BG_HasPerk(ps,0x35))
        { Scr_AddEntity(player);GscVm.Scr_NotifyNum(inst,mem.I32(item+GE.s_number),0,scr_const["scavenger"],1);G_FreeEntity(item);return; }
        if(WeaponDefs.Def(ps.WeaponData).bIsCarriedKillstreakWeapon && !def.bThrowBack && !T6BgWeaponsPs.PlayerHasCompatibleWeapon(WeaponDefs,ps,weapon))return;
        if(def.blocksProne && (ps.PmFlags&1)!=0 && !def.bIsCarriedKillstreakWeapon){T6PmoveEvents.AddPredictableEvent(ps,0xd6,(int)weapon);StorePlayerState(player,ps);return;}
        // WeaponPickup_Grab's missile lane does not grant a held weapon or ammo.
        // It publishes the pickup/trigger/death events, then removes the old missile.
        if(!touched && mem.I16(item+GE.s_eType)==4)
        {
            GscVm.Scr_AddUndefined(inst);Scr_AddEntity(player);
            GscVm.Scr_NotifyNum(inst,mem.I32(item+GE.s_number),0,scr_const["trigger"],2);
            if(mem.I32(client+GC.sess+(uint)GL.clientSession_t.predictItemPickup)!=0)
            { T6PmoveEvents.AddPredictableEvent(ps,0xc,(int)weapon);StorePlayerState(player,ps); }
            else
            {
                int sequence=mem.I16(client+GL.playerState_s.unpredictableEventSequence),slot=sequence&3;
                mem.I32(client+GL.playerState_s.unpredictableEvents+(uint)slot*4)=0xc;
                mem.U32(client+GL.playerState_s.unpredictableEventParms+(uint)slot*4)=weapon;
                mem.I16(client+GL.playerState_s.unpredictableEventSequence)=(short)((sequence+1)&0xff);
            }
            GscVm.Scr_NotifyNum(inst,mem.I32(item+GE.s_number),0,scr_const["death"],0);
            G_FreeEntity(item);
            return;
        }
        int ev=0;bool remove=false;uint swapped=0;
        if(!touched)
        {
            if(def.inventoryType==T6InventoryType.WEAPINVENTORY_PRIMARY)
            {
                var primaries=ps.HeldWeapons.Where(h=>(h.Weapon&0xff)!=0 && WeaponDefs.Def(h.Weapon).inventoryType==T6InventoryType.WEAPINVENTORY_PRIMARY && !WeaponDefs.Def(h.Weapon).bIsCarriedKillstreakWeapon).Select(h=>h.Weapon).ToArray();
                if(primaries.Length>=2)
                {
                    uint replace=primaries.FirstOrDefault(w=>WeaponDefs.Def(w).weapType==T6WeapType.WEAPTYPE_MELEE);
                    uint current=WeaponDefs.Def(ps.WeaponData).inventoryType==T6InventoryType.WEAPINVENTORY_ALTMODE?ps.LastWeaponAltModeSwitch:ps.WeaponData;
                    if(replace==0 && primaries.Contains(current))replace=current;
                    if(replace==0)return;
                    mem.U32(item+GE.flags)|=0x2000000;swapped=ThrowDownWeapon(player,replace,"");mem.U32(item+GE.flags)&=~0x2000000u;
                    ps=LoadPlayerState(player);
                    if(swapped!=0)
                    {
                        mem.I32(swapped+GL.gentity_t.spawnflags)=mem.I32(item+GL.gentity_t.spawnflags)&~1;
                        mem.I16(swapped+GL.entityState_s.groundEntityNum)=mem.I16(item+GL.entityState_s.groundEntityNum);
                        if(mem.U32(item+GL.gentity_t.tagInfo)!=0)throw Trap(0x005996f0,"WeaponPickup_AddWeapon: linked drop placement requires tag linking.");
                        Vector3 at=EntOrigin(item),raised=at+new Vector3(0,0,2f),mins=ItemVector(swapped+GE.r_mins),maxs=ItemVector(swapped+GE.r_maxs);
                        uint mask=mem.U32(item+GE.clipmask);if(mask==0)mask=0x491;
                        var trace=GTraceWorld.HandlerTrace(at,mins,maxs,raised,0x3ff,mask);
                        if(!trace.StartSolid){raised=at+(raised-at)*trace.Fraction;trace=GTraceWorld.HandlerTrace(raised,mins,maxs,at,0x3ff,mask);at=raised+(at-raised)*trace.Fraction;}
                        G_SetOrigin(swapped,[at.X,at.Y,at.Z]);Vector3 angle=ItemVector(item+GE.r_currentAngles);
                        ItemVector(swapped+GE.r_currentAngles,angle);ItemVector(swapped+GE.s_apos+12,angle);SV_LinkEntity(swapped);
                    }
                }
            }
            if(!G_GivePlayerWeapon(ps,weapon,0,mem.U32(item+GL.entityState_s.renderOptions)))return;
            for(uint i=0;i<2;++i)
            {
                uint data=item+ItemStorage+i*12,w=mem.U32(data+8);if((w&0xff)==0 || !T6BgWeaponsPs.PlayerHasWeapon(ps,w))continue;
                int clip=mem.I32(data+4);if(clip>=0)T6BgWeaponsAmmo.SetAmmoInClip(WeaponDefs,ps,w,clip);
                ItemAddAmmo(ps,w,mem.I32(data),clip==-1);
            }
            ev=0xb;remove=true;
        }
        else
        {
            bool exact=T6BgWeaponsPs.PlayerHasWeapon(ps,weapon),accepted=false,remaining=false,grenade=false;
            for(uint i=0;i<2;++i)
            {
                uint data=item+ItemStorage+i*12,w=mem.U32(data+8);if((w&0xff)==0)continue;
                uint compatible=T6BgWeaponsPs.PlayerHasWeapon(ps,w)?w:ps.HeldWeapons.FirstOrDefault(h=>(h.Weapon&0xff)==(w&0xff))?.Weapon??0;
                if((compatible&0xff)==0)continue;
                grenade|=WeaponDefs.Def(w).weapType==T6WeapType.WEAPTYPE_GRENADE;
                int got=ItemAddAmmo(ps,compatible,mem.I32(data)+(exact?mem.I32(data+4):0),false);
                if(got!=0){accepted=true;int pool=mem.I32(data)-got;mem.I32(data)=Math.Max(pool,0);if(pool<0)mem.I32(data+4)=Math.Max(0,mem.I32(data+4)+pool);}
                remaining|=mem.I32(data)>0 || mem.I32(data+4)>0;
            }
            if(accepted)ev=0xc;
            remove=(grenade&&!remaining)||(exact&&accepted);
        }
        if(ev!=0)
        {
            if(mem.I32(client+GC.sess+(uint)GL.clientSession_t.predictItemPickup)!=0)T6PmoveEvents.AddPredictableEvent(ps,ev,(int)weapon);
            StorePlayerState(player,ps);
            if(mem.I32(client+GC.sess+(uint)GL.clientSession_t.predictItemPickup)==0)
            {
                int sequence=mem.I16(client+GL.playerState_s.unpredictableEventSequence),slot=sequence&3;
                mem.I32(client+GL.playerState_s.unpredictableEvents+(uint)slot*4)=ev;
                mem.U32(client+GL.playerState_s.unpredictableEventParms+(uint)slot*4)=weapon;
                mem.I16(client+GL.playerState_s.unpredictableEventSequence)=(short)((sequence+1)&0xff);
            }
            if(swapped==0)GscVm.Scr_AddUndefined(inst);else Scr_AddEntity(swapped);
            Scr_AddEntity(player);GscVm.Scr_NotifyNum(inst,mem.I32(item+GE.s_number),0,scr_const["trigger"],2);
            if(!touched && (def.weapType is not T6WeapType.WEAPTYPE_GRENADE and not T6WeapType.WEAPTYPE_MINE || (int)def.offhandClass==0))G_SelectWeapon(ps.ClientNum,weapon);
        }
        if(remove)G_FreeEntity(item);
    }
    Vector3 ItemVector(uint address) => new(mem.F32(address), mem.F32(address + 4), mem.F32(address + 8));
    void ItemVector(uint address, Vector3 value)
    { mem.F32(address)=value.X; mem.F32(address+4)=value.Y; mem.F32(address+8)=value.Z; }

    // g_items.cpp 0059c2c0. Constants verified in the server image: .1, 1, .01, .5 and 20.
    void G_RunItem(uint ent)
    {
        uint tr = ent + GE.s_pos;
        int ground = mem.I16(ent + GL.entityState_s.groundEntityNum);
        byte type = mem.U8(tr);
        if (ground == 0x3ff || mem.U8(T6GameMemory.Ent(ground) + GE.s_pos) != 0)
        {
            if (type == 10) return;
            if (type is not 6 and not 13 && (mem.I32(ent + GL.gentity_t.spawnflags) & 1) == 0)
            {
                mem.U8(tr)=6; mem.I32(tr+4)=level_time;
                ItemVector(tr+12,EntOrigin(ent)); ItemVector(tr+24,Vector3.Zero);
            }
        }
        if (mem.U8(tr)==0 || mem.U32(ent+GL.gentity_t.tagInfo)!=0) { G_RunThink(ent); return; }
        Span<float> evaluated=stackalloc float[3]; BG_EvaluateTrajectory(tr,level_time+50,evaluated);
        Vector3 start=EntOrigin(ent), end=new(evaluated[0],evaluated[1],evaluated[2]);
        uint mask=mem.U32(ent+GE.clipmask); if(mask==0) mask=0x491;
        if((end-start).LengthSquared()<.1f) end.Z-=1f;
        ushort owner=mem.U16(ent+GL.gentity_t.r+GL.entityShared_t.ownerNum);
        int pass=owner==0?0x3ff:owner-1;
        Vector3 mins=ItemVector(ent+GE.r_mins),maxs=ItemVector(ent+GE.r_maxs);
        T6Trace trace=GTraceWorld.HandlerTrace(start,mins,maxs,end,pass,mask);
        Vector3 hit=end;
        if(trace.Fraction<1f)
        {
            hit=start+(end-start)*trace.Fraction;
            if(!trace.AllSolid && trace.Fraction<.01f && trace.Normal.Z<.5f)
            {
                end+=trace.Normal*(1f-Vector3.Dot(trace.Normal,end-start));
                trace=GTraceWorld.HandlerTrace(hit,mins,maxs,end,pass,mask);
                hit+=(end-hit)*trace.Fraction;
            }
            mem.U8(tr)=4; mem.I32(tr+4)=level_time; mem.I32(tr+8)=50;
            ItemVector(tr+12,start); ItemVector(tr+24,(hit-start)*20f);
        }
        ItemVector(ent+GE.r_currentOrigin,hit); SV_LinkEntity(ent); G_RunThink(ent);
        if(mem.U8(ent+GE.r_inuse)==0 || trace.Fraction>=.01f) return;
        if(trace.Normal.Z>0f && SV_PointContents(hit,-1,0x80000000)==0)
        {
            OrientItemToGround(ent,trace.Normal, (mem.U32(ent+GL.entityState_s.weapon)&0xff)!=0);
            G_SetOrigin(ent,[hit.X,hit.Y,hit.Z]);
            int id=TraceEntityHitId(trace); mem.I16(ent+GL.entityState_s.groundEntityNum)=(short)id;
            mem.U32(T6GameMemory.Ent(id)+GE.flags)|=0x100000; SV_LinkEntity(ent);
        }
        else G_FreeEntity(ent);
    }

    // G_OrientItemToGround 0059c0e0; G_BounceCorpse uses the same basis without the weapon's +90 roll.
    void OrientItemToGround(uint ent, Vector3 normal, bool weaponRoll)
    {
        T6View.AngleVectors(ItemVector(ent+GE.r_currentAngles),out var forward,out _,out _);
        Vector3 y=Vector3.Cross(normal,forward),x=Vector3.Cross(y,normal);
        Span<float> axis=stackalloc float[9] { x.X,x.Y,x.Z,y.X,y.Y,y.Z,normal.X,normal.Y,normal.Z };
        Span<float> angles=stackalloc float[3]; GscBuiltinsCommon.AxisToAngles(axis,angles);
        if(weaponRoll) angles[2]+=90f;
        Vector3 value=new(angles[0],angles[1],angles[2]);
        uint tr=ent+GE.s_apos; mem.U8(tr)=0; mem.I32(tr+4)=0;mem.I32(tr+8)=0;
        ItemVector(tr+12,value);ItemVector(tr+24,Vector3.Zero);ItemVector(ent+GE.r_currentAngles,value);
    }
}
