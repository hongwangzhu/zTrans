using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32;

namespace zTrans
{
    internal enum ProxyMode { Direct, System, Custom }

    internal enum ScreenshotMode { Ocr, Vision }

    internal enum AutoCopyMode { Off, Source, Translation }

    internal enum WindowCornerStyle { Sharp, SmallRound, Round }

    // All user settings live in config.ini next to the exe, so the folder is portable.
    // The API key is encrypted with DPAPI (CurrentUser): the ini only holds ciphertext,
    // which can only be decrypted by the same Windows account on the same machine.
    internal sealed class AppConfig
    {
        public const string DefaultBaseUrl = "https://api.deepseek.com";
        public const string DefaultModel = "deepseek-v4-flash";
        public const string DefaultExtraBody = "{\"thinking\":{\"type\":\"disabled\"}}";
        public const string DefaultBlacklist =
            "idea64.exe;pycharm64.exe;clion64.exe;webstorm64.exe;goland64.exe;rider64.exe;" +
            "datagrip64.exe;phpstorm64.exe;rubymine64.exe;studio64.exe";
        private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string RunValueName = "zTrans";
        private const string LegacyRunValueName = "QuickTranslate"; // name used before the rename
        // Kept from the tool's former name on purpose: changing it would make already saved keys undecryptable.
        private static readonly byte[] DpapiEntropy = Encoding.UTF8.GetBytes("QuickTranslate.ApiKey.v1");

        public string BaseUrl = DefaultBaseUrl;
        public string Model = DefaultModel;
        public string ApiKeyEncrypted = "";
        public string ExtraBody = DefaultExtraBody;
        public double Temperature = 0.3;
        public int MaxTokens = 2048;
        public int TimeoutSeconds = 60;
        public ProxyMode Proxy = ProxyMode.Direct;
        public string ProxyAddress = "http://127.0.0.1:7890";
        public int DoubleTapMs = 300;
        public int MaxChars = 5000;
        public bool AutoStart = true;
        public string Blacklist = DefaultBlacklist;
        public bool Paused = false;
        public string LastReviewNotice = "";
        public Accent PreferredAccent = Accent.US;
        public bool AutoPronounce = false;
        public string ScreenshotHotkey = DefaultScreenshotHotkey;
        public string CleanCopyHotkey = DefaultCleanCopyHotkey;
        public AutoCopyMode AutoCopy = AutoCopyMode.Source;
        public string SourceLang = Prompts.AutoSource;
        public string TargetLang = Prompts.AutoTarget;
        public ScreenshotMode Screenshot = ScreenshotMode.Ocr;
        // Vision model used for screenshots. When VisionSameAsText is true the text-translation
        // endpoint, model, key and extra body are reused.
        public bool VisionSameAsText = true;
        public string VisionBaseUrl = "";
        public string VisionModel = "";
        public string VisionApiKeyEncrypted = "";
        public string VisionExtraBody = "";

        public const string DefaultScreenshotHotkey = "Alt+Q";
        public const string DefaultCleanCopyHotkey = "Alt+C";
        public const int DefaultPopupWidth = 440;
        public const int DefaultInputWidth = 440;
        public const int DefaultReviewWidth = 520;
        public const int DefaultReviewHeight = 450;
        public const int MinWindowWidth = 300;
        public const int MaxWindowWidth = 2000;
        public const int MinWindowHeight = 160;
        public const int MaxWindowHeight = 2000;

        // Window size & shape preferences (stored in logical 96-DPI pixels; Height = 0 means auto-fit).
        public int PopupWidth = DefaultPopupWidth;
        public int PopupHeight = 0;
        public int InputWidth = DefaultInputWidth;
        public int InputHeight = 0;
        public int ReviewWidth = DefaultReviewWidth;
        public int ReviewHeight = DefaultReviewHeight;
        public WindowCornerStyle WindowCorner = WindowCornerStyle.Sharp;
        public bool RememberWindowSize = true;

        public static string AppDir
        {
            get { return AppDomain.CurrentDomain.BaseDirectory; }
        }

        public static string ConfigPath { get { return Path.Combine(AppDir, "config.ini"); } }
        public static string WordBookPath { get { return Path.Combine(AppDir, "wordbook.csv"); } }
        public static string PromptDir { get { return Path.Combine(AppDir, "prompts"); } }

