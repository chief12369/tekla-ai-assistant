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
TOOL = sys.argv[1] if len(sys.argv) > 1 else "schema"
ARGS = json.loads(sys.argv[2]) if len(sys.argv) > 2 else None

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
    def wait_id(id_, timeout=180):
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
    send({"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"call","version":"1.0"}}})
    wait_id(1, 60)
    send({"jsonrpc":"2.0","method":"notifications/initialized"})
    if TOOL == "schema":
        send({"jsonrpc":"2.0","id":2,"method":"tools/list"})
        r = wait_id(2, 60)
        tools = (r or {}).get("result", {}).get("tools", [])
        for t in tools:
            if t.get("name") in ("tekla_open_model",):
                print(json.dumps(t, ensure_ascii=False, indent=1)[:3000])
    else:
        send({"jsonrpc":"2.0","id":2,"method":"tools/call","params":{"name":TOOL,"arguments":ARGS or {}}})
        r = wait_id(2, 180)
        txt = ""
        if r and "result" in r:
            for c in r["result"].get("content", []):
                txt += c.get("text", "")
        else:
            txt = json.dumps(r, ensure_ascii=False) if r else "TIMEOUT"
        print(txt[:1500])
    p.terminate()

if __name__ == "__main__":
    main()
