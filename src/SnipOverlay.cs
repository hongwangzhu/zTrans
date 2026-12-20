using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Windows.Forms;

namespace zTrans
{
    internal sealed class SnipResult
    {
        public Bitmap Image;           // the selected region, in physical pixels
        public Rectangle LogicalRect;  // the same region in this process's (system-DPI) coordinates
    }

    // Screenshot region picker: freezes every monitor, dims it, and lets the user drag a
    // rectangle. The overlay windows run per-monitor DPI aware (only they do; the rest of the
    // app stays system-DPI aware), so captures are pixel-exact on monitors with different
    // scaling. Releasing the mouse completes; Esc, right click or a tiny box cancels.
    internal sealed class SnipSession
    {
        private static SnipSession current;

        private readonly Control invoker;
        private readonly Action<SnipResult> done;
        private readonly List<SnipForm> forms = new List<SnipForm>();
        private readonly bool perMonitor;
        // Monitor rectangles as seen by this (system-DPI aware) process, keyed by HMONITOR.
        private readonly Dictionary<IntPtr, Rectangle> logicalMonitors = new Dictionary<IntPtr, Rectangle>();
        private bool finished;

        public static bool Active { get { return current != null; } }

        private SnipSession(Control invoker, Action<SnipResult> done, bool perMonitor)
        {
            this.invoker = invoker;
            this.done = done;
            this.perMonitor = perMonitor;
        }

        // done(null) on cancel. done runs on the UI thread in system-DPI context.
        public static void Start(Control invoker, string hint, Action<SnipResult> done)
        {
            if (current != null) return;
            // Enumerated before switching DPI context: these are the coordinates popups use.
            List<KeyValuePair<IntPtr, Rectangle>> logical = EnumMonitors();
            IntPtr old = IntPtr.Zero;
            bool perMonitor = false;
            try
            {
                old = Native.SetThreadDpiAwarenessContext(Native.DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);
                perMonitor = old != IntPtr.Zero;
            }
            catch (EntryPointNotFoundException) { } // before Windows 10 1607: system-DPI capture
            SnipSession s = new SnipSession(invoker, done, perMonitor);
            foreach (KeyValuePair<IntPtr, Rectangle> kv in logical) s.logicalMonitors[kv.Key] = kv.Value;
            current = s;
            try
            {
                List<KeyValuePair<IntPtr, Rectangle>> physical = EnumMonitors();
                List<Rectangle> monitors = physical.ConvertAll(kv => kv.Value);
                Log.Write("snip start: perMonitorDpi=" + perMonitor + ", monitors=" + string.Join(" ", monitors.ConvertAll(m => m.ToString()).ToArray()));
                List<Bitmap> captures = new List<Bitmap>();
                foreach (Rectangle m in monitors) captures.Add(Capture(m));
                Native.POINT cursor;
                Native.GetCursorPos(out cursor);
                SnipForm active = null;
                for (int i = 0; i < monitors.Count; i++)
                {
                    SnipForm f = new SnipForm(s, monitors[i], captures[i], hint);
                    f.MonitorHandle = physical[i].Key;
                    s.forms.Add(f);
                    f.Show();
                    Native.SetWindowPos(f.Handle, Native.HWND_TOPMOST, monitors[i].X, monitors[i].Y,
                        monitors[i].Width, monitors[i].Height, Native.SWP_SHOWWINDOW);
                    if (monitors[i].Contains(cursor.X, cursor.Y)) active = f;
                }
                if (active == null && s.forms.Count > 0) active = s.forms[0];
                Log.Write("snip overlay shown: " + s.forms.Count + " window(s)");
                if (active != null) ForceForeground(active);
            }
            catch (Exception)
            {
                s.Finish(null);
                throw;
            }
            finally
            {
                if (perMonitor) Native.SetThreadDpiAwarenessContext(old);
            }
        }

        public static void CancelCurrent()
        {
            if (current != null) current.Finish(null);
        }

        private static void ForceForeground(Form f)
        {
            Log.Write("snip overlay foreground=" + Ui.ForceForeground(f));
        }

        private static List<KeyValuePair<IntPtr, Rectangle>> EnumMonitors()
        {
            List<KeyValuePair<IntPtr, Rectangle>> list = new List<KeyValuePair<IntPtr, Rectangle>>();
            Native.MonitorEnumProc proc = delegate (IntPtr h, IntPtr hdc, ref Native.RECT r, IntPtr data)
            {
                Native.MONITORINFO mi = new Native.MONITORINFO();
                mi.cbSize = System.Runtime.InteropServices.Marshal.SizeOf(typeof(Native.MONITORINFO));
                if (Native.GetMonitorInfo(h, ref mi))
                    list.Add(new KeyValuePair<IntPtr, Rectangle>(h,
                        Rectangle.FromLTRB(mi.rcMonitor.Left, mi.rcMonitor.Top, mi.rcMonitor.Right, mi.rcMonitor.Bottom)));
                return true;
            };
            Native.EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, proc, IntPtr.Zero);
            GC.KeepAlive(proc);
            if (list.Count == 0) list.Add(new KeyValuePair<IntPtr, Rectangle>(IntPtr.Zero, SystemInformation.VirtualScreen));
            return list;
        }

