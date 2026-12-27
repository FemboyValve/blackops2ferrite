import os,sys,struct
sys.path.insert(0,os.path.join(os.path.dirname(__file__),'..','ViewOracle'))
from t6mp_image import T6mpImage
t=T6mpImage();world=t.alloc(64);nodes=t.alloc(144*48);smooth=t.alloc(288)
t.w32(0xd70874,world);t.w32(world+8,48);t.w32(world+12,nodes);t.w32(world+32,smooth)
path=t.alloc(0x414);start=t.alloc(12);goal=t.alloc(12);find=t.alloc(0x40)
t.w32(find,path);t.w32(find+4,start);t.w32(find+8,goal);t.w32(find+12,nodes);t.w32(find+16,nodes+3*144);t.w32(find+36,1023);t.w32(find+40,1)
t.write(0x24e59cc,struct.pack('<H',65535))
def graph(edges,positions):
 t.write(nodes,bytes(144*48));t.write(path,bytes(0x414))
 for i,pos in enumerate(positions):
  n=nodes+i*144;t.wf(n+24,*pos);links=t.alloc(16*max(1,len(edges.get(i,[]))));out=edges.get(i,[])
  t.write(n+60,struct.pack('<H',len(out)));t.write(n+104,struct.pack('<h',len(out)));t.w32(n+64,links)
  for j,(target,cost) in enumerate(out):t.wf(links+j*16,cost);t.write(links+j*16+4,struct.pack('<H',target))
 t.w32(path+0x408,1023);t.wf(start,*positions[0]);t.wf(goal,*positions[-1])
def run():
 r=t.call(0x64d6a0,[],regs={'ecx':find});length=struct.unpack('<h',t.read(path+0x380,2))[0];route=[struct.unpack('<i',t.read(path+i*28+24,4))[0] for i in range(length)];return r,route
for name,edges,pos in [('equal',{0:[(1,1),(2,1)],1:[(3,1)],2:[(3,1)]},[(-100,0,0),(0,0,0),(0,0,0),(0,0,0)]),('euclid',{0:[(1,1),(2,1)],1:[(3,1)],2:[(3,1)]},[(0,0,0),(100,0,0),(0,100,0),(200,0,0)])]:
 graph(edges,pos);result=run();assert result == (1,[3,2,0] if name=='equal' else [3,1,0]),(name,result)

edges={0:[(1,1),(2,1)],1:[(3,1)],2:[(3,1)]};pos=[(-100,0,0),(0,0,0),(0,0,0),(0,0,0)]
for name in ['spawn200','usercount','minuse','nopatrol','linkfilter']:
 graph(edges,pos)
 t.w32(0x2366b78,t.fake_dvar(2,300))
 if name=='spawn200':t.w32(nodes+2*144+4,0x200)
 if name=='usercount':t.write(nodes+2*144+110,struct.pack('<h',1))
 if name=='minuse':t.wf(nodes+2*144+52,20000)
 if name=='nopatrol':t.write(nodes+2*144+12,struct.pack('<H',65535))
 if name=='linkfilter':
  t.w32(path+0x3d0,0x20000)
  for i in [0,1]:t.write(t.r32(nodes+i*144+64)+8,b'\x08')
 result=run();assert result==(1,[3,1,0]),(name,result)
print('unchanged client: seven complete FindPath/publication transactions PASS')
