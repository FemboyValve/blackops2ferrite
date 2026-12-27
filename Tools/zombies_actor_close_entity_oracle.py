"""Unchanged paired ZM close-entity/player-push differential fixtures.

No code patches or call hooks. This is isolated CPU execution, not gameplay.
Handle allocator infoIndex is normalized to the port's documented zero index;
all other bytes of both actors, three entities and three sentients are retained.
"""
import hashlib, json, os, pathlib, struct, sys
import capstone
root = pathlib.Path(__file__).resolve().parents[1]
image = pathlib.Path('E:/GhidraProj/ida-t6zm/t6zm.exe')
digest = hashlib.sha256(image.read_bytes()).hexdigest()
assert digest == '293647b8c9adac63a54eb21f1add24ca5aee8c0219814409b6c84c4bf457e2ce'
os.environ['T6MP_EXE'] = str(image)
sys.path.insert(0, str(root / 'Tests/ViewOracle'))
from t6mp_image import T6mpImage
output = root.parents[1] / 'build/t6-town-20261009/actor-close-entity'
output.mkdir(parents=True, exist_ok=True)
auth=T6mpImage();dis=capstone.Cs(capstone.CS_ARCH_X86,capstone.CS_MODE_32)
authentication=dict(image=str(image),sha256=digest,
    abi={'008fa180':'EAX=actor; returns normally without stack arguments',
         '008fa030':'EDI=actor,ESI=player; no stack arguments',
         '00483270':'ECX=actor; EAX=boolean',
         '0051b190':'EDX=actor sentient,ECX=player sentient; forwards current claimed node to006c6280'},
    routines={f'{a:08x}':dict(bytes=auth.read(a,size).hex(),sha256=hashlib.sha256(auth.read(a,size)).hexdigest(),
        disassembly=[f'{i.address:08x} {i.mnemonic} {i.op_str}' for i in dis.disasm(auth.read(a,size),a)])
        for a,size in [(0x8fa180,0x1ef),(0x8fa030,0x147),(0x483270,0x69),(0x51b190,0x12),(0x61a7e0,0xd)]},
    constants={f'{a:08x}':auth.rf(a)[0] for a in [0xc55a3c,0xc0a248,0xc083d0,0xc81c54,0xc81c58,0xc81c5c,0xc81c60,0xc81c64,0xc81c68,0xc3e258,0xc310cc,0xbe308c,0xbe6db8]})
(output/'authentication.json').write_text(json.dumps(authentication,indent=2))
cases = []
def case(name, **kw):
    data = dict(name=name, distance=10., otherActor=False, pile=False, reciprocal=False,
                path=0, anim=0, pileUp=False, look=-1., client=False, team=2,
                dontAvoid=0, trace=0x2000000, state=1, velocity=0., playerX=0., health=100)
    data.update(kw); cases.append(data)
case('null', distance=None, client=True)
for distance in [0., 29.999, 30., 37.499, 37.5, 37.501, float('nan')]:
    for reciprocal in [False, True]:
        case('distance-%s-reciprocal-%s' % (distance, reciprocal), distance=distance,
             otherActor=True, reciprocal=reciprocal)
case('near-pile', otherActor=True, pile=True, reciprocal=True)
for path in [-1,0,1]:
    for look in [-1.,0.,1.,float('nan')]:
        case('path-%s-dot-%s' % (path,look), distance=30.,path=path,anim=1,look=look)
case('pileup-preserves',distance=30.,path=1,anim=1,pileUp=True)
for args in [dict(),dict(health=0),dict(team=1),dict(dontAvoid=1),dict(trace=0),dict(state=2),
             dict(playerX=80.),dict(playerX=80.,velocity=-800.),dict(playerX=1.,velocity=800.)]:
    case('player-%s' % len(cases),client=True,**args)
