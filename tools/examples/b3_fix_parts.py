# -*- coding: utf-8 -*-
"""修正 NT/DCL/LT 高度，并用 tekla_create_plate 创建 ZJ / LZ / LL 板件。"""
import json, sys
import os
sys.path.insert(0, os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
from mcpp import Mcp

MODEL = os.environ.get('TEKLA_MODEL_PATH', r'C://TeklaStructuresModels//PortalFrame_Final')
MAT = 'S440J2H'
YS = [0, 6000, 12000, 18000]

m = Mcp()

# 0) 删除之前创建位置不对的 NT/DCL/LT 以及测试底板 ZJ
for nm in ('NT', 'DCL', 'LT', 'ZJ'):
    r = m.call('tekla_delete_objects', {'nameContains': nm, 'apply': True, 'limit': 100, 'expectedModelPath': MODEL})
    try:
        j = json.loads(r)
        print('delete', nm, '->', j.get('deletedCount'), j.get('outcome'))
    except Exception:
        print('delete', nm, r[:300])

# 1) 柱脚底板 ZJ: 600x600x30 顶面 Z=0 -> 中面 Z=-15
for x in (0, 18000):
    for y in YS:
        c = '; '.join('%s,%s,%s' % (px, py, -15) for px, py in ((x-300, y-300), (x+300, y-300), (x+300, y+300), (x-300, y+300)))
        r = m.call('tekla_create_plate', {'contour': c, 'profile': 'PL30', 'material': 'S355JR', 'name': 'ZJ', 'class': '11', 'apply': True, 'expectedModelPath': MODEL})
        j = json.loads(r); print('ZJ', x, y, j.get('outcome'), j.get('errors'))

# 2) 梁柱节点 LZ: 460(Y) x 800(Z) x 20 端板
for y in YS:
    # 左柱外翼缘 X=0 -> 中面 X=-10
    c = '; '.join('%s,%s,%s' % (-10, py, pz) for py, pz in ((y-230, 5700), (y+230, 5700), (y+230, 6500), (y-230, 6500)))
    r = m.call('tekla_create_plate', {'contour': c, 'profile': 'PL20', 'material': MAT, 'name': 'LZ', 'class': '12', 'apply': True, 'expectedModelPath': MODEL})
    j = json.loads(r); print('LZ L', y, j.get('outcome'), j.get('errors'))
    # 右柱外翼缘 X=18300 -> 中面 X=18310
    c = '; '.join('%s,%s,%s' % (18310, py, pz) for py, pz in ((y-230, 5700), (y+230, 5700), (y+230, 6500), (y-230, 6500)))
    r = m.call('tekla_create_plate', {'contour': c, 'profile': 'PL20', 'material': MAT, 'name': 'LZ', 'class': '12', 'apply': True, 'expectedModelPath': MODEL})
    j = json.loads(r); print('LZ R', y, j.get('outcome'), j.get('errors'))

# 3) 梁梁节点 LL: 屋脊端板 460(Y) x 440(Z) x 20，中面 X=9000
for y in YS:
    c = '; '.join('%s,%s,%s' % (9000, py, pz) for py, pz in ((y-230, 6690), (y+230, 6690), (y+230, 7130), (y-230, 7130)))
    r = m.call('tekla_create_plate', {'contour': c, 'profile': 'PL20', 'material': MAT, 'name': 'LL', 'class': '14', 'apply': True, 'expectedModelPath': MODEL})
    j = json.loads(r); print('LL', y, j.get('outcome'), j.get('errors'))

# 4) 牛腿 NT / 吊车梁 DCL / 檩条 LT（梁轴线在截面顶面，按实测修正 Z）
beams = []
for y in YS:
    beams.append(dict(kind='beam', name='NT', **{'class': '13'}, profile='HEB200', material=MAT,
                      start=dict(x=0, y=y, z=4500), end=dict(x=800, y=y, z=4500)))
    beams.append(dict(kind='beam', name='NT', **{'class': '13'}, profile='HEB200', material=MAT,
                      start=dict(x=18000, y=y, z=4500), end=dict(x=17200, y=y, z=4500)))
for x in (700, 17300):
    for i in range(3):
        beams.append(dict(kind='beam', name='DCL', **{'class': '15'}, profile='IPE450', material=MAT,
                          start=dict(x=x, y=YS[i], z=4950), end=dict(x=x, y=YS[i+1], z=4950)))
def purlin_z(x):
    zc = 6000 + 0.1 * x if x <= 9000 else 6000 + 0.1 * (18000 - x)
    return zc + 200
for x in [1500, 3000, 4500, 6000, 7500, 9000, 10500, 12000, 13500, 15000, 16500]:
    beams.append(dict(kind='beam', name='LT', **{'class': '16'}, profile='Z200/2.5', material=MAT,
                      start=dict(x=x, y=0, z=purlin_z(x)), end=dict(x=x, y=18000, z=purlin_z(x)),
                      position=dict(rotation='TOP')))
r = m.call('tekla_create_beams', {'beams': beams, 'apply': True, 'expectedModelPath': MODEL}, timeout=300)
j = json.loads(r)
print('beams created', j.get('createdCount'), 'of', j.get('plannedCount'), 'outcome', j.get('outcome'), 'errors', j.get('errors'))
m.close()
