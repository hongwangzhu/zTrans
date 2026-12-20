using System;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

namespace zTrans
{
    // Interactive input-and-translate popup shown when Ctrl is double-tapped with nothing
    // selected (or from the tray menu). The input box stays directly editable at the top while
    // translations stream below it, so the user can edit and re-translate in place.
    internal sealed class InputForm : Form
    {
        private const int SB_VERT = 1;
        private const int EM_GETSCROLLPOS = 0x04DD;

        [DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, ref Point lParam);
        [DllImport("user32.dll")] private static extern bool ShowScrollBar(IntPtr hWnd, int wBar, bool bShow);

        private readonly AppConfig cfg;
        private readonly TranslationCache cache;
        private readonly WordBook wordBook;
        private readonly Point anchor;
        private readonly bool centerOnScreen;
        private readonly string windowTitle;

        private readonly Panel inner = new Panel();
        private readonly Panel header = new Panel();
        private Button langButton;
        private ContextMenuStrip langMenu;
        private Font langMenuFont;
        private Button shapeButton;
        private ContextMenuStrip shapeMenu;
        private Font shapeMenuFont;
        private readonly ToolTip tip = new ToolTip();
        private readonly FlowLayoutPanel buttons = new FlowLayoutPanel();
        private Button addWordButton;
        private Button rawToggleButton;
        private Button copyButton;
        private Button pinButton;
        private Button closeButton;
        private readonly CueTextBox inputBox = new CueTextBox();
        private readonly Panel topDivider = new Panel();
        private readonly Panel actionBar = new Panel();
        private readonly Label hintLabel = new Label();
        private Button clearButton;
        private readonly Button translateButton = new Button();
        private readonly Panel bottomDivider = new Panel();
        private readonly RichTextView resultBox = new RichTextView();
        private readonly Label status = new Label();
        private FlowLayoutPanel audioLinks;
        private readonly Timer uiTimer = new Timer();
        private readonly Font bodyFont = Ui.NewFont(11f, FontStyle.Regular);
        private readonly Font smallFont = Ui.NewFont(9f, FontStyle.Regular);

        private readonly StringBuilder result = new StringBuilder();
        private readonly object resultLock = new object();
        private int width;
        private int customHeight;
        private BorderlessResizer resizer;
        private bool cornerApplied;
        private bool pinned;
        private bool positioned;
        private bool dragging;
        private Point dragStartCursor;
        private Point dragStartLocation;
        private Control dragCaptureControl;
        private bool readyForDeactivate;
        private bool menuOpen;
        private bool suppressLangReopen;
        private int menuClosedTick;
        private bool suppressShapeReopen;
        private int shapeMenuClosedTick;
        private bool closing;
        private bool needScroll;
        private bool hasResult;
        private bool showRawSource;
        private string lastResultText = "";
        private Color lastResultColor = Ui.TextMain;
        private volatile bool dirty;
        private bool done;
        private int requestSeq;
        private LlmClient client;
        private string sourceLang = Prompts.AutoSource;
        private string targetLang = Prompts.AutoTarget;
        private PromptKind currentKind = PromptKind.EnToZh;
        private string currentQuery = "";
        private string currentWord = "";
        private WordEntry parsedWord;

        public bool Pinned { get { return pinned; } }
        public bool IsMenuOpen { get { return menuOpen; } }

        private InputForm(AppConfig cfg, TranslationCache cache, WordBook wordBook, Point anchor,
            bool centerOnScreen, string windowTitle)
        {
            this.cfg = cfg;
            this.cache = cache;
            this.wordBook = wordBook;
            this.anchor = anchor;
            this.centerOnScreen = centerOnScreen;
            this.windowTitle = windowTitle ?? "";
            this.sourceLang = cfg != null ? Prompts.NormalizeSource(cfg.SourceLang) : Prompts.AutoSource;
            this.targetLang = cfg != null ? Prompts.NormalizeTarget(cfg.TargetLang) : Prompts.AutoTarget;
            BuildUi();
        }

        public static InputForm ShowInput(AppConfig cfg, TranslationCache cache, WordBook wordBook,
            Point anchor, bool centerOnScreen, string windowTitle)
        {
            InputForm f = new InputForm(cfg, cache, wordBook, anchor, centerOnScreen, windowTitle);
            f.Show();
            bool fg = Ui.ForceForeground(f);
            Log.Write("input popup foreground=" + fg);
            f.FocusInput();
            // Arm Deactivate after activation settles so startup never closes the window.
            f.BeginInvoke(new Action(delegate { if (!f.IsDisposed) f.readyForDeactivate = true; }));
            return f;
        }

        // Used by the --preview self-check (input only).
        public static InputForm ShowForPreview(string initialText, Point location)
        {
            InputForm f = new InputForm(new AppConfig(), new TranslationCache(1), null, location, false, "");
            f.SetPinned(true);
            f.positioned = true;
            f.Location = location;
            if (!string.IsNullOrEmpty(initialText))
                f.inputBox.Text = initialText.Replace("\r", "").Replace("\n", "\r\n");
            f.Relayout();
            f.Show();
            return f;
        }

        // Used by the --preview self-check (input + finished result below).
        public static InputForm ShowResultForPreview(string initialText, PromptKind kind, string resultText,
            WordBook wordBook, Point location)
        {
            AppConfig previewCfg = new AppConfig();
            previewCfg.AutoCopy = AutoCopyMode.Off; // never touch the user's clipboard during --preview
            InputForm f = new InputForm(previewCfg, new TranslationCache(1), wordBook, location, false, "");
            f.SetPinned(true);
            f.positioned = true;
            f.Location = location;
            f.inputBox.Text = (initialText ?? "").Replace("\r", "").Replace("\n", "\r\n");
            f.Show();
            f.currentKind = kind;
            f.currentQuery = TextUtil.CleanSelection(initialText ?? "");
            f.currentWord = kind == PromptKind.Word ? TextUtil.TrimWordPunctuation(f.currentQuery) : "";
            f.hasResult = true;
            f.PrepareResultUi();
            lock (f.resultLock) f.result.Append(resultText ?? "");
            f.Finish(f.requestSeq, null, true);
            return f;
        }

