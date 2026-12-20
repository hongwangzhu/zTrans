using System;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

namespace zTrans
{
    internal sealed class PopupRequest
    {
        public string Query = "";          // cleaned (and possibly truncated) text sent to the model
        public PromptKind Kind = PromptKind.EnToZh;
        public string SourceLang = Prompts.AutoSource;
        public string TargetLang = Prompts.AutoTarget;
        public bool Truncated;
        public int MaxChars;
        public string WindowTitle = "";
        public Point Anchor;               // cursor position when triggered

        // Screenshot translation
        public bool FromScreenshot;
        public Bitmap Image;               // the captured region; owned (and disposed) by the popup
        public Rectangle AnchorRect;       // captured region in screen coordinates; the popup goes beside it
        public string OcrText;             // recognized text; null in vision mode until requested
        public string Notice;              // extra status line, e.g. "fell back to OCR"
        public Point? FixedLocation;       // keep the position of the popup this one replaces
        public int? FixedWidth;            // logical px; keep custom width across replacement
        public int? FixedHeight;           // logical px (0 = auto-fit); keep custom height across replacement
        public bool StartPinned;
        public bool StartOriginalExpanded;

        // Classifies cleaned text into dictionary / en->zh / zh->en / custom according to language settings.
        public static PopupRequest ForText(string cleaned, AppConfig cfg, Point anchor, string title)
        {
            return ForText(cleaned, cfg, anchor, title, cfg.SourceLang, cfg.TargetLang);
        }

        public static PopupRequest ForText(string cleaned, AppConfig cfg, Point anchor, string title,
            string sourceLang, string targetLang)
        {
            PopupRequest req = new PopupRequest();
            req.Anchor = anchor;
            req.WindowTitle = title ?? "";
            req.MaxChars = cfg.MaxChars;
            req.SourceLang = Prompts.NormalizeSource(sourceLang);
            req.TargetLang = Prompts.NormalizeTarget(targetLang);
            string effSrc, effTgt;
            req.Kind = Prompts.Resolve(cleaned, req.SourceLang, req.TargetLang, out effSrc, out effTgt);

            if (req.Kind == PromptKind.Word)
            {
                req.Query = TextUtil.TrimWordPunctuation(cleaned);
            }
            else
            {
                bool truncated;
                req.Query = TextUtil.Truncate(cleaned, cfg.MaxChars, out truncated);
                req.Truncated = truncated;
            }
            return req;
        }
    }

    // The translation popup: appears next to the cursor, streams the translation, closes on
    // Esc or a click outside unless pinned.
    internal sealed class PopupForm : Form
    {
        private const int EM_GETSCROLLPOS = 0x04DD;

        [DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, ref Point lParam);

        private readonly PopupRequest req;
        private readonly AppConfig cfg;
        private readonly TranslationCache cache;
        private readonly WordBook wordBook;
        private readonly bool noticeOnly;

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
        private readonly RichTextView body = new RichTextView();
        private readonly LinkLabel originalToggle = new LinkLabel();
        private FlowLayoutPanel audioLinks;
        private readonly TextBox originalBox = new TextBox();
        private FlowLayoutPanel bottomLinks;
        private LinkLabel retranslateLink;
        private bool ocrRunning;
        private readonly Label status = new Label();
        private readonly Timer uiTimer = new Timer();
        private readonly Font bodyFont = Ui.NewFont(11f, FontStyle.Regular);
        private readonly Font smallFont = Ui.NewFont(9f, FontStyle.Regular);

        private readonly StringBuilder result = new StringBuilder();
        private readonly object resultLock = new object();
        private volatile bool dirty;
        private bool done;
        private bool pinned;
        private bool userMoved;
        private bool dragging;
        private Point dragStartCursor;
        private Point dragStartLocation;
        private Control dragCaptureControl;
        private bool originalExpanded;
        private int lastOriginalHeight;
        private bool showRawSource;
        private string lastBodyText = "";
        private Color lastBodyColor = Ui.TextMain;
        private bool menuOpen;
        private bool suppressLangReopen;
        private int menuClosedTick;
        private bool suppressShapeReopen;
        private int shapeMenuClosedTick;
        private bool closing;
        private bool prevMouseDown = true; // ignore a button that is already held when the popup appears
        private LlmClient client;
        private WordEntry parsedWord;
        private int width;
        private int customHeight;          // physical/scaled px; 0 = auto-fit height
        private BorderlessResizer resizer;
        private bool cornerApplied;

        public bool Pinned { get { return pinned; } }
        public bool IsMenuOpen { get { return menuOpen; } }

        // Raised for every translation popup, including ones opened from inside another popup
        // (re-translate, vision retry), so the tray app always knows the current popup.
        public static event Action<PopupForm> Opened;

        private PopupForm(PopupRequest req, AppConfig cfg, TranslationCache cache, WordBook wordBook, bool noticeOnly)
        {
            this.req = req;
            this.cfg = cfg;
            this.cache = cache;
            this.wordBook = wordBook;
            this.noticeOnly = noticeOnly;
            BuildUi();
        }

        public static PopupForm ShowTranslation(PopupRequest req, AppConfig cfg, TranslationCache cache, WordBook wordBook)
        {
            PopupForm f = new PopupForm(req, cfg, cache, wordBook, false);
            f.Show();
            f.Activate();
            if (Opened != null) Opened(f);
            f.Start();
            return f;
        }

