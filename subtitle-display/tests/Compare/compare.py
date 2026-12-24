"""Checks of recorded runs. Numbers and times only.

compare.py                                    self test
compare.py <timing.csv> [--limit MS] [--min N]   delay samples of --timing, matched by sample number. Default limit 300 ms for
                                              samples that add up to two rows, always 1000 ms for longer bursts (AC2.3).
                                              --min: at least so many painted samples of up to two rows
compare.py <sent.jsonl> <seen.jsonl> [A B]    sentences sent and shown; A..B: milliseconds of a fault to leave out
Exit code 0: nothing missing, repeated, late or out of order.
"""
import json,sys,statistics
from collections import Counter
REASON={1:'replaced',2:'timeout',3:'closed',4:'scrolled_out'}
BURST=1000

def compare(sent,seen,start=-1,end=-1):
    fault=[x['n'] for x in sent if start<=x['ms']<=end]
    want=[x['n'] for x in sent if x['n'] not in fault]
    actual=[n for n in seen if n not in fault]
    counts=Counter(actual)
    return dict(missing=sorted(set(want)-set(actual)),duplicate=sorted(k for k in counts if counts[k]>1),
                order=[b for a,b in zip(actual,actual[1:]) if b<a],unexpected=sorted(set(actual)-set(want)),fault=fault)

def timing(lines,limit=300,least=1):
    """Each page must settle every sample that was received while it was open, exactly once: painted, or named as not
    shown. Words replaced before a paint and words of a page that closed were never on screen; they are counted, not
    passed off as fast. A sample without a line, with two lines, without confirmation in time or over the limit fails.
    The program writes the lines in the order of the events, so everything above the line of a closing page counts."""
    received,order,opened,closed,settled,delays,summary={},{},{},{},{},{},None
    for at,line in enumerate(lines):
        r=line.strip().split(',')
        if r==['']:continue
        kind=int(r[0])
        if kind==2:summary=int(r[1]);continue
        if kind==0:received[int(r[1])]=float(r[3]);order[int(r[1])]=at;continue
        page=int(r[5])
        if kind==5:opened[page]=float(r[3])
        elif kind==6:closed[page]=at
        else:
            n=int(r[1]);settled.setdefault(page,Counter())[n]+=1
            delays.setdefault(int(r[6]) if kind==3 else 0,[]).append((float(r[4]),n,page,int(r[7]) if len(r)>7 else 1))
    missing,repeated,extra=[],[],[]
    for page,start in opened.items():
        want={n for n,t in received.items() if start<=t and order[n]<closed.get(page,float('inf'))}
        have=settled.get(page,Counter())
        missing+=[(page,n) for n in sorted(want-set(have))]
        repeated+=[(page,n) for n,c in sorted(have.items()) if c>1]
        extra+=[(page,n) for n in sorted(set(have)-set(received))]
    painted=sorted(d for d,*_ in delays.get(0,[]))
    plain=sorted(d for d,*_,rows in delays.get(0,[]) if rows<=2)
    bursts=sorted(d for d,*_,rows in delays.get(0,[]) if rows>2)
    over=[(p,n,d) for d,n,p,rows in delays.get(0,[]) if not 0<=d<=(limit if rows<=2 else max(limit,BURST))]
    out=dict(pages=len(opened),received=len(received),painted=len(painted),
             not_shown={name:len(delays.get(k,[])) for k,name in REASON.items()},
             missing=len(missing),missing_samples=missing[:20],repeated=len(repeated),repeated_samples=repeated[:20],unknown=len(extra)+len(set(settled)-set(opened)),
             over_limit=len(over),over_samples=over[:20],limit=limit,
             median=round(statistics.median(painted),3) if painted else None,maximum=plain[-1] if plain else None,
             samples=len(plain),bursts=dict(n=len(bursts),limit=max(limit,BURST),maximum=bursts[-1] if bursts else None))
    out['ok']=bool(opened and painted) and len(plain)>=least and summary==len(painted) and not(missing or repeated or extra or over or set(settled)-set(opened)) and not delays.get(2)
    return out

