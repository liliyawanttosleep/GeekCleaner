"""Checks src/en.txt against every L.T / L.F key in the source.
usage: python tools/lang-check.py [-m list missing] [-c drop unused entries]
Expect: missing 0, stale 0 (the two CJK lines are intended: the language name and a bilingual label)."""
import re,os,sys
R=os.path.join(os.path.dirname(os.path.abspath(__file__)),'..','src','')
sys.stdout.reconfigure(encoding='utf-8')
CJK=re.compile(r'[\u3000-\u303f\u3400-\u9fff\uff00-\uffef]')
keys=[]
for f in sorted(os.listdir(R)):
    if not f.endswith('.cs') or f in('SelfTest.cs','Lang.cs'): continue
    s=open(R+f,encoding='utf-8-sig').read()
    keys+=[m for m in re.findall(r'L\.[TF]\((?:[^()"]*\? )?"((?:[^"\\]|\\.)*)"',s)]
    keys+=[m for m in re.findall(r'L\.F\([^"()]*\? "(?:[^"\\]|\\.)*" : "((?:[^"\\]|\\.)*)"',s)]
    if f=='Knowledge.cs':
        for m in re.finditer(r'^\s*R\(@?"(?:[^"\\]|\\.|"")*", "([^"]*)", "([^"]*)"',s,re.M): keys+=[m.group(1),m.group(2)]
        keys+=re.findall(r'"([^"]+)"',re.search(r'Groups = \{(.*?)\}',s).group(1))
        keys+=['游戏','商店应用','其他']
s=open(R+'Lang.cs',encoding='utf-8').read(); keys+=re.findall(r'\bT\("([^"]*)"',s)
keys=[k for k in dict.fromkeys(keys) if CJK.search(k)]
en={}
for l in open(R+'en.txt',encoding='utf-8-sig'):
    l=l.rstrip('\r\n')
    if ' = ' in l and l[0]!='#':
        a,b=l.split(' = ',1); en[a]=b
def enc(k):  # key as written in en.txt: visible leading/trailing spaces
    return re.sub(r'^ +| +$',lambda m:'␣'*len(m.group(0)),k.replace('\\"','"'))
if __name__=='__main__':
    miss=[k for k in keys if enc(k) not in en]
    if '-m' in sys.argv:
        for k in miss: print(enc(k))
    bad=0
    for k in keys:
        v=en.get(enc(k))
        if v is None: continue
        if sorted(set(re.findall(r'\{\d+[^}]*\}',k)))!=sorted(set(re.findall(r'\{\d+[^}]*\}',v))): print('PLACEHOLDER',k,'=>',v); bad+=1
        if CJK.search(v): print('CJK',k,'=>',v); bad+=1
        if v.count('\\n')!=k.count('\\n'): print('NEWLINE',k,'=>',v)
    stale=[k for k in en if k not in set(map(enc,keys))]
    print('keys',len(keys),'missing',len(miss),'bad',bad,'stale',len(stale))
    if '-c' in sys.argv: # drop stale
        open(R+'en.txt','w',encoding='utf-8',newline='\n').write(open(R+'en.txt',encoding='utf-8').read().split('\n')[0]+'\n'+''.join(k+' = '+v+'\n' for k,v in en.items() if k not in stale))
