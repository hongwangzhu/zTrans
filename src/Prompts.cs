using System;
using System.IO;
using System.Text;

namespace zTrans
{
    internal enum PromptKind { EnToZh, ZhToEn, Word, Screenshot, Custom }

    // System prompts are stored as editable text files in the prompts folder.
    // They are re-read on every request, so edits take effect without a restart.
    internal static class Prompts
    {
        public const string AutoSource = "自动检测";
        public const string AutoTarget = "自动（中↔英）";

        public static readonly string[] SourcePresets = new string[]
        {
            AutoSource, "简体中文", "繁体中文", "英语", "日语", "韩语", "法语", "德语", "西班牙语", "俄语", "意大利语", "葡萄牙语", "阿拉伯语"
        };

        public static readonly string[] TargetPresets = new string[]
        {
            AutoTarget, "简体中文", "繁体中文", "英语", "日语", "韩语", "法语", "德语", "西班牙语", "俄语", "意大利语", "葡萄牙语", "阿拉伯语"
        };

        public static readonly string[] QuickTargets = new string[]
        {
            AutoTarget, "简体中文", "繁体中文", "英语", "日语", "韩语", "法语", "德语", "西班牙语", "俄语"
        };

        public static readonly string[] QuickSources = new string[]
        {
            AutoSource, "简体中文", "英语", "日语", "韩语", "法语", "德语", "西班牙语", "俄语", "繁体中文"
        };
        // Previous built-in version of en2zh.txt; an unmodified copy is upgraded automatically.
        private const string EnToZhDefaultV1 =
"你是一名专业的学术翻译。把用户给出的英文内容翻译成简体中文。要求：\r\n" +
"1. 准确、通顺，符合中文学术写作习惯，不要逐词硬译。\r\n" +
"2. 专业术语第一次出现时写成“中文（English）”，之后直接用中文。\r\n" +
"3. 数学公式、变量名、符号、代码、引用编号（如 [12]、(Smith et al., 2020)）原样保留。\r\n" +
"4. 保留原文的段落划分。\r\n" +
"5. 只输出译文，不要任何解释、前言或注释。\r\n";

        public const string EnToZhDefault =
"你是一名专业的学术翻译。把用户给出的英文内容翻译成简体中文。要求：\r\n" +
"1. 准确、通顺，符合中文学术写作习惯，不要逐词硬译。\r\n" +
"2. 专业术语第一次出现时写成“中文（English）”，之后直接用中文。\r\n" +
"3. 数学公式、变量名、符号、代码、引用编号（如 [12]、(Smith et al., 2020)）原样保留。\r\n" +
"4. 若原文包含 LaTeX 源码，忽略纯版式控制参数（如 [nosep,leftmargin=...]、\\clubpenalty、\\vspace 等），用简洁的 Markdown（加粗、列表、行内公式）或清晰段落呈现语义结构，保留公式和 \\ref/\\cite 引用。\r\n" +
"5. 保留原文的段落划分。\r\n" +
"6. 只输出译文，不要任何解释、前言或注释。\r\n";

        public const string ZhToEnDefault =
"你是一名专业的学术翻译。把用户给出的中文内容翻译成英文，用于学术论文写作。要求：\r\n" +
"1. 准确、简洁、地道，符合英文学术论文的表达习惯。\r\n" +
"2. 术语使用该领域通用的英文表达。\r\n" +
"3. 数学公式、变量名、符号、代码、引用编号原样保留。\r\n" +
"4. 保留原文的段落划分。\r\n" +
"5. 只输出译文，不要任何解释、前言或注释。\r\n";

