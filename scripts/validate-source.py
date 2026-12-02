#!/usr/bin/env python3
"""Source/SQL checks available without .NET. Never describes these as a build."""
from pathlib import Path
import json
import re
import sqlite3
import xml.etree.ElementTree as ET

root = Path(__file__).resolve().parents[1]
checks = []
def passed(name):
    checks.append({"check": name, "status": "passed"})

xml_files = sorted(p for p in root.rglob('*') if p.suffix in {'.csproj', '.props', '.slnx', '.xaml', '.manifest'})
for path in xml_files:
    tree = ET.parse(path)
    if path.suffix == '.csproj':
        for node in tree.iter('ProjectReference'):
            assert (path.parent / node.attrib['Include']).is_file(), path
passed(f'{len(xml_files)} XML/project/XAML/manifest files parse; project references resolve')

desktop = root / 'src/MediaTransfer.Desktop'
events = {'Click', 'SelectionChanged', 'TextChanged', 'SelectedDateChanged', 'Sorting', 'CurrentCellChanged'}
for xaml in sorted(desktop.glob('*.xaml')):
    if xaml.stem == 'App':
        continue
    code = '\n'.join(p.read_text() for p in desktop.glob(f'{xaml.stem}.*.cs'))
    handlers = set()
    names = set()
    for element in ET.parse(xaml).iter():
        for key, value in element.attrib.items():
            if key in events:
                handlers.add(value)
                assert re.search(r'\b' + re.escape(value) + r'\s*\(', code), value
            if key.endswith('}Name'):
                assert value not in names, value
                names.add(value)
        text = element.attrib.get('Text', '')
        if text.startswith('{'):
            assert text.startswith(('{}', '{Binding', '{StaticResource', '{DynamicResource')), text
    passed(f'{xaml.name}: {len(handlers)} event handlers exist; {len(names)} control names unique; literal braces escaped')

json.loads((root / 'global.json').read_text())
passed('SDK selection JSON parses')

# Execute the exact schema and incomplete-job query from the managed implementation.
sql_source = (root / 'src/MediaTransfer.Infrastructure/SqliteBackupIndex.cs').read_text()
sql_blocks = re.findall(r'"""(.*?)"""', sql_source, flags=re.S)
assert len(sql_blocks) == 4, len(sql_blocks)
db = sqlite3.connect(':memory:')
db.executescript(sql_blocks[0])
assert db.execute('pragma user_version').fetchone()[0] == 1
cols = {r[1] for r in db.execute('pragma table_info(backups)')}
assert {'media_key', 'destination', 'asset_json', 'size', 'write_ticks', 'sha256', 'imported_at'} <= cols
passed('Exact SQLite schema executes with expected backup columns')

journal = sql_blocks[2]
args = dict(job='job1', key='asset1', device='device1', asset='{"FileName":"test.mov"}', status='Running', path=None, error=None, at='2026-09-09T00:00:00Z')
db.execute(journal, args)
incomplete = sql_blocks[3]
assert len(db.execute(incomplete, {'device':'device1'}).fetchall()) == 1
args['status'] = 'Completed'
db.execute(journal, args)
assert len(db.execute(incomplete, {'device':'device1'}).fetchall()) == 0
args.update(job='job2', status='Failed', at='2026-09-09T01:00:00Z')
db.execute(journal, args)
assert len(db.execute(incomplete, {'device':'device1'}).fetchall()) == 1
assert len(db.execute(incomplete, {'device':'other'}).fetchall()) == 0
passed('Exact journal upsert and latest-incomplete query execute, respect device scope and status changes')

insert = 'INSERT INTO backups VALUES(?,?,?,?,?,?,?)'
db.execute(insert, ('a', 'D:/Test.MOV', '{}', 2**33, 123, None, '2026-09-09'))
assert db.execute('select size from backups').fetchone()[0] == 2**33
try:
    db.execute(insert, ('b', 'd:/test.mov', '{}', 1, 123, None, '2026-09-09'))
except sqlite3.IntegrityError:
    pass
else:
    raise AssertionError('Case-insensitive destination uniqueness missing')
passed('SQLite preserves 64-bit media sizes and prevents case-insensitive duplicate destinations')

all_source = '\n'.join(p.read_text() for folder in ('src', 'native') for p in (root/folder).rglob('*') if p.suffix in {'.cs','.cpp','.hpp'})
for forbidden in ('HttpClient(', 'WebClient(', 'DeleteObjects(', 'GENERIC_WRITE'):
    assert forbidden not in all_source, forbidden
passed('Source audit found no network-client construction, source deletion or write-access request')

test_count = sum(len(re.findall(r'\bawait\s+Test\s*\(', path.read_text()))
                 for path in (root / 'tests/MediaTransfer.Tests').glob('*.cs'))
output = {
    'scope': 'Source structure and actual SQLite SQL, not managed/Windows compilation or hardware qualification',
    'checks': checks,
    'managed_test_cases_authored': test_count,
    'managed_tests_executed': False,
    'windows_build_executed': False,
    'hardware_gate': 'not run'
}
(root/'benchmarks/source-validation.json').write_text(json.dumps(output, indent=2)+'\n')
print(json.dumps(output, indent=2))
