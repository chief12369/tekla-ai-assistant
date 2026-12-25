import json, os, subprocess, sys, threading, time, queue

def _find_server():
    env = os.environ.get("TEKLA_MCP_SERVER")
    if env and os.path.exists(env):
        return env
    here = os.path.dirname(os.path.abspath(__file__))
    for rel in (os.path.join("..", "dist", "TeklaAI-Portable", "mcp", "TeklaMcp.Server.exe"),
                os.path.join("mcp", "TeklaMcp.Server.exe")):
        p = os.path.normpath(os.path.join(here, rel))
        if os.path.exists(p):
            return p
    return os.path.normpath(os.path.join(here, "..", "dist", "TeklaAI-Portable", "mcp", "TeklaMcp.Server.exe"))


SERVER = _find_server()

def main():
    env = os.environ.copy()
    env.setdefault("TEKLA_MCP_TOOLSETS", "core,model,analytics,scripting")
    p = subprocess.Popen([SERVER], stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.PIPE,
                         cwd=os.path.dirname(SERVER), env=env)
    q = queue.Queue()
    def rd(stream, tag):
        for line in iter(stream.readline, b""):
            q.put((tag, line.decode("utf-8", "replace").rstrip("\n")))
    threading.Thread(target=rd, args=(p.stdout, "OUT"), daemon=True).start()
    threading.Thread(target=rd, args=(p.stderr, "ERR"), daemon=True).start()
    def send(obj):
        p.stdin.write((json.dumps(obj, ensure_ascii=False) + "\n").encode("utf-8")); p.stdin.flush()
    def wait_id(id_, timeout=120):
        end = time.time() + timeout
        while time.time() < end:
            try:
                tag, line = q.get(timeout=1)
            except queue.Empty:
                continue
            if tag == "ERR": continue
            line = line.strip()
            if not line: continue
            try: obj = json.loads(line)
            except Exception: continue
            if obj.get("id") == id_: return obj
        return None
    send({"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"state","version":"1.0"}}})
    wait_id(1, 60)
    send({"jsonrpc":"2.0","method":"notifications/initialized"})
    def call(i, tool, args):
        send({"jsonrpc":"2.0","id":i,"method":"tools/call","params":{"name":tool,"arguments":args}})
        r = wait_id(i, 180)
        txt = ""
        if r and "result" in r:
            for c in r["result"].get("content", []):
                txt += c.get("text", "")
        else:
            txt = json.dumps(r, ensure_ascii=False)[:300] if r else "TIMEOUT"
        return txt
    print("CONN:", call(10, "tekla_get_connection_info", {})[:300])
    print("SUMMARY:", call(11, "tekla_get_model_summary", {})[:800])
    txt = call(12, "tekla_list_objects", {"limit": 300})
    print("LIST len:", len(txt))
    try:
        arr = json.loads(txt)
        if isinstance(arr, dict): arr = arr.get("objects") or arr.get("items") or []
        from collections import Counter
        names = Counter(); profs = Counter(); classes = Counter()
        for o in arr:
            if isinstance(o, dict):
                names[o.get("name") or "-"] += 1
                profs[o.get("profile") or "-"] += 1
                classes[o.get("class") or "-"] += 1
        print("count objects:", len(arr))
        print("by name:", dict(names))
        print("by profile:", dict(profs))
        print("by class:", dict(classes))
    except Exception as e:
        print("parse fail:", e, txt[:300])
    p.terminate()

if __name__ == "__main__":
    main()
