import json,re,collections,sys,xml.etree.ElementTree as ET
from pathlib import Path
sys.stdout.reconfigure(encoding='utf-8')
root=Path(__file__).parent
cases=json.loads((root/'workbook-cases.json').read_text(encoding='utf-8'))
methods=json.loads((root/'source-methods.json').read_text(encoding='utf-8'))
tests=[m for m in methods if m['isTest'] and m['file'].startswith('tests/Integration/')]
labels=collections.defaultdict(list)
byname=collections.defaultdict(list)
for m in methods:
    if m['file'].startswith('tests/Integration/'):byname[m['name']].append(m)
for m in tests:
    attrs=' '.join(m['attributes'])
    for uc,num in re.findall(r'\[IT\s+(UC-[A-Z]+-\d+)\s+#(\d+)\]',attrs):labels[(uc,int(num))].append(m)
    for uc,grp,num in re.findall(r'IT[_-]([A-Z]+)[_-](\d+)[_-](\d+)',m['name']):labels[(f'UC-{uc}-{int(grp):02}',int(num))].append(m)

results={}
trx=Path(sys.argv[1]) if len(sys.argv)>1 else None
if trx and trx.exists():
    ns={'t':'http://microsoft.com/schemas/VisualStudio/TeamTest/2010'}
    tree=ET.parse(trx)
    ids={}
    for t in tree.findall('.//t:UnitTest',ns):
        tm=t.find('t:TestMethod',ns)
        if tm is not None:ids[t.attrib['id']]=tm.attrib['className'].split(',')[0]+'.'+tm.attrib['name']
    for t in tree.findall('.//t:UnitTestResult',ns):
        fqn=ids.get(t.attrib.get('testId'))
        if fqn:results.setdefault(fqn,[]).append(dict(name=t.attrib.get('testName'),outcome=t.attrib['outcome'],
            error=t.findtext('t:Output/t:ErrorInfo/t:Message',default='',namespaces=ns)))
    (root/'run-results.json').write_text(json.dumps(results,ensure_ascii=False,indent=2),encoding='utf-8')

rows=[]
for c in cases:
    note=c['note'] or ''
    tokens=set(re.findall(r'[A-Za-z_][A-Za-z0-9_]+',note))
    named=[m for token in tokens for m in byname.get(token,[]) if len(token)>5]
    testnamed=[m for m in named if m['isTest']]
    # Helper references are recorded separately; they do not prove execution of a test entrypoint.
    candidates=testnamed
    origin='named note' if candidates else None
    if not candidates:
        number=re.search(r'(\d+)$',c['id'])
        candidates=labels.get((c['sheet'],int(number[1])),[]) if number else []
        if candidates:origin='explicit test label (review required)'
    unique={m['fqn']:m for m in candidates}
    found=[]
    for m in unique.values():
        runs=results.get(m['fqn'],[])
        found.append(dict(fqn=m['fqn'],file=m['file'],line=m['line'],
            asserts=sum(1 for a in m['calls'] if a.startswith('Assert.') or 'ApiAssert.' in a),
            runOutcomes=dict(collections.Counter(r['outcome'] for r in runs)),
            failure=[r['error'][:1200] for r in runs if r['outcome']=='Failed']))
    scope=' '.join(str(c.get(k) or '') for k in ('procedure','expected','note'))
    ui=bool(re.search(r'clipboard|sessionStorage|localStorage|redirect|browser|UI |UI\.|screen|Screen|E2E|render|dialog|button|navigate',scope,re.I))
    browser=any('Browser' in m['name'] or 'ProcessStartInfo' in m['code'] or 'Playwright' in m['code'] for m in unique.values())
    rows.append(dict(**c,mappingOrigin=origin,mapped=found,helperReferences=[m['fqn'] for m in named if not m['isTest']],
        hasUIClaim=ui,hasMappedBrowserRun=browser))
(root/'case-evidence-matrix.json').write_text(json.dumps(rows,ensure_ascii=False,indent=2),encoding='utf-8')
passed=[r for r in rows if r['status']=='Passed']
print(json.dumps({'reportPassed':len(passed),'namedMapping':sum(r['mappingOrigin']=='named note' for r in passed),
    'labelOnlyMapping':sum(r['mappingOrigin']=='explicit test label (review required)' for r in passed),
    'noMapping':sum(not r['mapped'] for r in passed),
    'namedMappedRunFailures':[{'sheet':r['sheet'],'id':r['id'],'methods':[m['fqn'] for m in r['mapped'] if m['failure']]} for r in passed if r['mappingOrigin']=='named note' and any(m['failure'] for m in r['mapped'])],
    'noMappingByUC':dict(collections.Counter(r['sheet'] for r in passed if not r['mapped']))},ensure_ascii=False))
