using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Newtonsoft.Json.Linq;

namespace TeklaAI.Services
{
    /// <summary>把 MCP 工具的 JSON 结果翻译成卡片上的人话摘要。</summary>
    public static class ToolFormatter
    {
        public static string FormatArgs(JObject args)
        {
            if (args == null || args.Count == 0) return "";
            var parts = new List<string>();
            foreach (var p in args.Properties())
            {
                if (p.Name == "apply" || p.Name == "expectedModelPath") continue;
                string v;
                if (p.Value.Type == JTokenType.String)
                {
                    v = ToolGate.Truncate(((string)p.Value).Replace("\r", " ").Replace("\n", " "), 40);
                }
                else if (p.Value is JArray || p.Value is JObject)
                {
                    v = ToolGate.Truncate(p.Value.ToString(Newtonsoft.Json.Formatting.None).Replace("\n", " "), 40);
                }
                else v = p.Value.ToString();
                parts.Add(p.Name + "=" + v);
            }
            return ToolGate.Truncate(string.Join(", ", parts), 150);
        }

        public static string BriefResult(string tool, string text, bool isError)
        {
            if (isError) return FirstLine(text, 110);
            if (string.IsNullOrWhiteSpace(text)) return "完成";
            var t = text.Trim();
            try
            {
                if (t.StartsWith("{"))
                {
                    var jo = JObject.Parse(t);
                    if (tool == "tekla_get_connection_info")
                    {
                        bool connected = jo.Value<bool?>("connected") ?? false;
                        if (!connected) return "未连接到 Tekla（请先打开 Tekla 并加载模型）";
                        var name = (string)jo["modelName"] ?? "模型";
                        return "已连接 · " + TrimModelName(name);
                    }
                    if (jo["outcome"] != null)
                    {
                        var outcome = (string)jo["outcome"];
                        bool applied = jo.Value<bool?>("applied") ?? false;
                        if (!applied && outcome == "planned") return "预览完成（尚未提交）";
                        int c = jo.Value<int?>("createdCount") ?? 0, m = jo.Value<int?>("modifiedCount") ?? 0, d = jo.Value<int?>("deletedCount") ?? 0;
                        var bits = new List<string>();
                        if (c > 0) bits.Add("新建 " + c + " 个");
                        if (m > 0) bits.Add("修改 " + m + " 个");
                        if (d > 0) bits.Add("删除 " + d + " 个");
                        if (bits.Count > 0) return (outcome == "committed" ? "已提交：" : "结果：" ) + string.Join("，", bits);
                        return outcome == "committed" ? "已提交" : ("结果：" + outcome);
                    }
                    if (jo["totalObjects"] != null)
                    {
                        int n = jo.Value<int?>("totalObjects") ?? 0;
                        double w = jo.Value<double?>("totalWeightKg") ?? 0;
                        return "共 " + n + " 个对象 · 总重 " + (w / 1000.0).ToString("0.###") + " t";
                    }
                    if (jo["success"] != null)
                    {
                        bool ok = jo.Value<bool?>("success") ?? false;
                        bool compiled = jo.Value<bool?>("compiled") ?? false;
                        bool executed = jo.Value<bool?>("executed") ?? false;
                        if (executed) return ok ? "执行成功" : "执行失败";
                        if (compiled) return "编译通过";
                        return ok ? "成功" : "失败";
                    }
                }
                if (t.StartsWith("["))
                {
                    var arr = JArray.Parse(t);
                    return "共 " + arr.Count + " 条";
                }
            }
            catch { }
            return FirstLine(t, 110);
        }