        protected override void SetVisibleCore(bool value)
        {
            if (value)
            {
                if (!IsHandleCreated) CreateHandle();
                if (!cornerApplied)
                {
                    cornerApplied = true;
                    Ui.ApplyWindowCorner(this, cfg != null ? cfg.WindowCorner : WindowCornerStyle.Sharp);
                    Relayout();
                }
                Ui.SyncMixedDpiBounds(this);
            }
            base.SetVisibleCore(value);
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= 0x80;       // WS_EX_TOOLWINDOW: hidden from Alt+Tab and taskbar
                cp.ExStyle |= 0x8;        // WS_EX_TOPMOST
                cp.ClassStyle |= 0x20000; // CS_DROPSHADOW
                return cp;
            }
        }

        // Live classification preview for the header bar (mirrors PopupRequest.ForText).
        public static string ModeHint(string raw)
        {
            return ModeHint(raw, Prompts.AutoSource, Prompts.AutoTarget);
        }

        public static string ModeHint(string raw, string sourceLang, string targetLang)
        {
            string src = Prompts.NormalizeSource(sourceLang);
            string tgt = Prompts.NormalizeTarget(targetLang);
            if (!Prompts.IsDefaultAuto(src, tgt)) return Prompts.PairLabel(src, tgt);
            if (string.IsNullOrWhiteSpace(raw)) return "输入翻译";
            string sample = raw.Length > 600 ? raw.Substring(0, 600) : raw;
            string cleaned = TextUtil.CleanSelection(sample);
            if (cleaned.Length == 0) return "输入翻译";
            string effSrc, effTgt;
            PromptKind kind = Prompts.Resolve(cleaned, src, tgt, out effSrc, out effTgt);
            if (kind == PromptKind.ZhToEn) return "输入翻译 · 中 → 英";
            if (kind == PromptKind.Word && raw.Length <= 200) return "输入翻译 · 词典";
            if (kind == PromptKind.Custom) return "输入翻译 · 自动 → 中文";
            return "输入翻译 · 英 → 中";
        }

        public void FocusInput()
        {
            if (IsDisposed) return;
            inputBox.Focus();
            if (inputBox.TextLength > 0) inputBox.SelectAll();
        }

        private void BuildUi()
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            KeyPreview = true;
            BackColor = Ui.Border;
            Padding = new Padding(1);
            int initLogicalW = cfg != null ? cfg.InputWidth : AppConfig.DefaultInputWidth;
            int initLogicalH = cfg != null ? cfg.InputHeight : 0;
            width = Ui.S(Math.Max(AppConfig.MinWindowWidth, Math.Min(AppConfig.MaxWindowWidth, initLogicalW)));
            customHeight = initLogicalH > 0 ? Ui.S(Math.Max(180, Math.Min(AppConfig.MaxWindowHeight, initLogicalH))) : 0;

            inner.Dock = DockStyle.Fill;
            inner.BackColor = Color.White;
            Controls.Add(inner);

            resizer = new BorderlessResizer(
                this,
                GetMinSize,
                GetMaxSize,
                delegate { return dragging; },
                OnResizeStarted,
                OnResizeStep,
                OnResizeEnded,
                ResetAutoHeight);
            resizer.AttachSurface(this, Cursors.Default);
            resizer.AttachSurface(inner, Cursors.Default);
            inner.Paint += delegate (object ps, PaintEventArgs pe)
            {
                if (hasResult || status.Visible) WindowSizer.PaintResizeGrip(pe.Graphics, inner);
            };

            // Header
            header.BackColor = Ui.HeaderBack;
            header.Height = Ui.S(32);
            header.Cursor = Cursors.SizeAll;
            resizer.AttachSurface(header, Cursors.SizeAll);
            header.MouseUp += delegate (object hs, MouseEventArgs he)
            {
                if (he.Button == MouseButtons.Right && !dragging && !resizer.Resizing)
                    ShowShapeMenu(header, he.Location);
            };
            AttachDrag(header);
            inner.Controls.Add(header);

            langButton = Ui.FlatButton("输入翻译 ▾", smallFont);
            langButton.ForeColor = Ui.TextSub;
            langButton.Location = new Point(Ui.S(6), Ui.S(3));
            langButton.Height = Ui.S(26);
            langButton.Click += LangButtonClicked;
            header.Controls.Add(langButton);

            buttons.FlowDirection = FlowDirection.RightToLeft;
            buttons.WrapContents = false;
            buttons.AutoSize = true;
            buttons.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            buttons.BackColor = Color.Transparent;
            buttons.Padding = new Padding(0);
            buttons.Margin = new Padding(0);
            header.Controls.Add(buttons);

            closeButton = Ui.FlatButton("✕", smallFont);
            closeButton.Click += delegate { Close(); };
            pinButton = Ui.FlatButton("固定", smallFont);
            pinButton.Click += delegate { SetPinned(!pinned); };
            shapeButton = Ui.FlatButton("窗口", smallFont);
            shapeButton.ForeColor = Ui.TextSub;
            shapeButton.Click += ShapeButtonClicked;
            tip.SetToolTip(shapeButton, "调节窗口大小与形状（也可直接拖拽四边/四角）");
            copyButton = Ui.FlatButton("复制译文", smallFont);
            copyButton.Click += CopyClicked;
            copyButton.Visible = false;
            copyButton.Enabled = false;
            rawToggleButton = Ui.FlatButton("源码", smallFont);
            rawToggleButton.ForeColor = Ui.TextSub;
            rawToggleButton.Visible = false;
            rawToggleButton.Click += delegate
            {
                showRawSource = !showRawSource;
                SetResultText(lastResultText, lastResultColor);
            };
            addWordButton = Ui.FlatButton("☆ 加入单词本", smallFont);
            addWordButton.Click += AddWordClicked;
            addWordButton.Visible = false;
            addWordButton.Enabled = false;
            buttons.Controls.Add(closeButton);
            buttons.Controls.Add(pinButton);
            buttons.Controls.Add(shapeButton);
            buttons.Controls.Add(copyButton);
            buttons.Controls.Add(rawToggleButton);
            buttons.Controls.Add(addWordButton);
            foreach (Control c in buttons.Controls)
            {
                c.Margin = new Padding(Ui.S(1), Ui.S(3), Ui.S(1), 0);
                c.Height = Ui.S(26);
            }

