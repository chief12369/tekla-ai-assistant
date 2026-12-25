# -*- coding: utf-8 -*-
"""重命名现有 41 根构件为作业要求的零件代号。"""
import json, sys
import os
sys.path.insert(0, os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
from mcpp import Mcp

MAP = {'COLUMN': 'GZ', 'RAFTER': 'GL', 'BRACE-COLUMN': 'ZC', 'BRACE-ROOF': 'SC', 'TIE': 'XG'}
MODEL = os.environ.get('TEKLA_MODEL_PATH', r'C://TeklaStructuresModels//PortalFrame_Final')

m = Mcp()
txt = m.call('tekla_list_objects', {'limit': 400})
arr = json.loads(txt)
if isinstance(arr, dict):
    arr = arr.get('objects') or arr.get('items') or []
print('objects', len(arr), list(arr[0].keys())[:20] if arr else None)
mods = []
for o in arr:
    if o.get('type') == 'Beam' and o.get('name') in MAP:
        mods.append({'guid': o['guid'], 'name': MAP[o['name']]})
print('to modify', len(mods))
r = m.call('tekla_modify_parts', {'modifications': mods, 'apply': True, 'expectedModelPath': MODEL})
print(r[:800])
m.close()
