using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using Newtonsoft.Json.Linq;
using TeklaAI.Services;
using TeklaAI.UI;

namespace TeklaAI
{
    public partial class MainWindow : Window
    {
        // ======================= 状态 =======================
        private enum StatusKind { None, Connected, Waiting, Error }
        private enum ToolState { Running, Ok, Error, WaitingConfirm, Cancelled }
        private enum ConfirmDecision { Approved, Cancelled }
        private enum NoticeKind { Info, Warn, Error }

        private AppConfig _config;
        private readonly string _promptArg;
        private readonly LlmClient _llm = new LlmClient();
        private McpClient _mcp;
        private readonly SemaphoreSlim _mcpLock = new SemaphoreSlim(1, 1);
        private bool _mcpReady;
        private List<McpTool> _mcpTools = new List<McpTool>();
        private List<LlmToolDef> _toolDefs = new List<LlmToolDef>();
        private readonly List<LlmMessage> _history = new List<LlmMessage>();

        private bool _busy;
        private CancellationTokenSource _cts;
        private bool _toolsUnsupported;
        private TaskCompletionSource<ConfirmDecision> _pendingConfirm;

        private DispatcherTimer _healthTimer;
        private DispatcherTimer _typingTimer;
        private int _dotPhase;
        private readonly HashSet<TurnCard> _typingCards = new HashSet<TurnCard>();
        private bool _healthRunning;
        private int _healthFails;
        private bool _mcpRestartPending;
        private bool _hadConnected;
        private bool _stickToBottom = true;
        private Border _welcomeCard;

        private static readonly SolidColorBrush Accent = Freeze(0x4F, 0x46, 0xE5);
        private static readonly SolidColorBrush AccentHover = Freeze(0x43, 0x38, 0xCA);
        private static readonly SolidColorBrush Green = Freeze(0x16, 0xA3, 0x4A);
        private static readonly SolidColorBrush Amber = Freeze(0xB4, 0x53, 0x09);
        private static readonly SolidColorBrush AmberDot = Freeze(0xD9, 0x77, 0x06);
        private static readonly SolidColorBrush Red = Freeze(0xDC, 0x26, 0x26);
        private static readonly SolidColorBrush Gray = Freeze(0x98, 0xA0, 0xB3);
        private static readonly SolidColorBrush TextBrush = Freeze(0x1B, 0x22, 0x33);
        private static readonly SolidColorBrush Text2 = Freeze(0x5B, 0x64, 0x78);
        private static readonly SolidColorBrush Text3 = Freeze(0x98, 0xA0, 0xB3);
        private static readonly SolidColorBrush Surface = Freeze(0xFF, 0xFF, 0xFF);
        private static readonly SolidColorBrush Line = Freeze(0xE6, 0xE8, 0xF0);

        private static SolidColorBrush Freeze(byte r, byte g, byte b)
        {
            var br = new SolidColorBrush(Color.FromRgb(r, g, b));
            br.Freeze();
            return br;
        }

        private static Style Res(string key)
        {
            try { return Application.Current.TryFindResource(key) as Style; } catch { return null; }
        }

        // ======================= 生命周期 =======================
        public MainWindow(AppConfig config, string promptArg)
        {
            InitializeComponent();
            _config = config;
            _promptArg = promptArg;

            try
            {
                var wa = SystemParameters.WorkArea;
                Width = 488;
                Height = Math.Min(848, Math.Max(620, wa.Height - 48));
                Left = wa.Right - Width - 16;
                Top = wa.Top + 22;
            }
            catch { }

            Loaded += MainWindow_Loaded;
            Closing += MainWindow_Closing;
            ChatScroll.ScrollChanged += ChatScroll_ScrollChanged;

            _typingTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(380) };
            _typingTimer.Tick += TypingTimer_Tick;
        }

        private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
        {
            BuildChips();
            ShowWelcome();
            await EnsureMcpAsync();
            UpdateChipAvailability();

            _healthTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
            _healthTimer.Tick += HealthTimer_Tick;
            _healthTimer.Start();
            _ = CheckHealthAsync();

            if (!string.IsNullOrEmpty(_promptArg))
            {
                await Task.Delay(600);
                await RunUserTurnAsync(_promptArg);
            }
        }

        private void MainWindow_Closing(object sender, System.ComponentModel.CancelEventArgs e)
        {
            try { if (_healthTimer != null) _healthTimer.Stop(); _typingTimer.Stop(); } catch { }
            try { if (_cts != null) _cts.Cancel(); } catch { }
            try { if (_mcp != null) _mcp.Dispose(); } catch { }
            Logger.Log("window closing");
        }

        // ======================= MCP 后端管理 =======================
        private async Task<bool> EnsureMcpAsync()
        {
            await _mcpLock.WaitAsync();
            try { return await StartLockedAsync("ensure"); } finally { _mcpLock.Release(); }
        }

        private async Task<bool> RestartMcpAsync(string reason)
        {
            await _mcpLock.WaitAsync();
            try { return await StartLockedAsync(reason ?? "restart"); } finally { _mcpLock.Release(); }
        }

        private async Task<bool> StartLockedAsync(string reason)
        {
            if (_mcpReady && _mcp != null && _mcp.IsRunning) return true;
            if (_mcp == null) _mcp = new McpClient(AppPaths.McpExe);
            if (!_mcp.Exists)
            {
                SetStatus(StatusKind.Error, "缺少 mcp 组件");
                Logger.Log("MCP exe missing: " + AppPaths.McpExe);
                return false;
            }
            SetStatus(StatusKind.Waiting, "正在启动工具后端…");
            Logger.Log("MCP start requested (" + reason + ")");
            bool ok = await _mcp.StartAsync(_config.ToolsetsEnv, _config.ReadOnly);
            _mcpReady = ok;
            if (ok)
            {
                _mcpTools = _mcp.Tools ?? new List<McpTool>();
                RebuildToolDefs();
                _healthFails = 0;
                _hadConnected = false;
                _mcpRestartPending = false;
                UpdateChipAvailability();
                Logger.Log("MCP ready: " + _mcpTools.Count + " tools");
                _ = CheckHealthAsync();
                return true;
            }
            _mcpTools = new List<McpTool>();
            RebuildToolDefs();
            SetStatus(StatusKind.Error, "工具后端启动失败");
            Logger.Log("MCP start failed: " + _mcp.LastError + " | " + _mcp.StderrTail);
            UpdateChipAvailability();
            return false;
        }