def selftest():
    d=compare([dict(n=i,ms=i) for i in range(5)],[0,2,2,4,3])
    assert d['missing']==[1] and d['duplicate']==[2] and d['order']==[3]
    def run(*rows,painted=None):
        n=sum(r.startswith('1,') for r in rows) if painted is None else painted
        return timing(['5,0,0,1000,0,1,0',*rows,f'2,{n},0,0,0'])
    a,b='0,1,0,1010,0','0,2,0,1020,0'
    good=run(a,b,'1,1,3,1040,30,1,0','1,2,3,1040,20,1,0')
    assert good['ok'] and good['painted']==2 and good['maximum']==30
    lone=run(a,b,'1,2,3,1040,20,1,0');assert not lone['ok'] and lone['missing_samples']==[(1,1)]        # two received, one receipt
    assert run(a,b,'3,1,2,1040,30,1,1','1,2,3,1040,20,1,0')['ok']                                        # replaced before a paint
    assert not run(a,b,'3,1,2,3040,2030,1,2','1,2,3,1040,20,1,0')['ok']                                  # never confirmed
    assert run(a,'1,1,3,1040,30,1,0','1,1,4,1050,40,1,0')['repeated']==1
    slow=run(a,'1,1,3,1400,390,1,0');assert not slow['ok'] and slow['over_limit']==1
    assert not run(a,'1,1,3,1000,-10,1,0')['ok'] and not run(a,'1,1,3,1040,30,1,0',painted=2)['ok'] and not run()['ok']
    late='0,2,0,1950,0'                                                                                  # 50 ms before the page closed
    assert run(a,late,'1,1,3,1040,30,1,0','6,0,0,2000,0,1,0')['missing_samples']==[(1,2)]
    assert run(a,late,'1,1,3,1040,30,1,0','3,2,0,2000,50,1,3','6,0,0,2000,0,1,0')['ok']
    assert run(a,'1,1,3,1040,30,1,0','6,0,0,2000,0,1,0','0,3,0,2001,0')['ok']                            # after it closed
    long=run(a,'1,1,3,1510,500,1,0,5');assert not long['ok'] and long['samples']==0                      # a burst alone says nothing about AC2.1
    assert run(a,b,'1,1,3,1510,500,1,0,5','1,2,3,1040,20,1,0,2')['ok'] and not run(a,b,'1,1,3,2011,1001,1,0,5','1,2,3,1040,20,1,0,2')['ok']
    assert not run(a,'1,1,3,1400,390,1,0,2')['ok']
    assert run('0,9,0,900,0',a,'1,1,3,1040,30,1,0')['ok']                                                # received before the page opened
    two=timing([a.replace('1010','1100'),'5,0,0,1000,0,1,0','5,0,0,1000,0,2,0','1,1,3,1120,20,1,0','2,1,0,0,0'])
    assert two['missing_samples']==[(2,1)]                                                               # the second page counts as well
    print(json.dumps(dict(selftest='ok')))

if __name__=='__main__':
    if len(sys.argv)==1:selftest()
    elif sys.argv[1].endswith('.csv'):
        limit=float(sys.argv[sys.argv.index('--limit')+1]) if '--limit' in sys.argv else 300
        least=int(sys.argv[sys.argv.index('--min')+1]) if '--min' in sys.argv else 1
        result=timing(open(sys.argv[1],encoding='utf-8-sig'),limit,least)
        print(json.dumps(result));sys.exit(0 if result['ok'] else 1)
    else:
        sent=[json.loads(x) for x in open(sys.argv[1],encoding='utf-8-sig')]
        data=[json.loads(x) for x in open(sys.argv[2],encoding='utf-8-sig')]
        fail=False
        for i,prefix in enumerate(['en-','tr-']):
            seen=[];last=set()
            for snap in data:
                if 'rows' not in snap:continue
                values=[int(n) for r in snap['rows'] if r['id'].startswith(prefix) for n in (r.get('n') or [])]
                seen.extend(n for n in values if n not in last);last=set(values)
            result=compare([r for r in sent if r['channel']==i],seen,*map(int,sys.argv[3:5]))
            print(json.dumps(result));fail|=any(v for k,v in result.items() if k!='fault')
        sys.exit(int(fail))
