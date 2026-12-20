using System;
using System.Text;
using System.Text.RegularExpressions;

namespace zTrans
{
    internal sealed class WordEntry
    {
        public string Word = "";
        public string Phonetic = "";
        public string Meaning = "";
        public string Example = "";
        public string ExampleZh = "";
        public int Stage = 0;          // number of successful reviews so far
        public string NextDue = "";    // yyyy-MM-dd, or WordBook.MasteredMark
    }

    internal static class TextUtil
    {
        // "trans-\nlation" -> "translation"; "Self-\nAttention" -> "Self-Attention" (a capital usually
        // means a real hyphenated compound).
        private static readonly Regex HyphenBreak = new Regex(@"([A-Za-z])[-\u2010\u2011][ \t]*\n[ \t]*([a-z])", RegexOptions.Compiled);
        private static readonly Regex HyphenCompoundBreak = new Regex(@"([A-Za-z])[-\u2010\u2011][ \t]*\n[ \t]*([A-Z0-9])", RegexOptions.Compiled);
        private static readonly Regex ParagraphBreak = new Regex(@"\n[ \t]*\n\s*", RegexOptions.Compiled);
        private static readonly Regex SpaceRun = new Regex(@"[ \t\u00A0]+", RegexOptions.Compiled);
        private static readonly Regex WordQuery = new Regex(@"^[A-Za-z][A-Za-z'\u2019\-]*( [A-Za-z][A-Za-z'\u2019\-]*){0,2}$", RegexOptions.Compiled);

        // Repairs text copied out of PDFs: ligatures, soft hyphens, words split across
        // lines with a hyphen, and hard line breaks inside paragraphs. Blank lines are kept
        // as paragraph separators.
        public static string CleanSelection(string text)
        {
            if (text == null) return "";
            string t = text.Replace("\r\n", "\n").Replace('\r', '\n');
            t = t.Replace("\u00AD", "")
                 .Replace("\uFB00", "ff").Replace("\uFB01", "fi").Replace("\uFB02", "fl")
                 .Replace("\uFB03", "ffi").Replace("\uFB04", "ffl")
                 .Replace('\u2028', '\n').Replace('\u2029', '\n').Replace("\f", "\n");
            t = HyphenBreak.Replace(t, "$1$2");
            t = HyphenCompoundBreak.Replace(t, "$1-$2");

            string[] paragraphs = ParagraphBreak.Split(t);
            StringBuilder outSb = new StringBuilder();
            foreach (string para in paragraphs)
            {
                string joined = JoinLines(para);
                joined = SpaceRun.Replace(joined, " ").Trim();
                if (joined.Length == 0) continue;
                if (outSb.Length > 0) outSb.Append("\n\n");
                outSb.Append(joined);
            }
            return outSb.ToString();
        }

        // Single newlines become a space between Latin text, and nothing between CJK characters.
        private static string JoinLines(string para)
        {
            string[] lines = para.Split('\n');
            StringBuilder sb = new StringBuilder();
            foreach (string raw in lines)
            {
                string line = raw.Trim();
                if (line.Length == 0) continue;
                if (sb.Length > 0)
                {
                    char prev = sb[sb.Length - 1];
                    char next = line[0];
                    if (!(IsCjk(prev) && IsCjk(next))) sb.Append(' ');
                }
                sb.Append(line);
            }
            return sb.ToString();
        }

        public static bool IsCjk(char c)
        {
            return (c >= '\u4E00' && c <= '\u9FFF') || (c >= '\u3400' && c <= '\u4DBF') ||
                   (c >= '\u3000' && c <= '\u303F') || (c >= '\uFF00' && c <= '\uFFEF');
        }

        private static bool IsHan(char c)
        {
            return (c >= '\u4E00' && c <= '\u9FFF') || (c >= '\u3400' && c <= '\u4DBF');
        }

        // "Mostly Chinese": each Han character carries roughly as much content as a short
        // English word, so compare Han count against Latin letters / 2. Japanese text with
        // Hiragana or Katakana is not classified as Chinese.
        public static bool IsMostlyChinese(string text)
        {
            int han = 0, latin = 0;
            foreach (char c in text)
            {
                if ((c >= '\u3040' && c <= '\u309F') || (c >= '\u30A0' && c <= '\u30FF')) return false;
                if (IsHan(c)) han++;
                else if ((c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z')) latin++;
            }
            if (han == 0) return false;
            return han * 2 >= latin;
        }

        // True when the text contains non-Latin scripts (CJK, Japanese Kana, Korean Hangul,
        // Cyrillic, Arabic, Greek, Thai, etc.).
        public static bool HasNonLatinLetters(string text)
        {
            foreach (char c in text ?? "")
            {
                if (c >= '\u0400' && char.IsLetter(c)) return true;
            }
            return false;
        }

        // Strips surrounding punctuation/quotes that often come along with a double-click selection.
        public static string TrimWordPunctuation(string text)
        {
            return text.Trim().Trim(new char[] { '.', ',', ';', ':', '!', '?', '(', ')', '[', ']', '"', '\'',
                '\u201C', '\u201D', '\u2018', '\u2019', '*', '\u2014', '\u2013' }).Trim();
        }

        // Dictionary mode: an English word or a phrase of at most 3 words.
        public static bool IsWordQuery(string text)
        {
            string t = TrimWordPunctuation(text);
            if (t.Length == 0 || t.Length > 50) return false;
            return WordQuery.IsMatch(t);
        }

        public static string Truncate(string text, int maxChars, out bool truncated)
        {
            truncated = text.Length > maxChars;
            if (!truncated) return text;
            int cut = maxChars;
            // Do not split a UTF-16 surrogate pair.
            if (char.IsHighSurrogate(text[cut - 1])) cut--;
            return text.Substring(0, cut);
        }

        // Parses the dictionary-format reply defined in prompts/word.txt. Tolerates ASCII colons,
        // Markdown bold markers and a missing phonetic line.
        public static WordEntry ParseWordEntry(string word, string output)
        {
            WordEntry e = new WordEntry();
            e.Word = word;
            string section = "";
            StringBuilder meaning = new StringBuilder();
            foreach (string raw in (output ?? "").Replace("\r", "").Split('\n'))
            {
                string line = raw.Replace("**", "").Trim();
                if (line.Length == 0) continue;
                string rest;
                if (TryLabel(line, "音标", out rest)) { e.Phonetic = rest; section = ""; }
                else if (TryLabel(line, "释义", out rest))
                {
                    section = "meaning";
                    if (rest.Length > 0) meaning.AppendLine(rest);
                }
                else if (TryLabel(line, "例句", out rest)) { e.Example = rest; section = "example"; }
                else if (TryLabel(line, "译文", out rest)) { e.ExampleZh = rest; section = "zh"; }
                else if (section == "meaning") meaning.AppendLine(line);
                else if (section == "example") e.Example = (e.Example + " " + line).Trim();
                else if (section == "zh") e.ExampleZh = (e.ExampleZh + line).Trim();
            }
            e.Meaning = meaning.ToString().Trim().Replace("\r\n", "\n");
            return e;
        }

        private static bool TryLabel(string line, string label, out string rest)
        {
            rest = "";
            if (!line.StartsWith(label)) return false;
            string after = line.Substring(label.Length).TrimStart();
            if (after.Length == 0) return true;
            if (after[0] == '：' || after[0] == ':')
            {
                rest = after.Substring(1).Trim();
                return true;
            }
            return false;
        }
    }
}