            // Input box (always directly editable)
            inputBox.Multiline = true;
            inputBox.AcceptsReturn = true;
            inputBox.WordWrap = true;
            inputBox.BorderStyle = BorderStyle.None;
            inputBox.BackColor = Color.White;
            inputBox.ForeColor = Ui.TextMain;
            inputBox.Font = bodyFont;
            inputBox.ScrollBars = ScrollBars.Vertical;
            inputBox.ShortcutsEnabled = true;
            inputBox.Placeholder = "输入英文或中文单词、句子…";
            inputBox.TextChanged += delegate { OnInputChanged(); };
            inputBox.KeyDown += OnInputKeyDown;
            inputBox.HandleCreated += delegate { ShowScrollBar(inputBox.Handle, SB_VERT, needScroll); };
            inner.Controls.Add(inputBox);

            // Action strip between input and result
            topDivider.BackColor = Color.FromArgb(229, 231, 235);
            resizer.AttachSurface(topDivider, Cursors.Default);
            inner.Controls.Add(topDivider);

            actionBar.BackColor = Color.FromArgb(249, 250, 251);
            resizer.AttachSurface(actionBar, Cursors.Default);
            actionBar.Paint += delegate (object ps, PaintEventArgs pe)
            {
                if (!hasResult && !status.Visible) WindowSizer.PaintResizeGrip(pe.Graphics, actionBar);
            };
            inner.Controls.Add(actionBar);

            hintLabel.AutoSize = true;
            hintLabel.Font = smallFont;
            hintLabel.ForeColor = Ui.TextSub;
            hintLabel.Text = "Enter 翻译 · Shift+Enter 换行 · Esc 关闭";
            actionBar.Controls.Add(hintLabel);

            clearButton = Ui.FlatButton("清空", smallFont);
            clearButton.ForeColor = Ui.TextSub;
            clearButton.Height = Ui.S(25);
            clearButton.Visible = false;
            clearButton.Click += delegate { ClearAll(); };
            actionBar.Controls.Add(clearButton);

            translateButton.Text = "翻译";
            translateButton.Font = smallFont;
            translateButton.FlatStyle = FlatStyle.Flat;
            translateButton.FlatAppearance.BorderSize = 0;
            translateButton.FlatAppearance.MouseOverBackColor = Color.FromArgb(29, 78, 216);
            translateButton.FlatAppearance.MouseDownBackColor = Color.FromArgb(30, 64, 175);
            translateButton.ForeColor = Color.White;
            translateButton.Cursor = Cursors.Hand;
            translateButton.TabStop = false;
            translateButton.UseVisualStyleBackColor = false;
            translateButton.Size = new Size(Ui.S(58), Ui.S(25));
            translateButton.Click += delegate { TranslateCurrent(); };
            actionBar.Controls.Add(translateButton);

            // Result area (shown after first translation)
            bottomDivider.BackColor = Color.FromArgb(229, 231, 235);
            bottomDivider.Visible = false;
            resizer.AttachSurface(bottomDivider, Cursors.Default);
            inner.Controls.Add(bottomDivider);

            resultBox.ReadOnly = true;
            resultBox.BorderStyle = BorderStyle.None;
            resultBox.BackColor = Color.White;
            resultBox.ForeColor = Ui.TextMain;
            resultBox.Font = bodyFont;
            resultBox.DetectUrls = false;
            resultBox.ScrollBars = RichTextBoxScrollBars.Vertical;
            resultBox.WordWrap = true;
            resultBox.TabStop = false;
            resultBox.ShortcutsEnabled = true;
            resultBox.Visible = false;
            resultBox.HandleCreated += delegate { MarkupRenderer.EnableTypography(resultBox); };
            inner.Controls.Add(resultBox);

            status.AutoSize = false;
            status.Font = smallFont;
            status.ForeColor = Ui.Warn;
            status.Visible = false;
            inner.Controls.Add(status);

            audioLinks = Pronouncer.BuildLinks(smallFont, () => currentWord,
                () => parsedWord == null ? "" : parsedWord.Example, cfg,
                err => ShowStatus(err, Ui.Error));
            audioLinks.Visible = false;
            inner.Controls.Add(audioLinks);

            uiTimer.Interval = 60;
            uiTimer.Tick += UiTick;
            uiTimer.Start();

            KeyDown += delegate (object s, KeyEventArgs e)
            {
                if (e.KeyCode == Keys.Escape && !menuOpen) Close();
            };
            // Rely on Deactivate rather than polling mouse buttons, so clicking a Chinese IME
            // candidate bar outside the window does not dismiss it.
            Deactivate += delegate
            {
                if (readyForDeactivate && !pinned && !menuOpen && !dragging && !resizer.Resizing)
                    BeginInvoke(new Action(CloseIfOpen));
            };
            FormClosed += delegate
            {
                closing = true;
                dragging = false;
                if (resizer != null) resizer.Cancel();
                uiTimer.Stop();
                if (client != null) client.Cancel();
            };

