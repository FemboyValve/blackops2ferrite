"""Pairs the dedicated-server pmove routines with their t6mp counterparts (mutual best match by constant signature); run
`python xmatch.py build` once, then `python xmatch_pmove.py`. See Docs/PmoveParity.md (Image authority)."""
import sys, math
sys.argv=['x']
import xmatch
cache=xmatch.load()
S=cache['server']; T=cache['t6mp']
idfS=xmatch.idf_table(S); idfT=xmatch.idf_table(T)
def score(a,b,idf):
    ac,acalls,_,an=a; bc,bcalls,_,bn=b
    w={k:idf.get(k,8.0) for k in ac}
    tot=sum(w.values()) or 1.0
    sh=sum(v for k,v in w.items() if k in bc)
    return sh/tot*1.0/(1.0+0.15*abs(acalls-bcalls))*1.0/(1.0+0.002*abs(an-bn))
def best_s_for_t(ta):
    t=T[ta]; res=[]
    for sa,s in S.items():
        sc=score(t,s,idfT)
        if sc>0: res.append((sc,sa))
    res.sort(reverse=True)
    return res[:1]
names={}
import re
for l in open(xmatch.SERVER_MAP,errors='ignore'):
    m=re.match(r'\s*[0-9a-f]{4}:[0-9a-f]{8}\s+(\S+)\s+([0-9a-f]{8})',l)
    if m: names[int(m.group(2),16)]=m.group(1).split('@@')[0].lstrip('?')
lst='846ed0 846f70 847d70 848010 848210 8485e0 848710 848820 848b30 848c00 848e60 8490b0 849520 8498f0 849d00 849f50 84a3d0 84a6a0 84a800 84add0 84af40 84b4e0 84cf60 84d140 84faf0 84f6b0 84dad0 84efd0 84f1e0 8561d0 855ba0 8531c0 853f30 8534b0 837bc0 837d00 838140 837b20 846c00 8473c0 847970 84ac10 8506b0 83aaee 842ec0 83ad90'.split()
for h in lst:
    a=int(h,16)
    if a not in S: continue
    sa,si,res=xmatch.best(cache,a,top=1)
    if not res: continue
    sc,ta,tc,tx,tn=res[0]
    rb=best_s_for_t(ta)
    mutual = rb and rb[0][1]==sa
    print('%08x %-32s S[x%-2d n%-3d c%-2d] -> %08x sc%.2f T[x%-2d n%-3d c%-2d] %s'%(sa,names.get(sa,'?')[:32],si[1],si[2],si[0],ta,sc,tx,tn,tc,'MUTUAL' if mutual else 'one-way'))