        // Plain GDI BitBlt: Graphics.CopyFromScreen rejects the SRCCOPY | CAPTUREBLT combination,
        // and CAPTUREBLT is needed to include layered windows such as tooltips and menus.
        internal static Bitmap Capture(Rectangle m)
        {
            Bitmap b = new Bitmap(m.Width, m.Height, PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(b))
            {
                IntPtr dest = g.GetHdc();
                IntPtr screen = Native.GetDC(IntPtr.Zero);
                try
                {
                    if (!Native.BitBlt(dest, 0, 0, m.Width, m.Height, screen, m.X, m.Y, Native.SRCCOPY | Native.CAPTUREBLT))
                        throw new InvalidOperationException("BitBlt failed: " + System.Runtime.InteropServices.Marshal.GetLastWin32Error());
                }
                finally
                {
                    Native.ReleaseDC(IntPtr.Zero, screen);
                    g.ReleaseHdc(dest);
                }
            }
            return b;
        }

        internal void Complete(SnipForm form, Rectangle sel)
        {
            if (finished) return;
            SnipResult r = new SnipResult();
            r.Image = form.Shot.Clone(sel, PixelFormat.Format32bppArgb);
            Rectangle phys = new Rectangle(form.Monitor.X + sel.X, form.Monitor.Y + sel.Y, sel.Width, sel.Height);
            r.LogicalRect = ToLogical(phys, form);
            Log.Write("snip selection physical " + phys + " -> logical " + r.LogicalRect);
            Finish(r);
        }

        // Physical (per-monitor) coordinates -> coordinates of the system-DPI aware windows. Within
        // one monitor the mapping is linear, so it follows from that monitor's two rectangles.
        private Rectangle ToLogical(Rectangle phys, SnipForm form)
        {
            if (!perMonitor) return phys;
            Rectangle lm;
            if (!logicalMonitors.TryGetValue(form.MonitorHandle, out lm) || form.Monitor.Width == 0 || form.Monitor.Height == 0)
                return phys;
            double sx = (double)lm.Width / form.Monitor.Width;
            double sy = (double)lm.Height / form.Monitor.Height;
            int left = lm.X + (int)Math.Round((phys.Left - form.Monitor.X) * sx);
            int top = lm.Y + (int)Math.Round((phys.Top - form.Monitor.Y) * sy);
            int right = lm.X + (int)Math.Round((phys.Right - form.Monitor.X) * sx);
            int bottom = lm.Y + (int)Math.Round((phys.Bottom - form.Monitor.Y) * sy);
            return Rectangle.FromLTRB(left, top, Math.Max(left + 1, right), Math.Max(top + 1, bottom));
        }

