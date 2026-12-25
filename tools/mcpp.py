"""长期存活的 MCP 客户端助手：一个进程里连续调用多个工具。"""
import json, os, subprocess, threading, time, queue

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


class Mcp:
    def __init__(self, timeout=240):
        env = os.environ.copy()
        env.setdefault("TEKLA_MCP_TOOLSETS", "core,model,analytics,scripting")
        self.p = subprocess.Popen([SERVER], stdin=subprocess.PIPE, stdout=subprocess.PIPE,
                                  stderr=subprocess.PIPE, cwd=os.path.dirname(SERVER), env=env)
        self.q = queue.Queue()
        self.timeout = timeout
        self._id = 0
        threading.Thread(target=self._rd, args=(self.p.stdout,), daemon=True).start()
        threading.Thread(target=self._rd, args=(self.p.stderr,), daemon=True).start()
        self._rpc("initialize", {"protocolVersion": "2025-06-18", "capabilities": {},
                                 "clientInfo": {"name": "mcpp", "version": "1.0"}})
        self._send({"jsonrpc": "2.0", "method": "notifications/initialized"})

    def _rd(self, stream):
        for line in iter(stream.readline, b""):
            self.q.put(line.decode("utf-8", "replace").rstrip("\n"))

    def _send(self, obj):
        self.p.stdin.write((json.dumps(obj, ensure_ascii=False) + "\n").encode("utf-8"))
        self.p.stdin.flush()

    def _rpc(self, method, params, timeout=None):
        self._id += 1
        mid = self._id
        self._send({"jsonrpc": "2.0", "id": mid, "method": method, "params": params})
        end = time.time() + (timeout or self.timeout)
        while time.time() < end:
            try:
                line = self.q.get(timeout=1)
            except queue.Empty:
                continue
            line = line.strip()
            if not line.startswith("{"):
                continue
            try:
                obj = json.loads(line)
            except Exception:
                continue
            if obj.get("id") == mid:
                return obj
        return None

    def call(self, tool, args=None, timeout=None):
        r = self._rpc("tools/call", {"name": tool, "arguments": args or {}}, timeout)
        if r and "result" in r:
            txt = "".join(c.get("text", "") for c in r["result"].get("content", []))
            return txt
        return json.dumps(r, ensure_ascii=False)[:500] if r else "TIMEOUT"

    def tools(self):
        r = self._rpc("tools/list", {})
        return (r or {}).get("result", {}).get("tools", [])

    def close(self):
        try:
            self.p.terminate()
        except Exception:
            pass
