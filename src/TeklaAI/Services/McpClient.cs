using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace TeklaAI.Services
{
    public class McpTool
    {
        public string Name;
        public string Description;
        public JObject InputSchema;
    }

    public class McpToolResult
    {
        public bool IsError;
        public string Text;
    }

    /// <summary>
    /// MCP (Model Context Protocol) stdio 客户端：拉起 TeklaMcp.Server.exe，换行分隔 JSON-RPC 2.0 通信。
    /// </summary>
    public class McpClient : IDisposable
    {
        private readonly string _exePath;
        private readonly string _workDir;
        private Process _proc;
        private Stream _stdin;
        private readonly object _writeLock = new object();
        private readonly ConcurrentDictionary<int, TaskCompletionSource<JObject>> _pending = new ConcurrentDictionary<int, TaskCompletionSource<JObject>>();
        private int _nextId;
        private readonly SemaphoreSlim _callLock = new SemaphoreSlim(1, 1);
        private volatile bool _disposed;
        private Thread _outThread;
        private Thread _errThread;
        private readonly ConcurrentQueue<string> _errTail = new ConcurrentQueue<string>();
        private readonly string _stdoutEncoding = "utf-8";
        private volatile bool _procExited;

        public List<McpTool> Tools { get; private set; }
        public string LastError { get; private set; }
        public bool IsRunning
        {
            get
            {
                try { return _proc != null && !_proc.HasExited; } catch { return false; }
            }
        }
        public string StderrTail
        {
            get { return string.Join(" | ", _errTail.ToArray()); }
        }

        public McpClient(string exePath)
        {
            _exePath = exePath;
            _workDir = Path.GetDirectoryName(exePath);
            Tools = new List<McpTool>();
        }

        public bool Exists { get { return File.Exists(_exePath); } }

        public async Task<bool> StartAsync(string toolsetsEnv, bool readOnly, int timeoutMs = 30000)
        {
            Stop();
            LastError = null;
            _procExited = false;
            while (_errTail.TryDequeue(out _)) { }
            if (!File.Exists(_exePath))
            {
                LastError = "未找到 MCP 后端: " + _exePath;
                return false;
            }
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = _exePath,
                    WorkingDirectory = _workDir,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardInput = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    StandardOutputEncoding = Encoding.UTF8,
                    StandardErrorEncoding = Encoding.UTF8,
                };
                psi.EnvironmentVariables["TEKLA_MCP_TOOLSETS"] = toolsetsEnv;
                if (readOnly) psi.EnvironmentVariables["TEKLA_MCP_READ_ONLY"] = "1";
                else psi.EnvironmentVariables.Remove("TEKLA_MCP_READ_ONLY");

                _proc = new Process { StartInfo = psi };
                _proc.Start();
                _stdin = _proc.StandardInput.BaseStream;

                _outThread = new Thread(OutputLoop) { IsBackground = true, Name = "mcp-stdout" };
                _outThread.Start();
                _errThread = new Thread(ErrorLoop) { IsBackground = true, Name = "mcp-stderr" };
                _errThread.Start();

                Logger.Log("MCP start: " + _exePath + " | toolsets=" + toolsetsEnv + " | readonly=" + readOnly);

                var initParams = new JObject
                {
                    ["protocolVersion"] = "2025-06-18",
                    ["capabilities"] = new JObject(),
                    ["clientInfo"] = new JObject { ["name"] = "TeklaAI", ["version"] = "1.0" }
                };
                var resp = await SendRequestAsync("initialize", initParams, timeoutMs, CancellationToken.None).ConfigureAwait(false);
                if (resp == null || resp["result"] == null)
                {
                    LastError = "MCP 初始化失败：" + (resp == null ? "无响应（" + Trunc(StderrTail, 300) + "）" : resp.ToString());
                    Stop();
                    return false;
                }
                Notify("notifications/initialized", null);

                Tools = await FetchToolsAsync(timeoutMs).ConfigureAwait(false);
                Logger.Log("MCP ready, tools=" + Tools.Count);
                return true;
            }
            catch (Exception ex)
            {
                LastError = "MCP 启动异常: " + ex.Message;
                Logger.Log(LastError + " | " + ex);
                Stop();
                return false;
            }
        }

        private async Task<List<McpTool>> FetchToolsAsync(int timeoutMs)
        {
            var list = new List<McpTool>();
            string cursor = null;
            for (int page = 0; page < 20; page++)
            {
                var p = new JObject();
                if (!string.IsNullOrEmpty(cursor)) p["cursor"] = cursor;
                var resp = await SendRequestAsync("tools/list", p, timeoutMs, CancellationToken.None).ConfigureAwait(false);
                var res = resp == null ? null : resp["result"] as JObject;
                if (res == null) break;
                var arr = res["tools"] as JArray;
                if (arr != null)
                {
                    foreach (var t in arr)
                    {
                        var name = (string)t["name"];
                        if (string.IsNullOrEmpty(name)) continue;
                        list.Add(new McpTool
                        {
                            Name = name,
                            Description = (string)t["description"] ?? "",
                            InputSchema = t["inputSchema"] as JObject ?? new JObject { ["type"] = "object", ["properties"] = new JObject() }
                        });
                    }
                }
                cursor = (string)res["nextCursor"];
                if (string.IsNullOrEmpty(cursor)) break;
            }
            return list;
        }

        /// <summary>调用 MCP 工具。不会抛出异常（除取消），错误通过 McpToolResult.IsError 返回。</summary>
        public async Task<McpToolResult> CallAsync(string name, JObject args, int timeoutMs, CancellationToken ct)
        {
            if (_disposed) return Err("客户端已关闭");
            if (!IsRunning) return Err("MCP 后端未运行" + (LastError != null ? "：" + LastError : ""));
            try
            {
                await _callLock.WaitAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { return Err("操作已取消"); }
            try
            {
                if (!IsRunning) return Err("MCP 后端已退出" + (_procExited ? "（" + Trunc(StderrTail, 200) + "）" : ""));
                var p = new JObject { ["name"] = name, ["arguments"] = args ?? new JObject() };
                JObject resp;
                try
                {
                    resp = await SendRequestAsync("tools/call", p, timeoutMs, ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException) { return Err("操作已取消"); }

                if (resp == null)
                {
                    if (ct.IsCancellationRequested) return Err("操作已取消");
                    var why = _procExited ? "后端进程已退出（" + Trunc(StderrTail, 200) + "）" : "等待超时";
                    return Err("调用工具 " + name + " 失败：" + why);
                }
                var err = resp["error"];
                if (err != null && err.Type != JTokenType.Null)
                {
                    var msg = (string)err["message"] ?? err.ToString();
                    return Err("MCP 错误: " + msg);
                }
                var res = resp["result"] as JObject;
                if (res == null) return Err("MCP 返回空结果");
                bool isErr = res.Value<bool?>("isError") ?? false;
                var sb = new StringBuilder();
                var content = res["content"] as JArray;
                if (content != null)
                {
                    foreach (var c in content)
                    {
                        var type = (string)c["type"];
                        if (type == "text") sb.Append((string)c["text"] ?? "");
                        else if (type == "image") sb.Append("[图片结果（当前界面不展示）]");
                        else sb.Append("[" + type + "]");
                    }
                }
                return new McpToolResult { IsError = isErr, Text = sb.ToString() };
            }
            finally
            {
                try { _callLock.Release(); } catch { }
            }
        }

        private static McpToolResult Err(string text)
        {
            return new McpToolResult { IsError = true, Text = text };
        }

        private async Task<JObject> SendRequestAsync(string method, JObject param, int timeoutMs, CancellationToken ct)
        {
            int id = Interlocked.Increment(ref _nextId);
            var tcs = new TaskCompletionSource<JObject>(TaskCreationOptions.RunContinuationsAsynchronously);
            _pending[id] = tcs;
            try
            {
                var req = new JObject { ["jsonrpc"] = "2.0", ["id"] = id, ["method"] = method };
                if (param != null) req["params"] = param;
                WriteLine(req.ToString(Newtonsoft.Json.Formatting.None));
            }
            catch (Exception ex)
            {
                TaskCompletionSource<JObject> _;
                _pending.TryRemove(id, out _);
                Logger.Log("MCP write failed: " + ex.Message);
                return null;
            }

            var delay = Task.Delay(timeoutMs, ct);
            var done = await Task.WhenAny(tcs.Task, delay).ConfigureAwait(false);
            TaskCompletionSource<JObject> __;
            _pending.TryRemove(id, out __);
            if (done == tcs.Task) return tcs.Task.Result;
            if (ct.IsCancellationRequested) throw new OperationCanceledException(ct);
            Logger.Log("MCP timeout: " + method + " after " + timeoutMs + "ms");
            return null;
        }

        private void Notify(string method, JObject param)
        {
            try
            {
                var msg = new JObject { ["jsonrpc"] = "2.0", ["method"] = method };
                if (param != null) msg["params"] = param;
                WriteLine(msg.ToString(Newtonsoft.Json.Formatting.None));
            }
            catch (Exception ex) { Logger.Log("MCP notify failed: " + ex.Message); }
        }

        private void WriteLine(string json)
        {
            lock (_writeLock)
            {
                if (_stdin == null) throw new InvalidOperationException("stdin not open");
                var bytes = Encoding.UTF8.GetBytes(json + "\n");
                _stdin.Write(bytes, 0, bytes.Length);
                _stdin.Flush();
            }
        }

        private void OutputLoop()
        {
            try
            {
                var reader = new StreamReader(_proc.StandardOutput.BaseStream, Encoding.UTF8);
                string line;
                while ((line = reader.ReadLine()) != null)
                {
                    line = line.Trim();
                    if (line.Length == 0) continue;
                    JObject jo;
                    try { jo = JObject.Parse(line); }
                    catch { Logger.Mcp("NONJSON " + Trunc(line, 240)); continue; }
                    var idTok = jo["id"];
                    if (idTok != null && (idTok.Type == JTokenType.Integer || idTok.Type == JTokenType.String))
                    {
                        int id;
                        if (int.TryParse(idTok.ToString(), out id))
                        {
                            TaskCompletionSource<JObject> tcs;
                            if (_pending.TryRemove(id, out tcs)) tcs.TrySetResult(jo);
                        }
                    }
                    // 服务器主动通知（notifications/*）忽略即可
                }
            }
            catch (Exception ex) { Logger.Mcp("stdout loop ended: " + ex.Message); }
            finally
            {
                _procExited = true;
                FailAllPending();
            }
        }

        private void ErrorLoop()
        {
            try
            {
                var reader = _proc.StandardError;
                string line;
                while ((line = reader.ReadLine()) != null)
                {
                    Logger.Mcp(line);
                    _errTail.Enqueue(line);
                    string old;
                    while (_errTail.Count > 25) _errTail.TryDequeue(out old);
                }
            }
            catch { }
        }

        private void FailAllPending()
        {
            foreach (var kv in _pending.ToArray())
            {
                TaskCompletionSource<JObject> tcs;
                if (_pending.TryRemove(kv.Key, out tcs)) tcs.TrySetResult(null);
            }
        }

        public void Stop()
        {
            var p = _proc;
            _proc = null;
            _stdin = null;
            if (p == null) return;
            try { if (!p.HasExited) { try { p.StandardInput.Close(); } catch { } p.WaitForExit(400); } } catch { }
            try { if (!p.HasExited) p.Kill(); } catch { }
            try { p.Dispose(); } catch { }
            FailAllPending();
        }

        public void Dispose()
        {
            _disposed = true;
            try { Stop(); } catch { }
        }

        private static string Trunc(string s, int n)
        {
            if (string.IsNullOrEmpty(s)) return "";
            return s.Length <= n ? s : s.Substring(0, n) + "…";
        }
    }
}
