using System;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Speech.Synthesis;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace zTrans
{
    internal enum Accent { UK = 1, US = 2 }

    // Plays English pronunciation. Words and short phrases use Youdao dictionary audio (real
    // UK/US pronunciation); sentences, or words Youdao does not have, use Baidu Translate's
    // speech (UK/US). Downloads are cached in %TEMP%\zTrans\audio. When offline,
    // falls back to the Windows built-in English voice (System.Speech), which has no UK/US
    // distinction.
    internal static class Pronouncer
    {
        private const string Alias = "qt_audio";
        private const string DictUrl = "https://dict.youdao.com/dictvoice?audio={0}&type={1}";
        private const string SentenceUrl = "https://fanyi.baidu.com/gettts?lan={1}&text={0}&spd=4&source=web";
        private const int MaxTextLength = 300;

        [DllImport("winmm.dll", CharSet = CharSet.Unicode)]
        private static extern int mciSendString(string command, StringBuilder returnValue, int returnLength, IntPtr hwndCallback);

        private static Control invoker;
        private static SpeechSynthesizer synth;
        private static int generation; // only the most recent request is played

        public static string CacheDir
        {
            get { return Path.Combine(Path.GetTempPath(), "zTrans", "audio"); }
        }

        // Call once on the UI thread. Also removes cached audio older than 30 days.
        public static void Init()
        {
            invoker = new Control();
            invoker.CreateControl();
            ThreadPool.QueueUserWorkItem(delegate
            {
                try
                {
                    // Audio cache of the tool's former name.
                    string legacy = Path.Combine(Path.GetTempPath(), "QuickTranslate");
                    if (Directory.Exists(legacy)) Directory.Delete(legacy, true);
                }
                catch (Exception) { }
                try
                {
                    if (!Directory.Exists(CacheDir)) return;
                    foreach (string f in Directory.GetFiles(CacheDir, "*.mp3"))
                        if (File.GetLastWriteTime(f) < DateTime.Now.AddDays(-30)) File.Delete(f);
                }
                catch (Exception) { }
            });
        }

        // Must be called on the UI thread. onError (UI thread) receives a message only when
        // neither online audio nor the offline voice could play.
        public static void Speak(string text, Accent accent, AppConfig cfg, Action<string> onError)
        {
            text = (text ?? "").Trim();
            if (text.Length == 0 || invoker == null) return;
            if (text.Length > MaxTextLength) text = text.Substring(0, MaxTextLength);
            int gen = Interlocked.Increment(ref generation);
            StopAll();
            string captured = text;
            ThreadPool.QueueUserWorkItem(delegate
            {
                string path = null;
                try { path = Download(captured, accent, cfg); }
                catch (Exception) { path = null; }
                try
                {
                    invoker.BeginInvoke(new Action(delegate
                    {
                        if (gen != generation) return;
                        if (path == null || !PlayFile(path))
                        {
                            string err = SpeakOffline(captured);
                            if (err != null && onError != null) onError(err);
                        }
                    }));
                }
                catch (InvalidOperationException) { }
            });
        }

        // Returns the cached mp3 path, downloading it first if needed. Throws when every source fails.
        public static string Download(string text, Accent accent, AppConfig cfg)
        {
            Directory.CreateDirectory(CacheDir);
            string path = Path.Combine(CacheDir, (accent == Accent.UK ? "uk_" : "us_") + Hash(text) + ".mp3");
            if (File.Exists(path) && new FileInfo(path).Length > 0) return path;

            string q = Uri.EscapeDataString(text);
            string dict = string.Format(DictUrl, q, (int)accent);
            string sentence = string.Format(SentenceUrl, q, accent == Accent.UK ? "uk" : "en");
            // The dictionary only knows words and set phrases; it returns HTTP 500 for sentences.
            bool isWord = text.Split(new char[] { ' ' }, StringSplitOptions.RemoveEmptyEntries).Length <= 3;
            string[] urls = isWord ? new string[] { dict, sentence } : new string[] { sentence };
            Exception last = null;
            foreach (string url in urls)
            {
                try
                {
                    Fetch(url, path, cfg);
                    return path;
                }
                catch (Exception ex)
                {
                    last = ex;
                }
            }
            throw last;
        }

        private static void Fetch(string url, string path, AppConfig cfg)
        {
            HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
            req.Timeout = 8000;
            req.ReadWriteTimeout = 8000;
            req.UserAgent = "Mozilla/5.0 zTrans/1.0";
            req.Proxy = LlmClient.BuildProxy(cfg);
            using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
            {
                if (resp.ContentType == null || !resp.ContentType.StartsWith("audio", StringComparison.OrdinalIgnoreCase))
                    throw new IOException("unexpected content type: " + resp.ContentType);
                string tmp = path + "." + Guid.NewGuid().ToString("N") + ".part";
                using (Stream s = resp.GetResponseStream())
                using (FileStream fs = File.Create(tmp))
                    s.CopyTo(fs);
                if (new FileInfo(tmp).Length < 500) { File.Delete(tmp); throw new IOException("audio too small"); }
                if (File.Exists(path)) File.Delete(tmp);
                else File.Move(tmp, path);
            }
        }

        // Self-test helper: opens the file with MCI and returns its length in ms (0 = cannot decode).
        // Nothing is played.
        public static int ProbeLengthMs(string path)
        {
            const string probe = "qt_probe";
            if (mciSendString("open \"" + path + "\" type mpegvideo alias " + probe, null, 0, IntPtr.Zero) != 0) return 0;
            try
            {
                mciSendString("set " + probe + " time format milliseconds", null, 0, IntPtr.Zero);
                StringBuilder sb = new StringBuilder(64);
                if (mciSendString("status " + probe + " length", sb, sb.Capacity, IntPtr.Zero) != 0) return 0;
                int ms;
                return int.TryParse(sb.ToString(), out ms) ? ms : 0;
            }
            finally
            {
                mciSendString("close " + probe, null, 0, IntPtr.Zero);
            }
        }

        private static bool PlayFile(string path)
        {
            mciSendString("close " + Alias, null, 0, IntPtr.Zero);
            if (mciSendString("open \"" + path + "\" type mpegvideo alias " + Alias, null, 0, IntPtr.Zero) != 0) return false;
            return mciSendString("play " + Alias, null, 0, IntPtr.Zero) == 0;
        }

        private static string SpeakOffline(string text)
        {
            try
            {
                if (synth == null)
                {
                    synth = new SpeechSynthesizer();
                    synth.SetOutputToDefaultAudioDevice();
                    foreach (InstalledVoice v in synth.GetInstalledVoices())
                    {
                        if (v.Enabled && v.VoiceInfo.Culture.TwoLetterISOLanguageName == "en")
                        {
                            synth.SelectVoice(v.VoiceInfo.Name);
                            break;
                        }
                    }
                    synth.Rate = -1;
                }
                if (synth.Voice.Culture.TwoLetterISOLanguageName != "en")
                    return "无法联网获取发音，且系统没有安装英文语音。";
                synth.SpeakAsync(text);
                return null;
            }
            catch (Exception ex)
            {
                return "发音失败：" + ex.Message;
            }
        }

        private static void StopAll()
        {
            mciSendString("close " + Alias, null, 0, IntPtr.Zero);
            if (synth != null)
            {
                try { synth.SpeakAsyncCancelAll(); } catch (Exception) { }
            }
        }

        private static string Hash(string text)
        {
            using (SHA1 sha = SHA1.Create())
            {
                byte[] h = sha.ComputeHash(Encoding.UTF8.GetBytes(text.ToLowerInvariant()));
                StringBuilder sb = new StringBuilder();
                for (int i = 0; i < 10; i++) sb.Append(h[i].ToString("x2", CultureInfo.InvariantCulture));
                return sb.ToString();
            }
        }

        // Builds the "▶ 英音  ▶ 美音  ▶ 例句" link row used by the popup and the review card.
        public static FlowLayoutPanel BuildLinks(Font font, Func<string> word, Func<string> example,
            AppConfig cfg, Action<string> onError)
        {
            FlowLayoutPanel p = new FlowLayoutPanel();
            p.AutoSize = true;
            p.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            p.WrapContents = false;
            p.BackColor = System.Drawing.Color.Transparent;
            p.Margin = new Padding(0);
            p.Padding = new Padding(0);
            p.Controls.Add(Link("▶ 英音", font, delegate { Speak(word(), Accent.UK, cfg, onError); }));
            p.Controls.Add(Link("▶ 美音", font, delegate { Speak(word(), Accent.US, cfg, onError); }));
            LinkLabel ex = Link("▶ 例句", font, delegate { Speak(example(), cfg.PreferredAccent, cfg, onError); });
            ex.Name = "example";
            p.Controls.Add(ex);
            return p;
        }

        private static LinkLabel Link(string text, Font font, Action onClick)
        {
            LinkLabel l = new LinkLabel();
            l.Text = text;
            l.Font = font;
            l.AutoSize = true;
            l.LinkColor = Ui.Accent;
            l.ActiveLinkColor = Ui.Accent;
            l.LinkBehavior = LinkBehavior.HoverUnderline;
            l.Margin = new Padding(0, 0, Ui.S(14), 0);
            l.TabStop = false;
            l.LinkClicked += delegate { onClick(); };
            return l;
        }
    }
}