        private void RebuildToolDefs()
        {
            var defs = new List<LlmToolDef>();
            foreach (var t in _mcpTools)
            {
                defs.Add(new LlmToolDef
                {
                    Name = t.Name,
                    Description = t.Description,
                    Parameters = ToolGate.SanitizeSchema(t.InputSchema),
                });
            }
            _toolDefs = defs;
        }

        private async void HealthTimer_Tick(object sender, EventArgs e)
        {
            if (_busy || _healthRunning) return;
            await CheckHealthAsync();
            UpdateChipAvailability();
        }

        private async Task CheckHealthAsync()
        {
            if (_healthRunning) return;
            _healthRunning = true;
            try
            {
                if (_mcp == null || !_mcp.Exists)
                {
                    SetStatus(StatusKind.Error, "缺少 mcp 组件");
                    return;
                }
                if (!_mcpReady || !_mcp.IsRunning)
                {
                    await EnsureMcpAsync();
                    if (!_mcpReady) return;
                }
                var res = await _mcp.CallAsync("tekla_get_connection_info", new JObject(), 8000, CancellationToken.None);
                if (res.IsError)
                {
                    _healthFails++;
                    SetStatus(StatusKind.Error, "工具后端无响应");
                    if (_healthFails >= 2)
                    {
                        _healthFails = 0;
                        _ = RestartMcpAsync("health check failed");
                    }
                    return;
                }
                _healthFails = 0;
                bool connected = false;
                string model = "";
                try
                {
                    var jo = JObject.Parse(res.Text);
                    connected = jo.Value<bool?>("connected") ?? false;
                    bool modelOpen = jo.Value<bool?>("modelOpen") ?? false;
                    if (modelOpen) model = ToolFormatter.TrimModelName((string)jo["modelName"] ?? "");
                }
                catch { }

                if (connected)
                {
                    if (_mcpRestartPending)
                    {
                        // Tekla 重启过：MCP 传输需要重连
                        await RestartMcpAsync("tekla reconnected");
                        return;
                    }
                    _hadConnected = true;
                    SetStatus(StatusKind.Connected, "已连接 · " + (model.Length > 0 ? model : "模型"));
                }
                else
                {
                    // 未连接（Tekla 还没打开 / 还没打开模型 / 重启过）：标记待重连，
                    // 一旦检测到 Tekla 已连接就重启 MCP 后端重建传输，兼容“先开助手、后开 Tekla”。
                    _mcpRestartPending = true;
                    _hadConnected = false;
                    SetStatus(StatusKind.Waiting, "等待 Tekla 打开模型…");
                }
            }
            catch (Exception ex)
            {
                Logger.Log("health ex: " + ex.Message);
            }
            finally
            {
                _healthRunning = false;
            }
        }

        private void SetStatus(StatusKind kind, string text)
        {
            StatusText.Text = text;
            switch (kind)
            {
                case StatusKind.Connected: StatusDot.Fill = Green; StatusText.Foreground = Freeze(0x15, 0x80, 0x3D); break;
                case StatusKind.Waiting: StatusDot.Fill = AmberDot; StatusText.Foreground = Text2; break;
                case StatusKind.Error: StatusDot.Fill = Red; StatusText.Foreground = Red; break;
                default: StatusDot.Fill = Gray; StatusText.Foreground = Text2; break;
            }
        }

