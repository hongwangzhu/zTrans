using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;

namespace zTrans
{
    internal static class Program
    {
        [STAThread]
        private static int Main(string[] args)
        {
            // csc-built exes run with legacy TLS defaults; HTTPS APIs need TLS 1.2.
            ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072;
            ServicePointManager.Expect100Continue = false;

            if (args.Length > 0 && args[0] == "--selftest")
                return SelfTest.Run(args.Length > 1 ? args[1] : null);

            Native.SetProcessDPIAware();
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += delegate (object s, ThreadExceptionEventArgs e)
            {
                Log.Write("UI exception: " + e.Exception);
            };

            if (args.Length > 1 && args[0] == "--preview")
                return SelfTest.Preview(args[1]);

            bool created;
            using (Mutex mutex = new Mutex(true, "Local\\zTrans.SingleInstance", out created))
            {
                if (!created)
                {
                    MessageBox.Show("zTrans 已经在运行（见右下角托盘图标）。", "zTrans",
                        MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return 0;
                }
                Application.Run(new TrayApp());
            }
            return 0;
        }
    }

    internal sealed class TrayApp : ApplicationContext
    {
        private readonly AppConfig cfg;
        private readonly WordBook wordBook;
        private readonly TranslationCache cache = new TranslationCache(50);
        private readonly KeyboardHook hook;
        private readonly GlobalHotKey snipHotKey = new GlobalHotKey("screenshot");
        private readonly GlobalHotKey cleanCopyHotKey = new GlobalHotKey("clean-copy");
        private readonly ToolStripMenuItem snipItem;
        private readonly ToolStripMenuItem inputItem;
        private readonly NotifyIcon tray = new NotifyIcon();
        private readonly Control invoker = new Control();
        private readonly ToolStripMenuItem reviewItem;
        private readonly ToolStripMenuItem pauseItem;
        private readonly System.Windows.Forms.Timer dayTimer = new System.Windows.Forms.Timer();
        private readonly System.Windows.Forms.Timer hookWatchdog = new System.Windows.Forms.Timer();
        private Icon normalIcon;
        private Icon pausedIcon;
        private PopupForm activePopup;
        private InputForm activeInput;
        private SettingsForm settingsForm;
        private ReviewForm reviewForm;
        private bool capturing;
        private DateTime lastCheckedDay = DateTime.Today;