        /// <summary>写操作确认卡上的“计划摘要”。</summary>
        public static string BuildPreview(string tool, JObject args, string previewText)
        {
            if (tool == "tekla_run_csharp")
            {
                var sb = new StringBuilder();
                var code = args != null ? (string)args["code"] : null;
                bool mut = args != null && (args.Value<bool?>("allowMutations") ?? false);
                sb.AppendLine("允许修改模型：" + (mut ? "是（脚本可增删改构件）" : "否（只读脚本）"));
                if (!string.IsNullOrEmpty(code))
                {
                    sb.AppendLine(ToolGate.Truncate(code.Trim(), 1400));
                }
                return sb.ToString().TrimEnd();
            }
            if (!string.IsNullOrWhiteSpace(previewText))
            {
                try
                {
                    var jo = JObject.Parse(previewText.Trim());
                    var sb = new StringBuilder();
                    var op = (string)jo["operation"] ?? (string)jo["outcome"] ?? "";
                    string opCn = OpName(op);
                    int planned = jo.Value<int?>("plannedCount") ?? jo.Value<int?>("matchedCount") ?? 0;
                    if (opCn.Length > 0 || planned > 0)
                        sb.AppendLine("操作：" + (opCn.Length > 0 ? opCn : "修改") + (planned > 0 ? " · 涉及 " + planned + " 个对象" : ""));
                    var arr = jo["preview"] as JArray;
                    if (arr != null && arr.Count > 0)
                    {
                        int shown = 0;
                        foreach (var it in arr)
                        {
                            if (shown >= 8) break;
                            sb.AppendLine("• " + DescribeItem(it));
                            shown++;
                        }
                        if (arr.Count > shown) sb.AppendLine("… 以及另外 " + (arr.Count - shown) + " 个对象");
                    }
                    var msg = (string)jo["message"];
                    if (!string.IsNullOrWhiteSpace(msg)) sb.AppendLine("说明：" + ToolGate.Truncate(msg, 300));
                    if (sb.Length > 0) return sb.ToString().TrimEnd();
                }
                catch { }
                return ToolGate.Truncate(previewText.Trim(), 900);
            }
            // 无预览结果（不需要 apply 参数的写工具）
            if (args == null) return "（无参数）";
            var copy = (JObject)args.DeepClone();
            copy.Remove("apply");
            copy.Remove("expectedModelPath");
            return ToolGate.Truncate(copy.ToString(Newtonsoft.Json.Formatting.None), 600);
        }

        private static string OpName(string op)
        {
            switch ((op ?? "").ToLowerInvariant())
            {
                case "create": return "新建";
                case "delete": return "删除";
                case "modify": return "修改";
                case "update": return "更新";
                case "save": return "保存";
                default: return op ?? "";
            }
        }

        private static string DescribeItem(JToken it)
        {
            if (it.Type != JTokenType.Object) return it.ToString();
            var o = (JObject)it;
            var parts = new List<string>();
            var type = (string)o["type"] ?? (string)o["objectType"];
            var name = (string)o["name"];
            var profile = (string)o["profile"];
            var material = (string)o["material"];
            var cls = (string)o["class"];
            if (!string.IsNullOrEmpty(type)) parts.Add(type);
            if (!string.IsNullOrEmpty(name)) parts.Add("“" + name + "”");
            if (!string.IsNullOrEmpty(profile)) parts.Add(profile);
            if (!string.IsNullOrEmpty(material)) parts.Add(material);
            if (!string.IsNullOrEmpty(cls)) parts.Add("class " + cls);
            var len = o["lengthMm"];
            if (len != null && len.Type != JTokenType.Null) parts.Add("长 " + len + " mm");
            var w = o["weightKg"];
            if (w != null && w.Type != JTokenType.Null) parts.Add(w + " kg");
            var id = o["id"];
            if (id != null && id.Type != JTokenType.Null && id.ToString() != "0") parts.Add("#" + id);
            return parts.Count > 0 ? string.Join(" · ", parts) : ToolGate.Truncate(o.ToString(Newtonsoft.Json.Formatting.None), 120);
        }

        private static string FirstLine(string text, int max)
        {
            if (string.IsNullOrEmpty(text)) return "";
            var line = text.Replace("\r", "").Split('\n').FirstOrDefault(s => s.Trim().Length > 0) ?? "";
            return ToolGate.Truncate(line.Trim(), max);
        }

        public static string TrimModelName(string modelName)
        {
            if (string.IsNullOrEmpty(modelName)) return "";
            if (modelName.EndsWith(".db1", StringComparison.OrdinalIgnoreCase)) return modelName.Substring(0, modelName.Length - 4);
            return modelName;
        }

        /// <summary>历史消息截断：保留首尾，避免超出上下文。</summary>
        public static string CapForModel(string text, int cap)
        {
            if (string.IsNullOrEmpty(text)) return "";
            if (text.Length <= cap) return text;
            int head = (int)(cap * 0.72);
            int tail = cap - head - 60;
            if (tail < 0) tail = 0;
            return text.Substring(0, head) + "\n...[结果过长已截断，共 " + text.Length + " 字符]...\n" + (tail > 0 ? text.Substring(text.Length - tail) : "");
        }
    }
}
