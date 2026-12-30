"""python3 auswertung.py <folder with the runs>: GPU time per pass and phase, clock and memory of the scene extent measurement."""
import glob, os, re, statistics as st, sys
NAMES={1:'clear',2:'shadow',3:'shadow',4:'sky',5:'terrain',6:'props',15:'composite',101:'march',102:'resolve',103:'composite',16:'legacy',17:'legacy',18:'legacy',19:'output',20:'rain',9:'present'}
OPTICAL={'composite','march','resolve'}
def q(v,p): v=sorted(v); return v[min(len(v)-1,int(len(v)*p))]
def rows(path):
    origin=freq=None; pending=[]
    for line in open(path,encoding='utf-8-sig'):
        if line.startswith('#'):
            print('  ',line.strip()); origin=int(re.search(r'origin=(\d+)',line)[1]); freq=int(re.search(r'qpcFrequency=(\d+)',line)[1]); continue
        f=line.strip().split(';'); passes={}
        for item in f[7:]:
            k,v=item.split('='); n=NAMES.get(int(k),k); passes[n]=passes.get(n,0)+float(v)
        yield (int(f[0])-origin)/freq,f[2],f[3],f[4]=='1' and f[5]=='1',float(f[6]),passes
for run in sorted(d for d in glob.glob(sys.argv[1]+'/*') if os.path.exists(d+'/paesse.csv')):
    print('==',os.path.basename(run))
    console=open(run+'/konsole.txt',encoding='utf-8-sig').read()
    phases=[(m[2],float(m[1])-float(m[3]),float(m[1]),m[4]) for m in re.finditer(r'^([\d.]+) PHASE (\S+) ([\d.]+)s shown=([\d.]+)fps',console,re.M)]
    gpu=[tuple(map(float,m)) for p in glob.glob(run+'/roh/*probe.log') for m in re.findall(r'^([\d.]+) GPU (\d+), (\d+), [\d.]+, P\d+, (\d+)',open(p,encoding='utf-8-sig').read(),re.M)]
    data=list(rows(run+'/paesse.csv'))
    for name,a,b,fps in phases:
        part=[r for r in data if a<=r[0]<=b]
        if len(part)<5: continue
        clocks=[g[2] for g in gpu if a<=g[0]<=b]; memory=[g[3] for g in gpu if a<=g[0]<=b]; total=[r[4] for r in part]
        keys=sorted({k for r in part for k in r[5]}); med={k:st.median(r[5].get(k,0) for r in part) for k in keys}
        opt=st.median(sum(v for k,v in r[5].items() if k in OPTICAL) for r in part); clock=st.median(clocks) if clocks else 0
        print(f"  {name:13} {part[0][1]:>10} clouds={sum(r[3] for r in part)/len(part):.0%} n={len(part)} p50={st.median(total):.2f} p95={q(total,.95):.2f} effects={opt:.2f} world={st.median(total)-opt:.2f} fps={fps} clock={clock:.0f} mem={max(memory,default=0):.0f} at1740={st.median(total)*clock/1740:.2f} | "+' '.join(f'{k}={v:.2f}' for k,v in med.items() if v>=.02))
