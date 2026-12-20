using System;
using System.Diagnostics;
using System.Drawing;
using System.Text;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace zTrans
{
    internal sealed class SettingsForm : Form
    {
        private readonly AppConfig cfg;
        private readonly TextBox baseUrl = new TextBox();
        private readonly TextBox model = new TextBox();
        private readonly TextBox apiKey = new TextBox();
        private readonly CheckBox showKey = new CheckBox();
        private readonly TextBox extraBody = new TextBox();
        private readonly ComboBox proxyMode = new ComboBox();
        private readonly TextBox proxyAddress = new TextBox();
        private readonly NumericUpDown doubleTap = new NumericUpDown();
        private readonly CheckBox autoStart = new CheckBox();
        private readonly ComboBox accent = new ComboBox();
        private readonly CheckBox autoPronounce = new CheckBox();
        private readonly ComboBox sourceLang = new ComboBox();
        private readonly ComboBox targetLang = new ComboBox();
        private readonly TextBox blacklist = new TextBox();
        private readonly HotKeyBox snipHotKey = new HotKeyBox();
        private readonly HotKeyBox cleanCopyHotKey = new HotKeyBox();
        private readonly ComboBox autoCopy = new ComboBox();
        private readonly ComboBox snipMode = new ComboBox();
        private readonly NumericUpDown popupWidth = new NumericUpDown();
        private readonly NumericUpDown popupHeight = new NumericUpDown();
        private readonly NumericUpDown inputWidth = new NumericUpDown();
        private readonly NumericUpDown inputHeight = new NumericUpDown();
        private readonly ComboBox windowCorner = new ComboBox();
        private readonly CheckBox rememberWindowSize = new CheckBox();
        private readonly Button visionTestButton = new Button();
        private LlmClient visionTestClient;

        // Raised when the hotkey box gains / loses focus (the tray app pauses the global hotkey meanwhile).
        public event Action HotKeyEditing;
        public event Action HotKeyEditDone;
        private readonly Label testResult = new Label();
        private readonly Button testButton = new Button();
        private LlmClient testClient;

        public SettingsForm(AppConfig cfg)
        {
            this.cfg = cfg;
            BuildUi();
            LoadValues();
        }

        private void BuildUi()
        {
            Text = "zTrans · 设置";
            Icon = Ui.CreateAppIcon(false);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            Font = Ui.NewFont(9.5f, FontStyle.Regular);
            AutoScaleMode = AutoScaleMode.None;
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;
            Padding = new Padding(Ui.S(12));

            TableLayoutPanel t = new TableLayoutPanel();
            t.ColumnCount = 2;
            t.AutoSize = true;
            t.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            t.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, Ui.S(392)));
            Controls.Add(t);

            AddRow(t, "接口地址", baseUrl, "OpenAI 兼容格式，例如 https://api.deepseek.com");
            AddRow(t, "模型名称", model, "DeepSeek 快速模型：deepseek-v4-flash");

            Panel keyPanel = new Panel();
            keyPanel.Height = Ui.S(26);
            keyPanel.Margin = new Padding(0);
            apiKey.UseSystemPasswordChar = true;
            apiKey.SetBounds(0, 0, Ui.S(300), Ui.S(24));
            showKey.Text = "显示";
            showKey.AutoSize = true;
            showKey.Location = new Point(Ui.S(308), Ui.S(2));
            showKey.CheckedChanged += delegate { apiKey.UseSystemPasswordChar = !showKey.Checked; };
            keyPanel.Controls.Add(apiKey);
            keyPanel.Controls.Add(showKey);
            AddRow(t, "API Key", keyPanel, cfg.ApiKeyEncrypted.Length > 0 ?
                "已保存（加密存储）。留空表示不修改；要更换就直接粘贴新 Key。" : "Key 会用 Windows 当前用户加密后保存。");

            AddRow(t, "额外请求参数", extraBody, "JSON，合并进请求体。默认关闭 DeepSeek 思考模式以加快速度；其他接口报错时可清空。");

            proxyMode.DropDownStyle = ComboBoxStyle.DropDownList;
            proxyMode.Items.AddRange(new object[] { "直连（推荐，国内接口）", "跟随系统代理", "指定代理地址" });
            proxyMode.SelectedIndexChanged += delegate { proxyAddress.Enabled = proxyMode.SelectedIndex == 2; };
            AddRow(t, "网络", proxyMode, null);
            AddRow(t, "代理地址", proxyAddress, "例如 http://127.0.0.1:7890");

            doubleTap.Minimum = 100;
            doubleTap.Maximum = 1000;
            doubleTap.Increment = 50;
            doubleTap.Width = Ui.S(100);
            AddRow(t, "双击间隔（毫秒）", doubleTap, "两次按下 Ctrl 的最大间隔，觉得难触发就调大。");

            autoStart.Text = "开机自动启动";
            autoStart.AutoSize = true;
            AddRow(t, "启动", autoStart, null);

            Panel voicePanel = new Panel();
            voicePanel.Height = Ui.S(26);
            voicePanel.Margin = new Padding(0);
            accent.DropDownStyle = ComboBoxStyle.DropDownList;
            accent.Items.AddRange(new object[] { "美音", "英音" });
            accent.SetBounds(0, 0, Ui.S(90), Ui.S(24));
            autoPronounce.Text = "查词和复习翻面时自动朗读";
            autoPronounce.AutoSize = true;
            autoPronounce.Location = new Point(Ui.S(104), Ui.S(2));
            voicePanel.Controls.Add(accent);
            voicePanel.Controls.Add(autoPronounce);
            AddRow(t, "发音", voicePanel, "单词用有道词典真人发音，例句用百度翻译语音（均需联网）；断网时改用 Windows 自带的英文语音。默认口音用于自动朗读、例句和复习时的 R 键。");

            Panel langPanel = new Panel();
            langPanel.Height = Ui.S(26);
            langPanel.Margin = new Padding(0);
            sourceLang.DropDownStyle = ComboBoxStyle.DropDown;
            sourceLang.Items.AddRange(Prompts.SourcePresets);
            sourceLang.SetBounds(0, 0, Ui.S(152), Ui.S(24));
            Label arrow = new Label();
            arrow.Text = "→";
            arrow.AutoSize = true;
            arrow.ForeColor = Ui.TextSub;
            arrow.Location = new Point(Ui.S(156), Ui.S(3));
            targetLang.DropDownStyle = ComboBoxStyle.DropDown;
            targetLang.Items.AddRange(Prompts.TargetPresets);
            targetLang.SetBounds(Ui.S(178), 0, Ui.S(160), Ui.S(24));
            Button swapLang = new Button();
            swapLang.Text = "⇄";
            swapLang.SetBounds(Ui.S(344), 0, Ui.S(32), Ui.S(24));
            swapLang.Click += delegate
            {
                string s = sourceLang.Text;
                string tg = targetLang.Text;
                Ui.SwapLanguages(ref s, ref tg);
                sourceLang.Text = s;
                targetLang.Text = tg;
            };
            langPanel.Controls.Add(sourceLang);
            langPanel.Controls.Add(arrow);
            langPanel.Controls.Add(targetLang);
            langPanel.Controls.Add(swapLang);
            AddRow(t, "翻译语言", langPanel, "下拉选择或直接输入任意语言（如 日语、法语、繁体中文、文言文）。默认“自动检测 → 自动（中↔英）”；弹窗左上角也可随时切换。");

            AddRow(t, "不触发的程序", blacklist, "进程名，用分号分隔。默认包含 JetBrains 系列（它们自己用双击 Ctrl）。只影响双击 Ctrl，不影响截图翻译。");

            AddSection(t, "截图翻译");
            snipHotKey.Width = Ui.S(200);
            snipHotKey.Enter += delegate { if (HotKeyEditing != null) HotKeyEditing(); };
            snipHotKey.Leave += delegate { if (HotKeyEditDone != null) HotKeyEditDone(); };
            AddRow(t, "快捷键", snipHotKey, "点一下输入框，再按想用的组合键；Backspace 清空表示不用快捷键。托盘菜单里的“截图翻译”始终可用。");

            snipMode.DropDownStyle = ComboBoxStyle.DropDownList;
            snipMode.Items.AddRange(new object[] { "Windows OCR 识别后翻译（快、免费）", "视觉模型看图翻译（适合公式、表格）" });
            string ocrHelp = "本机已安装的 OCR 语言：" + OcrService.DescribeLanguages() + "。";
            if (!OcrService.HasEnglish()) ocrHelp += "未装英文识别包时用中文引擎读英文，偶尔会认错字母；安装方法见 README。";
            ocrHelp += "弹窗里可以点“用视觉重译”。视觉模型沿用上面的接口和 Key（deepseek-v4-flash 已实测支持看图）。";
            AddRow(t, "默认识别方式", snipMode, ocrHelp);

            AddSection(t, "复制与去换行");
            cleanCopyHotKey.Width = Ui.S(200);
            cleanCopyHotKey.Enter += delegate { if (HotKeyEditing != null) HotKeyEditing(); };
            cleanCopyHotKey.Leave += delegate { if (HotKeyEditDone != null) HotKeyEditDone(); };
            AddRow(t, "去换行复制快捷键", cleanCopyHotKey, "单独把选中的 PDF 等多行文字去掉硬换行和断词连字符写入剪贴板；Backspace 清空表示关闭。");

            autoCopy.DropDownStyle = ComboBoxStyle.DropDownList;
            autoCopy.Items.AddRange(new object[]
            {
                "关闭（划词后还原原剪贴板）",
                "自动复制去换行后的原文（推荐）",
                "自动复制译文"
            });
            AddRow(t, "翻译时自动复制", autoCopy, "选“原文”时，划词或截图 OCR 翻译顺手把整理好的原文写入剪贴板；选“译文”时，翻完自动把译文写入剪贴板（开启后不再还原旧剪贴板）。");

            AddSection(t, "窗口大小与形状");
            Panel sizePanel = new Panel();
            sizePanel.Height = Ui.S(26);
            sizePanel.Margin = new Padding(0);
            Label pLbl = new Label();
            pLbl.Text = "划词";
            pLbl.AutoSize = true;
            pLbl.Location = new Point(0, Ui.S(4));
            ConfigureSizeSpinner(popupWidth, AppConfig.MinWindowWidth, AppConfig.MaxWindowWidth, 20, Ui.S(32), Ui.S(54));
            Label pMul = new Label();
            pMul.Text = "×";
            pMul.AutoSize = true;
            pMul.ForeColor = Ui.TextSub;
            pMul.Location = new Point(Ui.S(87), Ui.S(4));
            ConfigureSizeSpinner(popupHeight, 0, AppConfig.MaxWindowHeight, 20, Ui.S(100), Ui.S(54));

            Label iLbl = new Label();
            iLbl.Text = "输入";
            iLbl.AutoSize = true;
            iLbl.Location = new Point(Ui.S(162), Ui.S(4));
            ConfigureSizeSpinner(inputWidth, AppConfig.MinWindowWidth, AppConfig.MaxWindowWidth, 20, Ui.S(194), Ui.S(54));
            Label iMul = new Label();
            iMul.Text = "×";
            iMul.AutoSize = true;
            iMul.ForeColor = Ui.TextSub;
            iMul.Location = new Point(Ui.S(249), Ui.S(4));
            ConfigureSizeSpinner(inputHeight, 0, AppConfig.MaxWindowHeight, 20, Ui.S(262), Ui.S(54));

            Button resetSize = new Button();
            resetSize.Text = "重置";
            resetSize.SetBounds(Ui.S(324), 0, Ui.S(50), Ui.S(24));
            resetSize.Click += delegate
            {
                popupWidth.Value = AppConfig.DefaultPopupWidth;
                popupHeight.Value = 0;
                inputWidth.Value = AppConfig.DefaultInputWidth;
                inputHeight.Value = 0;
                windowCorner.SelectedIndex = 0;
            };
            sizePanel.Controls.AddRange(new Control[] { pLbl, popupWidth, pMul, popupHeight, iLbl, inputWidth, iMul, inputHeight, resetSize });
            AddRow(t, "弹窗尺寸", sizePanel, "宽 × 高（逻辑像素），高度填 0 表示随内容自适应。弹窗弹出后也可直接拖拽四边/四角，或点标题栏“窗口”按钮切换预设形状。");

            Panel shapePanel = new Panel();
            shapePanel.Height = Ui.S(26);
            shapePanel.Margin = new Padding(0);
            windowCorner.DropDownStyle = ComboBoxStyle.DropDownList;
            windowCorner.Items.AddRange(new object[] { "直角", "小圆角（Win11）", "圆角（Win11）" });
            windowCorner.SetBounds(0, 0, Ui.S(136), Ui.S(24));
            rememberWindowSize.Text = "记住鼠标拖拽后的大小与形状";
            rememberWindowSize.AutoSize = true;
            rememberWindowSize.Location = new Point(Ui.S(146), Ui.S(2));
            shapePanel.Controls.Add(windowCorner);
            shapePanel.Controls.Add(rememberWindowSize);
            AddRow(t, "窗口形状", shapePanel, null);


            FlowLayoutPanel bar = new FlowLayoutPanel();
            bar.AutoSize = true;
            bar.Dock = DockStyle.Fill;
            bar.Margin = new Padding(0, Ui.S(10), 0, 0);
            testButton.Text = "测试连接";
            testButton.AutoSize = true;
            testButton.Click += TestClicked;
            visionTestButton.Text = "测试视觉接口";
            visionTestButton.AutoSize = true;
            visionTestButton.Click += VisionTestClicked;
            Button promptButton = new Button();
            promptButton.Text = "编辑提示词…";
            promptButton.AutoSize = true;
            promptButton.Click += delegate
            {
                Prompts.EnsureFiles();
                Process.Start("explorer.exe", "\"" + AppConfig.PromptDir + "\"");
            };
            Button save = new Button();
            save.Text = "保存";
            save.AutoSize = true;
            save.Click += SaveClicked;
            Button cancel = new Button();
            cancel.Text = "取消";
            cancel.AutoSize = true;
            cancel.DialogResult = DialogResult.Cancel;
            bar.Controls.Add(testButton);
            bar.Controls.Add(visionTestButton);
            bar.Controls.Add(promptButton);
            bar.Controls.Add(save);
            bar.Controls.Add(cancel);
            t.Controls.Add(bar);
            t.SetColumnSpan(bar, 2);

            testResult.AutoSize = true;
            testResult.MaximumSize = new Size(Ui.S(520), 0);
            testResult.ForeColor = Ui.TextSub;
            testResult.Margin = new Padding(0, Ui.S(6), 0, 0);
            t.Controls.Add(testResult);
            t.SetColumnSpan(testResult, 2);

            AcceptButton = save;
            CancelButton = cancel;
            Shown += delegate { if (cfg.ApiKeyEncrypted.Length == 0) apiKey.Focus(); };
            FormClosed += delegate
            {
                if (testClient != null) testClient.Cancel();
                if (visionTestClient != null) visionTestClient.Cancel();
            };
        }

        private static void AddSection(TableLayoutPanel t, string title)
        {
            Label l = new Label();
            l.Text = title;
            l.AutoSize = true;
            l.Font = Ui.NewFont(10f, FontStyle.Bold);
            l.ForeColor = Ui.Accent;
            l.Margin = new Padding(0, Ui.S(14), 0, Ui.S(2));
            t.Controls.Add(l);
            t.SetColumnSpan(l, 2);
        }



        private static void AddRow(TableLayoutPanel t, string label, Control input, string help)
        {
            Label l = new Label();
            l.Text = label;
            l.AutoSize = true;
            l.Anchor = AnchorStyles.Left | AnchorStyles.Top;
            l.Margin = new Padding(0, Ui.S(8), Ui.S(10), 0);
            t.Controls.Add(l);

            Panel cell = new Panel();
            cell.AutoSize = true;
            cell.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            cell.Dock = DockStyle.Fill;
            cell.Margin = new Padding(0, Ui.S(4), 0, Ui.S(2));
            if (!(input is CheckBox) && !(input is NumericUpDown) && !(input is HotKeyBox)) input.Width = Ui.S(376);
            input.Location = new Point(0, 0);
            cell.Controls.Add(input);
            if (!string.IsNullOrEmpty(help))
            {
                Label h = new Label();
                h.Text = help;
                h.AutoSize = true;
                h.MaximumSize = new Size(Ui.S(376), 0);
                h.ForeColor = Ui.TextSub;
                h.Font = Ui.NewFont(8.5f, FontStyle.Regular);
                // Combo boxes and check boxes report a too-small Height before their handle exists.
                int ih = (input is ComboBox || input is CheckBox) ? Math.Max(input.Height, input.Font.Height + Ui.S(12)) : input.Height;
                h.Location = new Point(0, ih + Ui.S(2));
                cell.Controls.Add(h);
            }
            t.Controls.Add(cell);
        }

        private static void ConfigureSizeSpinner(NumericUpDown n, int min, int max, int inc, int x, int w)
        {
            n.Minimum = min;
            n.Maximum = max;
            n.Increment = inc;
            n.SetBounds(x, 0, w, Ui.S(24));
        }

        private void LoadValues()
        {
            baseUrl.Text = cfg.BaseUrl;
            model.Text = cfg.Model;
            extraBody.Text = cfg.ExtraBody;
            proxyMode.SelectedIndex = (int)cfg.Proxy;
            proxyAddress.Text = cfg.ProxyAddress;
            proxyAddress.Enabled = cfg.Proxy == ProxyMode.Custom;
            doubleTap.Value = Math.Max(doubleTap.Minimum, Math.Min(doubleTap.Maximum, cfg.DoubleTapMs));
            autoStart.Checked = cfg.AutoStart;
            accent.SelectedIndex = cfg.PreferredAccent == Accent.UK ? 1 : 0;
            autoPronounce.Checked = cfg.AutoPronounce;
            sourceLang.Text = Prompts.NormalizeSource(cfg.SourceLang);
            targetLang.Text = Prompts.NormalizeTarget(cfg.TargetLang);
            blacklist.Text = cfg.Blacklist;
            snipHotKey.Spec = HotKeySpec.Parse(cfg.ScreenshotHotkey) ?? new HotKeySpec();
            cleanCopyHotKey.Spec = HotKeySpec.Parse(cfg.CleanCopyHotkey) ?? new HotKeySpec();
            autoCopy.SelectedIndex = (int)cfg.AutoCopy;
            snipMode.SelectedIndex = cfg.Screenshot == ScreenshotMode.Vision ? 1 : 0;
            popupWidth.Value = Math.Max(popupWidth.Minimum, Math.Min(popupWidth.Maximum, cfg.PopupWidth));
            popupHeight.Value = Math.Max(popupHeight.Minimum, Math.Min(popupHeight.Maximum, cfg.PopupHeight));
            inputWidth.Value = Math.Max(inputWidth.Minimum, Math.Min(inputWidth.Maximum, cfg.InputWidth));
            inputHeight.Value = Math.Max(inputHeight.Minimum, Math.Min(inputHeight.Maximum, cfg.InputHeight));
            windowCorner.SelectedIndex = Math.Max(0, Math.Min(2, (int)cfg.WindowCorner));
            rememberWindowSize.Checked = cfg.RememberWindowSize;
        }

        // Validates the form into a config object. Returns null and shows a message on error.
        private AppConfig ReadValues(out string key)
        {
            key = apiKey.Text.Trim();
            if (key.Length == 0) key = cfg.GetApiKey();

            Uri u;
            if (!Uri.TryCreate(baseUrl.Text.Trim(), UriKind.Absolute, out u) || (u.Scheme != "https" && u.Scheme != "http"))
            {
                Warn("接口地址不正确，应以 https:// 或 http:// 开头。");
                return null;
            }
            if (model.Text.Trim().Length == 0)
            {
                Warn("请填写模型名称。");
                return null;
            }
            string extra = extraBody.Text.Trim();
            if (extra.Length > 0)
            {
                object parsed = null;
                try { parsed = new JavaScriptSerializer().DeserializeObject(extra); }
                catch (Exception) { }
                if (!(parsed is System.Collections.Generic.Dictionary<string, object>))
                {
                    Warn("额外请求参数必须是 JSON 对象（形如 {\"key\": value}），或者留空。");
                    return null;
                }
            }
            ProxyMode pm = (ProxyMode)Math.Max(0, proxyMode.SelectedIndex);
            if (pm == ProxyMode.Custom)
            {
                Uri p;
                if (!Uri.TryCreate(proxyAddress.Text.Trim(), UriKind.Absolute, out p))
                {
                    Warn("代理地址不正确，例如 http://127.0.0.1:7890");
                    return null;
                }
            }

            string snipStr = snipHotKey.Spec.ToString();
            string copyStr = cleanCopyHotKey.Spec.ToString();
            if (snipStr.Length > 0 && snipStr.Equals(copyStr, StringComparison.OrdinalIgnoreCase))
            {
                Warn("截图翻译和 PDF 去换行复制不能使用同一个快捷键。");
                return null;
            }

            AppConfig c = new AppConfig();
            c.BaseUrl = baseUrl.Text.Trim();
            c.Model = model.Text.Trim();
            c.ExtraBody = extra;
            c.Proxy = pm;
            c.ProxyAddress = proxyAddress.Text.Trim();
            c.DoubleTapMs = (int)doubleTap.Value;
            c.AutoStart = autoStart.Checked;
            c.Blacklist = blacklist.Text.Trim();
            c.Temperature = cfg.Temperature;
            c.MaxTokens = cfg.MaxTokens;
            c.TimeoutSeconds = cfg.TimeoutSeconds;
            c.MaxChars = cfg.MaxChars;
            // The vision endpoint is not shown in this window (the text API is used for screenshots);
            // a separate one can still be configured in config.ini and is kept as is.
            c.VisionSameAsText = cfg.VisionSameAsText;
            c.VisionBaseUrl = cfg.VisionBaseUrl;
            c.VisionModel = cfg.VisionModel;
            c.VisionExtraBody = cfg.VisionExtraBody;
            return c;
        }

        private void Warn(string msg)
        {
            MessageBox.Show(this, msg, "zTrans", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }

        private void SaveClicked(object sender, EventArgs e)
        {
            string key;
            AppConfig c = ReadValues(out key);
            if (c == null) return;
            cfg.BaseUrl = c.BaseUrl;
            cfg.Model = c.Model;
            cfg.ExtraBody = c.ExtraBody;
            cfg.Proxy = c.Proxy;
            cfg.ProxyAddress = c.ProxyAddress;
            cfg.DoubleTapMs = c.DoubleTapMs;
            cfg.AutoStart = c.AutoStart;
            cfg.Blacklist = c.Blacklist;
            cfg.PreferredAccent = accent.SelectedIndex == 1 ? Accent.UK : Accent.US;
            cfg.AutoPronounce = autoPronounce.Checked;
            cfg.SourceLang = Prompts.NormalizeSource(sourceLang.Text);
            cfg.TargetLang = Prompts.NormalizeTarget(targetLang.Text);
            cfg.ScreenshotHotkey = snipHotKey.Spec.ToString();
            cfg.CleanCopyHotkey = cleanCopyHotKey.Spec.ToString();
            cfg.AutoCopy = (AutoCopyMode)Math.Max(0, Math.Min(2, autoCopy.SelectedIndex));
            cfg.Screenshot = snipMode.SelectedIndex == 1 ? ScreenshotMode.Vision : ScreenshotMode.Ocr;
            cfg.PopupWidth = (int)popupWidth.Value;
            cfg.PopupHeight = popupHeight.Value > 0 ? Math.Max(AppConfig.MinWindowHeight, (int)popupHeight.Value) : 0;
            cfg.InputWidth = (int)inputWidth.Value;
            cfg.InputHeight = inputHeight.Value > 0 ? Math.Max(180, (int)inputHeight.Value) : 0;
            cfg.WindowCorner = (WindowCornerStyle)Math.Max(0, Math.Min(2, windowCorner.SelectedIndex));
            cfg.RememberWindowSize = rememberWindowSize.Checked;
            if (apiKey.Text.Trim().Length > 0) cfg.SetApiKey(apiKey.Text);
            try
            {
                cfg.Save();
                cfg.ApplyAutoStart(Application.ExecutablePath);
            }
            catch (Exception ex)
            {
                Warn("保存失败：" + ex.Message);
                return;
            }
            DialogResult = DialogResult.OK;
            Close();
        }

        private void TestClicked(object sender, EventArgs e)
        {
            string key;
            AppConfig c = ReadValues(out key);
            if (c == null) return;
            if (key.Length == 0)
            {
                testResult.ForeColor = Ui.Error;
                testResult.Text = "请先填写 API Key。";
                return;
            }
            if (testClient != null) testClient.Cancel();
            testButton.Enabled = false;
            testResult.ForeColor = Ui.TextSub;
            testResult.Text = "正在测试…";
            StringBuilder reply = new StringBuilder();
            Stopwatch sw = Stopwatch.StartNew();
            LlmClient client = new LlmClient(c, key);
            testClient = client;
            client.StartStream(Prompts.Load(PromptKind.EnToZh), "Hello, world. This is a connection test.",
                delegate (string d) { lock (reply) reply.Append(d); },
                delegate (string error)
                {
                    double secs = sw.Elapsed.TotalSeconds;
                    try
                    {
                        BeginInvoke(new Action(delegate
                        {
                            testButton.Enabled = true;
                            if (error == null)
                            {
                                testResult.ForeColor = Color.FromArgb(22, 163, 74);
                                string text;
                                lock (reply) text = reply.ToString().Trim();
                                testResult.Text = "连接成功（" + secs.ToString("0.0") + " 秒）：" + text;
                            }
                            else
                            {
                                testResult.ForeColor = Ui.Error;
                                testResult.Text = "连接失败：" + error;
                            }
                        }));
                    }
                    catch (InvalidOperationException) { } // window closed
                });
        }

        // Sends a small rendered test image through the vision settings currently in the form.
        private void VisionTestClicked(object sender, EventArgs e)
        {
            string key;
            AppConfig c = ReadValues(out key);
            if (c == null) return;
            string vkey = cfg.VisionSameAsText ? key : cfg.GetVisionApiKey();
            if (vkey.Length == 0)
            {
                testResult.ForeColor = Ui.Error;
                testResult.Text = cfg.VisionSameAsText ? "请先填写 API Key。" : "config.ini 中另配的视觉接口没有可用的 Key。";
                return;
            }
            if (visionTestClient != null) visionTestClient.Cancel();
            visionTestButton.Enabled = false;
            testResult.ForeColor = Ui.TextSub;
            testResult.Text = "正在测试视觉接口（发送一张小测试图）…";
            StringBuilder reply = new StringBuilder();
            Stopwatch sw = Stopwatch.StartNew();
            LlmClient client = new LlmClient(c.ForVision(), vkey);
            visionTestClient = client;
            object content;
            using (Bitmap img = SelfTest.RenderTextImage("Ablation study of attention heads", 16f))
                content = Vision.Content(Prompts.BuildUserMessage(PromptKind.Screenshot, "", ""), img);
            client.StartStream(Prompts.Load(PromptKind.Screenshot), content,
                delegate (string d) { lock (reply) reply.Append(d); },
                delegate (string error)
                {
                    double secs = sw.Elapsed.TotalSeconds;
                    try
                    {
                        BeginInvoke(new Action(delegate
                        {
                            visionTestButton.Enabled = true;
                            string text;
                            lock (reply) text = reply.ToString().Trim();
                            if (error == null)
                            {
                                testResult.ForeColor = Color.FromArgb(22, 163, 74);
                                testResult.Text = "视觉接口可用（" + secs.ToString("0.0") + " 秒）：测试图“Ablation study of attention heads”→ " + text;
                            }
                            else
                            {
                                testResult.ForeColor = Ui.Error;
                                testResult.Text = (Vision.LooksLikeImageUnsupported(error) ? "这个模型似乎不支持图片输入：" : "视觉接口测试失败：") + error;
                            }
                        }));
                    }
                    catch (InvalidOperationException) { } // window closed
                });
        }
    }
}