        // Previous built-in version of word.txt; an unmodified copy is upgraded automatically.
        private const string WordDefaultV1 =
"你是一本英汉学术词典。用户会给出一个英文单词或短语，以及用户正在阅读的材料的窗口标题（可能为空，用来判断语境）。\r\n" +
"严格按下面的格式输出，不要输出任何其他内容，不要使用 Markdown：\r\n" +
"音标：/音标/\r\n" +
"释义：\r\n" +
"词性缩写. 中文含义；中文含义\r\n" +
"例句：英文例句\r\n" +
"译文：例句的中文翻译\r\n" +
"\r\n" +
"规则：\r\n" +
"1. 短语没有音标时，“音标：”后面留空。\r\n" +
"2. 释义每个词性占一行，最多 4 行；与阅读材料语境最相关的含义放在第一行最前面。\r\n" +
"3. 例句要贴合阅读材料所在的领域，并体现上面的语境含义；没有标题时造一个常见的学术例句。\r\n";

        public const string WordDefault =
"你是一本英汉学术词典。用户会给出一个英文单词或短语，以及用户正在阅读的材料的窗口标题（可能为空，用来判断语境）。\r\n" +
"严格按下面的格式输出，不要输出任何其他内容，不要使用 Markdown：\r\n" +
"音标：英 /英式音标/  美 /美式音标/\r\n" +
"释义：\r\n" +
"词性缩写. 中文含义；中文含义\r\n" +
"例句：英文例句\r\n" +
"译文：例句的中文翻译\r\n" +
"\r\n" +
"规则：\r\n" +
"1. 音标同时给出英式和美式，两者相同也分别写出；短语没有音标时，“音标：”后面留空。\r\n" +
"2. 释义每个词性占一行，最多 4 行；与阅读材料语境最相关的含义放在第一行最前面。\r\n" +
"3. 例句要贴合阅读材料所在的领域，并体现上面的语境含义；没有标题时造一个常见的学术例句。\r\n";

        public const string ScreenshotDefault =
"你是一名专业的学术翻译。用户会给出一张截图（通常来自论文、网页或软件界面）以及截图所在窗口的标题（可能为空，用来判断领域）。请翻译截图中的文字。要求：\r\n" +
"1. 截图中的文字以英文为主时译成简体中文；以中文为主时译成英文。\r\n" +
"2. 准确、通顺，符合学术写作习惯；专业术语第一次出现时写成“中文（English）”，之后直接用中文。\r\n" +
"3. 引用编号（如 [12]、(Smith et al., 2020)）、变量名、代码原样保留。\r\n" +
"4. 简单公式写成可读的 Unicode 字符，例如 αᵢ、x²、∑、≤、→；分式、矩阵、多行推导等复杂公式保留 LaTeX 源码，用 $...$ 包起来。\r\n" +
"5. 表格按行输出，每行占一行，列之间用 | 分隔。\r\n" +
"6. 保留原文的段落划分；忽略截图边缘被截断的零散文字和界面图标。\r\n" +
"7. 只输出译文，不要输出原文，不要任何解释或前言，不要使用 Markdown 标题或加粗。\r\n" +
"8. 截图中没有可识别的文字时，只输出：（截图中没有可识别的文字）\r\n";

        public const string CustomDefault =
"你是一名专业的翻译。请将用户给出的{source}内容翻译成{target}。要求：\r\n" +
"1. 准确、自然、地道，符合{target}的表达习惯，不要逐词硬译。\r\n" +
"2. 数学公式、变量名、符号、代码、引用编号（如 [12]、(Smith et al., 2020)）原样保留。\r\n" +
"3. 保留原文的段落划分。\r\n" +
"4. 只输出译文，不要任何解释、前言或注释。\r\n";

        public static string NormalizeSource(string lang)
        {
            string s = (lang ?? "").Trim();
            if (s.Length == 0 || s.Equals("auto", StringComparison.OrdinalIgnoreCase) || s == "自动" || s == AutoSource)
                return AutoSource;
            return s;
        }

        public static string NormalizeTarget(string lang)
        {
            string s = (lang ?? "").Trim();
            if (s.Length == 0 || s.Equals("auto", StringComparison.OrdinalIgnoreCase) || s == "自动" || s == AutoTarget)
                return AutoTarget;
            return s;
        }