results=[]
for data in cases:
    o=T6mpImage(); a=o.alloc(0x2720); b=o.alloc(0x2720)
    entities=0x21c56c0; sentients=0x2334658
    own=entities+20*0x31c; close=entities+21*0x31c; player=entities
    o.write(entities,bytes(1024*0x31c));o.write(sentients,bytes(3*0x8c))
    # Genuine incoming handle allocator, initialized as a normal free chain.
    o.write(0x2189ce8,bytes(1024*2));o.write(0x218a580,bytes(64*8));o.w32(0x218a4e8,1)
    for i in range(1,63): o.write(0x218a580+i*8+4,struct.pack('<H',i+1))
    d=o.alloc(0x60);o.w32(d+0x10,6);o.w32(d+0x18,1);o.w32(0x25ba46c,d)
    o.w32(0x233ca84,entities)
    o.w32(a+4,own);o.w32(a+8,sentients);o.w32(own+0x158,a);o.w32(own+0x15c,sentients)
    o.w32(sentients,own);o.w32(sentients+4,2)
    o.w32(a+0x984,data['dontAvoid']);o.w32(a+0x1bf8,data['trace']);o.w32(a+0x10,data['state'])
    o.w32(a+0x528,data['anim']);o.write(a+0x8c0,struct.pack('<h',data['path']))
    o.wf(a+0x8e8,data['look'],0.)
    if data['pileUp']:o.w32(a+0x97c,b)
    if data['distance'] is not None:
        o.wf(close+0x134,data['distance'],0.,0.)
        if data['otherActor']:o.w32(close+0x158,b)
        if data['pile']:o.w32(b+0x980,own)
        o.call(0x5ab590,[close],regs={'ecx':a+0x9b0})
        if data['reciprocal']:o.call(0x5ab590,[own],regs={'ecx':b+0x9b0})
    if data['client']:
        c=o.alloc(0x57f8);o.w32(player+0x154,c);o.w32(player+0x15c,sentients+0x8c)
        o.w32(sentients+0x8c,player);o.w32(sentients+0x90,data['team'])
        o.w32(player+0x1a8,data['health']);o.wf(player+0x134,data['playerX'],0.,0.)
        o.wf(c+0x34,data['velocity'],0.,0.)
        o.write(own+0xfa,b'\x40');o.wf(own+0x10c,15.,15.,70.)
    ranges=[('actor',a,0x2720),('otherActor',b,0x2720),('ownEntity',own,0x31c),
            ('closeEntity',close,0x31c),('playerEntity',player,0x31c),('sentients',sentients,3*0x8c)]
    if data['client']: ranges.append(('client',c,0x57f8))
    def records():
        values={name:bytearray(o.read(address,size)) for name,address,size in ranges}
        for name in ['actor','otherActor']:values[name][0x9b2:0x9b4]=b'\0\0'
        return values
    before=records();o.call(0x8fa180,regs={'eax':a});after=records()
    differences={k:[i for i in range(len(v)) if before[k][i]!=v[i]] for k,v in after.items()}
    assert all(not differences[k] for k in ['ownEntity','closeEntity','playerEntity','sentients'])
    if data['client']: assert not differences['client']
    assert all(set(differences[k]) <= {0x9b0,0x9b1} for k in ['actor','otherActor'])
    results.append(dict(input=data,closeNumber=struct.unpack_from('<H',after['actor'],0x9b0)[0],
                        reciprocalNumber=struct.unpack_from('<H',after['otherActor'],0x9b0)[0],
                        changedOffsets=differences,wholeRecordSha256={k:hashlib.sha256(v).hexdigest() for k,v in after.items()}))
second=entities+0x31c; second_client=o.alloc(0x57f8); second_sentient=sentients+0x118
o.w32(second+0x154,second_client);o.w32(second+0x15c,second_sentient)
o.w32(second_sentient,second);o.w32(second_sentient+4,2)
o.wf(second+0x134,35.,0.,0.);o.wf(player+0x134,80.,0.,0.);o.wf(c+0x34,0.,0.,0.)
o.w32(d+0x18,2);o.call(0x5ab590,[second],regs={'ecx':a+0x9b0})
multi_ranges=ranges+[('secondPlayer',second,0x31c),('secondClient',second_client,0x57f8)]
multi_before={k:o.read(p,size) for k,p,size in multi_ranges}
o.call(0x8fa180,regs={'eax':a})
multi_after={k:o.read(p,size) for k,p,size in multi_ranges}
assert struct.unpack_from('<H',multi_after['actor'],0x9b0)[0]==2
multi=dict(unchangedRoutineExecuted=True,hooks=[],closeNumber=2,
           changedOffsets={k:[i for i in range(len(v)) if multi_before[k][i]!=v[i] and not (k=='actor' and i in [0x9b2,0x9b3])] for k,v in multi_after.items()},
           wholeRecordSha256={k:hashlib.sha256(v).hexdigest() for k,v in multi_after.items()})