        // Used by the --preview self-check: shows a finished result without any network request.
        public static PopupForm ShowWithResult(PopupRequest req, WordBook wordBook, string text)
        {
            return ShowWithResult(req, null, wordBook, text);
        }

        public static PopupForm ShowWithResult(PopupRequest req, AppConfig cfg, WordBook wordBook, string text)
        {
            PopupForm f = new PopupForm(req, cfg, new TranslationCache(1), wordBook, false);
            f.Show();
            f.SetPinned(true);
            lock (f.resultLock) f.result.Append(text);
            f.Finish(null, true);
            return f;
        }

        // A non-activating message that disappears by itself (e.g. "no text selected").
        public static PopupForm ShowNotice(string message, Point anchor, int autoCloseMs)
        {
            PopupRequest r = new PopupRequest();
            r.Anchor = anchor;
            PopupForm f = new PopupForm(r, null, null, null, true);
            f.SetBodyText(message, Ui.TextSub);
            f.Show();
            Timer t = new Timer();
            t.Interval = autoCloseMs;
            t.Tick += delegate { t.Dispose(); if (!f.IsDisposed) f.Close(); };
            t.Start();
            return f;
        }

        protected override bool ShowWithoutActivation { get { return noticeOnly; } }

        protected override void SetVisibleCore(bool value)
        {
            if (value)
            {
                if (!IsHandleCreated) CreateHandle();
                if (!noticeOnly && !cornerApplied)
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
                cp.ExStyle |= 0x80;          // WS_EX_TOOLWINDOW: hidden from Alt+Tab and taskbar
                cp.ExStyle |= 0x8;           // WS_EX_TOPMOST
                if (noticeOnly) cp.ExStyle |= 0x08000000; // WS_EX_NOACTIVATE
                cp.ClassStyle |= 0x20000;    // CS_DROPSHADOW
                return cp;
            }
        }

        private void BuildUi()
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            KeyPreview = true;
            BackColor = Ui.Border;            // 1px border drawn by the padding gap
            Padding = new Padding(1);
            int initLogicalW = noticeOnly ? 260
                : (req.FixedWidth.HasValue ? req.FixedWidth.Value : (cfg != null ? cfg.PopupWidth : AppConfig.DefaultPopupWidth));
            int initLogicalH = noticeOnly ? 0
                : (req.FixedHeight.HasValue ? req.FixedHeight.Value : (cfg != null ? cfg.PopupHeight : 0));
            width = Ui.S(Math.Max(AppConfig.MinWindowWidth, Math.Min(AppConfig.MaxWindowWidth, initLogicalW)));
            if (noticeOnly) width = Ui.S(260);
            customHeight = initLogicalH > 0 ? Ui.S(Math.Max(AppConfig.MinWindowHeight, Math.Min(AppConfig.MaxWindowHeight, initLogicalH))) : 0;

            inner.Dock = DockStyle.Fill;
            inner.BackColor = Color.White;
            Controls.Add(inner);

            if (!noticeOnly)
            {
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
                inner.Paint += delegate (object ps, PaintEventArgs pe) { WindowSizer.PaintResizeGrip(pe.Graphics, inner); };
            }
            AttachDrag(inner);

            // Body
            body.ReadOnly = true;
            body.BorderStyle = BorderStyle.None;
            body.BackColor = Color.White;
            body.ForeColor = Ui.TextMain;
            body.Font = bodyFont;
            body.DetectUrls = false;
            body.ScrollBars = RichTextBoxScrollBars.Vertical;
            body.WordWrap = true;
            body.TabStop = false;
            body.ShortcutsEnabled = true;
            body.HandleCreated += delegate { MarkupRenderer.EnableTypography(body); };
            inner.Controls.Add(body);

