# -*- coding: utf-8 -*-
"""对当前 Tekla 窗口：确保最大化 -> 滚轮放大视图 -> 截图裁剪保存。
用法: python stage_shot.py <out.png> [notches] [anchorX] [anchorY]
"""
import subprocess, sys, time, re, ctypes
from PIL import Image
import os

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
UI = os.environ.get("UIAUTO_EXE") or os.path.join(ROOT, "tools", "UiAuto", "bin", "Release", "net48", "UiAuto.exe")
u = ctypes.windll.user32
out = sys.argv[1]
notches = int(sys.argv[2]) if len(sys.argv) > 2 else 8
ax = int(sys.argv[3]) if len(sys.argv) > 3 else 1720
ay = int(sys.argv[4]) if len(sys.argv) > 4 else 680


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
x, y, w, h = rect
if w < 3000:
    r = subprocess.run([UI, 'clickxy', pid, str(w - 55), '20'], capture_output=True).stdout.decode('utf-8', 'replace').strip()
    print(r)
    time.sleep(3.0)
    pid, rect, line = list_win()
    print(line)
    x, y, w, h = rect

if notches:
    u.SetCursorPos(ax, ay); time.sleep(0.3)
    for i in range(abs(notches)):
        u.mouse_event(0x0800, 0, 0, 120 if notches > 0 else -120, 0)
        time.sleep(0.3)
    time.sleep(1.5)

raw = os.path.join(ROOT, "tools", "shots", "_raw_full.png")
subprocess.run([sys.executable, os.path.join(ROOT, 'tools', 'shot.py'), raw], capture_output=True)
im = Image.open(raw)
x = max(0, x); y = max(0, y); w = min(w, im.width - x); h = min(h, im.height - y)
im.crop((x, y, x + w, y + h)).save(out)
print('saved', out, (x, y, w, h))
