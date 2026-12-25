using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using TeklaAI.Services;

namespace TeklaAI
{
    public partial class SettingsWindow : Window
    {
        /// <summary>保存后的配置；用户取消时为 null。</summary>
        public AppConfig Result { get; private set; }

        private readonly AppConfig _cfg;
        private readonly LlmClient _llm = new LlmClient();
        private bool _loading;
        private bool _testing;
        private CancellationTokenSource _testCts;

        private static readonly SolidColorBrush GreenFg = Freeze(0x15, 0x80, 0x3D);
        private static readonly SolidColorBrush RedFg = Freeze(0xDC, 0x26, 0x26);
        private static readonly SolidColorBrush BodyFg = Freeze(0x5B, 0x64, 0x78);
        private static readonly SolidColorBrush HintFg = Freeze(0x98, 0xA0, 0xB3);

        private static SolidColorBrush Freeze(byte r, byte g, byte b)
        {
            var br = new SolidColorBrush(Color.FromRgb(r, g, b));
            br.Freeze();
            return br;
        }

        private class EndpointRow
        {
            public EndpointConfig Ep;
            public int Priority { get; set; }
            public string ListTitle { get { return Ep.ListTitle; } }
            public string ListSubtitle { get { return Ep.ListSubtitle; } }
        }

        public SettingsWindow(AppConfig config)
        {
            InitializeComponent();
            _cfg = config ?? new AppConfig();
            if (_cfg.Endpoints == null) _cfg.Endpoints = new List<EndpointConfig>();

            _loading = true;
            LoadGeneralFields();
            var presetItems = new List<string> { "套用预设填充…" };
            presetItems.AddRange(Presets.All.Select(p => p.Name));
            PresetBox.ItemsSource = presetItems;
            PresetBox.SelectedIndex = 0;
            _loading = false;

            RefreshList(_cfg.Endpoints.Count > 0 ? 0 : -1);
        }