        public static bool IsDefaultAuto(string sourceLang, string targetLang)
        {
            return NormalizeSource(sourceLang) == AutoSource && NormalizeTarget(targetLang) == AutoTarget;
        }

        public static bool IsSimplifiedChineseName(string lang)
        {
            string s = (lang ?? "").Trim();
            return s == "简体中文" || s == "中文" || s == "汉语" ||
                   s.Equals("Chinese", StringComparison.OrdinalIgnoreCase) ||
                   s.Equals("zh", StringComparison.OrdinalIgnoreCase) ||
                   s.Equals("zh-CN", StringComparison.OrdinalIgnoreCase);
        }

        public static bool IsEnglishName(string lang)
        {
            string s = (lang ?? "").Trim();
            return s == "英语" || s == "英文" ||
                   s.Equals("English", StringComparison.OrdinalIgnoreCase) ||
                   s.Equals("en", StringComparison.OrdinalIgnoreCase);
        }

        public static string ShortLang(string lang)
        {
            string s = (lang ?? "").Trim();
            if (s == AutoSource) return "自动";
            if (s == AutoTarget) return "中↔英";
            if (s == "简体中文") return "中文";
            return s;
        }

        public static string PairLabel(string sourceLang, string targetLang)
        {
            string src = NormalizeSource(sourceLang);
            string tgt = NormalizeTarget(targetLang);
            if (src == AutoSource && tgt == AutoTarget) return "自动（中↔英）";
            return ShortLang(src) + " → " + ShortLang(tgt);
        }

        // Resolves (cleaned text, sourceLang, targetLang) into the prompt kind and effective
        // source/target language names used for custom.txt and header labels.
        public static PromptKind Resolve(string cleaned, string sourceLang, string targetLang,
            out string effectiveSource, out string effectiveTarget)
        {
            string src = NormalizeSource(sourceLang);
            string tgt = NormalizeTarget(targetLang);
            effectiveSource = src;
            effectiveTarget = tgt;

            if (src == AutoSource && tgt == AutoTarget)
            {
                if (TextUtil.IsMostlyChinese(cleaned)) { effectiveTarget = "英语"; return PromptKind.ZhToEn; }
                if (TextUtil.IsWordQuery(cleaned)) { effectiveTarget = "简体中文"; return PromptKind.Word; }
                effectiveTarget = "简体中文";
                return TextUtil.HasNonLatinLetters(cleaned) ? PromptKind.Custom : PromptKind.EnToZh;
            }

            if (tgt == AutoTarget)
            {
                if (IsSimplifiedChineseName(src)) { effectiveTarget = "英语"; return PromptKind.ZhToEn; }
                if (IsEnglishName(src))
                {
                    effectiveTarget = "简体中文";
                    return TextUtil.IsWordQuery(cleaned) ? PromptKind.Word : PromptKind.EnToZh;
                }
                effectiveTarget = "简体中文";
                return PromptKind.Custom;
            }

            if (IsSimplifiedChineseName(tgt) && (src == AutoSource || IsEnglishName(src)))
            {
                if (TextUtil.IsWordQuery(cleaned)) return PromptKind.Word;
                if (IsEnglishName(src) || !TextUtil.HasNonLatinLetters(cleaned)) return PromptKind.EnToZh;
                return PromptKind.Custom;
            }

            if (IsEnglishName(tgt) && (IsSimplifiedChineseName(src) || (src == AutoSource && TextUtil.IsMostlyChinese(cleaned))))
                return PromptKind.ZhToEn;

            return PromptKind.Custom;
        }

        public static string FileName(PromptKind kind)
        {
            switch (kind)
            {
                case PromptKind.ZhToEn: return "zh2en.txt";
                case PromptKind.Word: return "word.txt";
                case PromptKind.Screenshot: return "screenshot.txt";
                case PromptKind.Custom: return "custom.txt";
                default: return "en2zh.txt";
            }
        }

