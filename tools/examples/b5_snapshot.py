# -*- coding: utf-8 -*-
"""测试 View.CreateSnapshot 导出视图图片，并把 3D_Overview 改为三维斜视角。"""
import json, sys
import os
sys.path.insert(0, os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
from mcpp import Mcp

MODEL = os.environ.get('TEKLA_MODEL_PATH', r'C://TeklaStructuresModels//PortalFrame_Final')
m = Mcp()

code = r'''
using System;
using Tekla.Structures.Geometry3d;
using Tekla.Structures.Model.UI;

View v = ViewHandler.GetActiveView();
string info = "";
if (v == null) { info = "no active view"; }
else
{
    info += "active=" + v.Name + ";";
    // 调成 3D 视图并设斜视角（相机位于 +X,-Y,+Z 方向）
    Vector zAxis = new Vector(0.68, -0.57, 0.45);
    zAxis.Normalize();
    Vector xAxis = new Vector(0.57, 0.68, 0.0);
    xAxis.Normalize();
    Vector yAxis = zAxis.Cross(xAxis);
    yAxis.Normalize();
    v.DisplayType = View.DisplayOrientationType.DISPLAY_3D;
    v.ViewCoordinateSystem = new CoordinateSystem(new Point(0, 0, 0), xAxis, yAxis);
    bool mod = v.Modify();
    info += "modified=" + mod + ";";
    var box = new AABB(new Point(-1200, -1200, -1500), new Point(19500, 19500, 9500));
    bool zoom = ViewHandler.ZoomToBoundingBox(v, box);
    info += "zoom=" + zoom + ";";
    var st = new SnapshotSettings();
    st.WhiteBG = 1; st.Width = 1600; st.Height = 1200; st.DPI = 96; st.UseSmoothLines = 1;
    string path = @"C:\Users\Administrator\WorkBuddy\2026-12-24-22-39-26\tools\shots\snap_test.png";
    bool snap = v.CreateSnapshot(path, st, true);
    info += "snap=" + snap + ";";
}
return info;
'''
chk = json.loads(m.call('tekla_check_csharp', {'code': code}))
print('CHECK:', json.dumps({k:v for k,v in chk.items() if k!='references'},ensure_ascii=False)[:1200])
if chk.get('success'):
    res = m.call('tekla_run_csharp', {'checkId': chk['checkId'], 'expectedSha256': chk['codeSha256'],
                                      'allowMutations': True, 'expectedModelPath': MODEL, 'timeoutSeconds': 60})
    print('run:', res[-700:])
m.close()