        public static AppConfig Load()
        {
            AppConfig c = new AppConfig();
            if (!File.Exists(ConfigPath))
            {
                c.Save();
                return c;
            }
            Dictionary<string, string> kv = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (string raw in File.ReadAllLines(ConfigPath, Encoding.UTF8))
            {
                string line = raw.Trim();
                if (line.Length == 0 || line.StartsWith(";") || line.StartsWith("#") || line.StartsWith("[")) continue;
                int eq = line.IndexOf('=');
                if (eq <= 0) continue;
                kv[line.Substring(0, eq).Trim()] = line.Substring(eq + 1).Trim();
            }
            c.BaseUrl = Get(kv, "BaseUrl", c.BaseUrl);
            c.Model = Get(kv, "Model", c.Model);
            c.ApiKeyEncrypted = Get(kv, "ApiKeyEncrypted", "");
            c.ExtraBody = Get(kv, "ExtraBody", c.ExtraBody);
            c.Temperature = GetDouble(kv, "Temperature", c.Temperature);
            c.MaxTokens = GetInt(kv, "MaxTokens", c.MaxTokens, 64, 32000);
            c.TimeoutSeconds = GetInt(kv, "TimeoutSeconds", c.TimeoutSeconds, 5, 600);
            ProxyMode pm;
            if (Enum.TryParse(Get(kv, "ProxyMode", "Direct"), true, out pm)) c.Proxy = pm;
            c.ProxyAddress = Get(kv, "ProxyAddress", c.ProxyAddress);
            c.DoubleTapMs = GetInt(kv, "DoubleTapMs", c.DoubleTapMs, 100, 1000);
            c.MaxChars = GetInt(kv, "MaxChars", c.MaxChars, 100, 50000);
            c.AutoStart = GetBool(kv, "AutoStart", c.AutoStart);
            c.Blacklist = Get(kv, "Blacklist", c.Blacklist);
            c.Paused = GetBool(kv, "Paused", false);
            c.LastReviewNotice = Get(kv, "LastReviewNotice", "");
            Accent acc;
            if (Enum.TryParse(Get(kv, "PreferredAccent", "US"), true, out acc) && Enum.IsDefined(typeof(Accent), acc)) c.PreferredAccent = acc;
            c.AutoPronounce = GetBool(kv, "AutoPronounce", false);
            string hk = Get(kv, "ScreenshotHotkey", c.ScreenshotHotkey);
            if (HotKeySpec.Parse(hk) != null) c.ScreenshotHotkey = hk;
            string ck = Get(kv, "CleanCopyHotkey", c.CleanCopyHotkey);
            if (HotKeySpec.Parse(ck) != null) c.CleanCopyHotkey = ck;
            AutoCopyMode ac;
            if (Enum.TryParse(Get(kv, "AutoCopy", "Source"), true, out ac) && Enum.IsDefined(typeof(AutoCopyMode), ac)) c.AutoCopy = ac;
            c.SourceLang = Prompts.NormalizeSource(Get(kv, "SourceLang", Prompts.AutoSource));
            c.TargetLang = Prompts.NormalizeTarget(Get(kv, "TargetLang", Prompts.AutoTarget));
            ScreenshotMode sm;
            if (Enum.TryParse(Get(kv, "ScreenshotMode", "Ocr"), true, out sm) && Enum.IsDefined(typeof(ScreenshotMode), sm)) c.Screenshot = sm;
            c.VisionSameAsText = GetBool(kv, "VisionSameAsText", true);
            c.VisionBaseUrl = Get(kv, "VisionBaseUrl", "");
            c.VisionModel = Get(kv, "VisionModel", "");
            c.VisionApiKeyEncrypted = Get(kv, "VisionApiKeyEncrypted", "");
            c.VisionExtraBody = Get(kv, "VisionExtraBody", "");
            c.PopupWidth = GetInt(kv, "PopupWidth", DefaultPopupWidth, MinWindowWidth, MaxWindowWidth);
            c.PopupHeight = NormalizeOptionalHeight(GetInt(kv, "PopupHeight", 0, 0, MaxWindowHeight), MinWindowHeight);
            c.InputWidth = GetInt(kv, "InputWidth", DefaultInputWidth, MinWindowWidth, MaxWindowWidth);
            c.InputHeight = NormalizeOptionalHeight(GetInt(kv, "InputHeight", 0, 0, MaxWindowHeight), 180);
            c.ReviewWidth = GetInt(kv, "ReviewWidth", DefaultReviewWidth, 420, MaxWindowWidth);
            c.ReviewHeight = GetInt(kv, "ReviewHeight", DefaultReviewHeight, 360, MaxWindowHeight);
            WindowCornerStyle wcs;
            if (Enum.TryParse(Get(kv, "WindowCorner", "Sharp"), true, out wcs) && Enum.IsDefined(typeof(WindowCornerStyle), wcs))
                c.WindowCorner = wcs;
            c.RememberWindowSize = GetBool(kv, "RememberWindowSize", true);
            return c;
        }

