# -*- coding: utf-8 -*-
"""对当前打开的 Tekla 窗口：视图内全选并缩放到选定、取消选择、最大化、全屏截图并裁剪到 Tekla 窗口区域。
用法: python snap_stage.py <输出png路径>
"""
import subprocess, sys, time, re
from PIL import Image
import os
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import pyui

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
UI = os.environ.get("UIAUTO_EXE") or os.path.join(ROOT, "tools", "UiAuto", "bin", "Release", "net48", "UiAuto.exe")
out = sys.argv[1]


def list_win():
    o = subprocess.run([UI, 'list'], capture_output=True).stdout
    try:
        s = o.decode('utf-8')
    except UnicodeDecodeError:
        s = o.decode('gbk', 'replace')
    for line in s.splitlines():
        if 'Tekla Structures' in line and 'class=Window' in line:
            m = re.search(r'pid=(\d+).*rect=(-?\d+),(-?\d+),(\d+)x(\d+)', line)
            if m:
                return m.group(1), tuple(int(v) for v in m.groups()[1:]), line
    return None, None, None


pid, rect, line = list_win()
print(line)
if not pid:
    print('NO TEKLA WINDOW'); sys.exit(1)
x, y, w, h = rect

# 1) 点击视图内部（窗口相对 650,500）
pyui.click(x + 650, y + 500)
time.sleep(0.6)
# 2) 全选 -> 缩放到选定 -> 取消选择
pyui.combo('ctrl', 'a'); time.sleep(1.3)
pyui.combo('shift', 'space'); time.sleep(2.5)
pyui.press('esc'); time.sleep(0.8)

# 3) 最大化（若尚未最大化）；UiAuto clickxy 会先还原窗口再按旧 rect 点击“最大化”按钮
if w < 3000:
    r = subprocess.run([UI, 'clickxy', pid, str(w - 55), '20'], capture_output=True).stdout.decode('utf-8', 'replace').strip()
    print(r)
    time.sleep(3.0)
    pid, rect, line = list_win()
    print(line)
    x, y, w, h = rect

# 4) 全屏截图并裁剪
raw = os.path.join(ROOT, "tools", "shots", "_raw_full.png")
subprocess.run([sys.executable, os.path.join(ROOT, 'tools', 'shot.py'), raw], capture_output=True)
im = Image.open(raw)
x = max(0, x); y = max(0, y)
w = min(w, im.width - x); h = min(h, im.height - y)
im.crop((x, y, x + w, y + h)).save(out)
print('saved', out, (x, y, w, h))
