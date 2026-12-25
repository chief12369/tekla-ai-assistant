# -*- coding: utf-8 -*-
"""DPI-aware full screen screenshot with optional crop rect (physical pixels)."""
import ctypes
import sys
from PIL import ImageGrab

try:
    ctypes.windll.shcore.SetProcessDpiAwareness(2)
except Exception:
    try:
        ctypes.windll.user32.SetProcessDPIAware()
    except Exception:
        pass

out = sys.argv[1]
img = ImageGrab.grab(all_screens=True)
if len(sys.argv) >= 6:
    x, y, w, h = map(int, sys.argv[2:6])
    img = img.crop((x, y, x + w, y + h))
img.save(out)
print("saved", out, img.size)