            if (!noticeOnly)
            {
                header.BackColor = Ui.HeaderBack;
                header.Height = Ui.S(32);
                header.Cursor = Cursors.SizeAll;
                resizer.AttachSurface(header, Cursors.SizeAll);
                header.MouseUp += delegate (object hs, MouseEventArgs he)
                {
                    if (he.Button == MouseButtons.Right && !dragging && (resizer == null || !resizer.Resizing))
                        ShowShapeMenu(header, he.Location);
                };
                AttachDrag(header);
                inner.Controls.Add(header);

                langButton = Ui.FlatButton(ModeText() + " ▾", smallFont);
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
                copyButton.Enabled = false;
                rawToggleButton = Ui.FlatButton("源码", smallFont);
                rawToggleButton.ForeColor = Ui.TextSub;
                rawToggleButton.Visible = false;
                rawToggleButton.Click += delegate
                {
                    showRawSource = !showRawSource;
                    SetBodyText(lastBodyText, lastBodyColor);
                };
                buttons.Controls.Add(closeButton);
                buttons.Controls.Add(pinButton);
                buttons.Controls.Add(shapeButton);
                buttons.Controls.Add(copyButton);
                buttons.Controls.Add(rawToggleButton);
                if (req.Kind == PromptKind.Word)
                {
                    addWordButton = Ui.FlatButton("☆ 加入单词本", smallFont);
                    addWordButton.Enabled = false;
                    addWordButton.Click += AddWordClicked;
                    buttons.Controls.Add(addWordButton);
                }
                foreach (Control c in buttons.Controls)
                {
                    c.Margin = new Padding(Ui.S(1), Ui.S(3), Ui.S(1), 0);
                    c.Height = Ui.S(26);
                }

                originalToggle.AutoSize = true;
                originalToggle.Font = smallFont;
                originalToggle.LinkColor = Ui.TextSub;
                originalToggle.ActiveLinkColor = Ui.Accent;
                originalToggle.LinkBehavior = LinkBehavior.HoverUnderline;
                originalToggle.Text = "原文 / 编辑 ▸";
                originalToggle.Visible = true;
                originalToggle.LinkClicked += delegate { ToggleOriginal(); };
                BuildBottomLinks(inner);

                if (req.Kind == PromptKind.Word)
                {
                    string word = TextUtil.TrimWordPunctuation(req.Query);
                    audioLinks = Pronouncer.BuildLinks(smallFont, () => word,
                        () => parsedWord == null ? "" : parsedWord.Example, cfg,
                        err => ShowStatus(err, Ui.Error));
                    audioLinks.Controls["example"].Enabled = false;
                    inner.Controls.Add(audioLinks);
                }

                originalBox.Multiline = true;
                originalBox.ReadOnly = false;
                originalBox.AcceptsReturn = true;
                originalBox.BorderStyle = BorderStyle.None;
                originalBox.BackColor = Color.FromArgb(255, 251, 235);
                originalBox.ForeColor = Ui.TextMain;
                originalBox.Font = smallFont;
                originalBox.ScrollBars = ScrollBars.Vertical;
                originalBox.Text = (req.FromScreenshot ? (req.OcrText ?? "") : req.Query).Replace("\r", "").Replace("\n", "\r\n");
                originalBox.Visible = false;
                originalBox.TabStop = false;
                originalBox.TextChanged += delegate
                {
                    if (!originalExpanded || closing || IsDisposed) return;
                    int oh = MeasureOriginalHeight(width - 2 - Ui.S(12) * 2);
                    if (oh != lastOriginalHeight) Relayout();
                };
                originalBox.KeyDown += delegate (object s, KeyEventArgs e)
                {
                    if (e.Control && e.KeyCode == Keys.A)
                    {
                        e.SuppressKeyPress = true;
                        originalBox.SelectAll();
                        return;
                    }
                    if (e.Control && e.KeyCode == Keys.Enter)
                    {
                        e.SuppressKeyPress = true;
                        RetranslateEdited();
                    }
                };
                inner.Controls.Add(originalBox);

                status.AutoSize = false;
                status.Font = smallFont;
                status.ForeColor = Ui.Warn;
                status.Visible = false;
                inner.Controls.Add(status);

                if (req.Kind == PromptKind.Word && wordBook != null && wordBook.Contains(TextUtil.TrimWordPunctuation(req.Query)))
                {
                    addWordButton.Text = "★ 已在单词本";
                }

                uiTimer.Interval = 60;
                uiTimer.Tick += UiTick;
                uiTimer.Start();
            }

            KeyDown += delegate (object s, KeyEventArgs e)
            {
                if (e.KeyCode == Keys.Escape && !menuOpen) Close();
            };
            Deactivate += delegate
            {
                if (!pinned && !noticeOnly && !menuOpen && !dragging && (resizer == null || !resizer.Resizing))
                    BeginInvoke(new Action(CloseIfOpen));
            };
            FormClosed += delegate
            {
                closing = true;
                dragging = false;
                if (resizer != null) resizer.Cancel();
                uiTimer.Stop();
                if (client != null) client.Cancel();
                if (req.Image != null) { req.Image.Dispose(); req.Image = null; }
            };
            if (req.Truncated) ShowStatus("原文较长，只翻译了前 " + req.MaxChars + " 个字符。", Ui.Warn);
            if (!string.IsNullOrEmpty(req.Notice)) ShowStatus(req.Notice, Ui.Warn);
            if (req.FixedLocation.HasValue)
            {
                userMoved = true;
                Location = req.FixedLocation.Value;
            }
            if (req.StartPinned && !noticeOnly) SetPinned(true);
            if (req.StartOriginalExpanded && !noticeOnly)
            {
                originalExpanded = true;
                originalToggle.Text = "原文 ▾";
                originalBox.Visible = true;
                if (retranslateLink != null) retranslateLink.Visible = true;
            }
            Relayout();
        }

        // Bottom row: 原文 / 编辑 ▸ · [复制原文 · 用视觉重译] · 重新翻译 (Ctrl+Enter)
        private void BuildBottomLinks(Panel inner)
        {
            bottomLinks = new FlowLayoutPanel();
            bottomLinks.AutoSize = true;
            bottomLinks.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            bottomLinks.WrapContents = false;
            bottomLinks.BackColor = Color.Transparent;
            bottomLinks.Margin = new Padding(0);
            bottomLinks.Padding = new Padding(0);
            originalToggle.Margin = new Padding(0, 0, Ui.S(10), 0);
            bottomLinks.Controls.Add(originalToggle);
            if (req.FromScreenshot)
            {
                bottomLinks.Controls.Add(MakeLink("复制原文", delegate { CopyOriginal(); }));
                if (req.Kind != PromptKind.Screenshot)
                    bottomLinks.Controls.Add(MakeLink("用视觉重译", delegate { RetryWithVision(); }));
            }
            retranslateLink = MakeLink("重新翻译 (Ctrl+Enter)", delegate { RetranslateEdited(); });
            retranslateLink.LinkColor = Ui.Accent;
            retranslateLink.Visible = false;
            bottomLinks.Controls.Add(retranslateLink);
            inner.Controls.Add(bottomLinks);
        }

