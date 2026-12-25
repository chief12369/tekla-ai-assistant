using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace TeklaAI.Services
{
    /// <summary>一个 OpenAI 兼容接口端点（Base URL + Key + 模型）。</summary>
    public class EndpointConfig
    {
        /// <summary>显示名称，例如 "OPC 网关 · 主用"。</summary>
        public string Name = "";
        public string BaseUrl = "";
        public string ApiKey = "";
        public string Model = "";
        /// <summary>是否参与调用与自动故障转移。</summary>
        public bool Enabled = true;

        [JsonIgnore]
        public bool IsLocal
        {
            get
            {
                var u = (BaseUrl ?? "").ToLowerInvariant();
                return u.Contains("127.0.0.1") || u.Contains("localhost");
            }
        }

        [JsonIgnore]
        public bool HasKey
        {
            get { return !string.IsNullOrWhiteSpace(ApiKey) || IsLocal; }
        }

        /// <summary>已启用、有密钥（或本地地址）且填写了模型。</summary>
        [JsonIgnore]
        public bool IsUsable
        {
            get { return Enabled && HasKey && !string.IsNullOrWhiteSpace(Model) && !string.IsNullOrWhiteSpace(BaseUrl); }
        }

        [JsonIgnore]
        public string ChatEndpoint
        {
            get
            {
                var b = (BaseUrl ?? "").Trim();
                if (b.Length == 0) b = "https://opc.fiime.cn/api/model-service/v1";
                b = b.TrimEnd('/');
                if (b.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase)) return b;
                return b + "/chat/completions";
            }
        }

        /// <summary>简短标签，如 "glm-5-3" 或 "DeepSeek 官方 · V4 Flash / deepseek-flash"。</summary>
        public string ShortLabel
        {
            get
            {
                var m = (Model ?? "").Trim();
                if (!string.IsNullOrWhiteSpace(Name) && !string.Equals(Name, m, StringComparison.OrdinalIgnoreCase))
                    return Name + " / " + m;
                return m.Length > 0 ? m : (string.IsNullOrWhiteSpace(Name) ? "未命名接口" : Name);
            }
        }

        /// <summary>列表主行：名称 + 模型。</summary>
        public string ListTitle
        {
            get
            {
                var n = string.IsNullOrWhiteSpace(Name) ? (string.IsNullOrWhiteSpace(Model) ? "未命名接口" : Model) : Name;
                if (!string.IsNullOrWhiteSpace(Model) && !string.Equals(n, Model, StringComparison.OrdinalIgnoreCase))
                    return n + "　·　" + Model;
                return n;
            }
        }

        /// <summary>列表副行：地址 + 脱敏密钥。</summary>
        public string ListSubtitle
        {
            get
            {
                var url = string.IsNullOrWhiteSpace(BaseUrl) ? "（未填写 Base URL）" : BaseUrl.Trim();
                var key = MaskKey(ApiKey);
                var s = url + "　·　" + key;
                if (!Enabled) s += "　·　已禁用";
                else if (!HasKey) s += "　·　缺少密钥";
                else if (string.IsNullOrWhiteSpace(Model)) s += "　·　未填模型";
                return s;
            }
        }

        public static string MaskKey(string key)
        {
            var k = (key ?? "").Trim();
            if (k.Length == 0) return "无密钥";
            if (k.Length <= 10) return k.Substring(0, Math.Min(3, k.Length)) + "…" + (k.Length > 5 ? k.Substring(k.Length - 2) : "");
            return k.Substring(0, 7) + "…" + k.Substring(k.Length - 4);
        }

        public EndpointConfig Clone()
        {
            return (EndpointConfig)MemberwiseClone();
        }
    }

    public class AppConfig
    {
        /// <summary>AI 接口列表，按顺序调用：第一个失败时自动切换到下一个（故障转移）。</summary>
        [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
        public List<EndpointConfig> Endpoints = DefaultEndpoints();

        public double Temperature = 0.2;
        public int MaxToolRounds = 12;
        /// <summary>启用的 MCP 工具集（逗号分隔，core 始终启用）：model,analytics,scripting,drawings,files,visual</summary>
        public string Toolsets = "model,analytics,scripting";
        /// <summary>修改 Tekla 模型前是否必须由用户点击确认。</summary>
        public bool ConfirmWrites = true;
        /// <summary>只读模式：禁止一切修改类工具。</summary>
        public bool ReadOnly = false;
        public string SystemPromptExtra = "";

        /// <summary>
        /// 示例接口列表：OPC 网关（glm-5-3 / opc-txt-v2）、DeepSeek 官方（deepseek-flash）、阿里云百炼（deepseek-v4.1-flash-1214）。
        /// 出于安全考虑，仓库中的 ApiKey 均为空字符串；请在「设置」界面或 config.json 中填入你自己的密钥。
        /// </summary>
        public static List<EndpointConfig> DefaultEndpoints()
        {
            return new List<EndpointConfig>
            {
                new EndpointConfig
                {
                    Name = "OPC 网关 · 主用", BaseUrl = "https://opc.fiime.cn/api/model-service/v1",
                    ApiKey = "", Model = "glm-5-3", Enabled = true,
                },
                new EndpointConfig
                {
                    Name = "OPC 网关 · 备用密钥", BaseUrl = "https://opc.fiime.cn/api/model-service/v1",
                    ApiKey = "", Model = "opc-txt-v2", Enabled = true,
                },
                new EndpointConfig
                {
                    Name = "DeepSeek 官方 · V4 Flash", BaseUrl = "https://api.deepseek.com",
                    ApiKey = "", Model = "deepseek-flash", Enabled = true,
                },
                new EndpointConfig
                {
                    Name = "阿里云百炼 · DeepSeek V4.1 Flash", BaseUrl = "https://ws-05cpvzshk87038p4.cn-beijing.maas.aliyuncs.com/compatible-mode/v1",
                    ApiKey = "", Model = "deepseek-v4.1-flash-1214", Enabled = true,
                },
            };
        }

        /// <summary>当前可用的接口（按配置顺序，即故障转移顺序）。</summary>
        [JsonIgnore]
        public List<EndpointConfig> UsableEndpoints
        {
            get
            {
                if (Endpoints == null) return new List<EndpointConfig>();
                return Endpoints.Where(e => e != null && e.IsUsable).ToList();
            }
        }

        /// <summary>是否至少有一个已启用且带密钥（或本地地址）的接口。</summary>
        [JsonIgnore]
        public bool HasApiKey
        {
            get { return Endpoints != null && Endpoints.Any(e => e != null && e.Enabled && e.HasKey); }
        }

        /// <summary>主用模型（第一个可用接口），用于界面展示。</summary>
        [JsonIgnore]
        public string Model
        {
            get
            {
                var p = UsableEndpoints.FirstOrDefault();
                return p != null ? p.Model : "";
            }
        }

        [JsonIgnore]
        public EndpointConfig Primary
        {
            get { return UsableEndpoints.FirstOrDefault(); }
        }

        /// <summary>接口数量说明，例如 "3 个接口（主用：glm-5-3）"。</summary>
        [JsonIgnore]
        public string EndpointsSummary
        {
            get
            {
                var usable = UsableEndpoints;
                if (usable.Count == 0) return "未配置可用接口";
                var names = string.Join(" → ", usable.Select(e => e.Model));
                return usable.Count + " 个接口：" + names;
            }
        }

        public List<string> EnabledToolsets
        {
            get
            {
                return (Toolsets ?? "").Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries)
                    .Select(s => s.Trim().ToLowerInvariant())
                    .Where(s => s.Length > 0 && s != "core")
                    .Distinct().ToList();
            }
        }

        public string ToolsetsEnv
        {
            get
            {
                var list = new List<string> { "core" };
                list.AddRange(EnabledToolsets);
                return string.Join(",", list);
            }
        }

        public AppConfig Clone()
        {
            var c = (AppConfig)MemberwiseClone();
            c.Endpoints = (Endpoints ?? new List<EndpointConfig>()).Where(e => e != null).Select(e => e.Clone()).ToList();
            return c;
        }
    }

    public class Preset
    {
        public string Name;
        public string BaseUrl;
        public string Model;
        public string Note;
        public string[] Models;
    }

    public static class Presets
    {
        public static readonly Preset[] All =
        {
            new Preset
            {
                Name = "OPC 网关", BaseUrl = "https://opc.fiime.cn/api/model-service/v1", Model = "glm-5-3",
                Note = "第三方 OpenAI 兼容网关，需自行注册并填写 API Key。glm-5-3 综合效果最好；备用/追求便宜可选 opc-txt-v2。",
                Models = new[] { "glm-5-3", "opc-txt-v2", "opc-txt-v1", "kimi-k3", "sensenova-6-9-flash", "meta-muse-ember-1-1", "mixmodel" }
            },
            new Preset
            {
                Name = "DeepSeek", BaseUrl = "https://api.deepseek.com", Model = "deepseek-flash",
                Note = "DeepSeek 官方 API。deepseek-flash 即 DeepSeek-V4.1-Flash（1M 上下文，支持工具调用）；也可用 deepseek-v4-pro。",
                Models = new[] { "deepseek-flash", "deepseek-v4-pro", "deepseek-chat", "deepseek-reasoner" }
            },
            new Preset
            {
                Name = "阿里云百炼 MaaS（专属网关）", BaseUrl = "https://ws-05cpvzshk87038p4.cn-beijing.maas.aliyuncs.com/compatible-mode/v1", Model = "deepseek-v4.1-flash-1214",
                Note = "阿里云百炼专属 MaaS 网关（兼容模式），需在设置里填入你自己的 Key。推荐 deepseek-v4.1-flash-1214；也可用 qwen4-max、glm-5.4、kimi-k3.1-pro 等。",
                Models = new[] { "deepseek-v4.1-flash-1214", "deepseek-v4.1-flash-1017", "qwen4-max", "glm-5.4", "kimi-k3.1-pro", "qwen4-35b-a3b", "MiniMax/MiniMax-M4" }
            },
            new Preset { Name = "OpenAI", BaseUrl = "https://api.openai.com/v1", Model = "gpt-4o-mini", Note = "需要自己的 OpenAI API Key。", Models = new[] { "gpt-4o-mini", "gpt-4o", "gpt-4.1", "gpt-4.1-mini" } },
            new Preset { Name = "通义千问", BaseUrl = "https://dashscope.aliyuncs.com/compatible-mode/v1", Model = "qwen-plus", Note = "阿里云百炼兼容模式。", Models = new[] { "qwen-plus", "qwen-max", "qwen-turbo" } },
            new Preset { Name = "硅基流动", BaseUrl = "https://api.siliconflow.cn/v1", Model = "deepseek-ai/DeepSeek-V3", Note = "SiliconFlow。", Models = new[] { "deepseek-ai/DeepSeek-V3", "Qwen/Qwen2.5-72B-Instruct" } },
            new Preset { Name = "智谱 GLM", BaseUrl = "https://open.bigmodel.cn/api/paas/v4", Model = "glm-4-plus", Note = "智谱开放平台。", Models = new[] { "glm-4-plus", "glm-4-air", "glm-4-flash" } },
            new Preset { Name = "本地 Ollama", BaseUrl = "http://127.0.0.1:11434/v1", Model = "qwen2.5:7b", Note = "本机 Ollama，无需 Key（需模型支持工具调用，如 qwen2.5、llama3.1）。", Models = new[] { "qwen2.5:7b", "qwen2.5:14b", "llama3.1:8b" } },
            new Preset { Name = "自定义（OpenAI 兼容）", BaseUrl = "", Model = "", Note = "任意 OpenAI 兼容接口：填写 Base URL（通常以 /v1 结尾）与模型名。", Models = new string[0] }
        };

        public static Preset Find(string name)
        {
            return All.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)) ?? All[0];
        }

        private static string NormUrl(string u)
        {
            var s = (u ?? "").Trim().TrimEnd('/').ToLowerInvariant();
            if (s.EndsWith("/chat/completions")) s = s.Substring(0, s.Length - "/chat/completions".Length).TrimEnd('/');
            return s;
        }

        /// <summary>按 Base URL 找匹配的预设（找不到返回 null）。</summary>
        public static Preset FindByUrl(string baseUrl)
        {
            var n = NormUrl(baseUrl);
            if (n.Length == 0) return null;
            return All.FirstOrDefault(p => p.BaseUrl.Length > 0 && NormUrl(p.BaseUrl) == n);
        }
    }

    public static class ConfigStore
    {
        private static readonly Encoding Utf8NoBom = new UTF8Encoding(false);

        public static AppConfig Load()
        {
            try
            {
                if (File.Exists(AppPaths.ConfigFile))
                {
                    var json = File.ReadAllText(AppPaths.ConfigFile, Encoding.UTF8);
                    var jo = JObject.Parse(json);
                    var cfg = jo.ToObject<AppConfig>();
                    if (cfg != null)
                    {
                        // 兼容旧版本单接口配置（只有 BaseUrl / ApiKey / Model / Preset，没有 Endpoints）
                        if (jo["Endpoints"] == null && jo["BaseUrl"] != null)
                        {
                            var legacy = new EndpointConfig
                            {
                                Name = (string)jo["Preset"] ?? "自定义接口",
                                BaseUrl = (string)jo["BaseUrl"] ?? "",
                                ApiKey = (string)jo["ApiKey"] ?? "",
                                Model = (string)jo["Model"] ?? "",
                                Enabled = true,
                            };
                            var list = new List<EndpointConfig> { legacy };
                            // 其余内置接口保留为后备
                            list.AddRange(AppConfig.DefaultEndpoints().Where(d => !string.Equals(NormUrl(d.BaseUrl), NormUrl(legacy.BaseUrl), StringComparison.OrdinalIgnoreCase)
                                                                                 || !string.Equals(d.Model, legacy.Model, StringComparison.OrdinalIgnoreCase)));
                            cfg.Endpoints = list;
                            Logger.Log("migrated legacy single-endpoint config to " + list.Count + " endpoints");
                        }
                        Normalize(cfg);
                        return cfg;
                    }
                }
            }
            catch (Exception ex)
            {
                Logger.Log("加载 config.json 失败: " + ex.Message);
            }
            var def = new AppConfig();
            try { Save(def); } catch { }
            return def;
        }

        private static string NormUrl(string u)
        {
            return (u ?? "").Trim().TrimEnd('/').ToLowerInvariant();
        }

        public static void Save(AppConfig cfg)
        {
            Normalize(cfg);
            var json = JsonConvert.SerializeObject(cfg, Formatting.Indented);
            File.WriteAllText(AppPaths.ConfigFile, json, Utf8NoBom);
        }

        public static void Normalize(AppConfig c)
        {
            if (c.MaxToolRounds <= 0 || c.MaxToolRounds > 40) c.MaxToolRounds = 12;
            if (c.Temperature < 0 || c.Temperature > 2) c.Temperature = 0.2;
            if (string.IsNullOrWhiteSpace(c.Toolsets)) c.Toolsets = "model,analytics,scripting";
            if (c.Endpoints == null) c.Endpoints = new List<EndpointConfig>();
            c.Endpoints.RemoveAll(e => e == null);
            foreach (var e in c.Endpoints)
            {
                if (e.Name == null) e.Name = "";
                if (e.BaseUrl == null) e.BaseUrl = "";
                e.BaseUrl = e.BaseUrl.Trim();
                if (e.ApiKey == null) e.ApiKey = "";
                e.ApiKey = e.ApiKey.Trim();
                if (e.Model == null) e.Model = "";
                e.Model = e.Model.Trim();
            }
            if (c.SystemPromptExtra == null) c.SystemPromptExtra = "";
        }
    }
}
