namespace T6.Game;

internal sealed partial class T6ServerGame
{
    // g_utils_mp.cpp 00601640: detach one matching model/tag, compact all nineteen slots and collision bits.
    bool G_EntDetach(uint ent,string modelName,uint tagName)
    {
        uint modelId=sl.SL_FindLowercaseString(Z(modelName));
        if(modelId==0 || modelId==EmptyScrConst)return false;
        for(uint i=0;i<19;++i)
        {
            ushort model=mem.U16(ent+GL.gentity_t.attachModelNames+i*2);
            if(mem.U16(ent+GL.gentity_t.attachTagNames+i*2)!=tagName
                || sv_configstrings[0x436+model]!=modelId)continue;
            mem.U16(ent+GL.gentity_t.attachModelNames+i*2)=0;
            sl.Scr_SetString(ref mem.U16(ent+GL.gentity_t.attachTagNames+i*2),0);
            for(uint j=i;j<18;++j)
            {
                mem.U16(ent+GL.gentity_t.attachModelNames+j*2)=mem.U16(ent+GL.gentity_t.attachModelNames+(j+1)*2);
                mem.U16(ent+GL.gentity_t.attachTagNames+j*2)=mem.U16(ent+GL.gentity_t.attachTagNames+(j+1)*2);
                uint bit=1u<<(int)j,nextBit=bit<<1;
                ref uint flags=ref mem.U32(ent+GL.gentity_t.attachIgnoreCollision);
                flags=(flags&nextBit)==0?flags&~bit:flags|bit;
            }
            mem.U16(ent+GL.gentity_t.attachModelNames+36)=0;
            mem.U16(ent+GL.gentity_t.attachTagNames+36)=0;
            mem.U32(ent+GL.gentity_t.attachIgnoreCollision)&=~(1u<<18);
            G_DObjUpdate(ent);
            return true;
        }
        return false;
    }

    // riotshield_server.cpp 0087f0a0; t6mp refresh entry 00589770. Called even with no shield in inventory.
    uint G_RefreshRiotshieldAttach(uint ent)
    {
        uint client=mem.U32(ent+GE.client);
        var ps=LoadPlayerState(ent);
        bool hasShield=ps.HeldWeapons.Any(h=>(h.Weapon&0xff)!=0 && WeaponDefs.Def(h.Weapon).weapType==T6WeapType.WEAPTYPE_RIOTSHIELD);
        bool carrying=WeaponDefs.Def(ps.WeaponData).weapType==T6WeapType.WEAPTYPE_RIOTSHIELD;
        uint left=scr_const["tag_weapon_left"],back=scr_const["tag_stowed_back"];
        if(!G_EntDetach(ent,"t6_wpn_shield_carry_world",left))G_EntDetach(ent,"t6_wpn_shield_stow_world",back);
        mem.U32(client+GL.playerState_s.otherFlags)&=~0x80u;
        if(!hasShield)return 0;
        mem.U32(client+GL.playerState_s.otherFlags)|=0x80;
        uint tag=carrying?left:back;
        for(uint i=0;i<19;++i)
        {
            uint slot=ent+GL.gentity_t.attachModelNames+i*2;
            if(mem.U16(slot)!=0)continue;
            int model=G_ModelIndex(carrying?"t6_wpn_shield_carry_world":"t6_wpn_shield_stow_world");
            if(model!=0)
            {
                mem.U16(slot)=(ushort)model;
                sl.Scr_SetString(ref mem.U16(ent+GL.gentity_t.attachTagNames+i*2),tag);
                G_DObjUpdate(ent);UpdatePlayerModel(ent);
            }
            break;
        }
        return tag;
    }
}