        private LinkLabel MakeLink(string text, Action onClick)
        {
            LinkLabel l = new LinkLabel();
            l.AutoSize = true;
            l.Font = smallFont;
            l.Text = text;
            l.LinkColor = Ui.TextSub;
            l.ActiveLinkColor = Ui.Accent;
            l.LinkBehavior = LinkBehavior.HoverUnderline;
            l.Margin = new Padding(0, 0, Ui.S(10), 0);
            l.LinkClicked += delegate { onClick(); };
            return l;
        }

        // Used by the --preview self-check.
        public void ExpandOriginalForPreview()
        {
            if (!originalExpanded) ToggleOriginal();
        }

        private async void ToggleOriginal()
        {
            originalExpanded = !originalExpanded;
            originalToggle.Text = originalExpanded ? "原文 ▾" : "原文 / 编辑 ▸";
            originalBox.Visible = originalExpanded;
            if (retranslateLink != null) retranslateLink.Visible = originalExpanded;
            Relayout();
            if (originalExpanded)
            {
                if (req.FromScreenshot) await EnsureOriginalAsync();
                if (!closing && !IsDisposed && originalBox.Visible)
                {
                    originalBox.Focus();
                    originalBox.Select(req.FromScreenshot ? 0 : originalBox.TextLength, 0);
                }
            }
        }

        // Vision mode has no recognized text yet: run Windows OCR on the same capture
        // (local, no API cost). Returns false when recognition failed.
        private async System.Threading.Tasks.Task<bool> EnsureOriginalAsync()
        {
            if (req.OcrText != null) return true;
            if (ocrRunning || req.Image == null) return false;
            ocrRunning = true;
            originalBox.Text = "正在用 Windows OCR 识别原文…";
            Relayout();
            try
            {
                OcrOutput o = await OcrService.RecognizeAsync(req.Image);
                if (IsDisposed) return false;
                req.OcrText = o.Text;
                originalBox.Text = o.Text.Replace("\n", "\r\n");
                if (o.Text.Trim().Length == 0) ShowStatus("Windows OCR 没有识别到文字。", Ui.Warn);
                Relayout();
                return true;
            }
            catch (Exception ex)
            {
                if (IsDisposed) return false;
                originalBox.Text = "";
                ShowStatus("识别原文失败：" + ex.Message, Ui.Error);
                return false;
            }
            finally
            {
                ocrRunning = false;
            }
        }

        private async void CopyOriginal()
        {
            if (!await EnsureOriginalAsync() || IsDisposed) return;
            string text = originalBox.Text.Trim();
            if (text.Length == 0) return;
            try
            {
                Clipboard.SetDataObject(text, true, 5, 50);
                ShowStatus("原文已复制。", Color.FromArgb(22, 163, 74));
            }
            catch (Exception)
            {
                ShowStatus("复制失败：剪贴板被其他程序占用。", Ui.Error);
            }
        }

        private void RetranslateEdited()
        {
            if (ocrRunning || cfg == null) return;
            string cleaned = TextUtil.CleanSelection(originalBox.Text);
            if (cleaned.Length == 0)
            {
                ShowStatus("原文为空，无法翻译。", Ui.Warn);
                return;
            }
            PopupRequest next = PopupRequest.ForText(cleaned, cfg, req.Anchor, req.WindowTitle, req.SourceLang, req.TargetLang);
            if (req.FromScreenshot) next.OcrText = originalBox.Text.Replace("\r", "");
            next.StartOriginalExpanded = true;
            OpenReplacement(next);
        }

        private void RetryWithVision()
        {
            PopupRequest next = new PopupRequest();
            next.Kind = PromptKind.Screenshot;
            next.SourceLang = req.SourceLang;
            next.TargetLang = req.TargetLang;
            next.MaxChars = req.MaxChars;
            next.WindowTitle = req.WindowTitle;
            next.Anchor = req.Anchor;
            next.OcrText = originalBox.Text.Replace("\r", "");
            OpenReplacement(next);
        }

        // The vision endpoint rejected the image: recognize locally and translate the text instead.
        private async void FallBackToOcr(string error)
        {
            SetBodyText("视觉接口不支持图片输入，正在改用 Windows OCR…", Ui.TextSub);
            OcrOutput o;
            try
            {
                o = await OcrService.RecognizeAsync(req.Image);
            }
            catch (Exception ex)
            {
                if (!IsDisposed) SetBodyText(error + "\n\n改用 OCR 也失败了：" + ex.Message, Ui.Error);
                return;
            }
            if (IsDisposed) return;
            string cleaned = TextUtil.CleanSelection(o.Text);
            if (cleaned.Length == 0)
            {
                SetBodyText("视觉接口不支持图片输入；Windows OCR 也没有识别到文字。", Ui.Error);
                return;
            }
            if (cfg != null && cfg.AutoCopy == AutoCopyMode.Source) Ui.TrySetClipboardText(cleaned);
            PopupRequest next = PopupRequest.ForText(cleaned, cfg, req.Anchor, req.WindowTitle, req.SourceLang, req.TargetLang);
            next.OcrText = o.Text;
            next.Notice = "视觉接口不支持图片输入，已改用 Windows OCR 识别后翻译（可在设置里另配视觉接口）。";
            OpenReplacement(next);
        }