        public static string Default(PromptKind kind)
        {
            switch (kind)
            {
                case PromptKind.ZhToEn: return ZhToEnDefault;
                case PromptKind.Word: return WordDefault;
                case PromptKind.Screenshot: return ScreenshotDefault;
                case PromptKind.Custom: return CustomDefault;
                default: return EnToZhDefault;
            }
        }

        public static void EnsureFiles()
        {
            Directory.CreateDirectory(AppConfig.PromptDir);
            foreach (PromptKind k in new PromptKind[] { PromptKind.EnToZh, PromptKind.ZhToEn, PromptKind.Word, PromptKind.Screenshot, PromptKind.Custom })
            {
                string path = Path.Combine(AppConfig.PromptDir, FileName(k));
                if (!File.Exists(path)) File.WriteAllText(path, Default(k), new UTF8Encoding(true));
                else if (k == PromptKind.Word && SameText(File.ReadAllText(path, Encoding.UTF8), WordDefaultV1))
                    File.WriteAllText(path, WordDefault, new UTF8Encoding(true));
                else if (k == PromptKind.EnToZh && SameText(File.ReadAllText(path, Encoding.UTF8), EnToZhDefaultV1))
                    File.WriteAllText(path, EnToZhDefault, new UTF8Encoding(true));
            }
        }

        private static bool SameText(string a, string b)
        {
            return a.Replace("\r", "").Trim() == b.Replace("\r", "").Trim();
        }

        public static string Load(PromptKind kind)
        {
            try
            {
                string path = Path.Combine(AppConfig.PromptDir, FileName(kind));
                if (File.Exists(path))
                {
                    string text = File.ReadAllText(path, Encoding.UTF8).Trim();
                    if (text.Length > 0) return text;
                }
            }
            catch (IOException) { }
            return Default(kind);
        }

        public static string Load(PromptKind kind, string sourceLang, string targetLang)
        {
            string text = Load(kind);
            if (kind != PromptKind.Custom) return text;
            string src = NormalizeSource(sourceLang);
            string tgt = NormalizeTarget(targetLang);
            if (tgt == AutoTarget) tgt = "简体中文";
            string srcPhrase = src == AutoSource ? "" : src;
            return text.Replace("{source}", srcPhrase).Replace("{target}", tgt);
        }

        public static string BuildUserMessage(PromptKind kind, string text, string windowTitle)
        {
            return BuildUserMessage(kind, text, windowTitle, AutoSource, AutoTarget);
        }

        public static string BuildUserMessage(PromptKind kind, string text, string windowTitle, string sourceLang, string targetLang)
        {
            if (kind == PromptKind.Screenshot)
            {
                string src = NormalizeSource(sourceLang);
                string tgt = NormalizeTarget(targetLang);
                string ask;
                if (src == AutoSource && tgt == AutoTarget)
                {
                    ask = "请翻译这张截图中的文字。";
                }
                else
                {
                    string srcPart = src == AutoSource ? "" : src;
                    string tgtPart = tgt == AutoTarget ? (IsSimplifiedChineseName(src) ? "英语" : "简体中文") : tgt;
                    ask = "请将这张截图中的" + srcPart + "文字翻译成" + tgtPart + "（以此方向为准，覆盖默认的中英互译规则）。";
                }
                return ask + "\n截图所在窗口标题：" + TitleOrNone(windowTitle);
            }
            if (kind != PromptKind.Word) return text;
            return "单词或短语：" + text + "\n阅读材料窗口标题：" + TitleOrNone(windowTitle);
        }

        private static string TitleOrNone(string windowTitle)
        {
            string title = (windowTitle ?? "").Trim();
            if (title.Length > 200) title = title.Substring(0, 200);
            return title.Length == 0 ? "（无）" : title;
        }
    }
}
