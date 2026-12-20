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
                if (ctrlHeld) return; // auto-repeat while held
                ctrlHeld = true;
                pressClean = true;
                pressDownTime = time;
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

        public KeyboardHook(uint intervalMs)
        {
            detector = new DoubleTapDetector(intervalMs);
            proc = HookCallback;
        }

        public uint IntervalMs
        {
            get { return detector.IntervalMs; }
            set { detector.IntervalMs = value; }
        }

        public void Install()
        {
            if (hook != IntPtr.Zero) return;
            using (Process p = Process.GetCurrentProcess())
            using (ProcessModule m = p.MainModule)
            {
                hook = Native.SetWindowsHookEx(Native.WH_KEYBOARD_LL, proc, Native.GetModuleHandle(m.ModuleName), 0);
            }
            if (hook == IntPtr.Zero)
                throw new InvalidOperationException("SetWindowsHookEx failed: " + Marshal.GetLastWin32Error());
        }

        private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0)
            {
                try
                {
                    Native.KBDLLHOOKSTRUCT k = (Native.KBDLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(Native.KBDLLHOOKSTRUCT));
                    // Ignore synthetic input, including our own simulated Ctrl+C.
                    if ((k.flags & Native.LLKHF_INJECTED) == 0)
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
