"""自动处理 Tekla 启动/加载过程中的弹框。
用法: python auto_dialogs.py <pid> <seconds> [buttons...]
默认按钮优先级: 确认(O) 忽略(I) 是(Y) 确认 完成(F)
"""
import os, subprocess, sys, time, re

HERE = os.path.dirname(os.path.abspath(__file__))
UI = os.environ.get("UIAUTO_EXE") or os.path.normpath(os.path.join(HERE, "UiAuto", "bin", "Release", "net48", "UiAuto.exe"))

def tree(pid):
    out = subprocess.run([UI, 'tree', str(pid)], capture_output=True).stdout
    try:
        return out.decode('utf-8')
    except UnicodeDecodeError:
        return out.decode('gbk', 'replace')

def main():
    pid = sys.argv[1]
    secs = float(sys.argv[2]) if len(sys.argv) > 2 else 120
    wanted = sys.argv[3:] or ['确认(O)', '忽略(I)', '是(Y)', '确认']
    t0 = time.time()
    seen = {}
    while time.time() - t0 < secs:
        t = tree(pid)
        # 只取前若干行（弹框通常在最前面）
        head = t.splitlines()[:60]
        clicked = False
        for line in head:
            m = re.match(r'\s*Button \| (.+?) \| id=', line)
            if not m:
                continue
            name = m.group(1).strip()
            if name in wanted:
                # 防抖：同名按钮 1.5 秒内不重复点
                if time.time() - seen.get(name, 0) < 1.5:
                    continue
                seen[name] = time.time()
                r = subprocess.run([UI, 'invoke', str(pid), name], capture_output=True)
                out = r.stdout.decode('utf-8', 'replace').strip()
                print('[%5.1fs] invoke %s -> %s' % (time.time() - t0, name, out), flush=True)
                clicked = True
                time.sleep(1.0)
                break
        if not clicked:
            time.sleep(1.0)
    print('done', flush=True)

if __name__ == '__main__':
    main()
