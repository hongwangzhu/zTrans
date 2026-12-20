using System;
using System.Collections.Generic;
using System.Windows.Forms;

namespace zTrans
{
    // A key combination such as "Alt+Q". Empty means "no hotkey".
    internal sealed class HotKeySpec
    {
        public uint Modifiers;   // Native.MOD_* flags
        public Keys Key = Keys.None;

        public bool IsEmpty { get { return Key == Keys.None; } }

        // Accepts "Alt+Q", "ctrl + shift + F1", "Win+Alt+S" ... Returns null when invalid.
        // An empty string parses to an empty spec (hotkey disabled).
        public static HotKeySpec Parse(string text)
        {
            HotKeySpec s = new HotKeySpec();
            if (string.IsNullOrWhiteSpace(text)) return s;
            string[] parts = text.Split('+');
            for (int i = 0; i < parts.Length; i++)
            {
                string p = parts[i].Trim();
                if (p.Length == 0) return null;
                string low = p.ToLowerInvariant();
                bool last = i == parts.Length - 1;
                if (!last)
                {
                    if (low == "ctrl" || low == "control") s.Modifiers |= Native.MOD_CONTROL;
                    else if (low == "alt") s.Modifiers |= Native.MOD_ALT;
                    else if (low == "shift") s.Modifiers |= Native.MOD_SHIFT;
                    else if (low == "win") s.Modifiers |= Native.MOD_WIN;
                    else return null;
                    continue;
                }
                Keys k = ParseKey(p);
                if (k == Keys.None) return null;
                s.Key = k;
            }
            return s.IsValid() ? s : null;
        }

        private static Keys ParseKey(string p)
        {
            if (p.Length == 1)
            {
                char c = char.ToUpperInvariant(p[0]);
                if (c >= 'A' && c <= 'Z') return (Keys)c;
                if (c >= '0' && c <= '9') return (Keys)c; // Keys.D0..D9 share the ASCII codes
                return Keys.None;
            }
            Keys k;
            // Reject modifier flags ("Shift", "Alt" parse to Keys.Shift / Keys.Alt) and modifier keys.
            if (Enum.TryParse(p, true, out k) && (k & ~Keys.KeyCode) == 0 && !IsModifierKey(k) && Enum.IsDefined(typeof(Keys), k)) return k;
            return Keys.None;
        }

        public static bool IsModifierKey(Keys k)
        {
            k &= Keys.KeyCode;
            return k == Keys.ControlKey || k == Keys.LControlKey || k == Keys.RControlKey ||
                   k == Keys.ShiftKey || k == Keys.LShiftKey || k == Keys.RShiftKey ||
                   k == Keys.Menu || k == Keys.LMenu || k == Keys.RMenu ||
                   k == Keys.LWin || k == Keys.RWin;
        }

        private static bool IsFunctionKey(Keys k)
        {
            return k >= Keys.F1 && k <= Keys.F24;
        }

        // Basic clipboard/edit shortcuts would break system-wide copy/paste (and zTrans's own
        // simulated Ctrl+C) if grabbed with RegisterHotKey.
        public bool IsReserved()
        {
            return Modifiers == Native.MOD_CONTROL &&
                   (Key == Keys.C || Key == Keys.V || Key == Keys.X || Key == Keys.Z || Key == Keys.A);
        }

        // A bare letter would swallow normal typing, so a modifier is required except for F-keys.
        public bool IsValid()
        {
            if (IsEmpty) return true;
            if (IsModifierKey(Key) || IsReserved()) return false;
            return Modifiers != 0 || IsFunctionKey(Key);
        }

        public override string ToString()
        {
            if (IsEmpty) return "";
            List<string> parts = new List<string>();
            if ((Modifiers & Native.MOD_CONTROL) != 0) parts.Add("Ctrl");
            if ((Modifiers & Native.MOD_ALT) != 0) parts.Add("Alt");
            if ((Modifiers & Native.MOD_SHIFT) != 0) parts.Add("Shift");
            if ((Modifiers & Native.MOD_WIN) != 0) parts.Add("Win");
            parts.Add(KeyName(Key));
            return string.Join("+", parts.ToArray());
        }

