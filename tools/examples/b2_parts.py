# -*- coding: utf-8 -*-
"""在 PortalFrame_Final 中创建作业要求的其余零件：ZJ 柱脚底板、LZ 梁柱节点、NT 牛腿、LL 梁梁节点、DCL 吊车梁、LT 屋面檩条。"""
import json, sys
import os
sys.path.insert(0, os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
from mcpp import Mcp

MODEL = os.environ.get('TEKLA_MODEL_PATH', r'C://TeklaStructuresModels//PortalFrame_Final')
MAT = 'S440J2H'
YS = [0, 6000, 12000, 18000]
XS = [0, 18000]

parts = []

# ---- 柱脚底板 ZJ：600x600x30，顶面 Z=0（板体 Z=-30~0）----
for x in XS:
    for y in YS:
        parts.append(dict(kind='plate', name='ZJ', class_='11', profile='PL30', material='S355JR',
                          contour=[dict(x=x-300, y=y-300, z=-30), dict(x=x+300, y=y-300, z=-30),
                                   dict(x=x+300, y=y+300, z=-30), dict(x=x-300, y=y+300, z=-30)]))
# ---- 梁柱节点 LZ：柱顶端板 460(Y) x 800(Z) x 20，贴柱外翼缘 ----
for y in YS:
    # 左柱 X=0，外翼缘 X=+150，板向 +X 厚 20
    parts.append(dict(kind='plate', name='LZ', class_='12', profile='PL20', material=MAT,
                      contour=[dict(x=150, y=y-230, z=5700), dict(x=150, y=y+230, z=5700),
                               dict(x=150, y=y+230, z=6500), dict(x=150, y=y-230, z=6500)]))
    # 右柱 X=18000，外翼缘 X=17850，板向 -X 厚 20（反序点）
    parts.append(dict(kind='plate', name='LZ', class_='12', profile='PL20', material=MAT,
                      contour=[dict(x=17850, y=y-230, z=6500), dict(x=17850, y=y+230, z=6500),
                               dict(x=17850, y=y+230, z=5700), dict(x=17850, y=y-230, z=5700)]))
# ---- 牛腿 NT：柱内侧 HEB200 悬臂，顶面 Z=4500，伸出 800 ----
for y in YS:
    parts.append(dict(kind='beam', name='NT', class_='13', profile='HEB200', material=MAT,
                      start=dict(x=0, y=y, z=4400), end=dict(x=800, y=y, z=4400)))
    parts.append(dict(kind='beam', name='NT', class_='13', profile='HEB200', material=MAT,
                      start=dict(x=18000, y=y, z=4400), end=dict(x=17200, y=y, z=4400)))
# ---- 梁梁节点 LL：屋脊拼接端板 460(Y) x 440(Z) x 20，位于 X=9000 ----
for y in YS:
    parts.append(dict(kind='plate', name='LL', class_='14', profile='PL20', material=MAT,
                      contour=[dict(x=8990, y=y-230, z=6690), dict(x=8990, y=y+230, z=6690),
                               dict(x=8990, y=y+230, z=7130), dict(x=8990, y=y-230, z=7130)]))
# ---- 吊车梁 DCL：IPE450，位于 X=700 / X=17300，底 Z=4500（中线 Z=4725），沿 Y 分 3 段 ----
for x in (700, 17300):
    for i in range(3):
        parts.append(dict(kind='beam', name='DCL', class_='15', profile='IPE450', material=MAT,
                          start=dict(x=x, y=YS[i], z=4725), end=dict(x=x, y=YS[i+1], z=4725)))
# ---- 屋面檩条 LT：Z200/2.5，沿 Y 全长 18000，布置在刚架梁上翼缘 ----
def rafter_top(x):
    zc = 6000 + 0.1 * x if x <= 9000 else 6000 + 0.1 * (18000 - x)
    return zc + 200 + 100  # 梁半高 200 + 檩条半高 100

for x in [1500, 3000, 4500, 6000, 7500, 9000, 10500, 12000, 13500, 15000, 16500]:
    parts.append(dict(kind='beam', name='LT', class_='16', profile='Z200/2.5', material=MAT,
                      start=dict(x=x, y=0, z=rafter_top(x)), end=dict(x=x, y=18000, z=rafter_top(x)),
                      position=dict(rotation='TOP')))

for p in parts:
    p['class'] = p.pop('class_')

print('total parts to create:', len(parts))
m = Mcp()
r = m.call('tekla_create_beams', {'beams': parts, 'apply': True, 'expectedModelPath': MODEL}, timeout=300)
print(r[:1200])
m.close()