        public void Save()
        {
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("; zTrans 配置文件。建议通过托盘菜单“设置”修改；手动修改后需重启程序。");
            sb.AppendLine("; API Key 已用 Windows 当前用户加密（DPAPI），不要手动填写 ApiKeyEncrypted。");
            sb.AppendLine("; 翻译提示词在 prompts 文件夹中，可直接编辑（修改后立即生效）。");
            sb.AppendLine("[General]");
            sb.AppendLine("BaseUrl=" + BaseUrl);
            sb.AppendLine("Model=" + Model);
            sb.AppendLine("ApiKeyEncrypted=" + ApiKeyEncrypted);
            sb.AppendLine("; 额外请求参数（JSON，会合并进请求体）。DeepSeek V4 默认开思考模式，这里关掉以加快速度；换其他接口若报错可清空。");
            sb.AppendLine("ExtraBody=" + ExtraBody);
            sb.AppendLine("Temperature=" + Temperature.ToString(CultureInfo.InvariantCulture));
            sb.AppendLine("MaxTokens=" + MaxTokens);
            sb.AppendLine("TimeoutSeconds=" + TimeoutSeconds);
            sb.AppendLine("; ProxyMode: Direct（直连）/ System（跟随系统代理）/ Custom（使用 ProxyAddress）");
            sb.AppendLine("ProxyMode=" + Proxy);
            sb.AppendLine("ProxyAddress=" + ProxyAddress);
            sb.AppendLine("; 两次按下 Ctrl 的最大间隔（毫秒）");
            sb.AppendLine("DoubleTapMs=" + DoubleTapMs);
            sb.AppendLine("; 单次最多翻译的字符数，超出部分截断");
            sb.AppendLine("MaxChars=" + MaxChars);
            sb.AppendLine("AutoStart=" + AutoStart);
            sb.AppendLine("; 在这些程序中双击 Ctrl 不触发（进程名，分号分隔）");
            sb.AppendLine("Blacklist=" + Blacklist);
            sb.AppendLine("Paused=" + Paused);
            sb.AppendLine("LastReviewNotice=" + LastReviewNotice);
            sb.AppendLine("; 发音：PreferredAccent = US（美音）/ UK（英音）；AutoPronounce = 查词和复习翻面时是否自动朗读");
            sb.AppendLine("PreferredAccent=" + PreferredAccent);
            sb.AppendLine("AutoPronounce=" + AutoPronounce);
            sb.AppendLine("; 截图翻译：快捷键（留空表示不用快捷键）；识别方式 Ocr（Windows 自带文字识别）/ Vision（视觉模型看图翻译）");
            sb.AppendLine("ScreenshotHotkey=" + ScreenshotHotkey);
            sb.AppendLine("; 去换行复制：选中 PDF 等处的文字后按此键，合并硬换行和断词连字符并复制到剪贴板（留空表示关闭）");
            sb.AppendLine("CleanCopyHotkey=" + CleanCopyHotkey);
            sb.AppendLine("; 翻译时自动复制：Off（关闭，划词后还原原剪贴板）/ Source（自动复制去换行后的原文）/ Translation（自动复制译文）");
            sb.AppendLine("AutoCopy=" + AutoCopy);
            sb.AppendLine("; 翻译语言：默认 自动检测 -> 自动（中↔英）；可填任意语言名（如 日语、韩语、法语、德语、繁体中文、文言文）");
            sb.AppendLine("SourceLang=" + SourceLang);
            sb.AppendLine("TargetLang=" + TargetLang);
            sb.AppendLine("ScreenshotMode=" + Screenshot);
            sb.AppendLine("; 视觉接口：VisionSameAsText=True 时沿用上面的接口地址、模型、Key 和额外参数；否则使用下面几项");
            sb.AppendLine("VisionSameAsText=" + VisionSameAsText);
            sb.AppendLine("VisionBaseUrl=" + VisionBaseUrl);
            sb.AppendLine("VisionModel=" + VisionModel);
            sb.AppendLine("VisionApiKeyEncrypted=" + VisionApiKeyEncrypted);
            sb.AppendLine("VisionExtraBody=" + VisionExtraBody);
            sb.AppendLine("; 窗口大小与形状（逻辑像素；高度 0 表示随内容自适应）；WindowCorner: Sharp（直角）/ SmallRound（小圆角）/ Round（圆角）");
            sb.AppendLine("PopupWidth=" + PopupWidth);
            sb.AppendLine("PopupHeight=" + PopupHeight);
            sb.AppendLine("InputWidth=" + InputWidth);
            sb.AppendLine("InputHeight=" + InputHeight);
            sb.AppendLine("ReviewWidth=" + ReviewWidth);
            sb.AppendLine("ReviewHeight=" + ReviewHeight);
            sb.AppendLine("WindowCorner=" + WindowCorner);
            sb.AppendLine("RememberWindowSize=" + RememberWindowSize);
            File.WriteAllText(ConfigPath, sb.ToString(), new UTF8Encoding(true));
        }