        private async void StatusPill_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            if (_busy) return;
            SetStatus(StatusKind.Waiting, "正在刷新状态…");
            await CheckHealthAsync();
        }

        // ======================= 顶部按钮 =======================
        private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ClickCount == 2)
            {
                WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
                return;
            }
            if (e.LeftButton == MouseButtonState.Pressed)
            {
                try { DragMove(); } catch { }
            }
        }

        private void CloseBtn_Click(object sender, RoutedEventArgs e) { Close(); }

        private async void NewChatBtn_Click(object sender, RoutedEventArgs e)
        {
            if (_busy) return;
            ChatStack.Children.Clear();
            _history.Clear();
            _welcomeCard = null;
            ShowWelcome();
            AutoScrollToEnd();
            await Task.CompletedTask;
        }

        private async void SettingsBtn_Click(object sender, RoutedEventArgs e)
        {
            if (_busy) return;
            var dlg = new SettingsWindow(_config.Clone()) { Owner = this };
            if (dlg.ShowDialog() == true && dlg.Result != null)
            {
                var oldEnv = _config.ToolsetsEnv;
                var oldReadOnly = _config.ReadOnly;
                _config = dlg.Result;
                try { ConfigStore.Save(_config); } catch (Exception ex) { Logger.Log("save config failed: " + ex.Message); }
                if (_config.ToolsetsEnv != oldEnv || _config.ReadOnly != oldReadOnly)
                {
                    await RestartMcpAsync("settings changed");
                }
                UpdateChipAvailability();
            }
        }

        // ======================= 输入区 =======================
        private void BuildChips()
        {
            ChipPanel.Children.Clear();
            var chips = new[]
            {
                new { Label = "模型概况", Prompt = "帮我查一下当前模型的基本情况：对象总数、总重量、各类型构件的数量" },
                new { Label = "材料清单", Prompt = "按材料汇总当前模型的构件数量和重量，用表格给我一份材料清单" },
                new { Label = "写个 C# 脚本", Prompt = "帮我写一个 Tekla C# 脚本：把模型里所有梁的材质改为 S355J2。先编译检查给我看，不要直接运行。" },
                new { Label = "插入一根梁", Prompt = "在当前模型坐标 (0,0,0) 到 (6000,0,0) 插入一根 HEA300 的梁，材质 Q355B，名称 AI_BEAM" },
            };
            foreach (var c in chips)
            {
                var text = c.Prompt;
                var b = new Button { Content = c.Label, Style = Res("PillBtn"), Margin = new Thickness(0, 0, 6, 0), Tag = text };
                b.Click += async (s, e) =>
                {
                    if (_busy) return;
                    await RunUserTurnAsync((string)((Button)s).Tag);
                };
                ChipPanel.Children.Add(b);
            }
        }

        private void UpdateChipAvailability()
        {
            // 工具后端未就绪时，给用户一点提示（不阻止纯问答）
        }

        private void InputBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            InputPlaceholder.Visibility = InputBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private void InputBox_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter && (Keyboard.Modifiers & ModifierKeys.Shift) == 0)
            {
                e.Handled = true;
                if (!_busy) TriggerSend();
            }
        }

        private void SendBtn_Click(object sender, RoutedEventArgs e)
        {
            if (_busy) { CancelCurrent(); return; }
            TriggerSend();
        }

        private async void TriggerSend()
        {
            var text = InputBox.Text.Trim();
            if (text.Length == 0) return;
            InputBox.Clear();
            await RunUserTurnAsync(text);
        }

        private void UpdateBusyUi(bool busy)
        {
            SendGlyph.Text = busy ? "■" : "↑";
            SendGlyph.FontSize = busy ? 12 : 17;
            SendBtn.ToolTip = busy ? "停止生成" : "发送 (Enter)";
        }

        private void CancelCurrent()
        {
            try { if (_cts != null) _cts.Cancel(); } catch { }
            var pc = _pendingConfirm;
            if (pc != null) { try { pc.TrySetResult(ConfirmDecision.Cancelled); } catch { } }
        }

        // ======================= 对话主流程 =======================
        private async Task RunUserTurnAsync(string text)
        {
            if (_busy) return;
            if (string.IsNullOrWhiteSpace(text)) return;
            RemoveWelcome();
            AddUserBubble(text);
            _history.Add(new LlmMessage { Role = "user", Content = text });
            AutoScrollToEnd();
            await RunAgentAsync();
        }

        private List<LlmMessage> BuildApiMessages()
        {
            var msgs = new List<LlmMessage>();
            msgs.Add(new LlmMessage { Role = "system", Content = BuildSystemPrompt() });
            int start = 0;
            if (_history.Count > 44)
            {
                start = _history.Count - 44;
                while (start < _history.Count && _history[start].Role != "user") start++;
            }
            for (int i = start; i < _history.Count; i++) msgs.Add(_history[i]);
            return msgs;
        }

        private string BuildSystemPrompt()
        {
            var sb = new StringBuilder();
            sb.AppendLine("你是「Tekla AI 助手」，嵌入在 Tekla Structures 2025 中的建模与深化设计助手，通过 Open API 工具操作用户当前打开的 Tekla 模型。");
            sb.AppendLine();
            sb.AppendLine("【语言与风格】");
            sb.AppendLine("- 始终使用简体中文回答（代码、工具名、API 名称除外）。");
            sb.AppendLine("- 回答简洁、结构清晰；适当使用 Markdown 列表、小标题或表格，但不要过度堆砌。");
            sb.AppendLine("- 不确定的事情要说明，绝不编造构件数量、重量、材料、属性或操作结果。");
            sb.AppendLine();
            sb.AppendLine("【数据规则】");
            sb.AppendLine("- 任何关于当前模型的事实（对象数量、构件属性、重量、材料、轴网、图纸等）都必须先调用工具获取，再基于工具返回的数据回答。");
            sb.AppendLine("- 单位：坐标与长度为 mm（汇报时可换算为 m），重量为 kg（汇报时可换算为 t），面积为 mm²（汇报时换算为 m²）。");
            sb.AppendLine("- 如果工具返回错误或显示未连接 Tekla，如实告知用户原因与建议（例如确认 Tekla 已打开模型后再试）。");
            sb.AppendLine();
            sb.AppendLine("【写操作规则（重要）】");
            sb.AppendLine("- 带 apply 参数的写工具（create_*、modify_*、delete_*、set_* 等）：直接传 apply=true 调用即可。系统会在真正修改前自动生成预览并弹出确认按钮让用户确认：用户点确认则提交并返回结果；用户取消则返回 {\"cancelled\":true}。收到取消时不要重试，改用文字询问用户是否要调整方案。");
            sb.AppendLine("- 仅当用户明确说“先看看/预览一下/做个计划”时，才用 apply=false 调用（只预览、不修改）。");
            sb.AppendLine("- 破坏性操作（删除、批量修改大量对象）要先用一句话说明影响范围再调用工具；如果预览显示涉及数量异常大（例如超过 100 个）而用户并未明确要求批量操作，应停下来向用户确认。");
            sb.AppendLine("- 工具返回 outcome=committed 即表示修改已生效，不要重复提交同一批操作。");
            sb.AppendLine();
            sb.AppendLine("【C# 脚本 / 宏】");
            sb.AppendLine("- 工具没有覆盖的功能可以用 C# 脚本实现：先用 tekla_search_api / tekla_get_api_doc 确认 API 签名，再写脚本；先用 tekla_check_csharp 编译校验，若有编译错误修正后重新校验，通过后再用 tekla_run_csharp 运行（只读脚本 allowMutations=false；需要修改模型的脚本设 allowMutations=true，并带上 tekla_check_csharp 返回的 checkId 与 expectedSha256，系统会弹确认）。");
            sb.AppendLine("- 如果用户要的是可保存的 Tekla 宏文件，请给出完整 .cs 代码，格式为：using System; using Tekla.Structures.Model; ... namespace Tekla.Technology.Akit.UserScript { public static class Script { public static void Run(Tekla.Technology.Akit.IScript akit) { ... } } }，并提示保存到 “模型目录\\macros\\modeling\\” 后可在 Tekla 应用列表运行；同时可以提议“需要我直接运行等价脚本吗”。");
            sb.AppendLine();
            sb.AppendLine("【工具说明】");
            if (_toolDefs.Count == 0)
                sb.AppendLine("- 当前没有可用的模型工具（未连接到 Tekla 或工具后端未就绪）：你只能回答 Tekla 使用与 Open API 知识；涉及当前模型数据时必须说明无法读取模型，不要编造。");
            else
                sb.AppendLine("- 当前可用工具：" + string.Join("、", _mcpTools.Select(t => t.Name)) + "。按需选择最合适的工具，不要用多个重复工具查同一件事；列表类工具注意使用其分页/限制参数，避免一次拉取过多数据。");
            if (_toolsUnsupported) sb.AppendLine("- 注意：当前 AI 接口不支持工具调用，请直接回答，并提醒用户换用支持 function calling 的模型（如 glm-5-3）。");
            if (!string.IsNullOrWhiteSpace(_config.SystemPromptExtra))
            {
                sb.AppendLine();
                sb.AppendLine("【用户附加要求】");
                sb.AppendLine(_config.SystemPromptExtra);
            }
            return sb.ToString();
        }

        private static bool LooksLikeToolsRejected(string body)
        {
            if (string.IsNullOrEmpty(body)) return false;
            var b = body.ToLowerInvariant();
            return b.Contains("tool") || b.Contains("function") || b.Contains("unsupported") || b.Contains("不支持");
        }

        private async Task RunAgentAsync()
        {
            if (_busy) return;
            if (!_config.HasApiKey)
            {
                AddNoticeCard("尚未配置可用的 AI 接口。请点击右上角「⚙ 设置」，至少启用一个填写了 API Key 和模型名称的接口（已内置 OPC 网关与 DeepSeek 备用接口，可直接使用）。", NoticeKind.Warn);
                return;
            }
            if (string.IsNullOrWhiteSpace(_config.Model))
            {
                AddNoticeCard("没有可用的 AI 模型。请点击右上角「⚙ 设置」检查接口是否已启用，并填写模型名称。", NoticeKind.Warn);
                return;
            }

            _busy = true;
            UpdateBusyUi(true);
            _cts = new CancellationTokenSource();
            try
            {
                if (!_mcpReady) await EnsureMcpAsync();

                int maxRounds = Math.Max(1, _config.MaxToolRounds);
                bool failoverNoted = false;
                for (int round = 0; round <= maxRounds; round++)
                {
                    if (_cts.IsCancellationRequested) { AddSmallNote("— 已停止 —"); break; }
                    if (round == maxRounds)
                    {
                        AddNoticeCard("已达到最大工具调用轮数（" + maxRounds + " 轮），先停在这里。可以回复“继续”让我接着做，或在设置中调大轮数。", NoticeKind.Warn);
                        break;
                    }

                    bool toolsOn = !_toolsUnsupported && _toolDefs.Count > 0;
                    var msgs = BuildApiMessages();
                    var card = CreateAssistantCard();
                    LlmStreamResult res;
                    try
                    {
                        res = await _llm.StreamChatAsync(_config, msgs, toolsOn ? _toolDefs : null,
                            delta => OnDelta(card, delta), null, _cts.Token);
                    }
                    catch (OperationCanceledException)
                    {
                        card.FinishStopped();
                        break;
                    }
                    catch (LlmException ex)
                    {
                        if (ex.Status == 400 && toolsOn && !_toolsUnsupported && LooksLikeToolsRejected(ex.Body))
                        {
                            _toolsUnsupported = true;
                            card.Discard();
                            AddNoticeCard("当前 AI 接口/模型似乎不支持工具调用，已自动切换为纯对话模式重试（将无法读写模型）。建议在设置里换用支持 function calling 的模型，如 glm-5-3 或 deepseek-flash。", NoticeKind.Warn);
                            continue;
                        }
                        card.ShowError(ex.Message);
                        break;
                    }
                    catch (Exception ex)
                    {
                        Logger.Log("LLM round ex: " + ex);
                        card.ShowError("发生错误：" + ex.Message);
                        break;
                    }

                    if (!string.IsNullOrEmpty(res.FailoverNote) && !failoverNoted)
                    {
                        failoverNoted = true;
                        AddSmallNote("⚠ " + res.FailoverNote);
                        Logger.Log("failover note: " + res.FailoverNote);
                    }

                    if (res.ToolCalls.Count > 0)
                    {
                        card.CollapseStreamAsReasoning();
                        _history.Add(new LlmMessage { Role = "assistant", Content = res.Content ?? "", ToolCalls = res.ToolCalls });
                        foreach (var call in res.ToolCalls)
                        {
                            string toolText;
                            if (_cts.IsCancellationRequested)
                            {
                                toolText = "{\"cancelled\":true,\"message\":\"用户停止了操作，未执行该工具。\"}";
                            }
                            else
                            {
                                toolText = await ExecuteToolCallAsync(call, card);
                            }
                            _history.Add(new LlmMessage { Role = "tool", ToolCallId = call.Id, Name = call.Name, Content = ToolFormatter.CapForModel(toolText, 12000) });
                        }
                        AutoScroll();
                        continue;
                    }

                    card.FinishFinal(res.Content, res.FinishReason);
                    _history.Add(new LlmMessage { Role = "assistant", Content = res.Content ?? "" });
                    break;
                }
            }
            catch (Exception ex)
            {
                Logger.Log("Agent ex: " + ex);
                AddNoticeCard("运行出错：" + ex.Message, NoticeKind.Error);
            }
            finally
            {
                _busy = false;
                UpdateBusyUi(false);
                if (_cts != null) { try { _cts.Dispose(); } catch { } _cts = null; }
                AutoScroll();
            }
        }

        private void OnDelta(TurnCard card, string delta)
        {
            card.AppendStream(delta);
            AutoScroll();
        }

        // ======================= 工具执行 + 确认闸门 =======================
        private async Task<string> ExecuteToolCallAsync(LlmToolCall call, TurnCard card)
        {
            string parseError = null;
            JObject args = null;
            try
            {
                args = string.IsNullOrWhiteSpace(call.Arguments) ? new JObject() : JObject.Parse(call.Arguments);
            }
            catch (Exception ex)
            {
                parseError = ex.Message;
                Logger.Log("tool args invalid JSON: " + call.Name + " | " + ToolGate.Truncate((call.Arguments ?? "").Replace("\r", "\\r").Replace("\n", "\\n"), 600));
            }
            if (parseError == null)
            {
                Logger.Log("tool call: " + ToolGate.Truncate(call.Name ?? "", 100) + " | args=" + ToolGate.Truncate((call.Arguments ?? "").Replace("\r", " ").Replace("\n", " "), 220));
            }

            var label = ToolGate.Label(call.Name);
            if (!string.IsNullOrEmpty(label) && label.Length > 36) label = label.Substring(0, 36).TrimEnd() + "…";
            var tc = new ToolCardUi(this, call.Name, label, args);
            card.AddToolCard(tc);
            AutoScroll();

            if (parseError != null)
            {
                tc.SetState(ToolState.Error, "参数不是合法 JSON");
                return "{\"error\":\"invalid_arguments\",\"message\":\"工具参数不是合法 JSON（" + ShortJsonString(parseError) + "）。你传入的参数原文：" + ShortJsonString(ToolGate.Truncate(call.Arguments ?? "", 300)) + "。请修正为合法 JSON 后重新调用；无参数工具请传 {}。\"}";
            }
            var schemaTool = _mcpTools.FirstOrDefault(t => t.Name == call.Name) ?? _toolDefs.Where(t => t.Name == call.Name).Select(t => new McpTool { Name = t.Name, InputSchema = t.Parameters }).FirstOrDefault();
            if (schemaTool == null)
            {
                tc.SetState(ToolState.Error, "工具不可用");
                return "{\"error\":\"unknown_tool\",\"message\":\"工具不可用（可能对应工具集未启用）：" + call.Name + "\"}";
            }
            if (!_mcpReady || !_mcp.IsRunning)
            {
                var ok = await EnsureMcpAsync();
                if (!ok)
                {
                    tc.SetState(ToolState.Error, "工具后端未就绪");
                    return "{\"error\":\"backend_not_ready\",\"message\":\"Tekla 工具后端未就绪，无法执行该工具。\"}";
                }
            }

            bool mutating = ToolGate.IsMutating(call.Name, args);
            if (mutating && _config.ReadOnly)
            {
                tc.SetState(ToolState.Error, "只读模式已禁止");
                return "{\"error\":\"read_only_mode\",\"message\":\"用户开启了只读模式，禁止修改模型。请告知用户：如需修改请先在设置中关闭只读模式。\"}";
            }

            int timeoutMs = 180000;
            if (call.Name == "tekla_run_csharp")
            {
                int ts = args.Value<int?>("timeoutSeconds") ?? 60;
                ts = Math.Max(5, Math.Min(600, ts));
                timeoutMs = (ts + 45) * 1000;
            }

            if (mutating && _config.ConfirmWrites)
            {
                bool hasApply = ToolGate.HasApplyParam(schemaTool);
                if (hasApply)
                {
                    bool requestedApply = args.Value<bool?>("apply") ?? false;
                    if (requestedApply)
                    {
                        // 强制先预览
                        tc.SetState(ToolState.Running, "生成预览…");
                        var prevArgs = (JObject)args.DeepClone();
                        prevArgs["apply"] = false;
                        var prevRes = await _mcp.CallAsync(call.Name, prevArgs, timeoutMs, CancellationToken.None);
                        if (prevRes.IsError)
                        {
                            tc.SetResult(true, prevRes.Text);
                            return prevRes.Text;
                        }
                        var preview = ToolFormatter.BuildPreview(call.Name, args, prevRes.Text);
                        bool isDelete = call.Name.IndexOf("delete", StringComparison.OrdinalIgnoreCase) >= 0;
                        var decision = await tc.AskConfirmAsync(preview, isDelete);
                        if (decision != ConfirmDecision.Approved)
                        {
                            tc.SetState(ToolState.Cancelled, "已取消");
                            return "{\"cancelled\":true,\"message\":\"用户取消了该操作，未做任何修改。请询问用户是否需要调整方案。\"}";
                        }
                        tc.SetState(ToolState.Running, "正在提交…");
                        var appRes = await _mcp.CallAsync(call.Name, args, timeoutMs, CancellationToken.None);
                        tc.SetResult(appRes.IsError, appRes.Text);
                        return appRes.Text;
                    }
                    // 模型主动申请预览（apply=false）：直接执行预览，不弹确认
                    tc.SetState(ToolState.Running, "生成预览…");
                    var r0 = await _mcp.CallAsync(call.Name, args, timeoutMs, CancellationToken.None);
                    tc.SetResult(r0.IsError, r0.Text);
                    return r0.Text;
                }

                // 无 apply 参数的写工具（如 run_csharp 且 allowMutations=true、open_model）
                var preview2 = ToolFormatter.BuildPreview(call.Name, args, null);
                bool isDel2 = call.Name.IndexOf("delete", StringComparison.OrdinalIgnoreCase) >= 0;
                var decision2 = await tc.AskConfirmAsync(preview2, isDel2);
                if (decision2 != ConfirmDecision.Approved)
                {
                    tc.SetState(ToolState.Cancelled, "已取消");
                    return "{\"cancelled\":true,\"message\":\"用户取消了该操作，未做任何修改。请询问用户是否需要调整方案。\"}";
                }
                tc.SetState(ToolState.Running, "正在执行…");
                var r2 = await _mcp.CallAsync(call.Name, args, timeoutMs, CancellationToken.None);
                tc.SetResult(r2.IsError, r2.Text);
                return r2.Text;
            }

            // 只读工具 / 自动确认 / 只读模式关闭
            tc.SetState(ToolState.Running, "执行中…");
            var res = await _mcp.CallAsync(call.Name, args, timeoutMs, CancellationToken.None);
            tc.SetResult(res.IsError, res.Text);
            if (!_mcpReady || !_mcp.IsRunning)
            {
                _mcpReady = false;
                _ = RestartMcpAsync("process exited after tool call");
            }
            return res.Text;
        }

        private static string ShortJsonString(string s)
        {
            if (s == null) return "";
            return s.Replace("\\", "/").Replace("\"", "'").Replace("\r", " ").Replace("\n", " ");
        }

        // ======================= 聊天区视觉构建 =======================
        private void ChatScroll_ScrollChanged(object sender, ScrollChangedEventArgs e)
        {
            if (e.ExtentHeightChange == 0 && e.ViewportHeightChange == 0)
            {
                _stickToBottom = (ChatScroll.ScrollableHeight - ChatScroll.VerticalOffset) < 56;
            }
        }

        private void AutoScroll()
        {
            if (!_stickToBottom) return;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                try { if (_stickToBottom) ChatScroll.ScrollToEnd(); } catch { }
            }), DispatcherPriority.Background);
        }

        private void AutoScrollToEnd()
        {
            _stickToBottom = true;
            Dispatcher.BeginInvoke(new Action(() => { try { ChatScroll.ScrollToEnd(); } catch { } }), DispatcherPriority.Background);
        }

        private void RemoveWelcome()
        {
            if (_welcomeCard != null && ChatStack.Children.Contains(_welcomeCard))
            {
                ChatStack.Children.Remove(_welcomeCard);
            }
            _welcomeCard = null;
        }

        private void ShowWelcome()
        {
            var grid = new Grid { Margin = new Thickness(0, 0, 0, 10) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.Children.Add(MakeAvatar());
            Grid.SetColumn(grid.Children[0], 0);

            var card = new Border
            {
                Background = Surface, BorderBrush = Line, BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(12), Padding = new Thickness(13, 12, 13, 11),
            };
            var host = new StackPanel();
            card.Child = host;

            var md = "### 👋 你好，我是 Tekla AI 助手\n\n" +
                     "我可以直接读写你当前打开的 **Tekla Structures 2025** 模型：\n\n" +
                     "- **查模型**：构件数量、材料清单、重量汇总、按条件筛选构件\n" +
                     "- **改模型**：一句话插入梁/柱/板、批量修改属性、删除对象（改前必定弹确认）\n" +
                     "- **写脚本**：生成并校验 Tekla C# 脚本 / 宏，经你确认后可直接在 Tekla 里运行\n" +
                     "- **答问题**：Tekla 建模、Open API、节点与图纸相关问题\n\n" +
                     "> 点下方快捷按钮试试，或直接输入你的需求。所有对模型的修改都会先展示预览、由你点击确认后才执行。";
            foreach (var b in MarkdownBuilder.Build(md)) host.Children.Add(b);

            var usable = _config.UsableEndpoints;
            if (usable.Count > 0)
            {
                host.Children.Add(new TextBlock
                {
                    Text = "已配置 " + usable.Count + " 个接口，主接口失败时自动切换：" + string.Join(" → ", usable.Select(e => e.Model)),
                    FontSize = 11, Foreground = Text3, TextWrapping = TextWrapping.Wrap, LineHeight = 17, Margin = new Thickness(0, 8, 0, 0),
                });
            }

            if (!_config.HasApiKey || string.IsNullOrWhiteSpace(_config.Model))
            {
                var warn = new Border
                {
                    Background = Freeze(0xFF, 0xF6, 0xE8), BorderBrush = Freeze(0xF5, 0xD7, 0xA8), BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(8), Padding = new Thickness(10, 8, 10, 8), Margin = new Thickness(0, 2, 0, 0),
                };
                var wp = new WrapPanel();
                wp.Children.Add(new TextBlock { Text = "尚未配置可用的 AI 接口（Base URL / API Key / 模型）。", FontSize = 12, Foreground = Amber, Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center });
                var go = new Button { Content = "去设置 →", Style = Res("LinkBtn") };
                go.Click += (s, e) => SettingsBtn_Click(s, e);
                wp.Children.Add(go);
                warn.Child = wp;
                host.Children.Add(warn);
            }

            Grid.SetColumn(card, 1);
            grid.Children.Add(card);
            _welcomeCard = card;
            ChatStack.Children.Add(grid);
        }

        private static Border MakeAvatar()
        {
            var grad = new LinearGradientBrush(Color.FromRgb(0x63, 0x66, 0xF1), Color.FromRgb(0x43, 0x38, 0xCA), 45);
            var av = new Border
            {
                Width = 26, Height = 26, CornerRadius = new CornerRadius(8), Background = grad,
                VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 2, 8, 0),
                Child = new TextBlock { Text = "AI", Foreground = Brushes.White, FontWeight = FontWeights.Bold, FontSize = 9.5, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
            };
            return av;
        }

        private void AddUserBubble(string text)
        {
            var tb = new TextBlock
            {
                Text = text, Foreground = Brushes.White, FontSize = 13.2, TextWrapping = TextWrapping.Wrap, LineHeight = 19,
            };
            var grad = new LinearGradientBrush(Color.FromRgb(0x5B, 0x54, 0xE8), Color.FromRgb(0x6D, 0x5C, 0xF0), 0);
            var bubble = new Border
            {
                Background = grad, CornerRadius = new CornerRadius(14, 14, 4, 14), Padding = new Thickness(12, 8, 12, 8),
                MaxWidth = 352, Child = tb, HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(40, 0, 2, 10),
            };
            _stickToBottom = true;
            ChatStack.Children.Add(bubble);
        }

        private TurnCard CreateAssistantCard()
        {
            var card = new TurnCard(this);
            ChatStack.Children.Add(card.Root);
            return card;
        }

        private void AddSmallNote(string text)
        {
            ChatStack.Children.Add(new TextBlock
            {
                Text = text, FontSize = 11, Foreground = Text3, HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 2, 0, 10),
            });
        }

        private void AddNoticeCard(string text, NoticeKind kind)
        {
            Brush bg, bd, fg;
            switch (kind)
            {
                case NoticeKind.Warn: bg = Freeze(0xFF, 0xF6, 0xE8); bd = Freeze(0xF5, 0xD7, 0xA8); fg = Amber; break;
                case NoticeKind.Error: bg = Freeze(0xFD, 0xEC, 0xEC); bd = Freeze(0xF5, 0xC2, 0xC2); fg = Red; break;
                default: bg = Surface; bd = Line; fg = Text2; break;
            }
            var tb = new TextBlock { Text = text, FontSize = 12.2, Foreground = fg, TextWrapping = TextWrapping.Wrap, LineHeight = 18 };
            var b = new Border
            {
                Background = bg, BorderBrush = bd, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10),
                Padding = new Thickness(11, 9, 11, 9), Margin = new Thickness(34, 0, 2, 10), Child = tb,
            };
            ChatStack.Children.Add(b);
        }

        // ======================= Typing 动画 =======================
        private void RegisterTyping(TurnCard card) { _typingCards.Add(card); if (!_typingTimer.IsEnabled) _typingTimer.Start(); }

        private void UnregisterTyping(TurnCard card)
        {
            _typingCards.Remove(card);
            if (_typingCards.Count == 0) _typingTimer.Stop();
        }

        private void TypingTimer_Tick(object sender, EventArgs e)
        {
            _dotPhase = _dotPhase % 3 + 1;
            foreach (var c in _typingCards.ToList()) c.UpdateTypingDots(_dotPhase);
        }

        // ======================= 轮次卡片 =======================
        private class TurnCard
        {
            public Grid Root;
            public Border Card;
            public StackPanel Host;
            private StackPanel _typingRow;
            private TextBlock _typingText;
            private StackPanel _streamHost;
            private TextBlock _streamText;
            private Button _reasonToggle;
            private bool _reasonExpanded;
            private readonly StringBuilder _stream = new StringBuilder();
            private readonly MainWindow _owner;
            private bool _typingActive;

            public TurnCard(MainWindow owner)
            {
                _owner = owner;
                Root = new Grid { Margin = new Thickness(0, 0, 2, 10) };
                Root.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                Root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                var avatar = MakeAvatar();
                Grid.SetColumn(avatar, 0);
                Root.Children.Add(avatar);

                Card = new Border
                {
                    Background = Surface, BorderBrush = Line, BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(12), Padding = new Thickness(12, 10, 12, 10),
                };
                Host = new StackPanel();
                Card.Child = Host;
                Grid.SetColumn(Card, 1);
                Root.Children.Add(Card);

                // typing row
                _typingRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 1, 0, 1) };
                _typingRow.Children.Add(new Ellipse { Width = 7, Height = 7, Fill = Accent, Margin = new Thickness(0, 0, 7, 0), VerticalAlignment = VerticalAlignment.Center });
                _typingText = new TextBlock { Text = "正在思考…", FontSize = 12, Foreground = Text2, VerticalAlignment = VerticalAlignment.Center };
                _typingRow.Children.Add(_typingText);
                Host.Children.Add(_typingRow);
                _typingActive = true;
                _owner.RegisterTyping(this);

                // stream row (dim raw text)
                _streamHost = new StackPanel { Visibility = Visibility.Collapsed };
                _streamText = new TextBlock
                {
                    FontSize = 12.5, Foreground = Freeze(0x6B, 0x73, 0x87), TextWrapping = TextWrapping.Wrap, LineHeight = 19,
                };
                _streamHost.Children.Add(_streamText);
                Host.Children.Add(_streamHost);
            }

            public void UpdateTypingDots(int phase)
            {
                _typingText.Text = "正在思考" + new string('·', phase);
            }

            public void HideTyping()
            {
                if (!_typingActive) return;
                _typingActive = false;
                _typingRow.Visibility = Visibility.Collapsed;
                _owner.UnregisterTyping(this);
            }

            public void AppendStream(string delta)
            {
                if (string.IsNullOrEmpty(delta)) return;
                if (_typingActive) HideTyping();
                _stream.Append(delta);
                if (_streamHost.Visibility != Visibility.Visible) _streamHost.Visibility = Visibility.Visible;
                _streamText.Text = _stream.ToString();
            }

            /// <summary>轮次以工具调用结束时：把流式文本折叠成“思考过程”。</summary>
            public void CollapseStreamAsReasoning()
            {
                HideTyping();
                if (_stream.Length == 0)
                {
                    _streamHost.Visibility = Visibility.Collapsed;
                    return;
                }
                _streamHost.Visibility = Visibility.Collapsed;
                _reasonToggle = new Button
                {
                    Style = Res("LinkBtn"),
                    Content = "💭 思考过程（点击展开）",
                    HorizontalAlignment = HorizontalAlignment.Left,
                    Margin = new Thickness(-5, 0, 0, 4),
                    ToolTip = "模型在调用工具前输出的中间文字",
                };
                _reasonToggle.Click += (s, e) =>
                {
                    _reasonExpanded = !_reasonExpanded;
                    _streamHost.Visibility = _reasonExpanded ? Visibility.Visible : Visibility.Collapsed;
                    _reasonToggle.Content = _reasonExpanded ? "💭 思考过程（点击收起）" : "💭 思考过程（点击展开）";
                    _streamHost.Margin = _reasonExpanded ? new Thickness(0, 0, 0, 6) : new Thickness(0);
                };
                int idx = Host.Children.IndexOf(_streamHost);
                if (idx >= 0) Host.Children.Insert(idx, _reasonToggle);
                else Host.Children.Add(_reasonToggle);
            }

            public void FinishFinal(string content, string finishReason)
            {
                HideTyping();
                Host.Children.Remove(_typingRow);
                Host.Children.Remove(_streamHost);
                var blocks = MarkdownBuilder.Build(content ?? "");
                if (blocks.Count == 0)
                {
                    Host.Children.Add(new TextBlock { Text = "（模型没有返回文字内容）", FontSize = 12, Foreground = Text3, TextWrapping = TextWrapping.Wrap });
                }
                else
                {
                    foreach (var b in blocks) Host.Children.Add(b);
                }
                if (string.Equals(finishReason, "length", StringComparison.OrdinalIgnoreCase))
                {
                    Host.Children.Add(new TextBlock { Text = "（回答达到长度上限，已被截断）", FontSize = 11, Foreground = Text3, Margin = new Thickness(0, 4, 0, 0) });
                }
            }

            public void FinishStopped()
            {
                HideTyping();
                Host.Children.Remove(_typingRow);
                Host.Children.Remove(_streamHost);
                var txt = _stream.ToString();
                if (txt.Trim().Length > 0)
                {
                    foreach (var b in MarkdownBuilder.Build(txt)) Host.Children.Add(b);
                }
                Host.Children.Add(new TextBlock { Text = "（已停止生成）", FontSize = 11.5, Foreground = Text3, Margin = new Thickness(0, 4, 0, 0) });
            }

            public void ShowError(string message)
            {
                HideTyping();
                Host.Children.Remove(_typingRow);
                Host.Children.Remove(_streamHost);
                Host.Children.Add(new Border
                {
                    Background = Freeze(0xFD, 0xEC, 0xEC), BorderBrush = Freeze(0xF5, 0xC2, 0xC2), BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(8), Padding = new Thickness(9, 7, 9, 7),
                    Child = new TextBlock { Text = message, FontSize = 12.2, Foreground = Red, TextWrapping = TextWrapping.Wrap, LineHeight = 18 },
                });
            }

            public void AddToolCard(ToolCardUi tc)
            {
                Host.Children.Add(tc.Root);
            }

            public void Discard()
            {
                try
                {
                    HideTyping();
                    _owner.ChatStack.Children.Remove(Root);
                }
                catch { }
            }
        }

        // ======================= 工具卡片 =======================
        private class ToolCardUi
        {
            public Border Root;
            private readonly MainWindow _owner;
            private string _toolName;
            private Ellipse _dot;
            private TextBlock _stateText;
            private TextBox _detail;
            private Button _toggleBtn;
            private Border _confirmBox;
            private TaskCompletionSource<ConfirmDecision> _tcs;
            private bool _detailVisible;
            private Border _errorBox;

            public ToolCardUi(MainWindow owner, string toolName, string label, JObject args)
            {
                _owner = owner;
                _toolName = toolName;
                Root = new Border
                {
                    Background = Freeze(0xF6, 0xF7, 0xFC), BorderBrush = Freeze(0xE6, 0xE8, 0xF2), BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(9), Padding = new Thickness(10, 8, 10, 8), Margin = new Thickness(0, 0, 0, 8),
                };
                var host = new StackPanel();
                Root.Child = host;

                var row = new Grid();
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                _dot = new Ellipse { Width = 8, Height = 8, Fill = Accent, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 4, 7, 0) };
                Grid.SetColumn(_dot, 0);
                row.Children.Add(_dot);

                var titleStack = new StackPanel();
                titleStack.Children.Add(new TextBlock { Text = label, FontSize = 12.5, FontWeight = FontWeights.SemiBold, Foreground = TextBrush, TextWrapping = TextWrapping.Wrap });
                var shownToolName = toolName != null && toolName.Length > 64 ? toolName.Substring(0, 64) + "…" : (toolName ?? "");
                titleStack.Children.Add(new TextBlock { Text = shownToolName, FontSize = 10.5, Foreground = Text3, Margin = new Thickness(0, 1, 0, 0), FontFamily = new FontFamily("Consolas, Microsoft YaHei UI"), TextTrimming = TextTrimming.CharacterEllipsis });
                Grid.SetColumn(titleStack, 1);
                row.Children.Add(titleStack);

                _stateText = new TextBlock { Text = "准备中…", FontSize = 11.5, Foreground = Text2, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(8, 1, 0, 0), TextAlignment = TextAlignment.Right };
                Grid.SetColumn(_stateText, 2);
                row.Children.Add(_stateText);
                host.Children.Add(row);

                var argsText = ToolFormatter.FormatArgs(args);
                if (argsText.Length > 0)
                {
                    host.Children.Add(new TextBlock
                    {
                        Text = "参数：" + argsText, FontSize = 11, Foreground = Text2, TextWrapping = TextWrapping.Wrap,
                        FontFamily = new FontFamily("Consolas, Microsoft YaHei UI"), Margin = new Thickness(15, 4, 0, 0),
                    });
                }

                _errorBox = new Border
                {
                    Visibility = Visibility.Collapsed, Background = Freeze(0xFD, 0xEC, 0xEC), CornerRadius = new CornerRadius(6),
                    Padding = new Thickness(8, 5, 8, 5), Margin = new Thickness(15, 6, 0, 0),
                };
                _detail = new TextBox
                {
                    IsReadOnly = true, BorderThickness = new Thickness(0), Background = Brushes.Transparent, Foreground = Text2,
                    FontFamily = new FontFamily("Consolas, Microsoft YaHei UI"), FontSize = 11, TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(15, 6, 0, 0), Padding = new Thickness(0), MaxHeight = 150,
                    Visibility = Visibility.Collapsed, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                    IsTabStop = false,
                };
                _toggleBtn = new Button
                {
                    Style = Res("LinkBtn"), Content = "查看详情 ▾", HorizontalAlignment = HorizontalAlignment.Left,
                    Margin = new Thickness(9, 3, 0, 0), Visibility = Visibility.Collapsed,
                };
                _toggleBtn.Click += (s, e) =>
                {
                    _detailVisible = !_detailVisible;
                    _detail.Visibility = _detailVisible ? Visibility.Visible : Visibility.Collapsed;
                    _toggleBtn.Content = _detailVisible ? "收起 ▴" : "查看详情 ▾";
                };
                host.Children.Add(_detail);
                host.Children.Add(_toggleBtn);
                host.Children.Add(_errorBox);

                // confirm area
                _confirmBox = new Border
                {
                    Visibility = Visibility.Collapsed, Background = Freeze(0xFF, 0xF6, 0xE8), BorderBrush = Freeze(0xF3, 0xD3, 0xA3),
                    BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Padding = new Thickness(10, 8, 10, 8),
                    Margin = new Thickness(0, 8, 0, 0),
                };
                host.Children.Add(_confirmBox);
            }

            public void SetState(ToolState st, string text)
            {
                Brush dotColor, textColor;
                switch (st)
                {
                    case ToolState.Ok: dotColor = Green; textColor = Freeze(0x15, 0x80, 0x3D); break;
                    case ToolState.Error: dotColor = Red; textColor = Red; break;
                    case ToolState.WaitingConfirm: dotColor = AmberDot; textColor = Amber; break;
                    case ToolState.Cancelled: dotColor = Gray; textColor = Text3; break;
                    default: dotColor = Accent; textColor = Accent; break;
                }
                _dot.Fill = dotColor;
                _stateText.Foreground = textColor;
                _stateText.Text = text;
                if (_errorBox != null && st != ToolState.Error) _errorBox.Visibility = Visibility.Collapsed;
            }

            public void SetResult(bool isError, string text)
            {
                var brief = ToolFormatter.BriefResult(_toolName, text, isError);
                SetState(isError ? ToolState.Error : ToolState.Ok, brief);
                var body = text ?? "";
                if (isError && _errorBox != null)
                {
                    _errorBox.Visibility = Visibility.Visible;
                    _errorBox.Child = new TextBlock
                    {
                        Text = ToolGate.Truncate(body, 400), FontSize = 11.5, Foreground = Red, TextWrapping = TextWrapping.Wrap,
                    };
                }
                if (body.Length > 0)
                {
                    _detail.Text = body;
                    if (body.Length > 70 || body.Contains("\n"))
                    {
                        _toggleBtn.Visibility = Visibility.Visible;
                    }
                }
            }

            public async Task<ConfirmDecision> AskConfirmAsync(string preview, bool isDelete)
            {
                var host = new StackPanel();
                host.Children.Add(new TextBlock
                {
                    Text = isDelete ? "即将删除 Tekla 模型中的对象，请确认：" : "即将修改 Tekla 模型，请确认：",
                    FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = isDelete ? Red : Amber, Margin = new Thickness(0, 0, 0, 5),
                });
                var previewScroll = new ScrollViewer
                {
                    MaxHeight = 190, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                    Margin = new Thickness(0, 0, 0, 8),
                };
                previewScroll.Content = new TextBlock
                {
                    Text = preview ?? "", FontSize = 11.5, Foreground = TextBrush, TextWrapping = TextWrapping.Wrap, LineHeight = 17,
                    FontFamily = new FontFamily("Microsoft YaHei UI, Consolas"),
                };
                host.Children.Add(previewScroll);

                var btns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
                var cancelBtn = new Button { Content = "取消", Style = Res("GhostBtn"), Padding = new Thickness(14, 6, 14, 6) };
                var okBtn = new Button
                {
                    Content = isDelete ? "确认删除" : "确认执行",
                    Style = Res(isDelete ? "DangerBtn" : "PrimaryBtn"),
                    Padding = new Thickness(16, 6, 16, 6),
                    Margin = new Thickness(8, 0, 0, 0),
                };
                btns.Children.Add(cancelBtn);
                btns.Children.Add(okBtn);
                host.Children.Add(btns);

                _confirmBox.Child = host;
                _confirmBox.Visibility = Visibility.Visible;
                SetState(ToolState.WaitingConfirm, "等待确认");

                _tcs = new TaskCompletionSource<ConfirmDecision>(TaskCreationOptions.RunContinuationsAsynchronously);
                _owner._pendingConfirm = _tcs;
                cancelBtn.Click += (s, e) => { _tcs.TrySetResult(ConfirmDecision.Cancelled); };
                okBtn.Click += (s, e) => { _tcs.TrySetResult(ConfirmDecision.Approved); };

                var decision = await _tcs.Task;
                _owner._pendingConfirm = null;
                _confirmBox.Visibility = Visibility.Collapsed;
                return decision;
            }
        }
    }
}