        public TrayApp()
        {
            cfg = AppConfig.Load();
            Prompts.EnsureFiles();
            wordBook = new WordBook(AppConfig.WordBookPath);
            invoker.CreateControl();
            Pronouncer.Init();
            normalIcon = Ui.CreateAppIcon(false);
            pausedIcon = Ui.CreateAppIcon(true);

            ContextMenuStrip menu = new ContextMenuStrip();
            menu.Font = Ui.NewFont(9.5f, FontStyle.Regular);
            reviewItem = new ToolStripMenuItem("复习单词", null, delegate { OpenReview(); });
            menu.Items.Add(reviewItem);
            menu.Items.Add(new ToolStripMenuItem("打开单词本", null, delegate { OpenWordBook(); }));
            menu.Items.Add(new ToolStripSeparator());
            // Wait for the menu to disappear before freezing the screen.
            snipItem = new ToolStripMenuItem("截图翻译", null, delegate { StartSnipAfter(250); });
            menu.Items.Add(snipItem);
            inputItem = new ToolStripMenuItem("输入翻译", null, delegate { OpenManualInput(Cursor.Position, true, ""); });
            menu.Items.Add(inputItem);
            menu.Items.Add(new ToolStripMenuItem("设置…", null, delegate { OpenSettings(); }));
            pauseItem = new ToolStripMenuItem("暂停翻译", null, delegate { SetPaused(!cfg.Paused); });
            menu.Items.Add(pauseItem);
            menu.Items.Add(new ToolStripMenuItem("打开程序文件夹", null, delegate
            {
                Process.Start("explorer.exe", "\"" + AppConfig.AppDir.TrimEnd('\\') + "\"");
            }));
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(new ToolStripMenuItem("退出", null, delegate { Exit(); }));
            menu.Opening += delegate { UpdateReviewItem(); };

            tray.ContextMenuStrip = menu;
            tray.DoubleClick += delegate { OpenSettings(); };
            tray.BalloonTipClicked += delegate { OpenReview(); };
            tray.Visible = true;

            Log.Write("zTrans started (pid=" + Process.GetCurrentProcess().Id + ", paused=" + cfg.Paused + ", doubleTapMs=" + cfg.DoubleTapMs + ")");

            hook = new KeyboardHook((uint)cfg.DoubleTapMs);
            hook.DoubleCtrl += delegate { invoker.BeginInvoke(new Action(OnTrigger)); };
            hook.EscapePressed += delegate { invoker.BeginInvoke(new Action(OnEscape)); };
            try
            {
                hook.Install();
            }
            catch (Exception ex)
            {
                Log.Write("keyboard hook startup failed: " + ex.Message);
                MessageBox.Show("无法注册键盘监听：" + ex.Message, "zTrans", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }

            SystemEvents.PowerModeChanged += OnPowerModeChanged;
            SystemEvents.SessionSwitch += OnSessionSwitch;
            SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;

            PopupForm.Opened += delegate (PopupForm f) { activePopup = f; };
            Ui.OpenSettingsRequested += delegate { invoker.BeginInvoke(new Action(OpenSettings)); };
            snipHotKey.Pressed += delegate { EnsureHookAliveAfterHotKey(); StartSnipAfter(0); };
            cleanCopyHotKey.Pressed += delegate { EnsureHookAliveAfterHotKey(); OnCleanCopy(); };
            string hotKeyWarning = ApplyPausedState(cfg.Paused);

            try { cfg.ApplyAutoStart(Application.ExecutablePath); }
            catch (Exception) { /* registry not writable: autostart simply stays off */ }

            dayTimer.Interval = 10 * 60 * 1000;
            dayTimer.Tick += delegate
            {
                if (DateTime.Today != lastCheckedDay)
                {
                    lastCheckedDay = DateTime.Today;
                    CheckReviewNotice();
                }
            };
            dayTimer.Start();

            hookWatchdog.Interval = 60 * 1000;
            hookWatchdog.Tick += delegate { CheckHookHealth(); };
            hookWatchdog.Start();

            System.Windows.Forms.Timer startup = new System.Windows.Forms.Timer();
            startup.Interval = 3000;
            startup.Tick += delegate
            {
                startup.Dispose();
                if (cfg.GetApiKey().Length == 0)
                {
                    tray.ShowBalloonTip(5000, "zTrans", "请先填写翻译 API Key。", ToolTipIcon.Info);
                    OpenSettings();
                }
                else if (hotKeyWarning != null)
                {
                    WarnHotKeysTaken(hotKeyWarning);
                }
                else
                {
                    CheckReviewNotice();
                }
            };
            startup.Start();
        }

        private async void OnTrigger()
        {
            if (cfg.Paused || capturing || SnipSession.Active)
            {
                Log.Write("double-ctrl skipped (paused=" + cfg.Paused + ", busy=" + capturing + ", snip=" + SnipSession.Active + ")");
                return;
            }
            IntPtr fg = Native.GetForegroundWindow();
            // Do not simulate Ctrl+C on our own input box if the user double-taps Ctrl inside it.
            if (activeInput != null && !activeInput.IsDisposed && fg == activeInput.Handle) return;
            string procName = ProcessNameOf(fg);
            if (cfg.IsBlacklisted(procName))
            {
                Log.Write("double-ctrl skipped (blacklisted: " + procName + ")");
                return;
            }
            string title = Native.GetWindowTitle(fg);
            Point anchor = Cursor.Position;

            string raw;
            capturing = true;
            bool restoreClipboard = cfg.AutoCopy != AutoCopyMode.Source;
            try
            {
                raw = await SelectionCapture.CaptureAsync(restoreClipboard, 0);
            }
            finally
            {
                capturing = false;
            }

            string cleaned = raw == null ? "" : TextUtil.CleanSelection(raw);
            Log.Write("double-ctrl captured " + cleaned.Length + " chars (proc=" + procName + ")");
            if (cleaned.Length == 0)
            {
                if (activePopup != null && !activePopup.IsDisposed && !activePopup.Pinned) activePopup.Close();
                OpenManualInput(anchor, false, title);
                return;
            }

            if (cfg.AutoCopy == AutoCopyMode.Source) Ui.TrySetClipboardText(cleaned);

            PopupRequest req = PopupRequest.ForText(cleaned, cfg, anchor, title);
            if (activePopup != null && !activePopup.IsDisposed && !activePopup.Pinned) activePopup.Close();
            activePopup = PopupForm.ShowTranslation(req, cfg, cache, wordBook);
        }

        private void ScheduleHookReinstall(string reason)
        {
            if (invoker.IsDisposed || !invoker.IsHandleCreated) return;
            try
            {
                invoker.BeginInvoke(new Action(delegate
                {
                    if (!invoker.IsDisposed) hook.Reinstall(reason);
                }));
            }
            catch (Exception) { }
        }

        private void OnPowerModeChanged(object sender, PowerModeChangedEventArgs e)
        {
            if (e.Mode == PowerModes.Resume) ScheduleHookReinstall("power-resume");
        }

        private void OnSessionSwitch(object sender, SessionSwitchEventArgs e)
        {
            if (e.Reason == SessionSwitchReason.SessionUnlock ||
                e.Reason == SessionSwitchReason.ConsoleConnect ||
                e.Reason == SessionSwitchReason.RemoteConnect)
            {
                ScheduleHookReinstall("session-" + e.Reason);
            }
        }

        private void OnDisplaySettingsChanged(object sender, EventArgs e)
        {
            ScheduleHookReinstall("display-change");
        }

        // If a WM_HOTKEY just fired (which requires pressing keys) while WH_KEYBOARD_LL saw
        // no key event recently, Windows has silently removed the hook; reinstall immediately.
        private void EnsureHookAliveAfterHotKey()
        {
            if (!hook.IsInstalled || hook.MsSinceLastKeyEvent > 5000)
                hook.Reinstall("hotkey-detected-silent-unhook");
        }

        private void CheckHookHealth()
        {
            if (!hook.IsInstalled)
            {
                hook.Reinstall("watchdog-missing");
                return;
            }
            if (cfg.Paused) return;
            if (Native.MillisecondsSinceLastInput() < 30000 &&
                hook.MsSinceLastKeyEvent > 180000 &&
                hook.MsSinceInstalled > 180000)
            {
                hook.Reinstall("watchdog-stale");
            }
        }

        private void OpenManualInput(Point anchor, bool centerOnScreen, string windowTitle)
        {
            if (activeInput != null && !activeInput.IsDisposed)
            {
                if (activeInput.Pinned)
                {
                    Ui.ForceForeground(activeInput);
                    activeInput.FocusInput();
                    return;
                }
                activeInput.Close();
            }
            InputForm form = InputForm.ShowInput(cfg, cache, wordBook, anchor, centerOnScreen, windowTitle);
            activeInput = form;
            form.FormClosed += delegate { if (ReferenceEquals(activeInput, form)) activeInput = null; };
        }

        // ---- Global hotkeys, clean copy, screenshot translation ----

        private void UnregisterHotKeys()
        {
            snipHotKey.Unregister();
            cleanCopyHotKey.Unregister();
        }

        // Registers configured global hotkeys (or unregisters them when paused).
        // Returns a human-readable warning string if any hotkey could not be registered, else null.
        private string RegisterHotKeys()
        {
            HotKeySpec snipSpec = HotKeySpec.Parse(cfg.ScreenshotHotkey) ?? HotKeySpec.Parse(AppConfig.DefaultScreenshotHotkey);
            HotKeySpec copySpec = HotKeySpec.Parse(cfg.CleanCopyHotkey) ?? HotKeySpec.Parse(AppConfig.DefaultCleanCopyHotkey);
            snipItem.ShortcutKeyDisplayString = snipSpec.IsEmpty ? "" : snipSpec.ToString();
            if (cfg.Paused)
            {
                UnregisterHotKeys();
                UpdateTrayText();
                return null;
            }
            bool snipOk = snipHotKey.Register(snipSpec);
            Log.Write("hotkey register screenshot '" + snipSpec + "' -> " + (snipOk ? "ok" : "FAILED (taken by another program)"));
            bool copyOk = cleanCopyHotKey.Register(copySpec);
            Log.Write("hotkey register clean-copy '" + copySpec + "' -> " + (copyOk ? "ok" : "FAILED (taken by another program)"));
            UpdateTrayText();

            System.Collections.Generic.List<string> failed = new System.Collections.Generic.List<string>();
            if (!snipOk) failed.Add("截图翻译 " + snipSpec);
            if (!copyOk) failed.Add("去换行复制 " + copySpec);
            return failed.Count == 0 ? null : string.Join("、", failed.ToArray());
        }

        private void WarnHotKeysTaken(string taken)
        {
            tray.ShowBalloonTip(8000, "zTrans", "快捷键 " + taken +
                " 已被其他程序占用。可以在“设置”里更换。", ToolTipIcon.Warning);
        }

        private async void OnCleanCopy()
        {
            if (cfg.Paused || capturing || SnipSession.Active) return;
            HotKeySpec spec = HotKeySpec.Parse(cfg.CleanCopyHotkey);
            int waitVk = spec != null && !spec.IsEmpty ? (int)(spec.Key & Keys.KeyCode) : 0;
            Point anchor = Cursor.Position;

            string raw;
            capturing = true;
            try
            {
                raw = await SelectionCapture.CaptureAsync(false, waitVk);
            }
            finally
            {
                capturing = false;
            }

            string cleaned = raw == null ? "" : TextUtil.CleanSelection(raw);
            if (cleaned.Length == 0)
            {
                PopupForm.ShowNotice("未检测到选中文字", anchor, 1200);
                return;
            }

            if (Ui.TrySetClipboardText(cleaned))
            {
                Log.Write("clean-copy: " + cleaned.Length + " chars");
            }
            else
            {
                Log.Write("clean-copy clipboard failed");
                PopupForm.ShowNotice("复制失败：剪贴板被其他程序占用", anchor, 1800);
            }
        }

        private async void StartSnipAfter(int delayMs)
        {
            Log.Write("snip requested (paused=" + cfg.Paused + ", busy=" + capturing + ", active=" + SnipSession.Active + ")");
            if (cfg.Paused || capturing || SnipSession.Active) return;
            IntPtr fg = Native.GetForegroundWindow();
            string title = Native.GetWindowTitle(fg);
            capturing = true;
            try
            {
                // An unpinned popup or input box would end up in the screenshot.
                if (activePopup != null && !activePopup.IsDisposed && !activePopup.Pinned)
                {
                    activePopup.Close();
                    delayMs = Math.Max(delayMs, 80);
                }
                if (activeInput != null && !activeInput.IsDisposed && !activeInput.Pinned)
                {
                    activeInput.Close();
                    delayMs = Math.Max(delayMs, 80);
                }
                if (delayMs > 0) await Task.Delay(delayMs);
                string mode = cfg.Screenshot == ScreenshotMode.Vision ? "视觉模型" : "Windows OCR";
                SnipSession.Start(invoker, "拖动鼠标框选要翻译的区域    Esc / 右键取消    识别方式：" + mode,
                    delegate (SnipResult r) { capturing = false; OnSnipDone(r, title); });
            }
            catch (Exception ex)
            {
                capturing = false;
                Log.Write("snip start failed: " + ex);
                tray.ShowBalloonTip(5000, "zTrans", "截图失败：" + ex.Message, ToolTipIcon.Error);
            }
        }

        private async void OnSnipDone(SnipResult r, string title)
        {
            Log.Write(r == null ? "snip cancelled" : "snip done: " + r.Image.Width + "x" + r.Image.Height + " logical " + r.LogicalRect);
            if (r == null) return; // cancelled
            Rectangle rect = r.LogicalRect;
            Point anchor = new Point(rect.Left, rect.Bottom);
            PopupRequest req;
            if (cfg.Screenshot == ScreenshotMode.Vision)
            {
                req = new PopupRequest();
                req.Kind = PromptKind.Screenshot;
                req.SourceLang = cfg.SourceLang;
                req.TargetLang = cfg.TargetLang;
                req.MaxChars = cfg.MaxChars;
                req.WindowTitle = title;
                req.Anchor = anchor;
            }
            else
            {
                OcrOutput o;
                try
                {
                    o = await OcrService.RecognizeAsync(r.Image);
                }
                catch (Exception ex)
                {
                    r.Image.Dispose();
                    Log.Write("ocr failed: " + ex);
                    PopupForm.ShowNotice("文字识别失败：" + ex.Message, anchor, 4000);
                    return;
                }
                string cleaned = TextUtil.CleanSelection(o.Text);
                if (cleaned.Length == 0)
                {
                    r.Image.Dispose();
                    PopupForm.ShowNotice("截图里没有识别到文字", anchor, 2000);
                    return;
                }
                Log.Write("ocr: " + cleaned.Length + " chars via " + o.Language);
                if (cfg.AutoCopy == AutoCopyMode.Source) Ui.TrySetClipboardText(cleaned);
                req = PopupRequest.ForText(cleaned, cfg, anchor, title);
                req.OcrText = o.Text;
            }
            req.FromScreenshot = true;
            req.Image = r.Image;
            req.AnchorRect = rect;
            activePopup = PopupForm.ShowTranslation(req, cfg, cache, wordBook);
        }

        private void OnEscape()
        {
            if (SnipSession.Active) SnipSession.CancelCurrent();
            else if (activeInput != null && !activeInput.IsDisposed && activeInput.Visible)
            {
                // When focused or showing a dropdown menu, let the form/menu handle Esc itself.
                if (!activeInput.IsMenuOpen && Native.GetForegroundWindow() != activeInput.Handle) activeInput.Close();
            }
            else if (activePopup != null && !activePopup.IsDisposed && activePopup.IsMenuOpen)
            {
                // Let ContextMenuStrip close itself on Esc without closing the popup underneath.
            }
            else CloseActivePopup();
        }

        private static string ProcessNameOf(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return "";
            uint pid;
            Native.GetWindowThreadProcessId(hwnd, out pid);
            try
            {
                using (Process p = Process.GetProcessById((int)pid)) return p.ProcessName;
            }
            catch (Exception)
            {
                return "";
            }
        }

        private void CloseActivePopup()
        {
            if (activePopup != null && !activePopup.IsDisposed && activePopup.Visible) activePopup.Close();
        }

        private void SetPaused(bool paused)
        {
            if (cfg.Paused != paused)
            {
                cfg.Paused = paused;
                SaveConfigQuietly();
            }
            if (!paused) hook.Reinstall("unpause");
            string warning = ApplyPausedState(paused);
            if (warning != null) WarnHotKeysTaken(warning);
        }

        private string ApplyPausedState(bool paused)
        {
            pauseItem.Checked = paused;
            tray.Icon = paused ? pausedIcon : normalIcon;
            snipItem.Enabled = !paused;
            inputItem.Enabled = !paused;
            return RegisterHotKeys();
        }

        // NotifyIcon.Text is limited to 63 characters.
        private void UpdateTrayText()
        {
            if (cfg.Paused) { tray.Text = "zTrans（已暂停）"; return; }
            HotKeySpec snipSpec = HotKeySpec.Parse(cfg.ScreenshotHotkey);
            HotKeySpec copySpec = HotKeySpec.Parse(cfg.CleanCopyHotkey);
            string text = "zTrans：双击 Ctrl 翻译";
            if (snipSpec != null && !snipSpec.IsEmpty) text += " / " + snipSpec + " 截图";
            if (copySpec != null && !copySpec.IsEmpty) text += " / " + copySpec + " 去换行复制";
            tray.Text = text.Length > 63 ? text.Substring(0, 63) : text;
        }

        private void SaveConfigQuietly()
        {
            try { cfg.Save(); }
            catch (Exception) { }
        }

        private void UpdateReviewItem()
        {
            int n = 0;
            try { n = wordBook.DueCount(DateTime.Today); }
            catch (Exception) { }
            reviewItem.Text = "复习单词（今日 " + n + " 个）";
        }

        // Shown once per day, at the first start of the day or when the date rolls over.
        private void CheckReviewNotice()
        {
            string today = DateTime.Today.ToString("yyyy-MM-dd");
            if (cfg.LastReviewNotice == today) return;
            int n;
            try { n = wordBook.DueCount(DateTime.Today); }
            catch (Exception) { return; }
            if (n == 0) return;
            cfg.LastReviewNotice = today;
            SaveConfigQuietly();
            tray.ShowBalloonTip(8000, "zTrans · 复习提醒", "今天有 " + n + " 个单词待复习，点这里开始。", ToolTipIcon.Info);
        }

        private void OpenSettings()
        {
            if (settingsForm != null && !settingsForm.IsDisposed)
            {
                settingsForm.Activate();
                return;
            }
            settingsForm = new SettingsForm(cfg);
            // Free global hotkeys only while a hotkey box has focus, so current combinations can
            // be re-typed without triggering them; elsewhere they keep working while settings is open.
            settingsForm.HotKeyEditing += delegate { UnregisterHotKeys(); };
            settingsForm.HotKeyEditDone += delegate { RegisterHotKeys(); };
            settingsForm.FormClosed += delegate
            {
                hook.IntervalMs = (uint)cfg.DoubleTapMs;
                hook.Reinstall("settings-closed");
                settingsForm = null;
                string warning = RegisterHotKeys();
                if (warning != null) WarnHotKeysTaken(warning);
            };
            settingsForm.Show();
            settingsForm.Activate();
        }

        private void OpenReview()
        {
            if (reviewForm != null && !reviewForm.IsDisposed)
            {
                reviewForm.Activate();
                return;
            }
            try
            {
                reviewForm = new ReviewForm(wordBook, cfg);
            }
            catch (IOException ex)
            {
                MessageBox.Show("无法读取单词本：" + ex.Message, "zTrans", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            reviewForm.FormClosed += delegate { reviewForm = null; };
            reviewForm.Show();
            reviewForm.Activate();
        }

        private void OpenWordBook()
        {
            try
            {
                if (!File.Exists(wordBook.FilePath))
                    File.WriteAllText(wordBook.FilePath, WordBook.Serialize(new System.Collections.Generic.List<WordEntry>()),
                        new System.Text.UTF8Encoding(true));
                Process.Start(new ProcessStartInfo(wordBook.FilePath) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                MessageBox.Show("无法打开单词本：" + ex.Message, "zTrans", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        private void Exit()
        {
            SnipSession.CancelCurrent();
            SystemEvents.PowerModeChanged -= OnPowerModeChanged;
            SystemEvents.SessionSwitch -= OnSessionSwitch;
            SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
            hookWatchdog.Stop();
            hookWatchdog.Dispose();
            hook.Dispose();
            snipHotKey.Dispose();
            cleanCopyHotKey.Dispose();
            dayTimer.Stop();
            dayTimer.Dispose();
            tray.Visible = false;
            tray.Dispose();
            ExitThread();
        }
    }
}