        private static string KeyName(Keys k)
        {
            if (k >= Keys.D0 && k <= Keys.D9) return ((char)('0' + (k - Keys.D0))).ToString();
            if (k >= Keys.A && k <= Keys.Z) return ((char)k).ToString();
            return k.ToString();
        }
    }

    // System-wide hotkey via RegisterHotKey. Lives on the UI thread; Pressed fires there.
    internal sealed class GlobalHotKey : NativeWindow, IDisposable
    {
        private const int Id = 1;
        private readonly string name;
        private bool registered;

        public event Action Pressed;

        public GlobalHotKey(string name)
        {
            this.name = name ?? "hotkey";
            CreateHandle(new CreateParams());
        }

        // Returns false when another program already owns the combination.
        public bool Register(HotKeySpec spec)
        {
            Unregister();
            if (spec == null || spec.IsEmpty) return true;
            registered = Native.RegisterHotKey(Handle, Id, spec.Modifiers | Native.MOD_NOREPEAT, (uint)spec.Key);
            return registered;
        }

        public void Unregister()
        {
            if (!registered) return;
            Native.UnregisterHotKey(Handle, Id);
            registered = false;
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == Native.WM_HOTKEY && m.WParam.ToInt32() == Id)
            {
                Log.Write("WM_HOTKEY received (" + name + ")");
                Native.MaskModifierRelease();
                if (Pressed != null) Pressed();
                return;
            }
            base.WndProc(ref m);
        }

        public void Dispose()
        {
            Unregister();
            DestroyHandle();
        }
    }

    // Settings text box that records a key combination instead of accepting text.
    internal sealed class HotKeyBox : TextBox
    {
        private HotKeySpec spec = new HotKeySpec();

        public HotKeyBox()
        {
            ReadOnly = true;
            BackColor = System.Drawing.SystemColors.Window;
            ShortcutsEnabled = false;
        }

        public HotKeySpec Spec
        {
            get { return spec; }
            set { spec = value ?? new HotKeySpec(); Text = spec.IsEmpty ? "（不使用快捷键）" : spec.ToString(); }
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            Keys key = keyData & Keys.KeyCode;
            Keys mods = keyData & Keys.Modifiers;
            bool win = Native.IsKeyDown(Native.VK_LWIN) || Native.IsKeyDown(Native.VK_RWIN);
            bool anyMod = mods != Keys.None || win;
            // Let plain Tab / Esc / Enter keep their dialog meaning.
            if (!anyMod && (key == Keys.Tab || key == Keys.Escape || key == Keys.Enter)) return base.ProcessCmdKey(ref msg, keyData);
            if (!anyMod && (key == Keys.Back || key == Keys.Delete))
            {
                Spec = new HotKeySpec();
                return true;
            }
            HotKeySpec s = new HotKeySpec();
            if ((mods & Keys.Control) != 0) s.Modifiers |= Native.MOD_CONTROL;
            if ((mods & Keys.Alt) != 0) s.Modifiers |= Native.MOD_ALT;
            if ((mods & Keys.Shift) != 0) s.Modifiers |= Native.MOD_SHIFT;
            if (win) s.Modifiers |= Native.MOD_WIN;
            if (HotKeySpec.IsModifierKey(key))
            {
                // Only modifiers so far: show the partial combination.
                s.Key = Keys.None;
                string partial = new HotKeySpec { Modifiers = s.Modifiers, Key = Keys.A }.ToString();
                Text = partial.Substring(0, partial.Length - 1) + "…";
                return true;
            }
            s.Key = key;
            if (s.IsReserved()) Text = "不能使用系统基础键（Ctrl+C/V/X/Z/A）";
            else if (s.IsValid()) Spec = s;
            else Text = "需要配合 Ctrl / Alt / Shift / Win 使用";
            return true;
        }

        protected override void OnLeave(EventArgs e)
        {
            base.OnLeave(e);
            Spec = spec; // drop any partial text
        }
    }
}