        public string GetApiKey()
        {
            return Decrypt(ApiKeyEncrypted);
        }

        public void SetApiKey(string key)
        {
            ApiKeyEncrypted = Encrypt(key);
        }

        public string GetVisionApiKey()
        {
            return VisionSameAsText ? GetApiKey() : Decrypt(VisionApiKeyEncrypted);
        }

        public void SetVisionApiKey(string key)
        {
            VisionApiKeyEncrypted = Encrypt(key);
        }

        // A config for the screenshot vision request: same network settings, but the vision
        // endpoint/model/extra body when a separate vision API is configured.
        public AppConfig ForVision()
        {
            AppConfig c = (AppConfig)MemberwiseClone();
            if (!VisionSameAsText)
            {
                c.BaseUrl = VisionBaseUrl;
                c.Model = VisionModel;
                c.ExtraBody = VisionExtraBody;
            }
            return c;
        }

        private static string Decrypt(string cipherText)
        {
            if (string.IsNullOrEmpty(cipherText)) return "";
            try
            {
                byte[] plain = ProtectedData.Unprotect(Convert.FromBase64String(cipherText), DpapiEntropy,
                    DataProtectionScope.CurrentUser);
                return Encoding.UTF8.GetString(plain);
            }
            catch (Exception)
            {
                // Ciphertext from another account/machine or a hand-edited value.
                return "";
            }
        }

        private static string Encrypt(string key)
        {
            key = (key ?? "").Trim();
            if (key.Length == 0) return "";
            byte[] cipher = ProtectedData.Protect(Encoding.UTF8.GetBytes(key), DpapiEntropy,
                DataProtectionScope.CurrentUser);
            return Convert.ToBase64String(cipher);
        }

        public string ChatEndpoint()
        {
            string u = (BaseUrl ?? "").Trim().TrimEnd('/');
            if (u.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase)) return u;
            return u + "/chat/completions";
        }

        public bool IsBlacklisted(string processName)
        {
            if (string.IsNullOrEmpty(processName)) return false;
            string p = processName.ToLowerInvariant();
            if (!p.EndsWith(".exe")) p += ".exe";
            foreach (string item in (Blacklist ?? "").Split(new char[] { ';', ',', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string b = item.Trim().ToLowerInvariant();
                if (b.Length == 0) continue;
                if (!b.EndsWith(".exe")) b += ".exe";
                if (b == p) return true;
            }
            return false;
        }

        // Keeps the HKCU Run entry in sync with the AutoStart setting and the exe's current path.
        public void ApplyAutoStart(string exePath)
        {
            using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RunKeyPath, true))
            {
                if (key == null) return;
                if (key.GetValue(LegacyRunValueName) != null) key.DeleteValue(LegacyRunValueName, false);
                if (AutoStart)
                {
                    string value = "\"" + exePath + "\"";
                    if (!value.Equals(key.GetValue(RunValueName) as string, StringComparison.OrdinalIgnoreCase))
                        key.SetValue(RunValueName, value);
                }
                else if (key.GetValue(RunValueName) != null)
                {
                    key.DeleteValue(RunValueName, false);
                }
            }
        }

        private static string Get(Dictionary<string, string> kv, string k, string def)
        {
            string v;
            return kv.TryGetValue(k, out v) ? v : def;
        }

        private static int GetInt(Dictionary<string, string> kv, string k, int def, int min, int max)
        {
            int v;
            if (!int.TryParse(Get(kv, k, ""), out v)) return def;
            return Math.Max(min, Math.Min(max, v));
        }

        private static double GetDouble(Dictionary<string, string> kv, string k, double def)
        {
            double v;
            if (!double.TryParse(Get(kv, k, ""), NumberStyles.Float, CultureInfo.InvariantCulture, out v)) return def;
            return Math.Max(0, Math.Min(2, v));
        }

        private static int NormalizeOptionalHeight(int h, int minPositive)
        {
            if (h <= 0) return 0;
            return Math.Max(minPositive, Math.Min(MaxWindowHeight, h));
        }

        private static bool GetBool(Dictionary<string, string> kv, string k, bool def)
        {
            bool v;
            return bool.TryParse(Get(kv, k, ""), out v) ? v : def;
        }
    }
}
