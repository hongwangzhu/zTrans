using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace zTrans
{
    [Flags]
    internal enum ResizeEdges
    {
        None = 0,
        Left = 1,
        Right = 2,
        Top = 4,
        Bottom = 8
    }

    internal sealed class WindowShapePreset
    {
        public readonly string Name;
        public readonly int Width;
        public readonly int Height; // 0 = auto-fit height

        public WindowShapePreset(string name, int width, int height)
        {
            Name = name;
            Width = width;
            Height = height;
        }

        public string DisplayText
        {
            get
            {
                return Name + "（" + Width + " × " + (Height > 0 ? Height.ToString() : "自适应") + "）";
            }
        }
    }

    // Shared 8-direction non-modal edge/corner resizing, resize grip painting, and shape preset
    // menu for borderless popups (PopupForm and InputForm).
    internal static class WindowSizer
    {
        public static readonly WindowShapePreset[] Presets = new WindowShapePreset[]
        {
            new WindowShapePreset("默认", 440, 0),
            new WindowShapePreset("紧凑小窗", 360, 0),
            new WindowShapePreset("宽屏阅读", 640, 0),
            new WindowShapePreset("扁宽横条", 680, 280),
            new WindowShapePreset("大号阅读", 620, 520),
            new WindowShapePreset("侧边竖条", 360, 580),
        };

        public static ResizeEdges HitTestEdges(Size formSize, Point clientPt, int edgePx, int cornerPx)
        {
            if (formSize.Width <= 0 || formSize.Height <= 0) return ResizeEdges.None;
            if (clientPt.X < 0 || clientPt.Y < 0 || clientPt.X > formSize.Width || clientPt.Y > formSize.Height)
                return ResizeEdges.None;

            int brCorner = cornerPx + Math.Max(2, edgePx / 2);
            bool inBottomRight = clientPt.X >= formSize.Width - brCorner && clientPt.Y >= formSize.Height - brCorner;
            if (inBottomRight) return ResizeEdges.Right | ResizeEdges.Bottom;

            bool nearLeft = clientPt.X < edgePx;
            bool nearRight = clientPt.X >= formSize.Width - edgePx;
            bool nearTop = clientPt.Y < edgePx;
            bool nearBottom = clientPt.Y >= formSize.Height - edgePx;

            bool cornerLeft = clientPt.X < cornerPx;
            bool cornerRight = clientPt.X >= formSize.Width - cornerPx;
            bool cornerTop = clientPt.Y < cornerPx;
            bool cornerBottom = clientPt.Y >= formSize.Height - cornerPx;

            ResizeEdges edges = ResizeEdges.None;
            if (nearLeft || (cornerLeft && (nearTop || nearBottom))) edges |= ResizeEdges.Left;
            if (nearRight || (cornerRight && (nearTop || nearBottom))) edges |= ResizeEdges.Right;
            if (nearTop || (cornerTop && (nearLeft || nearRight))) edges |= ResizeEdges.Top;
            if (nearBottom || (cornerBottom && (nearLeft || nearRight))) edges |= ResizeEdges.Bottom;
            return edges;
        }

        public static Cursor CursorForEdges(ResizeEdges edges)
        {
            bool l = (edges & ResizeEdges.Left) != 0;
            bool r = (edges & ResizeEdges.Right) != 0;
            bool t = (edges & ResizeEdges.Top) != 0;
            bool b = (edges & ResizeEdges.Bottom) != 0;
            if ((l && t) || (r && b)) return Cursors.SizeNWSE;
            if ((r && t) || (l && b)) return Cursors.SizeNESW;
            if (l || r) return Cursors.SizeWE;
            if (t || b) return Cursors.SizeNS;
            return null;
        }

        public static Rectangle ComputeResizedBounds(Rectangle startBounds, ResizeEdges edges,
            int dx, int dy, Size minSize, Size maxSize, Rectangle workArea)
        {
            int left = startBounds.Left;
            int top = startBounds.Top;
            int right = startBounds.Right;
            int bottom = startBounds.Bottom;

            int minW = Math.Max(100, minSize.Width);
            int minH = Math.Max(80, minSize.Height);
            int maxW = Math.Max(minW, Math.Min(maxSize.Width, workArea.Width));
            int maxH = Math.Max(minH, Math.Min(maxSize.Height, workArea.Height));

            if ((edges & ResizeEdges.Right) != 0)
            {
                int target = startBounds.Right + dx;
                int lo = left + minW;
                int hi = Math.Min(left + maxW, workArea.Right);
                if (hi < lo) hi = lo;
                right = Math.Max(lo, Math.Min(hi, target));
            }
            if ((edges & ResizeEdges.Left) != 0)
            {
                int target = startBounds.Left + dx;
                int hi = right - minW;
                int lo = Math.Max(right - maxW, workArea.Left);
                if (lo > hi) lo = hi;
                left = Math.Max(lo, Math.Min(hi, target));
            }
            if ((edges & ResizeEdges.Bottom) != 0)
            {
                int target = startBounds.Bottom + dy;
                int lo = top + minH;
                int hi = Math.Min(top + maxH, workArea.Bottom);
                if (hi < lo) hi = lo;
                bottom = Math.Max(lo, Math.Min(hi, target));
            }
            if ((edges & ResizeEdges.Top) != 0)
            {
                int target = startBounds.Top + dy;
                int hi = bottom - minH;
                int lo = Math.Max(bottom - maxH, workArea.Top);
                if (lo > hi) lo = hi;
                top = Math.Max(lo, Math.Min(hi, target));
            }

            return Rectangle.FromLTRB(left, top, right, bottom);
        }

        // Paints a subtle 3-line diagonal resize grip in the bottom-right corner of a surface.
        public static void PaintResizeGrip(Graphics g, Control surface)
        {
            if (g == null || surface == null) return;
            int w = surface.ClientSize.Width;
            int h = surface.ClientSize.Height;
            if (w < Ui.S(24) || h < Ui.S(20)) return;
            int inset = Ui.S(3);
            using (Pen pen = new Pen(Color.FromArgb(176, 188, 204), 1f))
            {
                int[] spans = new int[] { Ui.S(4), Ui.S(7), Ui.S(10) };
                for (int i = 0; i < spans.Length; i++)
                {
                    int s = spans[i];
                    g.DrawLine(pen, w - inset - s, h - inset, w - inset, h - inset - s);
                }
            }
        }

        public static string FormatSizeText(int logicalW, int logicalCustomH)
        {
            return logicalW + " × " + (logicalCustomH > 0 ? logicalCustomH.ToString() : "自适应");
        }

        public static void PopulateShapeMenu(ContextMenuStrip menu, int currentLogicalW, int currentLogicalCustomH,
            AppConfig cfg, Action<int, int> onSelectShape, Action<WindowCornerStyle> onSelectCorner,
            Action<bool> onToggleRemember)
        {
            menu.Items.Clear();

            ToolStripMenuItem header = new ToolStripMenuItem("窗口大小与形状（当前 " +
                FormatSizeText(currentLogicalW, currentLogicalCustomH) + "）");
            header.Enabled = false;
            menu.Items.Add(header);

            foreach (WindowShapePreset preset in Presets)
            {
                WindowShapePreset p = preset;
                ToolStripMenuItem item = new ToolStripMenuItem(p.DisplayText);
                bool widthMatch = Math.Abs(currentLogicalW - p.Width) <= 6;
                bool heightMatch = (p.Height == 0 && currentLogicalCustomH <= 0) ||
                    (p.Height > 0 && currentLogicalCustomH > 0 && Math.Abs(currentLogicalCustomH - p.Height) <= 6);
                if (widthMatch && heightMatch) item.Checked = true;
                item.Click += delegate { if (onSelectShape != null) onSelectShape(p.Width, p.Height); };
                menu.Items.Add(item);
            }

            if (currentLogicalCustomH > 0)
            {
                menu.Items.Add(new ToolStripSeparator());
                int keepW = currentLogicalW;
                ToolStripMenuItem autoH = new ToolStripMenuItem("高度随内容自适应（保持宽 " + keepW + "）");
                autoH.Click += delegate { if (onSelectShape != null) onSelectShape(keepW, 0); };
                menu.Items.Add(autoH);
            }

            menu.Items.Add(new ToolStripSeparator());

            WindowCornerStyle curCorner = cfg != null ? cfg.WindowCorner : WindowCornerStyle.Sharp;
            ToolStripMenuItem cornerMenu = new ToolStripMenuItem("窗口边角（" + Ui.WindowCornerLabel(curCorner) + "）");
            WindowCornerStyle[] styles = new WindowCornerStyle[]
            {
                WindowCornerStyle.Sharp,
                WindowCornerStyle.SmallRound,
                WindowCornerStyle.Round
            };
            string[] labels = new string[] { "直角", "小圆角（Win11）", "圆角（Win11）" };
            for (int i = 0; i < styles.Length; i++)
            {
                WindowCornerStyle st = styles[i];
                ToolStripMenuItem ci = new ToolStripMenuItem(labels[i]);
                ci.Checked = curCorner == st;
                ci.Click += delegate { if (onSelectCorner != null) onSelectCorner(st); };
                cornerMenu.DropDownItems.Add(ci);
            }
            menu.Items.Add(cornerMenu);

            if (cfg != null)
            {
                ToolStripMenuItem remember = new ToolStripMenuItem("记住拖拽后的大小与形状");
                remember.Checked = cfg.RememberWindowSize;
                remember.Click += delegate { if (onToggleRemember != null) onToggleRemember(!cfg.RememberWindowSize); };
                menu.Items.Add(remember);
            }

            menu.Items.Add(new ToolStripSeparator());
            ToolStripMenuItem tip = new ToolStripMenuItem("提示：拖拽四边/四角自由调节，双击下边缘恢复自动高度");
            tip.Enabled = false;
            menu.Items.Add(tip);
        }
    }

    // Attaches non-modal 8-direction resize handling to a borderless Form and its container surfaces.
    // Call AttachSurface BEFORE attaching drag handlers so edge clicks take priority over window drag.
    internal sealed class BorderlessResizer
    {
        private readonly Form form;
        private readonly Func<Size> getMinSize;
        private readonly Func<Size> getMaxSize;
        private readonly Func<bool> isBusyDragging;
        private readonly Action onResizeStart;
        private readonly Action<Rectangle, ResizeEdges> onResizeStep;
        private readonly Action<ResizeEdges> onResizeEnd;
        private readonly Action onResetAutoHeight;
        private readonly Dictionary<Control, Cursor> defaultCursors = new Dictionary<Control, Cursor>();

        private bool resizing;
        private ResizeEdges activeEdges;
        private Point startCursor;
        private Rectangle startBounds;
        private Rectangle startWorkArea;
        private Control captureControl;

        public bool Resizing { get { return resizing; } }

        public BorderlessResizer(Form form, Func<Size> getMinSize, Func<Size> getMaxSize,
            Func<bool> isBusyDragging, Action onResizeStart,
            Action<Rectangle, ResizeEdges> onResizeStep, Action<ResizeEdges> onResizeEnd,
            Action onResetAutoHeight)
        {
            this.form = form;
            this.getMinSize = getMinSize;
            this.getMaxSize = getMaxSize;
            this.isBusyDragging = isBusyDragging;
            this.onResizeStart = onResizeStart;
            this.onResizeStep = onResizeStep;
            this.onResizeEnd = onResizeEnd;
            this.onResetAutoHeight = onResetAutoHeight;
        }

        public void AttachSurface(Control surface, Cursor defaultCursor)
        {
            if (surface == null) return;
            defaultCursors[surface] = defaultCursor;
            surface.MouseMove += OnMouseMove;
            surface.MouseDown += OnMouseDown;
            surface.MouseUp += OnMouseUp;
            surface.MouseLeave += OnMouseLeave;
            surface.MouseDoubleClick += OnMouseDoubleClick;
            surface.MouseCaptureChanged += delegate { EndResize(false); };
        }

        public ResizeEdges HitTestControl(Control surface, Point controlPt)
        {
            if (form.IsDisposed || !form.IsHandleCreated || surface == null || surface.IsDisposed)
                return ResizeEdges.None;
            Point formPt = surface == form ? controlPt : form.PointToClient(surface.PointToScreen(controlPt));
            return WindowSizer.HitTestEdges(form.ClientSize, formPt, Ui.S(6), Ui.S(12));
        }

        private void OnMouseDown(object sender, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left) return;
            Control src = sender as Control;
            if (src == null) return;
            ResizeEdges edges = HitTestControl(src, e.Location);
            if (edges == ResizeEdges.None) return;

            resizing = true;
            activeEdges = edges;
            startCursor = Cursor.Position;
            startBounds = form.Bounds;
            startWorkArea = Screen.FromRectangle(startBounds).WorkingArea;
            captureControl = src;
            Cursor cur = WindowSizer.CursorForEdges(edges);
            if (cur != null) src.Cursor = cur;
            if (onResizeStart != null) onResizeStart();
            src.Capture = true;
        }

        private void OnMouseMove(object sender, MouseEventArgs e)
        {
            Control src = sender as Control;
            if (src == null) return;
            if (resizing)
            {
                Point cur = Cursor.Position;
                Rectangle next = WindowSizer.ComputeResizedBounds(
                    startBounds, activeEdges,
                    cur.X - startCursor.X, cur.Y - startCursor.Y,
                    getMinSize(), getMaxSize(), startWorkArea);
                if (onResizeStep != null) onResizeStep(next, activeEdges);
                return;
            }
            if (isBusyDragging != null && isBusyDragging()) return;
            ResizeEdges edges = HitTestControl(src, e.Location);
            Cursor want = WindowSizer.CursorForEdges(edges);
            if (want == null)
            {
                Cursor def;
                if (defaultCursors.TryGetValue(src, out def)) want = def;
                else want = Cursors.Default;
            }
            if (src.Cursor != want) src.Cursor = want;
        }

        private void OnMouseUp(object sender, MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left && resizing) EndResize(true);
        }

        private void OnMouseLeave(object sender, EventArgs e)
        {
            if (resizing) return;
            Control src = sender as Control;
            if (src == null || src.IsDisposed) return;
            Cursor def;
            if (defaultCursors.TryGetValue(src, out def) && src.Cursor != def) src.Cursor = def;
        }

        private void OnMouseDoubleClick(object sender, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left) return;
            Control src = sender as Control;
            if (src == null) return;
            ResizeEdges edges = HitTestControl(src, e.Location);
            if ((edges & (ResizeEdges.Top | ResizeEdges.Bottom)) != 0 && onResetAutoHeight != null)
            {
                onResetAutoHeight();
            }
        }

        public void Cancel()
        {
            EndResize(false);
        }

        private void EndResize(bool notify)
        {
            if (!resizing) return;
            ResizeEdges finishedEdges = activeEdges;
            resizing = false;
            activeEdges = ResizeEdges.None;
            Control src = captureControl;
            captureControl = null;
            if (src != null && !src.IsDisposed)
            {
                if (src.Capture) src.Capture = false;
                Cursor def;
                if (defaultCursors.TryGetValue(src, out def)) src.Cursor = def;
            }
            if (notify && !form.IsDisposed && onResizeEnd != null)
                onResizeEnd(finishedEdges);
        }
    }
}
