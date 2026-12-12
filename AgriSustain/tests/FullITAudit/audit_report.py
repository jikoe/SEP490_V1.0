import openpyxl,json,re,sys,collections
from pathlib import Path
sys.stdout.reconfigure(encoding='utf-8')
src=Path(sys.argv[1]);out=Path(sys.argv[2]);out.mkdir(parents=True,exist_ok=True)
w=openpyxl.load_workbook(src,data_only=True)
cases=[]
for s in w:
    if not s.title.startswith('UC-'):continue
    headers={}
    for row in s.iter_rows(min_row=1,max_row=15):
        if any(str(c.value).strip().lower()=='test case id' for c in row):
            headers={re.sub(r'[^a-z0-9]','',str(c.value).lower()):c.column for c in row if c.value};break
    def col(prefix,default):return next((v for k,v in headers.items() if k.startswith(prefix)),default)
    for row in s:
        a=row[0].value;r=row[0].row;status=s.cell(r,headers.get('round1',6)).value
        if not isinstance(a,str) or status not in ('Passed','Failed','Pending','N/A'):continue
        cases.append(dict(sheet=s.title,row=r,id=a,status=status,
            pre=s.cell(r,col('precondition',2)).value,
            procedure=s.cell(r,col('testcaseprocedure',3)).value,
            expected=s.cell(r,col('expected',4)).value,
            date=str(s.cell(r,col('testdate',7)).value),tester=s.cell(r,col('tester',8)).value,
            note=s.cell(r,col('note',16)).value,
            mapping=s.cell(r,17).value if s.max_column>=17 else None))
(out/'workbook-cases.json').write_text(json.dumps(cases,ensure_ascii=False,indent=2),encoding='utf-8')
counts=collections.Counter(x['status'] for x in cases)
notes=collections.Counter()
for c in cases:
    if c['status']!='Passed':continue
    n=c['note'] or ''
    if not n:notes['blankNote']+=1
    if re.search(r'Verified|verified',n):notes['verifiedWord']+=1
    if re.search(r'[A-Za-z0-9_]+\.cs|Tests[.:/]',n):notes['sourceReference']+=1
    if re.search(r'QA|manual|browser|UI',n,re.I):notes['manualOrUIWord']+=1
print(json.dumps({'cases':len(cases),'statuses':counts,'noteCategories':notes,'byUC':dict(collections.Counter(c['sheet'] for c in cases))}))
