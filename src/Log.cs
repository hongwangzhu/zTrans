using System;
using System.IO;
using System.Text;

namespace zTrans
{
    // Tiny diagnostic log in %TEMP%\zTrans\zTrans.log (events only, never translated text or keys).
    // Restarted when it grows beyond 256 KB.
    internal static class Log
    {
        private static readonly object Gate = new object();

        public static string FilePath
        {
            get { return Path.Combine(Path.GetTempPath(), "zTrans", "zTrans.log"); }
        }

        public static void Write(string message)
        {
            try
            {
                lock (Gate)
                {
                    string path = FilePath;
                    Directory.CreateDirectory(Path.GetDirectoryName(path));
                    FileInfo fi = new FileInfo(path);
                    if (fi.Exists && fi.Length > 256 * 1024) fi.Delete();
                    File.AppendAllText(path, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff") + "  " + message + "\r\n", Encoding.UTF8);
                }
            }
            catch (Exception) { } // logging must never break the app
        }
    }
}