        internal void Finish(SnipResult result)
        {
            if (finished) return;
            finished = true;
            current = null;
            foreach (SnipForm f in forms)
            {
                Bitmap cap = f.Shot;
                if (!f.IsDisposed) f.Close();
                cap.Dispose();
            }
            forms.Clear();
            // Deliver from the invoker's window procedure, i.e. back in system-DPI context.
            invoker.BeginInvoke(new Action(delegate { done(result); }));
        }
    }

    internal sealed class SnipForm : Form
    {
        private readonly SnipSession session;
        private readonly string hint;
        public Rectangle Monitor { get; private set; }
        public IntPtr MonitorHandle;
        public readonly Bitmap Shot;
        private bool dragging;
        private Point start;
        private Rectangle sel = Rectangle.Empty;
        private Rectangle labelRect = Rectangle.Empty;
        private readonly SolidBrush dim = new SolidBrush(Color.FromArgb(120, 0, 0, 0));

        public SnipForm(SnipSession session, Rectangle monitor, Bitmap capture, string hint)
        {
            this.session = session;
            this.hint = hint;
            Monitor = monitor;
            Shot = capture;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            AutoScaleMode = AutoScaleMode.None;
            Bounds = monitor;
            Cursor = Cursors.Cross;
            KeyPreview = true;
            BackColor = Color.Black;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.Opaque, true);
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= 0x80 | 0x8; // WS_EX_TOOLWINDOW | WS_EX_TOPMOST
                return cp;
            }
        }

        private float DpiScale
        {
            get
            {
                try { if (IsHandleCreated) return Math.Max(1f, Native.GetDpiForWindow(Handle) / 96f); }
                catch (EntryPointNotFoundException) { }
                return Ui.Scale;
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Render(e.Graphics, Shot, e.ClipRectangle, sel, dragging ? null : hint, DpiScale, dim, out labelRect);
        }

        // Shared with the --preview self-check, which renders into a bitmap.
        public static void Render(Graphics g, Bitmap capture, Rectangle clip, Rectangle sel, string hint, float scale,
            Brush dim, out Rectangle labelRect)
        {
            labelRect = Rectangle.Empty;
            g.CompositingMode = CompositingMode.SourceCopy;
            g.InterpolationMode = InterpolationMode.NearestNeighbor;
            g.DrawImage(capture, clip, clip, GraphicsUnit.Pixel);
            g.CompositingMode = CompositingMode.SourceOver;
            using (Region r = new Region(clip))
            {
                if (!sel.IsEmpty) r.Exclude(sel);
                g.FillRegion(dim, r);
            }
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            using (Font f = new Font(Ui.FontFamilyName, 13f * scale, FontStyle.Regular, GraphicsUnit.Pixel))
            {
                if (!sel.IsEmpty)
                {
                    using (Pen p = new Pen(Ui.Accent, Math.Max(1f, 2f * scale)))
                    {
                        p.Alignment = PenAlignment.Outset;
                        g.DrawRectangle(p, sel);
                    }
                    string size = sel.Width + " × " + sel.Height;
                    Size ts = TextRenderer.MeasureText(size, f);
                    int pad = (int)(4 * scale);
                    int ly = sel.Top - ts.Height - pad * 2 - (int)(3 * scale);
                    if (ly < 0) ly = sel.Top + (int)(3 * scale);
                    labelRect = new Rectangle(sel.Left, ly, ts.Width + pad * 2, ts.Height + pad);
                    using (SolidBrush bg = new SolidBrush(Color.FromArgb(220, 17, 24, 39)))
                        g.FillRectangle(bg, labelRect);
                    TextRenderer.DrawText(g, size, f, new Point(labelRect.X + pad, labelRect.Y + pad / 2), Color.White);
                }
                else if (!string.IsNullOrEmpty(hint))
                {
                    Size ts = TextRenderer.MeasureText(hint, f);
                    int padX = (int)(14 * scale), padY = (int)(8 * scale);
                    Rectangle box = new Rectangle((capture.Width - ts.Width) / 2 - padX, (int)(40 * scale), ts.Width + padX * 2, ts.Height + padY * 2);
                    using (SolidBrush bg = new SolidBrush(Color.FromArgb(230, 17, 24, 39)))
                        g.FillRectangle(bg, box);
                    TextRenderer.DrawText(g, hint, f, new Point(box.X + padX, box.Y + padY), Color.White);
                    labelRect = box;
                }
            }
        }

        private void UpdateSelection(Rectangle next)
        {
            int m = (int)(4 * DpiScale);
            Rectangle dirty = Rectangle.Union(Rectangle.Inflate(sel, m, m), Rectangle.Inflate(next, m, m));
            if (!labelRect.IsEmpty) dirty = Rectangle.Union(dirty, Rectangle.Inflate(labelRect, m, m));
            sel = next;
            // The new size label sits just above (or inside) the box; include that strip.
            dirty = Rectangle.Union(dirty, new Rectangle(next.Left - m, next.Top - (int)(40 * DpiScale), (int)(160 * DpiScale), (int)(80 * DpiScale)));
            Invalidate(dirty);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button == MouseButtons.Right)
            {
                session.Finish(null);
                return;
            }
            if (e.Button != MouseButtons.Left) return;
            dragging = true;
            start = e.Location;
            if (!labelRect.IsEmpty) { Invalidate(labelRect); labelRect = Rectangle.Empty; } // hide the hint
            UpdateSelection(Rectangle.Empty);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (!dragging) return;
            int x = Math.Max(0, Math.Min(ClientSize.Width - 1, e.X));
            int y = Math.Max(0, Math.Min(ClientSize.Height - 1, e.Y));
            UpdateSelection(Rectangle.FromLTRB(Math.Min(start.X, x), Math.Min(start.Y, y), Math.Max(start.X, x) + 1, Math.Max(start.Y, y) + 1));
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button != MouseButtons.Left || !dragging) return;
            dragging = false;
            int min = (int)(6 * DpiScale);
            if (sel.Width < min || sel.Height < min) session.Finish(null);
            else session.Complete(this, Rectangle.Intersect(sel, new Rectangle(0, 0, Shot.Width, Shot.Height)));
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode == Keys.Escape) session.Finish(null);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) dim.Dispose();
            base.Dispose(disposing);
        }
    }
}
