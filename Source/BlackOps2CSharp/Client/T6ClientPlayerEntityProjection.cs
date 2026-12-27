using System.Buffers.Binary;

namespace T6.Game;

// BG_PlayerStateToEntityState, t6mp004ea960, with snap=0 and handler=0.
// Owns both images: event sequence bookkeeping never mutates a server PS.
internal static class T6ClientPlayerEntityProjection
{
    internal static byte[] Project(byte[] ps, byte[]? previous, IT6WeaponDefs defs)
    {
        if(ps.Length!=GL.playerState_s.Size)throw new InvalidDataException("Invalid client player-state image.");
        byte[] s=previous?.ToArray()??new byte[GL.entityState_s.Size];
        if(s.Length!=GL.entityState_s.Size)throw new InvalidDataException("Invalid client entity-state image.");
        int P(int at)=>BinaryPrimitives.ReadInt32LittleEndian(ps.AsSpan(at));
        uint U(int at)=>unchecked((uint)P(at));
        short H(int at)=>BinaryPrimitives.ReadInt16LittleEndian(ps.AsSpan(at));
        float F(int at)=>BitConverter.ToSingle(ps,at);
        void W(int at,uint value)=>BinaryPrimitives.WriteUInt32LittleEndian(s.AsSpan(at),value);
        void I(int at,int value)=>W(at,unchecked((uint)value));
        void S(int at,int value)=>BinaryPrimitives.WriteInt16LittleEndian(s.AsSpan(at),unchecked((short)value));
        void V(int at,float value)=>I(at,BitConverter.SingleToInt32Bits(value));
        const int l=GL.entityState_s.lerp,u=l+GL.LerpEntityState.u;
        int client=P(GL.playerState_s.clientNum);
        foreach(var pair in new[]{(GL.LerpEntityState.pos,GL.playerState_s.origin),(GL.LerpEntityState.apos,GL.playerState_s.viewangles)})
        {
            int at=l+pair.Item1;s[at+GL.trajectory_t.trType]=1;
            I(at+GL.trajectory_t.trTime,0);I(at+GL.trajectory_t.trDuration,0);
            s.AsSpan(at+GL.trajectory_t.trDelta,12).Clear();
            if(pair.Item1==GL.LerpEntityState.pos||((U(GL.playerState_s.eFlags)&0x300)==0&&P(GL.playerState_s.vehicleState+GL.PlayerVehicleState.entity)==0x3ff))
                ps.AsSpan(pair.Item2,12).CopyTo(s.AsSpan(at+GL.trajectory_t.trBase));
        }
        I(u+4,H(GL.playerState_s.movementDir));
        uint flags=U(GL.playerState_s.eFlags);
        W(l+GL.LerpEntityState.eFlags,(flags&~0xc0000u)|(P(GL.playerState_s.pm_type)>=10?0x40000u:0)|((U(GL.playerState_s.pm_flags)&0x10)!=0?0x80000u:0));
        W(l+GL.LerpEntityState.eFlags2,U(GL.playerState_s.eFlags2));
        W(l+GL.LerpEntityState.clientFields,U(GL.playerState_s.entityStateClientFields));
        I(GL.entityState_s.un2,H(GL.playerState_s.legsAnim));I(GL.entityState_s.un2+4,H(GL.playerState_s.torsoAnim));
        V(u,F(GL.playerState_s.leanf));
        if((flags&0x300)!=0)S(GL.entityState_s.otherEntityNum,H(GL.playerState_s.viewlocked_entNum));
        S(GL.entityState_s.eType,(U(GL.playerState_s.otherFlags)&6)==0?5:1);s[GL.entityState_s.clientNum]=unchecked((byte)client);
        uint weapon=U(GL.playerState_s.weapon),melee=U(GL.playerState_s.meleeWeapon),stowed=U(GL.playerState_s.stowedWeapon);
        uint primary=defs.Def(weapon).inventoryType==T6InventoryType.WEAPINVENTORY_ALTMODE?U(GL.playerState_s.lastWeaponAltModeSwitch):weapon;
        int Held(uint w)
        {
            if(w==0||(w&255)==0)return -1;
            for(int n=0;n<15;n++){int at=GL.playerState_s.heldWeapons+n*28;if(U(at)==w)return at;}return -1;
        }
        uint Options(uint w)=>Held(w) is >=0 and var at?U(at+4):0;
        byte Model(uint w)=>Held(w) is >=0 and var at?ps[at+25]:(byte)0;
        I(u+8,P(GL.playerState_s.moveType));W(u+12,primary);W(u+16,stowed);W(u+20,U(GL.playerState_s.offHandWeapon));W(u+24,melee);
        W(GL.entityState_s.weapon,weapon);W(GL.entityState_s.lastStandPrevWeapon,U(GL.playerState_s.lastStandPrevWeapon));
        S(GL.entityState_s.groundEntityNum,P(GL.playerState_s.groundEntityNum));s[GL.entityState_s.weaponModel]=Model(weapon);
        uint so=Options(stowed);W(GL.entityState_s.renderOptions,(Options(primary)&0xf80fffffu)|((so>>15&31)<<22)|((so&0x6000)<<7));
        s[u+28]=(byte)(Options(melee)&127);s[u+29]=Model(melee);s[u+33]=(byte)(so&127);
        int heat=Held(weapon) is >=0 and var held?(int)(F(held+8)*.01f*255f):0;s[u+34]=(byte)Math.Clamp(heat,0,255);
        int target=P(GL.playerState_s.viewHeightTarget);
        bool aims=target==0x16?P(GL.playerState_s.waterlevel)==0:target==0xb;
        if(!aims){V(0x98,0);V(0x9c,0);}
        else
        {
            float factor=1;
            if(P(GL.playerState_s.viewHeightLerpTime)!=0)
            {
                int lt=P(GL.playerState_s.viewHeightLerpTarget),down=P(GL.playerState_s.viewHeightLerpDown);
                int denominator=lt==0xb?600:lt==0x28?(down!=0?200:400):200;
                factor=(float)(P(GL.playerState_s.commandTime)-P(GL.playerState_s.viewHeightLerpTime))/denominator;
                if(!(factor>=0))factor=0;else if(factor>1)factor=1;if(down==0)factor=1-factor;
            }
            float Norm(float a){float t=a*(1f/360f);return(t-T6Angles.SseFloor(t+.5f))*360f;}
            V(0x98,Norm(F(GL.playerState_s.fTorsoPitch))*factor);V(0x9c,Norm(F(GL.playerState_s.fWaistPitch))*factor);
            s[0x77]=unchecked((byte)(int)((double)T6Angles.Normalize360(F(GL.playerState_s.proneDirection))*(double)(1f/360f)*255));
        }
        Events(GL.playerState_s.predictableEventSequence,GL.playerState_s.predictableEventSequenceOld,GL.playerState_s.predictableEvents,GL.playerState_s.predictableEventParms);
        Events(GL.playerState_s.unpredictableEventSequence,GL.playerState_s.unpredictableEventSequenceOld,GL.playerState_s.unpredictableEvents,GL.playerState_s.unpredictableEventParms);
        void Events(int sequence,int old,int events,int parms)
        {
            int seq=H(sequence),start=H(old);if(seq+64<start)start=unchecked((short)(start-256));
            for(int n=start;n<seq;n++)
            {
                int ev=P(events+(n&3)*4);
                // Paired handler0 playerEvent slot010498d4 is NULL.
                if(ev==0||Array.IndexOf(ServerOnly,ev)>=0||Array.IndexOf(SingleClient,ev)>=0)continue;
                int es=BinaryPrimitives.ReadUInt16LittleEndian(s.AsSpan(GL.entityState_s.eventSequence)),slot=es&3;
                s[GL.entityState_s.events+slot]=unchecked((byte)ev);W(GL.entityState_s.eventParms+slot*4,U(parms+(n&3)*4));
                S(GL.entityState_s.eventSequence,(es+1)&255);
            }
            BinaryPrimitives.WriteInt16LittleEndian(ps.AsSpan(old),unchecked((short)seq));
        }
        // 004eaa21 clears the entire four-byte eventParm union, including its
        // retained bytes. Clearing only the first byte leaks the prior image.
        s.AsSpan(GL.entityState_s.eventParm,4).Clear();I(GL.entityState_s.loopSoundId,P(GL.playerState_s.loopSoundId));S(GL.entityState_s.loopSoundFade,P(GL.playerState_s.loopSoundFade));
        if((flags&0x4000)!=0){S(GL.entityState_s.otherEntityNum,H(GL.playerState_s.viewlocked_entNum));s[u+31]=(byte)P(GL.playerState_s.vehicleAnimBoneIndex);s[u+32]=(byte)P(GL.playerState_s.vehiclePos);s[u+30]=(byte)P(GL.playerState_s.vehicleType);}
        return s;
    }
    static readonly int[] ServerOnly=[0x28,0x17,0x16,0x1d];
    static readonly int[] SingleClient=[8,9,10,0xea,0x31,0x10,0x11,0x31,0x37,0x43,0x44];
}