            UpdateInputState();
            Relayout();
        }

        private void OnInputKeyDown(object sender, KeyEventArgs e)
        {
            // Multiline WinForms TextBox does not bind Ctrl+A by default.
            if (e.Control && e.KeyCode == Keys.A)
            {
                e.SuppressKeyPress = true;
                inputBox.SelectAll();
                return;
            }
            // Enter (and Ctrl+Enter) translates in place; Shift+Enter inserts a newline.
            // During IME composition KeyCode is Keys.ProcessKey, so IME Enter is not intercepted.
            if (e.KeyCode == Keys.Enter && !e.Shift)
            {
                e.SuppressKeyPress = true;
                TranslateCurrent();
            }
        }

        private void OnInputChanged()
        {
            UpdateInputState();
            Relayout();
        }

        private void UpdateInputState()
        {
            bool hasText = inputBox.Text.Trim().Length > 0;
            clearButton.Visible = inputBox.TextLength > 0;
            translateButton.Enabled = hasText;
            translateButton.BackColor = hasText ? Ui.Accent : Color.FromArgb(203, 213, 225);
            langButton.Text = ModeHint(inputBox.Text, sourceLang, targetLang) + " ▾";
            if (inputBox.TextLength == 0) inputBox.Invalidate();
        }

        private void LangButtonClicked(object sender, EventArgs e)
        {
            if (closing || IsDisposed) return;
            if (suppressLangReopen && unchecked(Environment.TickCount - menuClosedTick) < 400)
            {
                suppressLangReopen = false;
                return;
            }
            suppressLangReopen = false;
            if (langMenu == null)
            {
                langMenu = new ContextMenuStrip();
                langMenuFont = Ui.NewFont(9f, FontStyle.Regular);
                langMenu.Font = langMenuFont;
                langMenu.Closed += delegate (object ms, ToolStripDropDownClosedEventArgs me)
                {
                    if (closing || IsDisposed || !IsHandleCreated) return;
                    menuClosedTick = Environment.TickCount;
                    suppressLangReopen = me.CloseReason == ToolStripDropDownCloseReason.AppClicked &&
                        langButton.RectangleToScreen(langButton.ClientRectangle).Contains(Cursor.Position);
                    try { BeginInvoke(new Action(delegate { menuOpen = false; })); }
                    catch (InvalidOperationException) { menuOpen = false; }
                };
            }
            else if (langMenu.Visible)
            {
                langMenu.Close();
                return;
            }
            Ui.PopulateLanguageMenu(langMenu, sourceLang, targetLang, cfg,
                delegate (string newSrc, string newTgt)
                {
                    if (closing || IsDisposed) return;
                    BeginInvoke(new Action(delegate
                    {
                        if (closing || IsDisposed) return;
                        sourceLang = newSrc;
                        targetLang = newTgt;
                        UpdateInputState();
                        if (hasResult && inputBox.Text.Trim().Length > 0) TranslateCurrent();
                        inputBox.Focus();
                    }));
                },
                delegate (string newSrc, string newTgt)
                {
                    if (closing || IsDisposed || cfg == null) return;
                    BeginInvoke(new Action(delegate
                    {
                        if (closing || IsDisposed) return;
                        cfg.SourceLang = newSrc;
                        cfg.TargetLang = newTgt;
                        try { cfg.Save(); } catch (Exception) { }
                        ShowStatus("已设为默认语言：" + Prompts.PairLabel(newSrc, newTgt), Color.FromArgb(22, 163, 74));
                        inputBox.Focus();
                    }));
                });
            menuOpen = true;
            langMenu.Show(langButton, new Point(0, langButton.Height));
        }

        private void ClearAll()
        {
            CancelPending();
            hasResult = false;
            parsedWord = null;
            currentWord = "";
            currentQuery = "";
            bottomDivider.Visible = false;
            resultBox.Visible = false;
            resultBox.Clear();
            status.Visible = false;
            audioLinks.Visible = false;
            copyButton.Visible = false;
            copyButton.Enabled = false;
            rawToggleButton.Visible = false;
            showRawSource = false;
            lastResultText = "";
            addWordButton.Visible = false;
            addWordButton.Enabled = false;
            inputBox.Clear();
            inputBox.Focus();
            UpdateInputState();
            Relayout();
        }

        private void CancelPending()
        {
            requestSeq++;
            if (client != null) { client.Cancel(); client = null; }
            lock (resultLock) result.Clear();
            dirty = false;
            done = true;
        }

        private void TranslateCurrent()
        {
            string cleaned = TextUtil.CleanSelection(inputBox.Text);
            if (cleaned.Length == 0)
            {
                inputBox.Focus();
                return;
            }

            CancelPending();
            int seq = requestSeq;
            done = false;
            parsedWord = null;
            status.Visible = false;

            PopupRequest req = PopupRequest.ForText(cleaned, cfg, anchor, windowTitle, sourceLang, targetLang);
            currentKind = req.Kind;
            currentQuery = req.Query;
            currentWord = req.Kind == PromptKind.Word ? TextUtil.TrimWordPunctuation(req.Query) : "";
            hasResult = true;
            PrepareResultUi();
            if (req.Truncated) ShowStatus("原文较长，只翻译了前 " + req.MaxChars + " 个字符。", Ui.Warn);

            if (req.Kind == PromptKind.Word && cfg.AutoPronounce)
                Pronouncer.Speak(currentWord, cfg.PreferredAccent, cfg, null);

            string cached;
            if (req.Kind != PromptKind.Word && cache != null && cache.TryGet(CacheKey(), out cached))
            {
                lock (resultLock) result.Append(cached);
                dirty = true;
                Finish(seq, null, true);
                return;
            }

            SetResultText("翻译中…", Ui.TextSub);
            string system = Prompts.Load(req.Kind, req.SourceLang, req.TargetLang);
            string user = Prompts.BuildUserMessage(req.Kind, req.Query, req.WindowTitle, req.SourceLang, req.TargetLang);
            LlmClient c = new LlmClient(cfg, cfg.GetApiKey());
            client = c;
            c.StartStream(system, user,
                delegate (string delta)
                {
                    if (seq != requestSeq) return;
                    lock (resultLock) result.Append(delta);
                    dirty = true;
                },
                delegate (string error)
                {
                    try { BeginInvoke(new Action(delegate { Finish(seq, error, false); })); }
                    catch (InvalidOperationException) { } // window already closed
                });
        }

        private void PrepareResultUi()
        {
            bottomDivider.Visible = true;
            resultBox.Visible = true;
            copyButton.Visible = true;
            copyButton.Enabled = false;
            rawToggleButton.Visible = false;
            showRawSource = false;
            bool isWord = currentKind == PromptKind.Word;
            addWordButton.Visible = isWord;
            addWordButton.Enabled = false;
            if (isWord)
            {
                bool exists = wordBook != null && wordBook.Contains(currentWord);
                addWordButton.Text = exists ? "★ 已在单词本" : "☆ 加入单词本";
            }
            audioLinks.Visible = isWord;
            audioLinks.Controls["example"].Enabled = false;
        }

        private string CacheKey()
        {
            return ((int)currentKind).ToString() + "\u0001" + Prompts.NormalizeSource(sourceLang) +
                   "\u0001" + Prompts.NormalizeTarget(targetLang) + "\u0001" + currentQuery;
        }

        private string ResultText()
        {
            lock (resultLock) return result.ToString().Trim();
        }

        private void UiTick(object sender, EventArgs e)
        {
            if (dirty && !done)
            {
                dirty = false;
                SetResultText(ResultText(), Ui.TextMain);
            }
        }

        private void Finish(int seq, string error, bool fromCache)
        {
            if (IsDisposed || seq != requestSeq) return;
            done = true;
            string text = ResultText();
            if (error != null)
            {
                if (text.Length > 0) SetResultText(text, Ui.TextMain);
                else SetResultText(error, Ui.Error);
                if (text.Length > 0) ShowStatus(error, Ui.Error);
                copyButton.Enabled = text.Length > 0;
                return;
            }
            copyButton.Enabled = text.Length > 0;
            if (currentKind == PromptKind.Word)
            {
                parsedWord = TextUtil.ParseWordEntry(currentWord, text);
                if (parsedWord.Meaning.Length > 0)
                {
                    rawToggleButton.Visible = false;
                    PopupForm.RenderWordInto(resultBox, parsedWord, bodyFont);
                    Relayout();
                    if (addWordButton.Text.StartsWith("☆")) addWordButton.Enabled = true;
                }
                else
                {
                    SetResultText(text, Ui.TextMain);
                }
                audioLinks.Controls["example"].Enabled = parsedWord.Example.Length > 0;
            }
            else
            {
                SetResultText(text, Ui.TextMain);
                if (!fromCache && text.Length > 0 && cache != null) cache.Put(CacheKey(), text);
            }
            if (client != null && client.HitTokenLimit)
                ShowStatus("译文较长，已达到单次输出上限（可在 config.ini 调大 MaxTokens）。", Ui.Warn);
            if (cfg != null && cfg.AutoCopy == AutoCopyMode.Translation)
            {
                string toCopy = MarkupRenderer.CleanCopyText(resultBox.Text);
                if (toCopy.Length > 0 && Ui.TrySetClipboardText(toCopy)) FlashButton(copyButton, "已自动复制");
            }
        }

        private void SetResultText(string text, Color color)
        {
            lastResultText = text ?? "";
            lastResultColor = color;
            bool allowMarkup = currentKind != PromptKind.Word;
            bool hasMarkup = MarkupRenderer.ApplyTo(resultBox, lastResultText, bodyFont, color, allowMarkup && !showRawSource);
            rawToggleButton.Visible = allowMarkup && hasMarkup;
            rawToggleButton.Text = showRawSource ? "渲染" : "源码";
            Relayout();
        }

        private void ShowStatus(string text, Color color)
        {
            status.Text = text;
            status.ForeColor = color;
            status.Visible = true;
            Relayout();
        }

        private void CopyClicked(object sender, EventArgs e)
        {
            string text = MarkupRenderer.CleanCopyText(resultBox.Text);
            if (text.Length == 0) return;
            try
            {
                Clipboard.SetDataObject(text, true, 5, 50);
                FlashButton(copyButton, "已复制");
            }
            catch (Exception)
            {
                ShowStatus("复制失败：剪贴板被其他程序占用。", Ui.Error);
            }
        }

        private void AddWordClicked(object sender, EventArgs e)
        {
            if (parsedWord == null || wordBook == null) return;
            try
            {
                bool added = wordBook.Add(parsedWord);
                addWordButton.Text = added ? "★ 已加入" : "★ 已在单词本";
                addWordButton.Enabled = false;
            }
            catch (IOException)
            {
                ShowStatus("单词本文件被占用（可能正在 Excel 中打开），请关闭后再试。", Ui.Error);
            }
            catch (UnauthorizedAccessException)
            {
                ShowStatus("没有写入单词本文件的权限。", Ui.Error);
            }
        }

        private void FlashButton(Button b, string text)
        {
            string old = b.Text;
            b.Text = text;
            Relayout();
            Timer t = new Timer();
            t.Interval = 1000;
            t.Tick += delegate
            {
                t.Dispose();
                if (!b.IsDisposed) { b.Text = old; Relayout(); }
            };
            t.Start();
        }

        private void CloseIfOpen()
        {
            if (!IsDisposed && !pinned && !menuOpen && !dragging && (resizer == null || !resizer.Resizing)) Close();
        }

        private void ShapeButtonClicked(object sender, EventArgs e)
        {
            if (closing || IsDisposed) return;
            if (suppressShapeReopen && unchecked(Environment.TickCount - shapeMenuClosedTick) < 400)
            {
                suppressShapeReopen = false;
                return;
            }
            suppressShapeReopen = false;
            if (shapeMenu != null && shapeMenu.Visible)
            {
                shapeMenu.Close();
                return;
            }
            ShowShapeMenu(shapeButton, new Point(0, shapeButton.Height));
        }

        private void ShowShapeMenu(Control anchorCtrl, Point pt)
        {
            if (closing || IsDisposed) return;
            if (shapeMenu == null)
            {
                shapeMenu = new ContextMenuStrip();
                shapeMenuFont = Ui.NewFont(9f, FontStyle.Regular);
                shapeMenu.Font = shapeMenuFont;
                shapeMenu.Closed += delegate (object ms, ToolStripDropDownClosedEventArgs me)
                {
                    if (closing || IsDisposed || !IsHandleCreated) return;
                    shapeMenuClosedTick = Environment.TickCount;
                    suppressShapeReopen = me.CloseReason == ToolStripDropDownCloseReason.AppClicked &&
                        shapeButton != null && shapeButton.RectangleToScreen(shapeButton.ClientRectangle).Contains(Cursor.Position);
                    try { BeginInvoke(new Action(delegate { menuOpen = false; })); }
                    catch (InvalidOperationException) { menuOpen = false; }
                };
            }
            int curW = Ui.UnS(width);
            int curH = customHeight > 0 ? Ui.UnS(customHeight) : 0;
            WindowSizer.PopulateShapeMenu(shapeMenu, curW, curH, cfg,
                delegate (int newW, int newH)
                {
                    if (!closing && !IsDisposed) BeginInvoke(new Action(delegate { ApplyShapeChoice(newW, newH, true); }));
                },
                delegate (WindowCornerStyle style)
                {
                    if (!closing && !IsDisposed) BeginInvoke(new Action(delegate { ApplyCornerChoice(style); }));
                },
                delegate (bool remember)
                {
                    if (closing || IsDisposed || cfg == null) return;
                    BeginInvoke(new Action(delegate
                    {
                        if (closing || IsDisposed) return;
                        cfg.RememberWindowSize = remember;
                        try { cfg.Save(); } catch (Exception) { }
                    }));
                });
            menuOpen = true;
            shapeMenu.Show(anchorCtrl, pt);
        }

        private void ApplyShapeChoice(int logicalW, int logicalH, bool saveToConfig)
        {
            if (closing || IsDisposed) return;
            if (!pinned) SetPinned(true);
            positioned = true;
            Size minS = GetMinSize();
            Size maxS = GetMaxSize();
            width = Math.Max(minS.Width, Math.Min(maxS.Width, Ui.S(logicalW)));
            customHeight = logicalH > 0 ? Math.Max(minS.Height, Math.Min(maxS.Height, Ui.S(logicalH))) : 0;
            Relayout();
            Ui.SyncMixedDpiBounds(this);
            if (saveToConfig) SaveWindowSizeIfNeeded(true);
        }

        private void ApplyCornerChoice(WindowCornerStyle style)
        {
            if (closing || IsDisposed) return;
            if (cfg != null)
            {
                cfg.WindowCorner = style;
                try { cfg.Save(); } catch (Exception) { }
            }
            Ui.ApplyWindowCorner(this, style);
            Relayout();
            Ui.SyncMixedDpiBounds(this);
        }

        private void SaveWindowSizeIfNeeded(bool force)
        {
            if (cfg == null) return;
            if (!force && !cfg.RememberWindowSize) return;
            cfg.InputWidth = Math.Max(AppConfig.MinWindowWidth, Math.Min(AppConfig.MaxWindowWidth, Ui.UnS(width)));
            cfg.InputHeight = customHeight > 0
                ? Math.Max(180, Math.Min(AppConfig.MaxWindowHeight, Ui.UnS(customHeight)))
                : 0;
            try { cfg.Save(); } catch (Exception) { }
        }

        private Size GetMinSize()
        {
            int headerMin = Math.Max(Ui.S(AppConfig.MinWindowWidth), langButton.PreferredSize.Width + buttons.PreferredSize.Width + Ui.S(24));
            int minH = hasResult ? Ui.S(230) : Ui.S(145);
            return new Size(headerMin, minH);
        }

        private Size GetMaxSize()
        {
            Rectangle wa = IsHandleCreated ? Screen.FromRectangle(Bounds).WorkingArea : Screen.FromPoint(anchor).WorkingArea;
            return new Size(Math.Min(Ui.S(AppConfig.MaxWindowWidth), Math.Max(Ui.S(360), wa.Width - Ui.S(16))),
                            Math.Min(Ui.S(AppConfig.MaxWindowHeight), Math.Max(Ui.S(240), wa.Height - Ui.S(16))));
        }

        private void OnResizeStarted()
        {
            if (!pinned) SetPinned(true);
            positioned = true;
        }

        private void OnResizeStep(Rectangle next, ResizeEdges edges)
        {
            if (closing || IsDisposed) return;
            width = next.Width;
            bool vertical = (edges & (ResizeEdges.Top | ResizeEdges.Bottom)) != 0;
            if (vertical)
            {
                customHeight = next.Height;
                Bounds = next;
                Relayout();
            }
            else
            {
                if (Left != next.Left) Left = next.Left;
                Relayout();
            }
        }

        private void OnResizeEnded(ResizeEdges edges)
        {
            if (closing || IsDisposed) return;
            Relayout();
            Ui.SyncMixedDpiBounds(this);
            SaveWindowSizeIfNeeded(false);
        }

        private void ResetAutoHeight()
        {
            if (closing || IsDisposed || customHeight <= 0) return;
            customHeight = 0;
            Relayout();
            Ui.SyncMixedDpiBounds(this);
            SaveWindowSizeIfNeeded(false);
        }

        private void SetPinned(bool value)
        {
            pinned = value;
            pinButton.Text = pinned ? "已固定" : "固定";
            header.BackColor = pinned ? Ui.PinnedHeaderBack : Ui.HeaderBack;
        }

        private void AttachDrag(Control c)
        {
            c.MouseDown += DragMouseDown;
            c.MouseMove += DragMouseMove;
            c.MouseUp += DragMouseUp;
            c.MouseCaptureChanged += delegate { EndDrag(); };
        }

        private void DragMouseDown(object sender, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left) return;
            if (resizer != null && resizer.Resizing) return;
            Control src = sender as Control;
            if (src == null) return;
            if (resizer != null && resizer.HitTestControl(src, e.Location) != ResizeEdges.None) return;
            if (!pinned) SetPinned(true);
            positioned = true;
            dragging = true;
            dragStartCursor = Cursor.Position;
            dragStartLocation = Location;
            dragCaptureControl = src;
            src.Capture = true;
        }

        private void DragMouseMove(object sender, MouseEventArgs e)
        {
            if (!dragging) return;
            Point cur = Cursor.Position;
            Point next = new Point(dragStartLocation.X + (cur.X - dragStartCursor.X),
                                   dragStartLocation.Y + (cur.Y - dragStartCursor.Y));
            if (next != Location) Location = next;
        }

        private void DragMouseUp(object sender, MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left) EndDrag();
        }

        private void EndDrag()
        {
            if (!dragging) return;
            dragging = false;
            Control src = dragCaptureControl;
            dragCaptureControl = null;
            if (src != null && !src.IsDisposed && src.Capture) src.Capture = false;
            if (!closing && !IsDisposed)
            {
                Relayout();
                Ui.SyncMixedDpiBounds(this);
            }
        }

        private int MeasureHeight(string text, Font font, int w)
        {
            if (string.IsNullOrEmpty(text)) text = " ";
            if (text.EndsWith("\n")) text += " ";
            Size s = TextRenderer.MeasureText(text, font, new Size(w, int.MaxValue),
                TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl | TextFormatFlags.NoPadding);
            return s.Height;
        }

        private int MeasureResult(int textW, int lineH)
        {
            if (!resultBox.IsHandleCreated || resultBox.TextLength == 0)
                return MeasureHeight(resultBox.Text, bodyFont, textW) + lineH / 2;
            Point scroll = Point.Empty;
            SendMessage(resultBox.Handle, EM_GETSCROLLPOS, IntPtr.Zero, ref scroll);
            Point last = resultBox.GetPositionFromCharIndex(resultBox.TextLength - 1);
            return last.Y + scroll.Y + lineH * 3 / 2;
        }

        private void Relayout()
        {
            int pad = Ui.S(12);
            int borderPad = Padding.Left;
            int minW = GetMinSize().Width;
            if (width < minW) width = minW;
            int innerW = width - borderPad * 2;
            header.SetBounds(0, 0, innerW, Ui.S(32));
            buttons.Location = new Point(innerW - buttons.PreferredSize.Width - Ui.S(6), 0);

            int y = header.Height + Ui.S(10);
            int boxW = innerW - pad * 2;
            int barH = Ui.S(36);
            int minInputH = Math.Max(Ui.S(52), bodyFont.Height * 2 + Ui.S(6));

            // Pre-measure status / audio footer for custom-height allocation.
            int statusH = status.Visible ? MeasureHeight(status.Text, smallFont, innerW - pad * 2) + Ui.S(2) : 0;
            int audioH = audioLinks.Visible ? audioLinks.PreferredSize.Height : 0;
            int bottomPad = Ui.S(10);

            int inputTextH = (inputBox.TextLength == 0 ? bodyFont.Height : MeasureHeight(inputBox.Text, bodyFont, boxW)) + Ui.S(6);
            int boxH;
            int resultH = 0;

            if (customHeight > 0)
            {
                int targetInnerH = customHeight - borderPad * 2;
                if (hasResult)
                {
                    int footerH = (status.Visible ? statusH + Ui.S(4) : 0) +
                                  (audioLinks.Visible ? audioH + Ui.S(4) : 0) + bottomPad;
                    int overhead = y + Ui.S(8) + 1 + barH + 1 + Ui.S(8) + Ui.S(6) + footerH;
                    int avail = targetInnerH - overhead;
                    int minResultH = Math.Max(bodyFont.Height + Ui.S(4), Ui.S(52));
                    int maxInputH = Math.Max(minInputH, Math.Min(Ui.S(180), (int)(avail * 0.36)));
                    needScroll = inputTextH > maxInputH;
                    if (needScroll) inputTextH = MeasureHeight(inputBox.Text, bodyFont, boxW - SystemInformation.VerticalScrollBarWidth) + Ui.S(6);
                    boxH = Math.Max(minInputH, Math.Min(maxInputH, inputTextH));
                    resultH = Math.Max(minResultH, avail - boxH);
                }
                else
                {
                    int footerH = status.Visible ? Ui.S(6) + statusH + Ui.S(10) : 0;
                    int overhead = y + Ui.S(8) + 1 + barH + footerH;
                    boxH = Math.Max(minInputH, targetInnerH - overhead);
                    needScroll = inputTextH > boxH;
                    if (needScroll)
                    {
                        inputTextH = MeasureHeight(inputBox.Text, bodyFont, boxW - SystemInformation.VerticalScrollBarWidth) + Ui.S(6);
                        needScroll = inputTextH > boxH;
                    }
                }
            }
            else
            {
                int maxInputH = hasResult ? Ui.S(130) : Ui.S(180);
                needScroll = inputTextH > maxInputH;
                if (needScroll) inputTextH = MeasureHeight(inputBox.Text, bodyFont, boxW - SystemInformation.VerticalScrollBarWidth) + Ui.S(6);
                boxH = Math.Max(minInputH, Math.Min(maxInputH, inputTextH));
            }

            inputBox.SetBounds(pad, y, boxW, boxH);
            if (inputBox.IsHandleCreated) ShowScrollBar(inputBox.Handle, SB_VERT, needScroll);
            y += boxH + Ui.S(8);

            topDivider.SetBounds(0, y, innerW, 1);
            y += 1;

            actionBar.SetBounds(0, y, innerW, barH);
            int actionRightPad = (!hasResult && !status.Visible) ? Ui.S(18) : pad;
            translateButton.Location = new Point(innerW - actionRightPad - translateButton.Width, (barH - translateButton.Height) / 2);
            clearButton.Location = new Point(translateButton.Left - clearButton.PreferredSize.Width - Ui.S(6), (barH - clearButton.Height) / 2);
            int hintRightLimit = (clearButton.Visible ? clearButton.Left : translateButton.Left) - Ui.S(8);
            int hintAvail = hintRightLimit - pad;
            const string fullHint = "Enter 翻译 · Shift+Enter 换行 · Esc 关闭";
            const string shortHint = "Enter 翻译 · Esc 关闭";
            if (TextRenderer.MeasureText(fullHint, smallFont).Width <= hintAvail)
            {
                hintLabel.Text = fullHint;
                hintLabel.Visible = true;
            }
            else if (TextRenderer.MeasureText(shortHint, smallFont).Width <= hintAvail)
            {
                hintLabel.Text = shortHint;
                hintLabel.Visible = true;
            }
            else
            {
                hintLabel.Visible = false;
            }
            hintLabel.Location = new Point(pad, (barH - hintLabel.PreferredHeight) / 2);
            y += barH;

            if (hasResult)
            {
                bottomDivider.SetBounds(0, y, innerW, 1);
                y += 1 + Ui.S(8);

                int textW = innerW - pad * 2 - SystemInformation.VerticalScrollBarWidth;
                int lineH = bodyFont.Height;
                int bodyW = innerW - pad * 2 + Ui.S(4);
                resultBox.Width = bodyW;
                int bodyH;
                if (customHeight > 0)
                {
                    bodyH = resultH;
                }
                else
                {
                    int textH = MeasureResult(textW, lineH);
                    int maxBody = Ui.S(300);
                    bodyH = Math.Max(lineH + Ui.S(4), Math.Min(maxBody, textH));
                }
                resultBox.SetBounds(pad, y, bodyW, bodyH);
                y += bodyH + Ui.S(6);

                if (status.Visible)
                {
                    status.SetBounds(pad, y, innerW - pad * 2, statusH);
                    y += statusH + Ui.S(4);
                }
                if (audioLinks.Visible)
                {
                    audioLinks.Location = new Point(pad - Ui.S(2), y);
                    y += audioH + Ui.S(4);
                }
                y += bottomPad;
            }
            else if (status.Visible)
            {
                y += Ui.S(6);
                status.SetBounds(pad, y, innerW - pad * 2, statusH);
                y += statusH + Ui.S(10);
            }

            int h = y + borderPad * 2;
            bool isResizing = resizer != null && resizer.Resizing;
            if (isResizing || dragging)
            {
                if (Width != width || Height != h) Size = new Size(width, h);
                inner.Invalidate();
                actionBar.Invalidate();
                return;
            }
            if (positioned)
            {
                Rectangle waMoved = IsHandleCreated
                    ? Screen.FromRectangle(Bounds).WorkingArea
                    : Screen.FromPoint(Location).WorkingArea;
                int left = Math.Max(waMoved.Left, Math.Min(Left, waMoved.Right - width));
                int top = Math.Max(waMoved.Top, Math.Min(Top, waMoved.Bottom - h));
                Bounds = new Rectangle(left, top, width, h);
                inner.Invalidate();
                actionBar.Invalidate();
                return;
            }
            Rectangle wa = Screen.FromPoint(anchor).WorkingArea;
            int x, yPos;
            if (centerOnScreen)
            {
                x = wa.Left + (wa.Width - width) / 2;
                yPos = wa.Top + (wa.Height - h) / 3;
            }
            else
            {
                x = anchor.X + Ui.S(12);
                yPos = anchor.Y + Ui.S(20);
                if (x + width > wa.Right) x = wa.Right - width;
                if (x < wa.Left) x = wa.Left;
                if (yPos + h > wa.Bottom) yPos = anchor.Y - h - Ui.S(12);
                if (yPos < wa.Top) yPos = wa.Top;
            }
            Bounds = new Rectangle(x, yPos, width, h);
            positioned = true;
            inner.Invalidate();
            actionBar.Invalidate();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                closing = true;
                if (langMenu != null || langMenuFont != null)
                {
                    Ui.DisposeMenuLater(langMenu, langMenuFont);
                    langMenu = null;
                    langMenuFont = null;
                }
                if (shapeMenu != null || shapeMenuFont != null)
                {
                    Ui.DisposeMenuLater(shapeMenu, shapeMenuFont);
                    shapeMenu = null;
                    shapeMenuFont = null;
                }
                tip.Dispose();
                uiTimer.Dispose();
                bodyFont.Dispose();
                smallFont.Dispose();
            }
            base.Dispose(disposing);
        }

        // Multiline TextBox that draws placeholder text directly when empty (EM_SETCUEBANNER
        // only works on single-line edit controls).
        private sealed class CueTextBox : TextBox
        {
            private const int WM_PAINT = 0x000F;
            private const int WM_PRINTCLIENT = 0x0318;
            private static readonly Color CueColor = Color.FromArgb(156, 163, 175);

            public string Placeholder = "";

            protected override void WndProc(ref Message m)
            {
                base.WndProc(ref m);
                if ((m.Msg == WM_PAINT || m.Msg == WM_PRINTCLIENT) && TextLength == 0 && !string.IsNullOrEmpty(Placeholder))
                {
                    if (m.Msg == WM_PRINTCLIENT && m.WParam != IntPtr.Zero)
                    {
                        using (Graphics g = Graphics.FromHdc(m.WParam)) DrawCue(g);
                    }
                    else
                    {
                        using (Graphics g = Graphics.FromHwnd(Handle)) DrawCue(g);
                    }
                }
            }

            private void DrawCue(Graphics g)
            {
                TextRenderer.DrawText(g, Placeholder, Font, new Rectangle(1, 0, Math.Max(1, ClientSize.Width - 2), Math.Max(1, ClientSize.Height)),
                    CueColor, BackColor, TextFormatFlags.WordBreak | TextFormatFlags.NoPadding);
            }
        }
    }
}
