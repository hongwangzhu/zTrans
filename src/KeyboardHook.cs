using System;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace zTrans
{
    // Pure state machine for "tap Ctrl twice". Kept separate from the Win32 hook so it can
    // be unit-tested. A tap is a Ctrl press+release with no other key in between and held
    // no longer than the interval; two taps whose key-downs are within the interval trigger.
    internal sealed class DoubleTapDetector
    {
        public uint IntervalMs;
        private bool ctrlHeld;
        private bool pressClean;
        private uint pressDownTime;
        private uint lastCtrlDownEventTime;
        private bool hasFirstTap;
        private uint firstTapDownTime;

        public DoubleTapDetector(uint intervalMs)
        {
            IntervalMs = intervalMs;
        }

        public static bool IsCtrl(uint vk)
        {
            return vk == Native.VK_LCONTROL || vk == Native.VK_RCONTROL || vk == Native.VK_CONTROL;
        }

        public void OnKeyDown(uint vk, uint time)
        {
            if (IsCtrl(vk))
            {
                if (ctrlHeld)
                {
                    // Auto-repeat while held arrives within <= 1000 ms. A longer gap means the
                    // previous key-up was missed (e.g. UAC, lock screen, or remote reconnect).
                    if (unchecked(time - lastCtrlDownEventTime) <= 1000)
                    {
                        lastCtrlDownEventTime = time;
                        return;
                    }
                }
                ctrlHeld = true;
                pressClean = true;
                pressDownTime = time;
                lastCtrlDownEventTime = time;
                return;
            }
            // Any other key (Ctrl+C, typing, ...) cancels the gesture.
            pressClean = false;
            hasFirstTap = false;
        }

        // Returns true when this key-up completes a double tap.
        public bool OnKeyUp(uint vk, uint time)
        {
            if (!IsCtrl(vk)) return false;
            if (!ctrlHeld) return false;
            ctrlHeld = false;
            if (!pressClean || unchecked(time - pressDownTime) > IntervalMs)
            {
                hasFirstTap = false;
                return false;
            }
            if (hasFirstTap && unchecked(pressDownTime - firstTapDownTime) <= IntervalMs)
            {
                hasFirstTap = false;
                return true;
            }
            hasFirstTap = true;
            firstTapDownTime = pressDownTime;
            return false;
        }

        public void Reset()
        {
            ctrlHeld = false;
            pressClean = false;
            hasFirstTap = false;
        }
    }

    // Global low-level keyboard hook. Must be installed on a thread with a message loop
    // (the WinForms UI thread). The callback only updates state and posts events; it never
    // blocks, so typing latency is unaffected.
    internal sealed class KeyboardHook : IDisposable
    {
        public event Action DoubleCtrl;
        public event Action EscapePressed;

        private readonly DoubleTapDetector detector;
        private readonly Native.LowLevelKeyboardProc proc; // keep a reference: the GC must not collect it
        private IntPtr hook = IntPtr.Zero;
        private int installedTick;
        private int lastKeyEventTick;

        public KeyboardHook(uint intervalMs)
        {
            detector = new DoubleTapDetector(intervalMs);
            proc = HookCallback;
            int now = Environment.TickCount;
            installedTick = now;
            lastKeyEventTick = now;
        }

        public uint IntervalMs
        {
            get { return detector.IntervalMs; }
            set { detector.IntervalMs = value; }
        }

        public bool IsInstalled { get { return hook != IntPtr.Zero; } }

        public uint MsSinceLastKeyEvent
        {
            get { return unchecked((uint)(Environment.TickCount - lastKeyEventTick)); }
        }

        public uint MsSinceInstalled
        {
            get { return unchecked((uint)(Environment.TickCount - installedTick)); }
        }

        public void Reset()
        {
            detector.Reset();
        }

        public void Install()
        {
            if (hook != IntPtr.Zero) return;
            InstallInternal("startup");
        }

        // Reinstalls WH_KEYBOARD_LL to recover from Windows silently dropping the hook
        // (e.g. after sleep/resume, lock/unlock, display switch, or LowLevelHooksTimeout).
        public bool Reinstall(string reason)
        {
            Dispose();
            detector.Reset();
            try
            {
                InstallInternal(reason);
                return true;
            }
            catch (Exception ex)
            {
                Log.Write("keyboard hook reinstall failed (" + reason + "): " + ex.Message);
                return false;
            }
        }

        private void InstallInternal(string reason)
        {
            using (Process p = Process.GetCurrentProcess())
            using (ProcessModule m = p.MainModule)
            {
                hook = Native.SetWindowsHookEx(Native.WH_KEYBOARD_LL, proc, Native.GetModuleHandle(m.ModuleName), 0);
            }
            if (hook == IntPtr.Zero)
                throw new InvalidOperationException("SetWindowsHookEx failed: " + Marshal.GetLastWin32Error());
            int now = Environment.TickCount;
            installedTick = now;
            lastKeyEventTick = now;
            Log.Write("keyboard hook installed (" + reason + ")");
        }

        private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0)
            {
                try
                {
                    Native.KBDLLHOOKSTRUCT k = (Native.KBDLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(Native.KBDLLHOOKSTRUCT));
                    lastKeyEventTick = Environment.TickCount;
                    // Ignore only our own simulated input (Ctrl+C / modifier mask) so remote
                    // desktop tools (e.g. UU Remote / RDP) and key remappers still work.
                    if (k.dwExtraInfo != Native.SelfInputExtraInfo)
                    {
                        int msg = wParam.ToInt32();
                        if (msg == Native.WM_KEYDOWN || msg == Native.WM_SYSKEYDOWN)
                        {
                            detector.OnKeyDown(k.vkCode, k.time);
                            if (k.vkCode == Native.VK_ESCAPE && EscapePressed != null) EscapePressed();
                        }
                        else if (msg == Native.WM_KEYUP || msg == Native.WM_SYSKEYUP)
                        {
                            if (detector.OnKeyUp(k.vkCode, k.time) && DoubleCtrl != null) DoubleCtrl();
                        }
                    }
                }
                catch (Exception)
                {
                    // Never let an exception escape into the hook chain.
                }
            }
            return Native.CallNextHookEx(hook, nCode, wParam, lParam);
        }

        public void Dispose()
        {
            if (hook != IntPtr.Zero)
            {
                Native.UnhookWindowsHookEx(hook);
                hook = IntPtr.Zero;
            }
        }
    }
}
