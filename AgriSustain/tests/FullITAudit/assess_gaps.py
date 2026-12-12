import json,re,collections,csv,sys
from pathlib import Path
sys.stdout.reconfigure(encoding='utf-8')
root=Path(__file__).parent
rows=json.loads((root/'case-evidence-matrix.json').read_text(encoding='utf-8'))
methods=json.loads((root/'source-methods.json').read_text(encoding='utf-8'))
names=collections.defaultdict(list)
for m in methods:names[m['name']].append(m)
integrationFiles={Path(m['file']).name for m in methods if m['file'].startswith('tests/Integration/')}
allFiles={p.name for p in Path('tests').rglob('*.cs') if 'obj' not in p.parts and 'bin' not in p.parts}
summary=collections.Counter();ucreasons=collections.defaultdict(collections.Counter)
for r in rows:
    note=r['note'] or ''
    files=list(dict.fromkeys(re.findall(r'\b([A-Za-z0-9_.-]+\.cs)\b',note)))
    absent=[f for f in files if f not in integrationFiles]
    r['referencedFiles']=files;r['filesNotInIntegration']=absent
    r['filesAbsentInAllTests']=[f for f in files if f not in allFiles]
    foundnames=re.findall(r'\(method\s+([A-Za-z_]\w*)\)',note)
    foundnames+=re.findall(r'\.cs\s*(?:[·/]|::)\s*([A-Za-z_]\w*)',note)
    foundnames+=re.findall(r'\b\w*Tests\.([A-Za-z_]\w*)',note)
    foundnames=[n for n in dict.fromkeys(foundnames) if n not in ('cs','json')]
    r['referencedMethods']=foundnames
    r['methodsAbsentInAllTests']=[n for n in foundnames if n not in names]
    if r['status']!='Passed':category='WORKBOOK_PENDING_NOT_CHANGED'
    elif any(m['failure'] for m in r['mapped']):category='MAPPED_TEST_FAILS_NOW'
    elif not r['mapped'] and (r['filesAbsentInAllTests'] or r['methodsAbsentInAllTests']):category='REFERENCED_SOURCE_NOT_FOUND'
    elif not r['mapped']:category='NO_REPRODUCIBLE_CASE_MAPPING'
    elif r['mappingOrigin']!='named note':category='LABEL_MAPPING_PASSED_NEEDS_SCOPE_REVIEW'
    elif all(m['runOutcomes'] and set(m['runOutcomes'])=={'Passed'} for m in r['mapped']):category='NAMED_TEST_PASSED_NEEDS_SCOPE_REVIEW'
    else:category='MAPPED_TEST_HAS_NO_RUN_RESULT'
    r['auditCategory']=category
    summary[category]+=1;ucreasons[r['sheet']][category]+=1
    if r['hasUIClaim'] and not r['hasMappedBrowserRun']:
        r['uiCaveat']='Browser/UI assertions in the workbook are not established by this automated mapping; manual evidence or browser execution is required.'
    else:r['uiCaveat']=''
(root/'case-evidence-matrix.json').write_text(json.dumps(rows,ensure_ascii=False,indent=2),encoding='utf-8')
with (root/'case-evidence-matrix.csv').open('w',newline='',encoding='utf-8-sig') as f:
    writer=csv.writer(f);writer.writerow(['Use case','Case ID','Workbook row','Workbook result','Audit category','Mapping origin','Referenced test methods','Actual run outcomes','Missing source files','Missing method names','UI coverage limitation','Original note'])
    for r in rows:writer.writerow([r['sheet'],r['id'],r['row'],r['status'],r['auditCategory'],r['mappingOrigin'],
        '\n'.join(m['fqn'] for m in r['mapped']), '\n'.join(str(m['runOutcomes']) for m in r['mapped']),
        '\n'.join(r['filesAbsentInAllTests']), '\n'.join(r['methodsAbsentInAllTests']),r['uiCaveat'],r['note']])
print(json.dumps({'categories':summary,'missingSourceByUC':{uc:v.get('REFERENCED_SOURCE_NOT_FOUND',0) for uc,v in ucreasons.items() if v.get('REFERENCED_SOURCE_NOT_FOUND')},
    'unmappedWithoutNamedSourceByUC':{uc:v.get('NO_REPRODUCIBLE_CASE_MAPPING',0) for uc,v in ucreasons.items() if v.get('NO_REPRODUCIBLE_CASE_MAPPING')},
    'missingSourceExamples':[{'id':r['id'],'files':r['filesAbsentInAllTests'],'methods':r['methodsAbsentInAllTests']} for r in rows if r['auditCategory']=='REFERENCED_SOURCE_NOT_FOUND'][:8]},ensure_ascii=False))