assert all(not v for v in multi['changedOffsets'].values())
o.w32(d+0x18,1);o.w32(second+0x15c,0)
# Genuine paired node transfer: registered actor node owner, permanent claim,
# actual original notification with an initialized empty variable hash table,
# original Path_ForceClaimNode, Path_RelinquishNode and Path_ClaimNode execution.
# The empty script table represents no listeners; no notify hook or code patch.
n=o.alloc(0x90);o.write(n+0x38,b'\xff\xff\xff\xff');o.w32(sentients+0x64,n)
o.w32(n+0x48,0x7fffffff);o.w32(0x233d218,100)
o.w32(a+0x2b0,99);o.write(sentients+0x70,b'\x01')
o.wf(a+0x998,0.,0.);o.wf(player+0x134,80.,0.,0.);o.wf(c+0x34,0.,0.,0.)
hash_table=o.alloc(0x80000)
for instance in range(2):o.w32(0x2defb00+instance*0x200,hash_table)
o.call(0x5a22b0,[sentients],regs={'ecx':n+0x44})
o.call(0x5ab590,[close],regs={'ecx':a+0x9b0})
transfer_ranges=ranges+[('node',n,0x90),('scriptVariableHash',hash_table,0x80000)]
def transfer_records():
    values={name:bytearray(o.read(address,size)) for name,address,size in transfer_ranges}
    for name in ['actor','otherActor']:values[name][0x9b2:0x9b4]=b'\0\0'
    values['node'][0x46:0x48]=b'\0\0'
    return values
before=transfer_records();o.call(0x8fa180,regs={'eax':a});after=transfer_records()
claim_runs=[('permanent-claim-transfer',False,before,after)]
transfer=dict(unchangedRoutineExecuted=True,hooks=[],nodeAddress=n,
              scriptNotificationPolicy='original owner executed with initialized empty variable hash table',
              changedBytes={k:[[i,v[i]] for i in range(len(v)) if before[k][i]!=v[i]] for k,v in after.items()},
              wholeRecordSha256={k:hashlib.sha256(v).hexdigest() for k,v in after.items()})
assert o.r32(sentients+0x64)==0 and o.r32(sentients+0x8c+0x64)==n
assert struct.unpack_from('<H',after['node'],0x44)[0]==2
assert all(not transfer['changedBytes'][k] for k in ['ownEntity','closeEntity','playerEntity','client','scriptVariableHash'])
# Restore the complete genuine pre-call state, including incoming allocator
# lists, before executing a fresh unchanged-original horizontal NaN claim case.
# The actor contact still succeeds and replaces the close handle; node transfer
# and notification must be skipped by the ordered225>=distance comparison.
# Re-register entity handles through the real allocator to avoid stale lists.
o.call(0x5ab590,[0],regs={'ecx':a+0x9b0})
o.call(0x5a22b0,[0],regs={'ecx':n+0x44})
for name,address,size in transfer_ranges:
    if name not in ['actor','otherActor','node']:o.write(address,bytes(before[name]))
o.write(a,bytes(before['actor']));o.write(b,bytes(before['otherActor']))
o.write(a+0x9b0,b'\0\0\0\0')
o.write(n,bytes(before['node']));o.write(n+0x44,b'\0\0\0\0')
o.call(0x5a22b0,[sentients],regs={'ecx':n+0x44})
o.call(0x5ab590,[close],regs={'ecx':a+0x9b0})
o.wf(a+0x998,float('nan'),0.)
nan_before=transfer_records();o.call(0x8fa180,regs={'eax':a});nan_after=transfer_records()
assert o.r32(sentients+0x64)==n and o.r32(sentients+0x8c+0x64)==0
assert struct.unpack_from('<H',nan_after['actor'],0x9b0)[0]==1
assert all(nan_before[k]==nan_after[k] for k in ['sentients','node','scriptVariableHash','client'])
claim_runs.append(('horizontal-NaN-claim-rejected',True,nan_before,nan_after))
nan_claim=dict(unchangedRoutineExecuted=True,hooks=[],
              changedBytes={k:[[i,v[i]] for i in range(len(v)) if nan_before[k][i]!=v[i]] for k,v in nan_after.items()},
              wholeRecordSha256={k:hashlib.sha256(v).hexdigest() for k,v in nan_after.items()})