        private void LangButtonClicked(object sender, EventArgs e)
        {
            if (closing || IsDisposed || cfg == null) return;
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
                    try { BeginInvoke(new Action(delegate { menuOpen = false; prevMouseDown = true; })); }
                    catch (InvalidOperationException) { menuOpen = false; }
                };
            }
            else if (langMenu.Visible)
            {
                langMenu.Close();
                return;
            }
            Ui.PopulateLanguageMenu(langMenu, req.SourceLang, req.TargetLang, cfg,
                delegate (string newSrc, string newTgt)
                {
                    if (!closing && !IsDisposed) BeginInvoke(new Action(delegate { SwitchLanguage(newSrc, newTgt); }));
                },
                delegate (string newSrc, string newTgt)
                {
                    if (closing || IsDisposed) return;
                    BeginInvoke(new Action(delegate
                    {
                        if (closing || IsDisposed) return;
                        cfg.SourceLang = newSrc;
                        cfg.TargetLang = newTgt;
                        try { cfg.Save(); } catch (Exception) { }
                        ShowStatus("已设为默认语言：" + Prompts.PairLabel(newSrc, newTgt), Color.FromArgb(22, 163, 74));
                    }));
                });
            menuOpen = true;
            prevMouseDown = true;
            langMenu.Show(langButton, new Point(0, langButton.Height));
        }

        private void SwitchLanguage(string newSrc, string newTgt)
        {
            if (IsDisposed || cfg == null) return;
            if (req.Kind == PromptKind.Screenshot)
            {
                PopupRequest next = new PopupRequest();
                next.Kind = PromptKind.Screenshot;
                next.SourceLang = newSrc;
                next.TargetLang = newTgt;
                next.MaxChars = req.MaxChars;
                next.WindowTitle = req.WindowTitle;
                next.Anchor = req.Anchor;
                next.OcrText = req.OcrText;
                OpenReplacement(next);
                return;
            }
            string raw = originalBox.Text.Trim().Length > 0 ? originalBox.Text : req.Query;
            string cleaned = TextUtil.CleanSelection(raw);
            if (cleaned.Length == 0) return;
            PopupRequest nextText = PopupRequest.ForText(cleaned, cfg, req.Anchor, req.WindowTitle, newSrc, newTgt);
            if (req.FromScreenshot) nextText.OcrText = raw.Replace("\r", "");
            nextText.StartOriginalExpanded = originalExpanded;
            OpenReplacement(nextText);
        }

        // Opens a new popup for the same text or capture (keeping position and pin state) and closes this one.
        private void OpenReplacement(PopupRequest next)
        {
            if (req.Image != null)
            {
                next.FromScreenshot = true;
                next.Image = new Bitmap(req.Image);
                next.AnchorRect = req.AnchorRect;
            }
            next.FixedLocation = Location;
            next.FixedWidth = Ui.UnS(width);
            next.FixedHeight = customHeight > 0 ? Ui.UnS(customHeight) : 0;
            next.StartPinned = pinned;
            ShowTranslation(next, cfg, cache, wordBook);
            Close();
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
                    try { BeginInvoke(new Action(delegate { menuOpen = false; prevMouseDown = true; })); }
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
            prevMouseDown = true;
            shapeMenu.Show(anchorCtrl, pt);
        }

        private void ApplyShapeChoice(int logicalW, int logicalH, bool saveToConfig)
        {
            if (closing || IsDisposed) return;
            if (!pinned) SetPinned(true);
            userMoved = true;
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
            if (cfg == null || noticeOnly) return;
            if (!force && !cfg.RememberWindowSize) return;
            cfg.PopupWidth = Math.Max(AppConfig.MinWindowWidth, Math.Min(AppConfig.MaxWindowWidth, Ui.UnS(width)));
            cfg.PopupHeight = customHeight > 0
                ? Math.Max(AppConfig.MinWindowHeight, Math.Min(AppConfig.MaxWindowHeight, Ui.UnS(customHeight)))
                : 0;
            try { cfg.Save(); } catch (Exception) { }
        }

        private Size GetMinSize()
        {
            int headerMin = noticeOnly ? Ui.S(200)
                : Math.Max(Ui.S(AppConfig.MinWindowWidth), langButton.PreferredSize.Width + buttons.PreferredSize.Width + Ui.S(24));
            return new Size(headerMin, Ui.S(AppConfig.MinWindowHeight));
        }

        private Size GetMaxSize()
        {
            Rectangle wa = IsHandleCreated ? Screen.FromRectangle(Bounds).WorkingArea : Screen.FromPoint(req.Anchor).WorkingArea;
            return new Size(Math.Min(Ui.S(AppConfig.MaxWindowWidth), Math.Max(Ui.S(360), wa.Width - Ui.S(16))),
                            Math.Min(Ui.S(AppConfig.MaxWindowHeight), Math.Max(Ui.S(220), wa.Height - Ui.S(16))));
        }

        private void OnResizeStarted()
        {
            if (!pinned) SetPinned(true);
            userMoved = true;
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

        private string ModeText()
        {
            string text;
            switch (req.Kind)
            {
                case PromptKind.Word: text = "词典"; break;
                case PromptKind.ZhToEn: text = "中 → 英"; break;
                case PromptKind.Custom:
                    string tgt = req.TargetLang == Prompts.AutoTarget ? "简体中文" : req.TargetLang;
                    text = Prompts.ShortLang(req.SourceLang) + " → " + Prompts.ShortLang(tgt);
                    break;
                case PromptKind.Screenshot:
                    return Prompts.IsDefaultAuto(req.SourceLang, req.TargetLang)
                        ? "截图 · 视觉模型"
                        : "截图 · " + Prompts.PairLabel(req.SourceLang, req.TargetLang);
                default: text = "英 → 中"; break;
            }
            return req.FromScreenshot ? "截图 · OCR · " + text : text;
        }

        private void CloseIfOpen()
        {
            if (!IsDisposed && !pinned && !menuOpen && !dragging && (resizer == null || !resizer.Resizing)) Close();
        }

        private string CacheKey()
        {
            return ((int)req.Kind).ToString() + "\u0001" + Prompts.NormalizeSource(req.SourceLang) +
                   "\u0001" + Prompts.NormalizeTarget(req.TargetLang) + "\u0001" + req.Query;
        }

        private void Start()
        {
            if (req.Kind == PromptKind.Word && cfg.AutoPronounce)
                Pronouncer.Speak(TextUtil.TrimWordPunctuation(req.Query), cfg.PreferredAccent, cfg, null);

            string cached;
            if (req.Kind != PromptKind.Word && req.Kind != PromptKind.Screenshot && cache.TryGet(CacheKey(), out cached))
            {
                lock (resultLock) result.Append(cached);
                dirty = true;
                Finish(null, true);
                return;
            }

            string system = Prompts.Load(req.Kind, req.SourceLang, req.TargetLang);
            string userText = Prompts.BuildUserMessage(req.Kind, req.Query, req.WindowTitle, req.SourceLang, req.TargetLang);
            object user = userText;
            if (req.Kind == PromptKind.Screenshot)
            {
                SetBodyText("视觉模型正在看图翻译…", Ui.TextSub);
                user = Vision.Content(userText, req.Image);
                client = new LlmClient(cfg.ForVision(), cfg.GetVisionApiKey());
            }
            else
            {
                SetBodyText("翻译中…", Ui.TextSub);
                client = new LlmClient(cfg, cfg.GetApiKey());
            }
            client.StartStream(system, user,
                delegate (string delta)
                {
                    lock (resultLock) result.Append(delta);
                    dirty = true;
                },
                delegate (string error)
                {
                    try { BeginInvoke(new Action(delegate { Finish(error, false); })); }
                    catch (InvalidOperationException) { } // popup already closed
                });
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
                SetBodyText(ResultText(), Ui.TextMain);
            }
            if (!pinned && !menuOpen && !dragging && (resizer == null || !resizer.Resizing) && !originalBox.Focused)
            {
                bool down = Native.IsKeyDown(Native.VK_LBUTTON) || Native.IsKeyDown(Native.VK_RBUTTON) || Native.IsKeyDown(Native.VK_MBUTTON);
                if (down && !prevMouseDown && !Bounds.Contains(Cursor.Position))
                {
                    Close();
                    return;
                }
                prevMouseDown = down;
            }
            else
            {
                prevMouseDown = true;
            }
        }

        private void Finish(string error, bool fromCache)
        {
            if (IsDisposed) return;
            done = true;
            string text = ResultText();
            if (error != null)
            {
                if (req.Kind == PromptKind.Screenshot && text.Length == 0 && req.Image != null && Vision.LooksLikeImageUnsupported(error))
                {
                    FallBackToOcr(error);
                    return;
                }
                if (text.Length > 0) SetBodyText(text, Ui.TextMain);
                else SetBodyText(error, Ui.Error);
                if (text.Length > 0) ShowStatus(error, Ui.Error);
                copyButton.Enabled = text.Length > 0;
                return;
            }
            copyButton.Enabled = text.Length > 0;
            if (req.Kind == PromptKind.Word)
            {
                parsedWord = TextUtil.ParseWordEntry(TextUtil.TrimWordPunctuation(req.Query), text);
                if (parsedWord.Meaning.Length > 0)
                {
                    RenderWord(parsedWord);
                    if (addWordButton.Text.StartsWith("☆")) addWordButton.Enabled = true;
                }
                else
                {
                    SetBodyText(text, Ui.TextMain);
                }
                audioLinks.Controls["example"].Enabled = parsedWord.Example.Length > 0;
            }
            else
            {
                SetBodyText(text, Ui.TextMain);
                if (!fromCache && text.Length > 0 && req.Kind != PromptKind.Screenshot) cache.Put(CacheKey(), text);
            }
            if (client != null && client.HitTokenLimit)
                ShowStatus("译文较长，已达到单次输出上限（可在 config.ini 调大 MaxTokens）。", Ui.Warn);
            if (cfg != null && cfg.AutoCopy == AutoCopyMode.Translation)
            {
                string toCopy = MarkupRenderer.CleanCopyText(body.Text);
                if (toCopy.Length > 0 && Ui.TrySetClipboardText(toCopy)) FlashButton(copyButton, "已自动复制");
            }
        }

        private void RenderWord(WordEntry w)
        {
            if (rawToggleButton != null) rawToggleButton.Visible = false;
            RenderWordInto(body, w, bodyFont);
            Relayout();
        }

        // Shared dictionary formatter used by both PopupForm and InputForm.
        public static void RenderWordInto(RichTextBox box, WordEntry w, Font bodyFont)
        {
            box.Clear();
            MarkupRenderer.ResetLeft(box);
            using (Font wordFont = Ui.NewFont(13f, FontStyle.Bold))
                AppendStyledTo(box, w.Word, wordFont, Ui.TextMain);
            if (w.Phonetic.Length > 0) AppendStyledTo(box, "   " + w.Phonetic, bodyFont, Ui.TextSub);
            AppendStyledTo(box, "\n" + w.Meaning.Replace("\r", ""), bodyFont, Ui.TextMain);
            if (w.Example.Length > 0)
            {
                using (Font exFont = Ui.NewFont(10.5f, FontStyle.Italic))
                    AppendStyledTo(box, "\n\n" + w.Example, exFont, Color.FromArgb(55, 65, 81));
                if (w.ExampleZh.Length > 0)
                {
                    using (Font zhFont = Ui.NewFont(10f, FontStyle.Regular))
                        AppendStyledTo(box, "\n" + w.ExampleZh, zhFont, Ui.TextSub);
                }
            }
            box.Select(0, 0);
        }

        private static void AppendStyledTo(RichTextBox box, string text, Font font, Color color)
        {
            box.SelectionStart = box.TextLength;
            box.SelectionLength = 0;
            box.SelectionFont = font;
            box.SelectionColor = color;
            box.SelectedText = text;
        }

        private void SetBodyText(string text, Color color)
        {
            lastBodyText = text ?? "";
            lastBodyColor = color;
            bool allowMarkup = !noticeOnly && req.Kind != PromptKind.Word;
            bool hasMarkup = MarkupRenderer.ApplyTo(body, lastBodyText, bodyFont, color, allowMarkup && !showRawSource);
            if (rawToggleButton != null)
            {
                rawToggleButton.Visible = allowMarkup && hasMarkup;
                rawToggleButton.Text = showRawSource ? "渲染" : "源码";
            }
            Relayout();
        }

        private void ShowStatus(string text, Color color)
        {
            status.Text = text;
            status.ForeColor = color;
            status.Visible = true;
            Relayout();
        }

        // Content height as laid out by the RichTextBox itself (handles mixed fonts exactly);
        // falls back to GDI measurement before the control has a window handle.
        private int MeasureBody(int textW, int lineH)
        {
            if (!body.IsHandleCreated || body.TextLength == 0)
                return MeasureHeight(body.Text, bodyFont, textW) + lineH / 2;
            Point scroll = Point.Empty;
            SendMessage(body.Handle, EM_GETSCROLLPOS, IntPtr.Zero, ref scroll);
            Point last = body.GetPositionFromCharIndex(body.TextLength - 1);
            return last.Y + scroll.Y + lineH * 3 / 2;
        }

        private int MeasureHeight(string text, Font font, int w)
        {
            if (string.IsNullOrEmpty(text)) text = " ";
            Size s = TextRenderer.MeasureText(text, font, new Size(w, int.MaxValue),
                TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl | TextFormatFlags.NoPadding);
            return s.Height;
        }

        private int MeasureOriginalHeight(int boxW)
        {
            int minH = smallFont.Height * 2 + Ui.S(8);
            int h = MeasureHeight(originalBox.Text, smallFont, Math.Max(40, boxW - SystemInformation.VerticalScrollBarWidth)) + Ui.S(8);
            return Math.Max(minH, Math.Min(Ui.S(160), h));
        }

        private void Relayout()
        {
            int pad = Ui.S(12);
            int borderPad = Padding.Left;
            if (!noticeOnly)
            {
                int minW = GetMinSize().Width;
                if (width < minW) width = minW;
            }
            int innerW = width - borderPad * 2;
            int y = 0;
            if (!noticeOnly)
            {
                header.SetBounds(0, 0, innerW, Ui.S(32));
                buttons.Location = new Point(innerW - buttons.PreferredSize.Width - Ui.S(6), 0);
                y = header.Height;
            }
            y += Ui.S(8);

            // Measure footer items first so explicit customHeight allocates remaining height to body.
            int statusH = 0;
            int audioH = 0;
            int linksH = 0;
            int origH = 0;
            int footerTotal = 0;
            if (!noticeOnly)
            {
                if (status.Visible)
                {
                    statusH = MeasureHeight(status.Text, smallFont, innerW - pad * 2) + Ui.S(2);
                    footerTotal += statusH + Ui.S(4);
                }
                if (audioLinks != null)
                {
                    audioH = audioLinks.PreferredSize.Height;
                    footerTotal += audioH + Ui.S(4);
                }
                if (bottomLinks != null)
                {
                    linksH = bottomLinks.PreferredSize.Height;
                    footerTotal += linksH + Ui.S(4);
                }
                else if (originalToggle.Visible)
                {
                    linksH = originalToggle.PreferredHeight;
                    footerTotal += linksH + Ui.S(4);
                }
                if (originalBox.Visible)
                {
                    origH = MeasureOriginalHeight(innerW - pad * 2);
                    footerTotal += origH + Ui.S(6);
                }
            }
            int bottomPad = Ui.S(10);

            int textW = innerW - pad * 2 - SystemInformation.VerticalScrollBarWidth;
            int lineH = bodyFont.Height;
            int bodyW = innerW - pad * 2 + Ui.S(4);
            body.Width = bodyW;
            int minBodyH = noticeOnly ? (lineH + Ui.S(4)) : Math.Max(lineH + Ui.S(4), Ui.S(44));
            int bodyH;
            if (!noticeOnly && customHeight > 0)
            {
                int targetInnerH = customHeight - borderPad * 2;
                int avail = targetInnerH - y - Ui.S(6) - footerTotal - bottomPad;
                if (avail < minBodyH && originalBox.Visible)
                {
                    int minOrigH = smallFont.Height * 2 + Ui.S(8);
                    int shrink = Math.Min(origH - minOrigH, minBodyH - avail);
                    if (shrink > 0)
                    {
                        origH -= shrink;
                        footerTotal -= shrink;
                        avail += shrink;
                    }
                }
                bodyH = Math.Max(minBodyH, avail);
            }
            else
            {
                int textH = MeasureBody(textW, lineH);
                int maxBody = noticeOnly ? Ui.S(120) : Ui.S(380);
                bodyH = Math.Max(lineH + Ui.S(4), Math.Min(maxBody, textH));
            }
            body.SetBounds(pad, y, bodyW, bodyH);
            y += bodyH + Ui.S(6);

            if (!noticeOnly)
            {
                if (status.Visible)
                {
                    status.SetBounds(pad, y, innerW - pad * 2, statusH);
                    y += statusH + Ui.S(4);
                }
                if (audioLinks != null)
                {
                    audioLinks.Location = new Point(pad - Ui.S(2), y);
                    y += audioH + Ui.S(4);
                }
                if (bottomLinks != null)
                {
                    bottomLinks.Location = new Point(pad - Ui.S(2), y);
                    y += linksH + Ui.S(4);
                }
                else if (originalToggle.Visible)
                {
                    originalToggle.Location = new Point(pad - Ui.S(2), y);
                    y += linksH + Ui.S(4);
                }
                if (originalBox.Visible)
                {
                    lastOriginalHeight = origH;
                    originalBox.SetBounds(pad, y, innerW - pad * 2, origH);
                    y += origH + Ui.S(6);
                }
            }
            y += bottomPad;
            int h = y + borderPad * 2;

            bool isResizing = resizer != null && resizer.Resizing;
            if (isResizing)
            {
                if (Width != width || Height != h) Size = new Size(width, h);
                inner.Invalidate();
                return;
            }
            if (dragging)
            {
                if (Width != width || Height != h) Size = new Size(width, h);
                inner.Invalidate();
                return;
            }

            bool besideRect = !req.AnchorRect.IsEmpty;
            if (userMoved)
            {
                Rectangle waMoved = IsHandleCreated
                    ? Screen.FromRectangle(Bounds).WorkingArea
                    : Screen.FromPoint(req.FixedLocation.HasValue ? req.FixedLocation.Value : Location).WorkingArea;
                int left = Math.Max(waMoved.Left, Math.Min(Left, waMoved.Right - width));
                int top = Math.Max(waMoved.Top, Math.Min(Top, waMoved.Bottom - h));
                Bounds = new Rectangle(left, top, width, h);
                inner.Invalidate();
                return;
            }
            Rectangle wa = besideRect ? Screen.FromRectangle(req.AnchorRect).WorkingArea : Screen.FromPoint(req.Anchor).WorkingArea;
            if (besideRect)
            {
                Bounds = PlaceBeside(req.AnchorRect, wa, width, h);
                inner.Invalidate();
                return;
            }
            int x = req.Anchor.X + Ui.S(12);
            int yPos = req.Anchor.Y + Ui.S(20);
            if (x + width > wa.Right) x = wa.Right - width;
            if (x < wa.Left) x = wa.Left;
            if (yPos + h > wa.Bottom) yPos = req.Anchor.Y - h - Ui.S(12);
            if (yPos < wa.Top) yPos = wa.Top;
            Bounds = new Rectangle(x, yPos, width, h);
            inner.Invalidate();
        }

        // Below the captured region if it fits, else above, else to its right / left; always on screen.
        private static Rectangle PlaceBeside(Rectangle r, Rectangle wa, int w, int h)
        {
            int gap = Ui.S(8);
            int x = r.Left, y;
            if (r.Bottom + gap + h <= wa.Bottom) y = r.Bottom + gap;
            else if (r.Top - gap - h >= wa.Top) y = r.Top - gap - h;
            else
            {
                y = r.Top;
                x = r.Right + gap + w <= wa.Right ? r.Right + gap : r.Left - gap - w;
            }
            x = Math.Max(wa.Left, Math.Min(x, wa.Right - w));
            y = Math.Max(wa.Top, Math.Min(y, wa.Bottom - h));
            return new Rectangle(x, y, w, h);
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

        // Non-modal mouse-capture drag: avoids DefWindowProc's modal SC_MOVE loop, which locks
        // Form.Height to its pre-drag value and clips streaming translations that grow or finish
        // while the window is being moved.
        private void DragMouseDown(object sender, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left) return;
            if (resizer != null && resizer.Resizing) return;
            Control src = sender as Control;
            if (src == null) return;
            if (resizer != null && resizer.HitTestControl(src, e.Location) != ResizeEdges.None) return;
            if (!pinned) SetPinned(true); // dragging implies keeping the popup
            userMoved = true;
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

        private void CopyClicked(object sender, EventArgs e)
        {
            string text = MarkupRenderer.CleanCopyText(body.Text);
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
            if (parsedWord == null) return;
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
    }
}