        // ======================= 生命周期 =======================
        private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.LeftButton == MouseButtonState.Pressed)
            {
                try { DragMove(); } catch { }
            }
        }

        private void CloseBtn_Click(object sender, RoutedEventArgs e) { Close(); }

        private void CancelBtn_Click(object sender, RoutedEventArgs e) { Close(); }

        protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
        {
            try { if (_testCts != null) _testCts.Cancel(); } catch { }
            base.OnClosing(e);
        }

        // ======================= 通用字段 =======================
        private void LoadGeneralFields()
        {
            var ts = new HashSet<string>(_cfg.EnabledToolsets);
            TsModel.IsChecked = ts.Contains("model");
            TsAnalytics.IsChecked = ts.Contains("analytics");
            TsScripting.IsChecked = ts.Contains("scripting");
            TsDrawings.IsChecked = ts.Contains("drawings");
            TsFiles.IsChecked = ts.Contains("files");
            TsVisual.IsChecked = ts.Contains("visual");
            ReadOnlyCheck.IsChecked = _cfg.ReadOnly;
            ConfirmCheck.IsChecked = _cfg.ConfirmWrites;
            TempBox.Text = _cfg.Temperature.ToString("0.##", CultureInfo.InvariantCulture);
            RoundsBox.Text = _cfg.MaxToolRounds.ToString(CultureInfo.InvariantCulture);
            PromptBox.Text = _cfg.SystemPromptExtra ?? "";
        }

        private void ShowFooter(string text, bool isError)
        {
            ErrText.Text = text;
            ErrText.Foreground = isError ? RedFg : HintFg;
        }

        // ======================= 接口列表 =======================
        private EndpointConfig SelectedEndpoint
        {
            get
            {
                int i = EndpointList.SelectedIndex;
                if (i < 0 || i >= _cfg.Endpoints.Count) return null;
                return _cfg.Endpoints[i];
            }
        }

        private List<EndpointRow> BuildRows()
        {
            var rows = new List<EndpointRow>();
            for (int i = 0; i < _cfg.Endpoints.Count; i++)
                rows.Add(new EndpointRow { Ep = _cfg.Endpoints[i], Priority = i + 1 });
            return rows;
        }

        private void RefreshList(int selectIndex)
        {
            _loading = true;
            EndpointList.ItemsSource = BuildRows();
            if (selectIndex >= 0 && selectIndex < _cfg.Endpoints.Count) EndpointList.SelectedIndex = selectIndex;
            else EndpointList.SelectedIndex = -1;
            _loading = false;
            LoadEditor();
        }

        private void RefreshRowsInPlace()
        {
            int sel = EndpointList.SelectedIndex;
            _loading = true;
            EndpointList.ItemsSource = BuildRows();
            if (sel >= 0 && sel < _cfg.Endpoints.Count) EndpointList.SelectedIndex = sel;
            _loading = false;
            UpdateActionButtons();
        }

        private void EndpointList_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_loading) return;
            TestResultText.Visibility = Visibility.Collapsed;
            LoadEditor();
        }

        private void LoadEditor()
        {
            var ep = SelectedEndpoint;
            bool has = ep != null;
            _loading = true;
            EpNameBox.IsEnabled = EpUrlBox.IsEnabled = EpKeyBox.IsEnabled = EpModelBox.IsEnabled = EpEnabledCheck.IsEnabled = has;
            PresetBox.IsEnabled = has;
            if (!has)
            {
                EpNameBox.Text = ""; EpUrlBox.Text = ""; EpKeyBox.Text = ""; EpModelBox.Text = "";
                EpEnabledCheck.IsChecked = false;
                EditorTitle.Text = "接口详情（未选择接口）";
                PresetNote.Text = "";
                _loading = false;
                UpdateActionButtons();
                return;
            }
            int idx = EndpointList.SelectedIndex;
            EditorTitle.Text = "接口详情  ·  第 " + (idx + 1) + " 个尝试" + (idx == 0 ? "（主用）" : "（备用）");
            EpNameBox.Text = ep.Name ?? "";
            EpUrlBox.Text = ep.BaseUrl ?? "";
            EpKeyBox.Text = ep.ApiKey ?? "";
            EpModelBox.Text = ep.Model ?? "";
            EpEnabledCheck.IsChecked = ep.Enabled;
            PresetBox.SelectedIndex = 0;
            UpdatePresetNote();
            _loading = false;
            UpdateActionButtons();
        }

        private void UpdatePresetNote()
        {
            var p = Presets.FindByUrl(EpUrlBox.Text);
            if (p == null)
            {
                PresetNote.Text = "未匹配到内置预设，可直接填写模型名称（需支持工具调用 function calling）。";
                return;
            }
            var models = p.Models != null && p.Models.Length > 0
                ? "　可用模型：" + string.Join(" / ", p.Models.Take(8))
                : "";
            PresetNote.Text = p.Name + "：" + p.Note + models;
        }

        private void SyncEditorToEp()
        {
            var ep = SelectedEndpoint;
            if (ep == null) return;
            ep.Name = EpNameBox.Text.Trim();
            ep.BaseUrl = EpUrlBox.Text.Trim();
            ep.ApiKey = EpKeyBox.Text.Trim();
            ep.Model = EpModelBox.Text.Trim();
            ep.Enabled = EpEnabledCheck.IsChecked == true;
        }

        private void UpdateActionButtons()
        {
            int i = EndpointList.SelectedIndex;
            int n = _cfg.Endpoints.Count;
            bool busy = _testing;
            MoveUpBtn.IsEnabled = !busy && i > 0;
            MoveDownBtn.IsEnabled = !busy && i >= 0 && i < n - 1;
            AddBtn.IsEnabled = !busy;
            DeleteBtn.IsEnabled = !busy && i >= 0;
            TestOneBtn.IsEnabled = !busy && i >= 0;
            TestAllBtn.IsEnabled = !busy && n > 0;
        }

        private void Editor_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (_loading) return;
            SyncEditorToEp();
            RefreshRowsInPlace();
            UpdatePresetNote();
        }

        private void EpEnabledCheck_Click(object sender, RoutedEventArgs e)
        {
            if (_loading) return;
            SyncEditorToEp();
            RefreshRowsInPlace();
        }

        private void PresetBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_loading) return;
            int i = PresetBox.SelectedIndex;
            if (i <= 0) return;
            var ep = SelectedEndpoint;
            if (ep == null) { _loading = true; PresetBox.SelectedIndex = 0; _loading = false; return; }
            var p = Presets.All[i - 1];
            _loading = true;
            if (p.BaseUrl.Length > 0) EpUrlBox.Text = p.BaseUrl;
            if (p.Model.Length > 0)
            {
                EpModelBox.Text = p.Model;
                if (string.IsNullOrWhiteSpace(EpNameBox.Text) || EpNameBox.Text.Trim() == "新接口")
                    EpNameBox.Text = p.Name + " 接口";
            }
            PresetBox.SelectedIndex = 0;
            _loading = false;
            SyncEditorToEp();
            RefreshRowsInPlace();
            var models = p.Models != null && p.Models.Length > 0 ? "　可选模型：" + string.Join(" / ", p.Models.Take(8)) : "";
            PresetNote.Text = p.Note + models;
        }

        private void MoveUpBtn_Click(object sender, RoutedEventArgs e)
        {
            int i = EndpointList.SelectedIndex;
            if (i <= 0) return;
            var tmp = _cfg.Endpoints[i - 1];
            _cfg.Endpoints[i - 1] = _cfg.Endpoints[i];
            _cfg.Endpoints[i] = tmp;
            RefreshList(i - 1);
            ShowFooter("已调整顺序，点击「保存」后生效。", false);
        }

        private void MoveDownBtn_Click(object sender, RoutedEventArgs e)
        {
            int i = EndpointList.SelectedIndex;
            if (i < 0 || i >= _cfg.Endpoints.Count - 1) return;
            var tmp = _cfg.Endpoints[i + 1];
            _cfg.Endpoints[i + 1] = _cfg.Endpoints[i];
            _cfg.Endpoints[i] = tmp;
            RefreshList(i + 1);
            ShowFooter("已调整顺序，点击「保存」后生效。", false);
        }

        private void AddBtn_Click(object sender, RoutedEventArgs e)
        {
            _cfg.Endpoints.Add(new EndpointConfig
            {
                Name = "新接口", BaseUrl = "https://api.openai.com/v1", ApiKey = "", Model = "gpt-4o-mini", Enabled = false,
            });
            RefreshList(_cfg.Endpoints.Count - 1);
            EpNameBox.Focus();
            EpNameBox.SelectAll();
            ShowFooter("已添加新接口（默认禁用）。填好 Key 后勾选「启用该接口」，再点「保存」。", false);
        }

        private void DeleteBtn_Click(object sender, RoutedEventArgs e)
        {
            int i = EndpointList.SelectedIndex;
            if (i < 0) return;
            _cfg.Endpoints.RemoveAt(i);
            RefreshList(Math.Min(i, _cfg.Endpoints.Count - 1));
            ShowFooter("已删除该接口，点击「保存」后生效。", false);
        }

        private void ResetDefaultsBtn_Click(object sender, RoutedEventArgs e)
        {
            _cfg.Endpoints = AppConfig.DefaultEndpoints();
            RefreshList(0);
            TestResultText.Visibility = Visibility.Collapsed;
            ShowFooter("已恢复内置的 4 个接口（OPC 主用 / OPC 备用密钥 / DeepSeek 官方 / 阿里云百炼），点击「保存」后生效。", false);
        }

        // ======================= 测试连接 =======================
        private void BeginTest()
        {
            try { if (_testCts != null) _testCts.Cancel(); } catch { }
            _testCts = new CancellationTokenSource();
            _testing = true;
            UpdateActionButtons();
            TestResultText.Visibility = Visibility.Visible;
            TestResultText.Foreground = BodyFg;
        }

        private void EndTest()
        {
            _testing = false;
            UpdateActionButtons();
        }

        private async void TestOneBtn_Click(object sender, RoutedEventArgs e)
        {
            var ep = SelectedEndpoint;
            if (ep == null || _testing) return;
            SyncEditorToEp();
            BeginTest();
            var token = _testCts.Token;
            TestResultText.Foreground = BodyFg;
            TestResultText.Text = "正在测试「" + ep.ShortLabel + "」…";
            TestResult r;
            try { r = await _llm.TestAsync(ep.Clone(), token); }
            catch (Exception ex) { r = new TestResult { Ok = false, Message = ex.Message }; }
            if (token.IsCancellationRequested || !_testing) return;
            EndTest();
            TestResultText.Foreground = r.Ok ? GreenFg : RedFg;
            TestResultText.Text = (r.Ok ? "✓ " : "✗ ") + ep.ShortLabel + "：" + r.Message;
        }

        private async void TestAllBtn_Click(object sender, RoutedEventArgs e)
        {
            if (_testing || _cfg.Endpoints.Count == 0) return;
            SyncEditorToEp();
            BeginTest();
            var token = _testCts.Token;
            var eps = _cfg.Endpoints.Select(x => x.Clone()).ToList();
            var lines = new List<string>();
            TestResultText.Text = "正在依次测试 " + eps.Count + " 个接口…";
            for (int i = 0; i < eps.Count; i++)
            {
                var ep = eps[i];
                TestResultText.Foreground = BodyFg;
                TestResultText.Text = "（" + (i + 1) + "/" + eps.Count + "）正在测试「" + ep.ShortLabel + "」…\n" + string.Join("\n", lines);
                TestResult r;
                try { r = await _llm.TestAsync(ep, token); }
                catch (Exception ex) { r = new TestResult { Ok = false, Message = ex.Message }; }
                if (token.IsCancellationRequested || !_testing) return;
                lines.Add((r.Ok ? "✓ " : "✗ ") + ep.ShortLabel + "：" + r.Message);
            }
            EndTest();
            TestResultText.Foreground = BodyFg;
            TestResultText.Text = string.Join("\n", lines);
        }

        // ======================= 保存 =======================
        private void SaveBtn_Click(object sender, RoutedEventArgs e)
        {
            SyncEditorToEp();
            var problems = new List<string>();

            for (int i = 0; i < _cfg.Endpoints.Count; i++)
            {
                var ep = _cfg.Endpoints[i];
                if (!ep.Enabled) continue;
                var tag = "第 " + (i + 1) + " 个接口「" + (string.IsNullOrWhiteSpace(ep.Name) ? (string.IsNullOrWhiteSpace(ep.Model) ? "未命名" : ep.Model) : ep.Name) + "」";
                if (string.IsNullOrWhiteSpace(ep.BaseUrl)) problems.Add(tag + "缺少 Base URL");
                if (!ep.HasKey) problems.Add(tag + "缺少 API Key");
                if (string.IsNullOrWhiteSpace(ep.Model)) problems.Add(tag + "缺少模型名称");
            }
            if (problems.Count == 0 && _cfg.UsableEndpoints.Count == 0)
                problems.Add("至少需要一个已启用且配置完整的接口");

            double temp = 0;
            int rounds = 0;
            if (!double.TryParse((TempBox.Text ?? "").Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out temp) || temp < 0 || temp > 2)
                problems.Add("温度必须是 0 ~ 2 之间的数字（如 0.2）");
            if (!int.TryParse((RoundsBox.Text ?? "").Trim(), out rounds) || rounds < 1 || rounds > 40)
                problems.Add("最大工具轮数必须是 1 ~ 40 之间的整数");

            if (problems.Count > 0)
            {
                ShowFooter("无法保存：" + string.Join("；", problems), true);
                return;
            }

            _cfg.Temperature = temp;
            _cfg.MaxToolRounds = rounds;
            var sets = new List<string>();
            if (TsModel.IsChecked == true) sets.Add("model");
            if (TsAnalytics.IsChecked == true) sets.Add("analytics");
            if (TsScripting.IsChecked == true) sets.Add("scripting");
            if (TsDrawings.IsChecked == true) sets.Add("drawings");
            if (TsFiles.IsChecked == true) sets.Add("files");
            if (TsVisual.IsChecked == true) sets.Add("visual");
            _cfg.Toolsets = string.Join(",", sets);
            _cfg.ReadOnly = ReadOnlyCheck.IsChecked == true;
            _cfg.ConfirmWrites = ConfirmCheck.IsChecked == true;
            _cfg.SystemPromptExtra = (PromptBox.Text ?? "").Trim();

            ConfigStore.Normalize(_cfg);
            Result = _cfg;
            DialogResult = true;
        }
    }
}
