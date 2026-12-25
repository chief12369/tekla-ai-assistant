using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace TeklaAI.Services
{
    public class LlmToolCall
    {
        public string Id = "";
        public string Name = "";
        public string Arguments = "{}";
    }

    public class LlmMessage
    {
        public string Role = "user";          // system | user | assistant | tool
        public string Content = "";
        public List<LlmToolCall> ToolCalls;   // assistant 用
        public string ToolCallId;             // tool 用
        public string Name;                   // tool 用（可选）
    }

    public class LlmToolDef
    {
        public string Name;
        public string Description;
        public JObject Parameters;
    }

    public class LlmStreamResult
    {
        public string Content = "";
        public string Reasoning = "";
        public List<LlmToolCall> ToolCalls = new List<LlmToolCall>();
        public string FinishReason;
        public int? PromptTokens;
        public int? CompletionTokens;
        /// <summary>实际完成本次回答的接口名称 / 模型 / Base URL。</summary>
        public string EndpointName = "";
        public string EndpointModel = "";
        public string EndpointBaseUrl = "";
        /// <summary>若发生了自动切换，这里是一句可直接展示给用户的说明；否则为空。</summary>
        public string FailoverNote = "";
    }

    public class LlmException : Exception
    {
        public int Status { get; private set; }
        public string Body { get; private set; }
        /// <summary>是否值得尝试下一个备用接口（网络错误、鉴权/额度/限流/服务端错误等）。</summary>
        public bool Retryable { get; set; }
        public LlmException(int status, string message, string body) : base(message)
        {
            Status = status;
            Body = body ?? "";
        }
    }

    public class TestResult
    {
        public bool Ok;
        public string Message;
        public int ElapsedMs;
    }

    /// <summary>OpenAI 兼容 Chat Completions 客户端（流式 SSE + 工具调用 + 多接口自动故障转移）。</summary>
    public class LlmClient
    {
        private const int ConnectTimeoutMs = 30000;
        private const int ReadTimeoutMs = 120000;
        private static readonly HttpClient Http = CreateHttp();

        private static HttpClient CreateHttp()
        {
            try
            {
                ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12 | SecurityProtocolType.Tls11 | SecurityProtocolType.Tls;
                ServicePointManager.DefaultConnectionLimit = 16;
            }
            catch { }
            var handler = new HttpClientHandler
            {
                AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
                UseProxy = true,
                Proxy = WebRequest.DefaultWebProxy,
            };
            var c = new HttpClient(handler);
            c.Timeout = Timeout.InfiniteTimeSpan;
            return c;
        }

        /// <summary>这些错误说明当前接口暂时不可用，应切换到下一个备用接口。</summary>
        public static bool IsFailoverStatus(int status)
        {
            if (status == 0) return true;              // 网络错误 / 超时
            if (status == 401 || status == 402 || status == 403 || status == 404 || status == 408 || status == 429) return true;
            if (status >= 500) return true;
            if (status == 200) return true;            // 流内返回的 error 对象
            return false;
        }

        private static JArray SerializeMessages(List<LlmMessage> msgs)
        {
            var arr = new JArray();
            foreach (var m in msgs)
            {
                var jo = new JObject { ["role"] = m.Role };
                if (m.Role == "assistant")
                {
                    jo["content"] = m.Content ?? "";
                    if (m.ToolCalls != null && m.ToolCalls.Count > 0)
                    {
                        var tcs = new JArray();
                        foreach (var tc in m.ToolCalls)
                        {
                            tcs.Add(new JObject
                            {
                                ["id"] = tc.Id,
                                ["type"] = "function",
                                ["function"] = new JObject { ["name"] = tc.Name, ["arguments"] = string.IsNullOrEmpty(tc.Arguments) ? "{}" : tc.Arguments }
                            });
                        }
                        jo["tool_calls"] = tcs;
                    }
                }
                else if (m.Role == "tool")
                {
                    jo["tool_call_id"] = m.ToolCallId ?? "";
                    jo["content"] = m.Content ?? "";
                }
                else
                {
                    jo["content"] = m.Content ?? "";
                }
                arr.Add(jo);
            }
            return arr;
        }

        private static HttpRequestMessage BuildRequest(EndpointConfig ep, double temperature, JArray messages, List<LlmToolDef> tools, bool stream, int? maxTokens)
        {
            var body = new JObject
            {
                ["model"] = ep.Model,
                ["messages"] = messages,
                ["temperature"] = temperature,
                ["stream"] = stream,
            };
            if (tools != null && tools.Count > 0)
            {
                var arr = new JArray();
                foreach (var t in tools)
                {
                    arr.Add(new JObject
                    {
                        ["type"] = "function",
                        ["function"] = new JObject
                        {
                            ["name"] = t.Name,
                            ["description"] = ToolGate.Truncate(t.Description ?? "", 1600),
                            ["parameters"] = t.Parameters ?? new JObject { ["type"] = "object", ["properties"] = new JObject() }
                        }
                    });
                }
                body["tools"] = arr;
                body["tool_choice"] = "auto";
            }
            if (maxTokens.HasValue) body["max_tokens"] = maxTokens.Value;

            var req = new HttpRequestMessage(HttpMethod.Post, ep.ChatEndpoint);
            req.Content = new StringContent(body.ToString(Formatting.None), Encoding.UTF8, "application/json");
            if (!string.IsNullOrWhiteSpace(ep.ApiKey))
            {
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", ep.ApiKey.Trim());
            }
            req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(stream ? "text/event-stream" : "application/json"));
            return req;
        }

        private static string Friendly(int status, string body)
        {
            string head;
            switch (status)
            {
                case 400: head = "请求被拒绝（400）"; break;
                case 401: head = "API Key 无效或未授权（401）"; break;
                case 402: head = "账户余额或额度不足（402）"; break;
                case 403: head = "没有访问权限（403）"; break;
                case 404: head = "接口地址或模型名称不正确（404）"; break;
                case 408: head = "服务端超时（408）"; break;
                case 413: head = "请求内容过长（413）"; break;
                case 429: head = "请求太频繁或额度受限（429）"; break;
                default:
                    head = status >= 500 ? "AI 服务端错误（" + status + "）" : "请求失败（" + status + "）";
                    break;
            }
            var snippet = ExtractErrorSnippet(body);
            return snippet.Length > 0 ? head + "：" + snippet : head;
        }

        private static string ExtractErrorSnippet(string body)
        {
            if (string.IsNullOrWhiteSpace(body)) return "";
            try
            {
                var jo = JObject.Parse(body);
                var err = jo["error"];
                if (err != null)
                {
                    if (err.Type == JTokenType.Object) return ToolGate.Truncate(((string)err["message"] ?? err.ToString(Formatting.None)), 220);
                    return ToolGate.Truncate(err.ToString(), 220);
                }
                var msg = (string)jo["message"] ?? (string)jo["detail"];
                if (!string.IsNullOrEmpty(msg)) return ToolGate.Truncate(msg, 220);
            }
            catch { }
            return ToolGate.Truncate(body.Replace("\r", " ").Replace("\n", " "), 220);
        }

        /// <summary>
        /// 流式对话：按配置顺序尝试各个可用接口（主用 → 备用1 → 备用2 …）。
        /// 某个接口在“尚未输出任何文字”之前失败（网络错误、401/402/403/404/429/5xx、连接超时等），
        /// 自动切换到下一个接口；全部失败时抛出包含每个接口失败原因的 LlmException。
        /// </summary>
        public async Task<LlmStreamResult> StreamChatAsync(AppConfig cfg, List<LlmMessage> messages, List<LlmToolDef> tools,
            Action<string> onText, Action<string> onReasoning, CancellationToken ct)
        {
            var endpoints = cfg != null ? cfg.UsableEndpoints : new List<EndpointConfig>();
            if (endpoints.Count == 0)
            {
                throw new LlmException(0, "没有可用的 AI 接口：请点击右上角「⚙ 设置」，至少启用一个填写了 API Key 和模型名称的接口。", "");
            }

            var failures = new List<string>();
            for (int i = 0; i < endpoints.Count; i++)
            {
                var ep = endpoints[i];
                bool isLast = i == endpoints.Count - 1;
                try
                {
                    var res = await StreamChatSingleAsync(ep, cfg.Temperature, messages, tools, onText, onReasoning, ct);
                    res.EndpointName = ep.Name ?? "";
                    res.EndpointModel = ep.Model ?? "";
                    res.EndpointBaseUrl = ep.BaseUrl ?? "";
                    if (failures.Count > 0)
                    {
                        res.FailoverNote = string.Join("；", failures) + " → 已自动切换到「" + ep.ShortLabel + "」继续完成";
                    }
                    return res;
                }
                catch (OperationCanceledException) { throw; }
                catch (LlmException ex)
                {
                    if (ex.Retryable && !isLast)
                    {
                        var line = ep.ShortLabel + " 失败：" + ex.Message;
                        failures.Add(line);
                        Logger.Log("LLM failover: " + line);
                        continue;
                    }
                    if (failures.Count > 0)
                    {
                        failures.Add(ep.ShortLabel + " 失败：" + ex.Message);
                        Logger.Log("LLM all endpoints failed: " + string.Join(" | ", failures));
                        throw new LlmException(ex.Status, "AI 接口全部调用失败：" + string.Join("；", failures), ex.Body) { Retryable = false };
                    }
                    throw;
                }
            }
            throw new LlmException(0, "没有可用的 AI 接口。", "");
        }

        private static bool IsValidJsonObject(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return false;
            try
            {
                JObject.Parse(s);
                return true;
            }
            catch { return false; }
        }

        /// <summary>
        /// 规范化工具参数：有的网关/模型会在真实参数前多流一个空的 "{}" 占位
        /// （例如 "{}{\"type\":\"Beam\"}"），直接拼接会得到非法 JSON，这里做修复。
        /// </summary>
        private static string NormalizeToolArguments(string raw)
        {
            var s = (raw ?? "").Trim();
            if (s.Length == 0) return "{}";
            if (IsValidJsonObject(s)) return s;

            // 1) 去掉首部多余的 "{}" 占位（如 "{}{"type":"Beam"}"）
            var t = s;
            while (t.StartsWith("{}", StringComparison.Ordinal))
            {
                t = t.Substring(2).Trim();
                if (t.Length == 0) return "{}";
                if (IsValidJsonObject(t)) return t;
            }
            // 2) 去掉尾部多余的 "{}" 占位
            var u = t;
            while (u.EndsWith("{}", StringComparison.Ordinal))
            {
                u = u.Substring(0, u.Length - 2).TrimEnd();
                if (u.Length == 0) return "{}";
                if (IsValidJsonObject(u)) return u;
            }
            // 3) 截取首个 { 到最后一个 } 之间的内容再试
            int a = t.IndexOf('{');
            int b = t.LastIndexOf('}');
            if (a >= 0 && b > a)
            {
                var mid = t.Substring(a, b - a + 1);
                if (IsValidJsonObject(mid)) return mid;
            }
            // 4) 多个完整对象直接拼接的情况（如 "{...}{...}"）：取最后一个合法的对象
            int pos = t.LastIndexOf("}{", StringComparison.Ordinal);
            while (pos >= 0)
            {
                var tail = t.Substring(pos + 1);
                if (IsValidJsonObject(tail)) return tail;
                pos = t.LastIndexOf("}{", pos - 1, StringComparison.Ordinal);
            }
            Logger.Log("NormalizeToolArguments failed: len=" + s.Length + " head=[" + ToolGate.Truncate(s, 70) + "] tail=[" + (s.Length > 140 ? s.Substring(s.Length - 140) : s) + "]");
            return s;
        }

        /// <summary>对单个接口发起一次流式请求（不做故障转移）。</summary>
        private async Task<LlmStreamResult> StreamChatSingleAsync(EndpointConfig ep, double temperature, List<LlmMessage> messages, List<LlmToolDef> tools,
            Action<string> onText, Action<string> onReasoning, CancellationToken ct)
        {
            var req = BuildRequest(ep, temperature, SerializeMessages(messages), tools, true, null);
            using (req)
            {
                HttpResponseMessage resp;
                using (var connectCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
                {
                    connectCts.CancelAfter(ConnectTimeoutMs);
                    try
                    {
                        resp = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, connectCts.Token);
                    }
                    catch (OperationCanceledException)
                    {
                        if (ct.IsCancellationRequested) throw;
                        throw new LlmException(0, "连接超时（" + (ConnectTimeoutMs / 1000) + " 秒内没有响应）", "") { Retryable = true };
                    }
                    catch (HttpRequestException ex)
                    {
                        throw new LlmException(0, "网络请求失败：" + ex.Message + "（请检查网络、代理或 Base URL）", "") { Retryable = true };
                    }
                    catch (Exception ex)
                    {
                        throw new LlmException(0, "请求异常：" + ex.Message, "") { Retryable = true };
                    }
                }
                using (resp)
                {
                    if (!resp.IsSuccessStatusCode)
                    {
                        int code = (int)resp.StatusCode;
                        string body = "";
                        try { body = await resp.Content.ReadAsStringAsync(); } catch { }
                        throw new LlmException(code, Friendly(code, body), body) { Retryable = IsFailoverStatus(code) };
                    }
                    var result = new LlmStreamResult();
                    var calls = new SortedDictionary<int, LlmToolCall>();
                    bool emitted = false;
                    try
                    {
                        using (var stream = await resp.Content.ReadAsStreamAsync())
                        using (var reader = new StreamReader(stream, Encoding.UTF8))
                        {
                            while (true)
                            {
                                if (ct.IsCancellationRequested) throw new OperationCanceledException(ct);
                                var readTask = reader.ReadLineAsync();
                                var delayTask = Task.Delay(ReadTimeoutMs, ct);
                                var done = await Task.WhenAny(readTask, delayTask);
                                if (done != readTask)
                                {
                                    if (ct.IsCancellationRequested) throw new OperationCanceledException(ct);
                                    throw new LlmException(0, "读取响应超时（" + (ReadTimeoutMs / 1000) + " 秒没有收到新数据）", "") { Retryable = !emitted };
                                }
                                string line = await readTask;
                                if (line == null) break;
                                line = line.Trim();
                                if (line.Length == 0 || line.StartsWith(":")) continue;
                                if (line.StartsWith("event:")) continue;
                                if (!line.StartsWith("data:")) continue;
                                var payload = line.Substring(5).Trim();
                                if (payload == "[DONE]") break;
                                JObject jo;
                                try { jo = JObject.Parse(payload); } catch { continue; }

                                var err = jo["error"];
                                if (err != null && err.Type != JTokenType.Null)
                                {
                                    var emsg = err.Type == JTokenType.Object ? ((string)err["message"] ?? err.ToString(Formatting.None)) : err.ToString();
                                    throw new LlmException(200, "AI 服务返回错误：" + ToolGate.Truncate(emsg, 240), payload) { Retryable = !emitted };
                                }
                                var usage = jo["usage"] as JObject;
                                if (usage != null)
                                {
                                    result.PromptTokens = usage.Value<int?>("prompt_tokens");
                                    result.CompletionTokens = usage.Value<int?>("completion_tokens");
                                }
                                var choices = jo["choices"] as JArray;
                                if (choices == null || choices.Count == 0) continue;
                                var ch = choices[0];
                                var fr = (string)ch["finish_reason"];
                                if (!string.IsNullOrEmpty(fr)) result.FinishReason = fr;
                                var delta = ch["delta"] as JObject ?? ch["message"] as JObject;
                                if (delta == null) continue;

                                var ctok = delta["content"];
                                if (ctok != null && ctok.Type == JTokenType.String)
                                {
                                    var s = (string)ctok;
                                    if (!string.IsNullOrEmpty(s))
                                    {
                                        emitted = true;
                                        result.Content += s;
                                        if (onText != null) onText(s);
                                    }
                                }
                                var rtok = delta["reasoning_content"] ?? delta["reasoning"];
                                if (rtok != null && rtok.Type == JTokenType.String)
                                {
                                    var s = (string)rtok;
                                    if (!string.IsNullOrEmpty(s))
                                    {
                                        result.Reasoning += s;
                                        if (onReasoning != null) onReasoning(s);
                                    }
                                }
                                var tcs = delta["tool_calls"] as JArray;
                                if (tcs != null)
                                {
                                    foreach (var tc in tcs)
                                    {
                                        if (tc.Type != JTokenType.Object) continue;
                                        int idx = tc.Value<int?>("index") ?? calls.Count;
                                        LlmToolCall c;
                                        if (!calls.TryGetValue(idx, out c)) { c = new LlmToolCall(); calls[idx] = c; }
                                        var id = (string)tc["id"];
                                        if (!string.IsNullOrEmpty(id)) c.Id = id;
                                        var fn = tc["function"] as JObject;
                                        if (fn != null)
                                        {
                                            var n = (string)fn["name"];
                                            if (!string.IsNullOrEmpty(n)) c.Name += n;
                                            var a = fn["arguments"];
                                            if (a != null && a.Type == JTokenType.String) c.Arguments += (string)a;
                                        }
                                    }
                                }
                            }
                        }
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (LlmException) { throw; }
                    catch (Exception ex)
                    {
                        // 连接中断等：如果还没有输出任何文字，可以安全切换到下一个接口重试
                        throw new LlmException(0, "读取响应中断：" + ex.Message, "") { Retryable = !emitted };
                    }

                    foreach (var c in calls.Values)
                    {
                        if (string.IsNullOrEmpty(c.Name)) continue;
                        if (string.IsNullOrEmpty(c.Id)) c.Id = "call_" + Guid.NewGuid().ToString("N").Substring(0, 16);
                        c.Arguments = NormalizeToolArguments(c.Arguments);
                        result.ToolCalls.Add(c);
                    }
                    return result;
                }
            }
        }

        /// <summary>非流式探测单个接口，用于设置页“测试连接”。</summary>
        public async Task<TestResult> TestAsync(EndpointConfig ep, CancellationToken ct)
        {
            var sw = Stopwatch.StartNew();
            try
            {
                if (ep == null) return new TestResult { Ok = false, Message = "未选择接口" };
                if (!ep.HasKey) return new TestResult { Ok = false, Message = "未填写 API Key" };
                if (string.IsNullOrWhiteSpace(ep.Model)) return new TestResult { Ok = false, Message = "未填写模型名称" };
                if (string.IsNullOrWhiteSpace(ep.BaseUrl)) return new TestResult { Ok = false, Message = "未填写 Base URL" };

                var msgs = new List<LlmMessage> { new LlmMessage { Role = "user", Content = "请只回复两个字：你好" } };
                var req = BuildRequest(ep, 0.2, SerializeMessages(msgs), null, false, 32);
                using (req)
                using (var tcts = CancellationTokenSource.CreateLinkedTokenSource(ct))
                {
                    tcts.CancelAfter(30000);
                    HttpResponseMessage resp;
                    try
                    {
                        resp = await Http.SendAsync(req, tcts.Token);
                    }
                    catch (OperationCanceledException)
                    {
                        sw.Stop();
                        return new TestResult { Ok = false, ElapsedMs = (int)sw.ElapsedMilliseconds, Message = ct.IsCancellationRequested ? "已取消" : "连接超时（30 秒）" };
                    }
                    using (resp)
                    {
                        string body = await resp.Content.ReadAsStringAsync();
                        sw.Stop();
                        if (!resp.IsSuccessStatusCode)
                        {
                            return new TestResult { Ok = false, ElapsedMs = (int)sw.ElapsedMilliseconds, Message = Friendly((int)resp.StatusCode, body) };
                        }
                        string reply = "";
                        try
                        {
                            var jo = JObject.Parse(body);
                            var ch = (jo["choices"] as JArray)?.FirstOrDefault();
                            reply = (string)ch?["message"]?["content"] ?? "";
                        }
                        catch { }
                        return new TestResult
                        {
                            Ok = true,
                            ElapsedMs = (int)sw.ElapsedMilliseconds,
                            Message = "连接成功（" + sw.ElapsedMilliseconds + " ms）" + (reply.Length > 0 ? " · 模型回复：" + ToolGate.Truncate(reply.Replace("\n", " "), 40) : "")
                        };
                    }
                }
            }
            catch (OperationCanceledException)
            {
                return new TestResult { Ok = false, ElapsedMs = (int)sw.ElapsedMilliseconds, Message = "已取消" };
            }
            catch (Exception ex)
            {
                return new TestResult { Ok = false, ElapsedMs = (int)sw.ElapsedMilliseconds, Message = "连接失败：" + ex.Message };
            }
        }
    }
}
