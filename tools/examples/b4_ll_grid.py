# -*- coding: utf-8 -*-
"""修正 LL 屋脊端板高度（板居中于梁高 6480~6940），并用 C# 重建轴网。"""
import json, sys, hashlib
import os
sys.path.insert(0, os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
from mcpp import Mcp

MODEL = os.environ.get('TEKLA_MODEL_PATH', r'C://TeklaStructuresModels//PortalFrame_Final')
MAT = 'S440J2H'
YS = [0, 6000, 12000, 18000]

m = Mcp()
r = m.call('tekla_delete_objects', {'nameContains': 'LL', 'apply': True, 'limit': 50, 'expectedModelPath': MODEL})
print('del LL', r[:120])
for y in YS:
    c = '; '.join('%s,%s,%s' % (9000, py, pz) for py, pz in ((y-230, 6480), (y+230, 6480), (y+230, 6940), (y-230, 6940)))
    r = m.call('tekla_create_plate', {'contour': c, 'profile': 'PL20', 'material': MAT, 'name': 'LL', 'class': '14', 'apply': True, 'expectedModelPath': MODEL})
    print('LL', y, json.loads(r).get('outcome'))

# ---- 轴网：C# 删除旧默认轴网并重建 ----
code = r'''
using System;
using System.Collections;
using Tekla.Structures.Model;
var m = new Model();
var sel = m.GetModelObjectSelector();
var it = sel.GetAllObjectsWithType(ModelObject.ModelObjectEnum.GRID);
int removed = 0;
while (it.MoveNext())
{
    var gg = it.Current as Grid;
    if (gg != null) { if (gg.Delete()) removed++; }
}
var g = new Grid();
g.Name = "AXIS";
g.CoordinateX = "0 9000 18000";
g.CoordinateY = "0 6000 12000 18000";
g.CoordinateZ = "0 6000 6900";
g.LabelX = "1 2 3";
g.LabelY = "A B C D";
g.LabelZ = "0 6000 6900";
g.ExtensionLeftX = 1000; g.ExtensionRightX = 1000;
g.ExtensionLeftY = 1000; g.ExtensionRightY = 1000;
g.ExtensionLeftZ = 1000; g.ExtensionRightZ = 1000;
bool ok = g.Insert();
m.CommitChanges();
return "removed=" + removed + "; inserted=" + ok + "; id=" + g.Identifier.ID;
'''
chk = m.call('tekla_check_csharp', {'code': code})
print('check:', chk[:300])
try:
    cj = json.loads(chk)
except Exception:
    cj = {}
cid = cj.get('checkId') or cj.get('id')
sha = cj.get('codeSha256') or cj.get('sha256')
if cj.get('ok') or cj.get('success') or cj.get('passed') or cj.get('compiled'):
    rr = m.call('tekla_run_csharp', {'checkId': cid, 'expectedSha256': sha, 'allowMutations': True,
                                     'expectedModelPath': MODEL, 'timeoutSeconds': 60})
    print('run:', rr[:600])
else:
    print('check failed, full:', chk[:1500])
m.close()