report=dict(image=str(image),sha256=digest,hooks=[],patches=[],unchangedRoutineExecuted=True,
            routine='008fa180',playerProducer='008fa030',cases=results,
            normalization='only allocator-private handle infoIndex bytes zeroed',
            claimTransferDifferential=True,claimTransfer=transfer,horizontalNaNClaim=nan_claim,multiClient=multi,gameplayAcceptance=False)
(output/'oracle.json').write_text(json.dumps(report,indent=2,allow_nan=True))
def csfloat(v):
    if v is None:return '0f'
    if v!=v:return 'float.NaN'
    return repr(v)+'f'
lines=['namespace T6.Game;','internal sealed partial class T6ServerGame','{',
       '    sealed record ActorCloseFixture(string Name, bool Handle, float Distance, bool OtherActor, bool Pile, bool Reciprocal, short Path, int Anim, bool PileUp, float Look, bool Client, int Team, int DontAvoid, int Trace, int State, float Velocity, float PlayerX, int Health, int CloseResult, bool ReciprocalResult);',
       '    static readonly ActorCloseFixture[] ActorCloseFixtures = [']
for r in results:
    v=r['input']; vals=[json.dumps(v['name']),str(v['distance'] is not None).lower(),csfloat(v['distance'])]
    vals += [str(v[k]).lower() for k in ['otherActor','pile','reciprocal']]
    vals += [str(v['path']),str(v['anim']),str(v['pileUp']).lower(),csfloat(v['look']),str(v['client']).lower()]
    vals += [str(v[k]) for k in ['team','dontAvoid','trace','state']]+[csfloat(v['velocity']),csfloat(v['playerX']),str(v['health'])]
    # Result identities: 0=null,1=original close,2=player.
    vals += [str({0:0,22:1,1:2}[r['closeNumber']]),str(r['reciprocalNumber']!=0).lower()]
    lines.append('        new('+', '.join(vals)+'),')
lines += ['    ];',
          '    sealed record ActorCloseClaimPatch(string Record, int Offset, byte[] Bytes, string Relocation);',
          '    sealed record ActorCloseClaimFixture(string Name, bool NaN, ActorCloseClaimPatch[] Patches);',
          '    static readonly ActorCloseClaimFixture[] ActorCloseClaimFixtures = [']
for name,nan,claim_before,claim_after in claim_runs:
    lines.append('        new('+json.dumps(name)+', '+str(nan).lower()+', [')
    for record in claim_after:
        if record=='scriptVariableHash':continue
        pairs=[(record,claim_before[record],claim_after[record])]
        if record=='sentients':
            pairs=[('self',claim_before[record][:0x8c],claim_after[record][:0x8c]),
                   ('playerSentient',claim_before[record][0x8c:0x118],claim_after[record][0x8c:0x118])]
        for rec,old,new in pairs:
            relocations={'actor':[(0x9b0,4,'playerHandle')],
                         'self':[(0x64,4,'zero')],
                         'playerSentient':[(0x64,4,'node')],
                         'node':[(0x44,4,'playerSentientHandle')]}.get(rec,[])
            covered=set()
            for offset,width,symbol in relocations:
                if old[offset:offset+width]==new[offset:offset+width]:continue
                covered.update(range(offset,offset+width))
                lines.append(f'            new({json.dumps(rec)}, {offset}, [], {json.dumps(symbol)}),')
            for offset,value in enumerate(new):
                if offset in covered or old[offset]==value:continue
                lines.append(f'            new({json.dumps(rec)}, {offset}, [{value}], ""),')
    lines.append('        ]),')
lines += ['    ];','}']
(root/'Source/BlackOps2CSharp/Server/GActorCloseEntityOracle.g.cs').write_text('\n'.join(lines)+'\n')
print(json.dumps(dict(cases=len(results)+3,hooks=[],unchangedRoutineExecuted=True,output=str(output/'oracle.json'))))
