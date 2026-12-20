using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace zTrans
{
    // Shared fonts, colours and DPI scaling. The process is system-DPI aware, so pixel sizes
    // are scaled manually by the primary monitor's DPI.
    internal static class Ui
    {
        public static readonly float Scale;
        public const string FontFamilyName = "Microsoft YaHei UI";
        public static readonly Color Accent = Color.FromArgb(37, 99, 235);
        public static readonly Color HeaderBack = Color.FromArgb(243, 244, 246);
        public static readonly Color PinnedHeaderBack = Color.FromArgb(219, 234, 254);
        public static readonly Color Border = Color.FromArgb(203, 213, 225);
        public static readonly Color TextMain = Color.FromArgb(17, 24, 39);
        public static readonly Color TextSub = Color.FromArgb(107, 114, 128);
        public static readonly Color Error = Color.FromArgb(220, 38, 38);
        public static readonly Color Warn = Color.FromArgb(217, 119, 6);

        static Ui()
        {
            using (Graphics g = Graphics.FromHwnd(IntPtr.Zero)) Scale = g.DpiX / 96f;
        }

        public static int S(int px)
        {
            return (int)Math.Round(px * Scale);
        }

        public static int UnS(int px)
        {
            return (int)Math.Round(px / Scale);
        }

        // Applies Win11 DWM rounded corner & border preference to borderless popups.
        // Falls back cleanly to a 1px WinForms padding border on Sharp mode or Windows 10.
        public static void ApplyWindowCorner(Form f, WindowCornerStyle style)
        {
            if (f == null || f.IsDisposed || !f.IsHandleCreated) return;
            int pref = style == WindowCornerStyle.Round ? Native.DWMWCP_ROUND
                     : style == WindowCornerStyle.SmallRound ? Native.DWMWCP_ROUNDSMALL
                     : Native.DWMWCP_DONOTROUND;
            int hr = -1;
            try
            {
                hr = Native.DwmSetWindowAttribute(f.Handle, Native.DWMWA_WINDOW_CORNER_PREFERENCE, ref pref, sizeof(int));
                if (hr == 0)
                {
                    int borderColor = style == WindowCornerStyle.Sharp
                        ? unchecked((int)Native.DWMWA_COLOR_NONE)
                        : ColorTranslator.ToWin32(Border);
                    Native.DwmSetWindowAttribute(f.Handle, Native.DWMWA_BORDER_COLOR, ref borderColor, sizeof(int));
                }
            }
            catch (Exception) { }
            Padding want = (hr == 0 && style != WindowCornerStyle.Sharp) ? new Padding(0) : new Padding(1);
            if (f.Padding != want) f.Padding = want;
        }

        public static string WindowCornerLabel(WindowCornerStyle style)
        {
            switch (style)
            {
                case WindowCornerStyle.SmallRound: return "小圆角";
                case WindowCornerStyle.Round: return "圆角";
                default: return "直角";
            }
        }

        public static Font NewFont(float pt, FontStyle style)
        {
            return new Font(FontFamilyName, pt, style, GraphicsUnit.Point);
        }

        public static Button FlatButton(string text, Font font)
        {
            Button b = new Button();
            b.Text = text;
            b.Font = font;
            b.FlatStyle = FlatStyle.Flat;
            b.FlatAppearance.BorderSize = 0;
            b.FlatAppearance.MouseOverBackColor = Color.FromArgb(229, 231, 235);
            b.FlatAppearance.MouseDownBackColor = Color.FromArgb(209, 213, 219);
            b.BackColor = Color.Transparent;
            b.ForeColor = TextMain;
            b.Cursor = Cursors.Hand;
            b.TabStop = false;
            b.AutoSize = true;
            b.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            b.Padding = new Padding(S(2), 0, S(2), 0);
            b.UseVisualStyleBackColor = false;
            return b;
        }

        // Briefly attaches to the foreground thread's input queue so a window launched from a
        // global hotkey or hook can reliably take keyboard focus.
        public static bool ForceForeground(Form f)
        {
            if (f == null || f.IsDisposed) return false;
            IntPtr fg = Native.GetForegroundWindow();
            uint pid;
            uint fgThread = fg == IntPtr.Zero ? 0 : Native.GetWindowThreadProcessId(fg, out pid);
            uint me = Native.GetCurrentThreadId();
            bool attached = fgThread != 0 && fgThread != me && Native.AttachThreadInput(me, fgThread, true);
            try
            {
                Native.SetForegroundWindow(f.Handle);
                Native.BringWindowToTop(f.Handle);
                f.Activate();
            }
            finally
            {
                if (attached) Native.AttachThreadInput(me, fgThread, false);
            }
            return Native.GetForegroundWindow() == f.Handle;
        }

        // Work around a Windows 11 mixed-DPI bug: when a system-DPI aware process creates a
        // borderless window on a monitor with a different scale factor, CreateWindowEx leaves it
        // unvirtualized (1x scale and shifted position) until the first SetWindowPos with a frame
        // change or resize, making the popup jump and rescale on the first layout update.
        public static void SyncMixedDpiBounds(Form f)
        {
            if (f == null || !f.IsHandleCreated) return;
            Native.SetWindowPos(f.Handle, IntPtr.Zero, f.Left, f.Top, f.Width, f.Height,
                Native.SWP_NOZORDER | Native.SWP_NOACTIVATE | Native.SWP_FRAMECHANGED);
        }

        // Writes plain text to the clipboard with Windows CRLF line endings. Returns false if locked.
        public static bool TrySetClipboardText(string text)
        {
            if (string.IsNullOrEmpty(text)) return false;
            try
            {
                string crlf = text.Replace("\r\n", "\n").Replace("\r", "\n").Replace("\n", "\r\n");
                Clipboard.SetDataObject(crlf, true, 5, 50);
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        // Raised when a popup's language menu asks to open Settings for typing a custom language.
        public static event Action OpenSettingsRequested;

        public static void RequestOpenSettings()
        {
            if (OpenSettingsRequested != null) OpenSettingsRequested();
        }

        public static void SwapLanguages(ref string sourceLang, ref string targetLang)
        {
            string src = Prompts.NormalizeSource(sourceLang);
            string tgt = Prompts.NormalizeTarget(targetLang);
            if (src == Prompts.AutoSource && tgt == Prompts.AutoTarget) return;
            if (src == Prompts.AutoSource)
            {
                sourceLang = tgt;
                targetLang = Prompts.IsSimplifiedChineseName(tgt) ? "英语" : "简体中文";
            }
            else if (tgt == Prompts.AutoTarget)
            {
                sourceLang = Prompts.AutoSource;
                targetLang = src;
            }
            else
            {
                sourceLang = tgt;
                targetLang = src;
            }
        }

        // Populates (or refreshes) a reusable language picker menu for PopupForm and InputForm.
        public static void PopulateLanguageMenu(ContextMenuStrip menu, string currentSource, string currentTarget,
            AppConfig cfg, Action<string, string> onSelect, Action<string, string> onSaveDefault)
        {
            string src = Prompts.NormalizeSource(currentSource);
            string tgt = Prompts.NormalizeTarget(currentTarget);

            menu.Items.Clear();

            ToolStripMenuItem header = new ToolStripMenuItem("翻译目标语言（" + Prompts.PairLabel(src, tgt) + "）");
            header.Enabled = false;
            menu.Items.Add(header);

            bool targetInList = false;
            foreach (string t in Prompts.QuickTargets)
            {
                string target = t;
                ToolStripMenuItem item = new ToolStripMenuItem(target);
                if (target.Equals(tgt, StringComparison.OrdinalIgnoreCase)) { item.Checked = true; targetInList = true; }
                item.Click += delegate { onSelect(src, target); };
                menu.Items.Add(item);
            }
            if (!targetInList)
            {
                string customTgt = tgt;
                ToolStripMenuItem item = new ToolStripMenuItem(customTgt);
                item.Checked = true;
                item.Click += delegate { onSelect(src, customTgt); };
                menu.Items.Add(item);
            }

            menu.Items.Add(new ToolStripSeparator());

            ToolStripMenuItem srcMenu = new ToolStripMenuItem("源语言（" + Prompts.ShortLang(src) + "）");
            bool sourceInList = false;
            foreach (string s in Prompts.QuickSources)
            {
                string source = s;
                ToolStripMenuItem item = new ToolStripMenuItem(source);
                if (source.Equals(src, StringComparison.OrdinalIgnoreCase)) { item.Checked = true; sourceInList = true; }
                item.Click += delegate { onSelect(source, tgt); };
                srcMenu.DropDownItems.Add(item);
            }
            if (!sourceInList)
            {
                string customSrc = src;
                ToolStripMenuItem item = new ToolStripMenuItem(customSrc);
                item.Checked = true;
                item.Click += delegate { onSelect(customSrc, tgt); };
                srcMenu.DropDownItems.Add(item);
            }
            menu.Items.Add(srcMenu);

            if (!(src == Prompts.AutoSource && tgt == Prompts.AutoTarget))
            {
                ToolStripMenuItem swapItem = new ToolStripMenuItem("互换源 / 目标语言");
                swapItem.Click += delegate
                {
                    string ns = src, nt = tgt;
                    SwapLanguages(ref ns, ref nt);
                    onSelect(ns, nt);
                };
                menu.Items.Add(swapItem);
            }

            menu.Items.Add(new ToolStripSeparator());

            if (cfg != null && (!src.Equals(Prompts.NormalizeSource(cfg.SourceLang), StringComparison.OrdinalIgnoreCase) ||
                                !tgt.Equals(Prompts.NormalizeTarget(cfg.TargetLang), StringComparison.OrdinalIgnoreCase)))
            {
                ToolStripMenuItem saveDef = new ToolStripMenuItem("设为全局默认（" + Prompts.PairLabel(src, tgt) + "）");
                saveDef.Click += delegate { if (onSaveDefault != null) onSaveDefault(src, tgt); };
                menu.Items.Add(saveDef);
            }

            ToolStripMenuItem customItem = new ToolStripMenuItem("自定义其他语言（打开设置）…");
            customItem.Click += delegate { RequestOpenSettings(); };
            menu.Items.Add(customItem);
        }

        // Disposes a ContextMenuStrip (and its owned font, if any) after pending WinForms
        // menu/mouse messages have completely drained, preventing ObjectDisposedException
        // inside ToolStripDropDown / ModalMenuFilter.
        public static void DisposeMenuLater(ContextMenuStrip menu, Font ownedFont)
        {
            if (menu == null || menu.IsDisposed)
            {
                if (ownedFont != null) { try { ownedFont.Dispose(); } catch (Exception) { } }
                return;
            }
            try { menu.Close(); } catch (Exception) { }
            Timer t = new Timer();
            t.Interval = 500;
            t.Tick += delegate
            {
                t.Stop();
                t.Dispose();
                if (!menu.IsDisposed)
                {
                    try { menu.Dispose(); } catch (Exception) { }
                }
                if (ownedFont != null)
                {
                    try { ownedFont.Dispose(); } catch (Exception) { }
                }
            };
            t.Start();
        }

        // Tray icon drawn at runtime ("译" on a rounded blue square), so no .ico file is needed.
        public static Icon CreateAppIcon(bool paused)
        {
            int size = Math.Max(16, S(16)) * 2;
            using (Bitmap bmp = new Bitmap(size, size))
            {
                using (Graphics g = Graphics.FromImage(bmp))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                    Color back = paused ? Color.FromArgb(156, 163, 175) : Accent;
                    using (GraphicsPath path = RoundedRect(new Rectangle(0, 0, size - 1, size - 1), size / 4))
                    using (SolidBrush b = new SolidBrush(back))
                        g.FillPath(b, path);
                    using (Font f = new Font(FontFamilyName, size * 0.48f, FontStyle.Bold, GraphicsUnit.Pixel))
                    using (StringFormat sf = new StringFormat())
                    {
                        sf.Alignment = StringAlignment.Center;
                        sf.LineAlignment = StringAlignment.Center;
                        g.DrawString("译", f, Brushes.White, new RectangleF(0, size * 0.04f, size, size), sf);
                    }
                }
                IntPtr h = bmp.GetHicon();
                Icon tmp = Icon.FromHandle(h);
                Icon icon = (Icon)tmp.Clone();
                tmp.Dispose();
                Native.DestroyIcon(h);
                return icon;
            }
        }

        private static GraphicsPath RoundedRect(Rectangle r, int radius)
        {
            GraphicsPath p = new GraphicsPath();
            int d = radius * 2;
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }
    }

    // Small LRU cache for sentence translations (memory only, cleared on exit).
    internal sealed class TranslationCache
    {
        private readonly int capacity;
        private readonly Dictionary<string, LinkedListNode<KeyValuePair<string, string>>> map =
            new Dictionary<string, LinkedListNode<KeyValuePair<string, string>>>();
        private readonly LinkedList<KeyValuePair<string, string>> order = new LinkedList<KeyValuePair<string, string>>();

        public TranslationCache(int capacity)
        {
            this.capacity = capacity;
        }

        public int Count { get { return map.Count; } }

        public bool TryGet(string key, out string value)
        {
            LinkedListNode<KeyValuePair<string, string>> node;
            if (map.TryGetValue(key, out node))
            {
                order.Remove(node);
                order.AddFirst(node);
                value = node.Value.Value;
                return true;
            }
            value = null;
            return false;
        }

        public void Put(string key, string value)
        {
            LinkedListNode<KeyValuePair<string, string>> node;
            if (map.TryGetValue(key, out node))
            {
                order.Remove(node);
                map.Remove(key);
            }
            node = new LinkedListNode<KeyValuePair<string, string>>(new KeyValuePair<string, string>(key, value));
            order.AddFirst(node);
            map[key] = node;
            while (map.Count > capacity)
            {
                LinkedListNode<KeyValuePair<string, string>> last = order.Last;
                order.RemoveLast();
                map.Remove(last.Value.Key);
            }
        }
    }
}
