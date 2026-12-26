using System;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace zTrans
{
    // Reads the current selection of the foreground app by simulating Ctrl+C, then puts the
    // previous clipboard contents back. Windows has no universal "get selected text" API, and
    // this approach works in browsers, PDF readers and Office alike.
    internal static class SelectionCapture
    {
        private const int CopyTimeoutMs = 700;

        // Returns the selected text, or null when the app did not copy anything (no selection).
        // Must be awaited on the UI (STA) thread.
        public static Task<string> CaptureAsync()
        {
            return CaptureAsync(true, 0);
        }

        // waitReleaseVk: optional non-modifier key (e.g. 'G' from Ctrl+G) to wait for release
        // before sending Ctrl+C. When restoreClipboard is false, the previous clipboard is only
        // restored if nothing usable was copied (so a caller that is about to overwrite the
        // clipboard does not leave an extra entry in Windows clipboard history).
        public static async Task<string> CaptureAsync(bool restoreClipboard, int waitReleaseVk)
        {
            // Wait until modifiers (and any hotkey trigger key) are physically released so the
            // target app sees a clean Ctrl+C rather than e.g. Ctrl+Shift+C or Ctrl+G+C.
            for (int i = 0; i < 35 && (AnyModifierDown() || (waitReleaseVk != 0 && Native.IsKeyDown(waitReleaseVk))); i++)
                await Task.Delay(20);

            DataObject saved = SnapshotClipboard();
            uint seq = Native.GetClipboardSequenceNumber();
            SendCtrlC();

            bool changed = false;
            for (int waited = 0; waited < CopyTimeoutMs; waited += 20)
            {
                await Task.Delay(20);
                if (Native.GetClipboardSequenceNumber() != seq) { changed = true; break; }
            }
            if (!changed) return null;

            await Task.Delay(40); // let the source app finish writing all formats
            string text = null;
            for (int i = 0; i < 10 && text == null; i++)
            {
                try
                {
                    text = Clipboard.ContainsText() ? Clipboard.GetText() : "";
                }
                catch (ExternalException)
                {
                    // Clipboard temporarily locked by another process; retry below.
                }
                if (text == null) await Task.Delay(30);
            }
            bool hasText = !string.IsNullOrWhiteSpace(text);
            if (restoreClipboard || !hasText) RestoreClipboard(saved);
            return hasText ? text : null;
        }

        private static bool AnyModifierDown()
        {
            return Native.IsKeyDown(Native.VK_CONTROL) || Native.IsKeyDown(Native.VK_SHIFT) || Native.IsKeyDown(Native.VK_MENU);
        }

        private static void SendCtrlC()
        {
            Native.INPUT[] inputs = new Native.INPUT[]
            {
                Key(Native.VK_CONTROL, false),
                Key(Native.VK_C, false),
                Key(Native.VK_C, true),
                Key(Native.VK_CONTROL, true)
            };
            Native.SendInput((uint)inputs.Length, inputs, Marshal.SizeOf(typeof(Native.INPUT)));
        }

        private static Native.INPUT Key(int vk, bool up)
        {
            Native.INPUT input = new Native.INPUT();
            input.type = Native.INPUT_KEYBOARD;
            input.U.ki.wVk = (ushort)vk;
            input.U.ki.dwFlags = up ? Native.KEYEVENTF_KEYUP : 0;
            input.U.ki.dwExtraInfo = Native.SelfInputExtraInfo;
            return input;
        }

        // Copies every clipboard format that can be read. Returns null when the clipboard was empty.
        private static DataObject SnapshotClipboard()
        {
            for (int attempt = 0; attempt < 5; attempt++)
            {
                try
                {
                    IDataObject current = Clipboard.GetDataObject();
                    if (current == null) return null;
                    string[] formats = current.GetFormats(false);
                    if (formats == null || formats.Length == 0) return null;
                    DataObject copy = new DataObject();
                    int copied = 0;
                    foreach (string f in formats)
                    {
                        try
                        {
                            object data = current.GetData(f, false);
                            if (data != null) { copy.SetData(f, false, data); copied++; }
                        }
                        catch (Exception)
                        {
                            // Some private formats cannot be marshalled; skip them.
                        }
                    }
                    return copied > 0 ? copy : null;
                }
                catch (ExternalException)
                {
                    System.Threading.Thread.Sleep(30);
                }
            }
            return null;
        }

        private static void RestoreClipboard(DataObject saved)
        {
            try
            {
                if (saved == null) Clipboard.Clear();
                else Clipboard.SetDataObject(saved, true, 5, 50);
            }
            catch (Exception)
            {
                // Restoring is best effort; never fail the translation because of it.
            }
        }
    }
}
