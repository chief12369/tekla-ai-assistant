# -*- coding: utf-8 -*-
"""用 ctypes 发送键鼠，不改变窗口大小。"""
import ctypes, time

u = ctypes.windll.user32

VK = {'ctrl': 0x11, 'shift': 0x10, 'alt': 0x12, 'esc': 0x1B, 'space': 0x20,
      'enter': 0x0D, 'tab': 0x09, 'f11': 0x7A}
KEYEVENTF_KEYUP = 0x0002


def vk_of(k):
    k = k.lower()
    if k in VK:
        return VK[k]
    if len(k) == 1:
        return ord(k.upper())
    raise ValueError(k)


def key_down(vk):
    u.keybd_event(vk, 0, 0, 0)


def key_up(vk):
    u.keybd_event(vk, 0, KEYEVENTF_KEYUP, 0)


def combo(*keys):
    """依次按下并反向抬起，例如 combo('ctrl','a') 或 combo('shift','space')。"""
    vks = [vk_of(k) for k in keys]
    for v in vks:
        key_down(v)
        time.sleep(0.05)
    time.sleep(0.08)
    for v in reversed(vks):
        key_up(v)
        time.sleep(0.05)


def press(k, n=1, delay=0.15):
    v = vk_of(k)
    for _ in range(n):
        key_down(v); time.sleep(0.05); key_up(v); time.sleep(delay)


def click(x, y, pause=0.15):
    u.SetCursorPos(int(x), int(y))
    time.sleep(0.15)
    u.mouse_event(0x0002, 0, 0, 0, 0)
    time.sleep(0.06)
    u.mouse_event(0x0004, 0, 0, 0, 0)
    time.sleep(pause)


def drag(x1, y1, x2, y2, steps=12, pause=0.02):
    u.SetCursorPos(int(x1), int(y1)); time.sleep(0.1)
    u.mouse_event(0x0002, 0, 0, 0, 0); time.sleep(0.05)
    for i in range(1, steps + 1):
        u.SetCursorPos(int(x1 + (x2 - x1) * i / steps), int(y1 + (y2 - y1) * i / steps))
        time.sleep(pause)
    u.mouse_event(0x0004, 0, 0, 0, 0)
