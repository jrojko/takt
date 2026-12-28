"""Runtime test of tests/verify/Tree.takt: D-120 - parameters, locals, results and edges of nested activations.
argv: <host:port> <project dir>"""
import sys

from mosaic_sim import Plc, find_map, settle
p=Plc(sys.argv[1], find_map(sys.argv[2]))
ch={1:[2,3],2:[4,5],3:[],4:[],5:[6],6:[]}
def Sum(n,d): return d*100+n+sum(Sum(c,d+1) for c in ch[n])
def Path(n): return f"{n}("+"".join(Path(c) for c in ch[n])+")"
def Path2(n):
    r=""
    for c in ch[n]: r=f"{r}<{Path2(c)}{n}>"
    return f"{n}{r}"
def Max(n,m):
    r=max(m,n)
    for c in ch[n]: r=Max(c,Max(c,r)+1)
    return r
def Arr(n,k):
    a=[1,2,3,4]; a[k%4]+=n
    return sum(Arr(c,k+1) for c in ch[n])+a[0]+a[1]*10+a[2]*100+a[3]*1000
def Find(n,w):
    if n==w: return 1
    for c in ch[n]:
        f=Find(c,w)
        if f: return f+1
    return 0
def Def(n,x=7): return x+sum(Def(c,n)*10+Def(c) for c in ch[n])
A={"a1":(1,["b1","b2"]),"b1":(2,["a2"]),"b2":(3,[]),"a2":(4,[])}
def W(n,d): return A[n][0]*d+sum(W(c,d+1)+d for c in A[n][1])
c0=p.get("G_CYCLES"); settle(.5); p.check("the PLC runs",p.get("G_CYCLES")>c0)
for n,e in (("SUMR",Sum(1,1)),("SUMBAD",0),("MAXR",Max(1,0)),("TOTALR",6),("OUTBAD",0),("ARRR",Arr(1,0)),("FINDR",Find(1,6)*10+Find(1,9)),("DEFR",Def(1,2)),("INDR",W("a1",1))):
    v=p.get("G_"+n); p.check(f"{n} = {e}",v==e,v)
for n,e in (("PATHR",Path(1)),("PATH2R",Path2(1))):
    v=p.get_str("G_"+n,60); p.check(f"{n} = {e}",v==e,v)
e0=p.get("G_EDGER")
p.check("Any/Lit false",(p.get("G_ANYR"),p.get("G_PROPR"))==(False,False))
for i in (1,2):
    p.set("G_INPUT",True); settle(); p.check(f"edge {i}: 6 instances",p.get("G_EDGER")==e0+6*i,p.get("G_EDGER"))
    p.check("Any/Lit true from a leaf",(p.get("G_ANYR"),p.get("G_PROPR"))==(True,True)); p.set("G_INPUT",False); settle()
p.finish()
