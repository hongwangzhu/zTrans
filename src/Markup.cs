using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Forms;

namespace zTrans
{
    // RichTextBox backed by Windows' built-in msftedit.dll (RICHEDIT50W) with advanced typography
    // enabled so East-Asian inter-character justification (\qd / PFA_FULL_INTERLETTER) and Latin
    // inter-word justification (\qj / PFA_JUSTIFY) both render cleanly without huge word gaps.
    internal sealed class RichTextView : RichTextBox
    {
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr LoadLibrary(string lpFileName);

        private static IntPtr msftedit;

        protected override CreateParams CreateParams
        {
            get
            {
                if (msftedit == IntPtr.Zero) msftedit = LoadLibrary("msftedit.dll");
                CreateParams cp = base.CreateParams;
                if (msftedit != IntPtr.Zero) cp.ClassName = "RICHEDIT50W";
                return cp;
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            MarkupRenderer.EnableTypography(this);
        }
    }

    // Lightweight zero-dependency Markdown + LaTeX -> RTF renderer for WinForms RichTextBox.
    // Converts common academic LaTeX structure/formatting, Markdown formatting, and math
    // symbols/super-subscripts into clean native RTF, while keeping streaming fast and flicker-free.
    internal static class MarkupRenderer
    {
        private const int WM_SETREDRAW = 0x000B;
        private const int EM_SETPARAFORMAT = 0x0447;
        private const int EM_SETTYPOGRAPHYOPTIONS = 0x04CA;
        private const int EM_GETSCROLLPOS = 0x04DD;
        private const int EM_SETSCROLLPOS = 0x04DE;
        private const int TO_ADVANCEDTYPOGRAPHY = 0x0001;
        private const uint PFM_ALIGNMENT = 0x00000008;
        private const short PFA_LEFT = 1;
        private const short PFA_JUSTIFY = 4;
        private const short PFA_FULL_INTERLETTER = 5;

        [StructLayout(LayoutKind.Sequential)]
        private struct PARAFORMAT2
        {
            public int cbSize;
            public uint dwMask;
            public short wNumbering;
            public short wReserved;
            public int dxStartIndent;
            public int dxRightIndent;
            public int dxOffset;
            public short wAlignment;
            public short cTabCount;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)]
            public int[] rgxTabs;
            public int dySpaceBefore;
            public int dySpaceAfter;
            public int dyLineSpacing;
            public short sStyle;
            public byte bLineSpacingRule;
            public byte bOutlineLevel;
            public short wShadingWeight;
            public short wShadingStyle;
            public short wNumberingStart;
            public short wNumberingStyle;
            public short wNumberingTab;
            public short wBorderSpace;
            public short wBorderWidth;
            public short wBorders;
        }

        [DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, ref Point lParam);
        [DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, ref PARAFORMAT2 lParam);

        public static void EnableTypography(RichTextBox box)
        {
            if (box != null && box.IsHandleCreated)
                SendMessage(box.Handle, EM_SETTYPOGRAPHYOPTIONS, (IntPtr)TO_ADVANCEDTYPOGRAPHY, (IntPtr)TO_ADVANCEDTYPOGRAPHY);
        }

        public static void ResetLeft(RichTextBox box)
        {
            if (box == null) return;
            box.SelectionIndent = 0;
            box.SelectionHangingIndent = 0;
            box.SelectionCharOffset = 0;
            box.SelectionBackColor = box.BackColor;
            SetAlignment(box, PFA_LEFT);
        }

        private static void SetAlignment(RichTextBox box, short align)
        {
            if (!box.IsHandleCreated) return;
            PARAFORMAT2 pf = new PARAFORMAT2();
            pf.cbSize = Marshal.SizeOf(typeof(PARAFORMAT2));
            pf.dwMask = PFM_ALIGNMENT;
            pf.wAlignment = align;
            SendMessage(box.Handle, EM_SETPARAFORMAT, IntPtr.Zero, ref pf);
        }

        private struct Style
        {
            public bool Bold;
            public bool Italic;
            public bool Strike;
            public bool Underline;
            public bool Code;
            public bool SmallCaps;
            public bool Math;
            public int Script;     // 0 = normal, 1 = super, -1 = sub
            public int Color;      // 1 = main, 2 = sub, 3 = accent, 4 = code, 6 = math
            public int HalfPts;    // RTF \fs value (2 * pt)
        }

        private sealed class Block
        {
            public string Kind = "p"; // p, h1, h2, h3, bullet, number, quote, code, math
            public int Number;
            public string Text = "";
        }

        private static readonly Regex LatexDetect = new Regex(
            @"\\(begin|end|item|paragraph|section|subsection|subsubsection|textbf|textit|emph|textsc|texttt|textrm|mathrm|mathbf|mathcal|mathbb|text|ref|eqref|autoref|cref|Cref|cite|citep|citet|label|frac|dfrac|tfrac|sqrt|sum|prod|int|alpha|beta|gamma|delta|epsilon|varepsilon|theta|lambda|mu|pi|sigma|omega|tau|phi|varphi|psi|le|leq|ge|geq|ne|neq|approx|times|cdot|pm|to|rightarrow|leftarrow|infty|in|forall|exists|partial|nabla|hat|bar|tilde|vec|underline|sout|href|url|vspace|hspace|noindent)\b|\\[,;%&_]|\\\(|\\\[|[A-Za-z\u4E00-\u9FFF.]~\\(ref|eqref|cite|autoref|cref)",
            RegexOptions.Compiled);

        private static readonly Regex MdHeadingDetect = new Regex(@"(?m)^[ \t]{0,3}#{1,4}[ \t]+\S", RegexOptions.Compiled);
        private static readonly Regex MdBoldDetect = new Regex(@"\*\*[^*\r\n]+\*\*|__[^_\r\n]+__", RegexOptions.Compiled);
        private static readonly Regex MdCodeDetect = new Regex(@"```|`[^`\r\n]+`", RegexOptions.Compiled);
        private static readonly Regex MdBulletDetect = new Regex(@"(?m)^[ \t]*[-*+][ \t]+\S", RegexOptions.Compiled);
        private static readonly Regex MdNumberDetect = new Regex(@"(?m)^[ \t]*\d+\.[ \t]+\S", RegexOptions.Compiled);
        private static readonly Regex MdQuoteDetect = new Regex(@"(?m)^[ \t]*>[ \t]+\S", RegexOptions.Compiled);
        private static readonly Regex MdLinkDetect = new Regex(@"\[[^\]\r\n]+\]\(https?://[^\)\r\n]+\)", RegexOptions.Compiled);
        private static readonly Regex DisplayMathDetect = new Regex(@"\$\$[\s\S]+?\$\$", RegexOptions.Compiled);
        private static readonly Regex InlineMathDetect = new Regex(@"(?<!\\)\$(?!\s)([^$\r\n]*[\\_^=<>+\-*/{}A-Za-z][^$\r\n]*)(?<!\s)\$", RegexOptions.Compiled);

        private static readonly Dictionary<string, string> MathSymbols = BuildMathSymbols();
        private static readonly Dictionary<string, string> BlackboardChars = BuildBlackboardChars();
        private static readonly HashSet<string> StripNoArgCommands = new HashSet<string>(StringComparer.Ordinal)
        {
            "centering", "noindent", "smallskip", "medskip", "bigskip", "newpage", "clearpage",
            "pagebreak", "raggedright", "raggedleft", "hfill", "vfill", "small", "footnotesize",
            "scriptsize", "tiny", "normalsize", "large", "Large", "LARGE", "huge", "Huge",
            "toprule", "midrule", "bottomrule", "hline", "protect", "relax", "xspace"
        };
        private static readonly HashSet<string> StripOneArgCommands = new HashSet<string>(StringComparer.Ordinal)
        {
            "label", "vspace", "hspace", "setlength", "addtolength", "phantom", "vphantom", "hphantom",
            "pagestyle", "thispagestyle", "bibliographystyle", "bibliography", "usepackage", "documentclass"
        };
        private static readonly HashSet<string> MathSizingCommands = new HashSet<string>(StringComparer.Ordinal)
        {
            "left", "right", "big", "Big", "bigg", "Bigg", "bigl", "bigr", "Bigl", "Bigr",
            "biggl", "biggr", "Biggl", "Biggr", "middle", "limits", "nolimits", "displaystyle", "textstyle"
        };

        // True when text contains recognizable LaTeX or Markdown syntax (and avoids plain-prose
        // false positives such as "$50" or a single numbered sentence).
        public static bool HasMarkup(string text)
        {
            if (string.IsNullOrEmpty(text)) return false;
            if (text.IndexOf('\\') >= 0 && LatexDetect.IsMatch(text)) return true;
            if (MdHeadingDetect.IsMatch(text)) return true;
            if (MdBoldDetect.IsMatch(text)) return true;
            if (MdCodeDetect.IsMatch(text)) return true;
            if (MdBulletDetect.IsMatch(text)) return true;
            if (MdQuoteDetect.IsMatch(text)) return true;
            if (MdLinkDetect.IsMatch(text)) return true;
            if (DisplayMathDetect.IsMatch(text)) return true;
            if (InlineMathDetect.IsMatch(text)) return true;
            if (MdNumberDetect.Matches(text).Count >= 2) return true;
            return false;
        }

        // Applies text to a RichTextBox, rendering Markdown/LaTeX as RTF when renderMarkup is true
        // and the text contains markup, while preserving scroll position without flicker.
        // Justifies body paragraphs when justifyPlain is true (disabled for raw source, notices, errors).
        // Returns true when the text contains markup (so callers can show a Raw/Rendered toggle).
        public static bool ApplyTo(RichTextBox box, string text, Font bodyFont, Color color, bool renderMarkup)
        {
            return ApplyTo(box, text, bodyFont, color, renderMarkup, renderMarkup);
        }

        public static string CleanCopyText(string text)
        {
            if (string.IsNullOrEmpty(text)) return "";
            return Regex.Replace(text.Trim(), @"(?m)^(\u2022|\d+\.)\t", "$1 ");
        }

        private static bool HasCjk(string text)
        {
            if (string.IsNullOrEmpty(text)) return false;
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if ((c >= '\u4E00' && c <= '\u9FFF') || (c >= '\u3400' && c <= '\u4DBF') ||
                    (c >= '\u3040' && c <= '\u30FF') || (c >= '\uAC00' && c <= '\uD7AF'))
                    return true;
            }
            return false;
        }

        public static bool ApplyTo(RichTextBox box, string text, Font bodyFont, Color color, bool renderMarkup, bool justifyPlain)
        {
            text = text ?? "";
            bool hasMarkup = color == Ui.TextMain && HasMarkup(text);
            bool useRtf = renderMarkup && hasMarkup;
            bool handle = box.IsHandleCreated;
            Point scroll = Point.Empty;
            if (handle)
            {
                EnableTypography(box);
                SendMessage(box.Handle, EM_GETSCROLLPOS, IntPtr.Zero, ref scroll);
                SendMessage(box.Handle, WM_SETREDRAW, IntPtr.Zero, IntPtr.Zero);
            }
            try
            {
                bool rtfApplied = false;
                if (useRtf)
                {
                    try
                    {
                        box.Rtf = ToRtf(text, bodyFont.SizeInPoints, bodyFont.FontFamily.Name);
                        box.Select(0, 0);
                        rtfApplied = true;
                    }
                    catch (Exception) { rtfApplied = false; }
                }
                if (!rtfApplied)
                {
                    // Reset any RTF paragraph indents/highlights when switching back to plain/raw text.
                    box.Clear();
                    box.SelectionIndent = 0;
                    box.SelectionHangingIndent = 0;
                    box.SelectionCharOffset = 0;
                    box.SelectionBackColor = box.BackColor;
                    box.Text = text;
                    box.SelectAll();
                    box.SelectionIndent = 0;
                    box.SelectionHangingIndent = 0;
                    box.SelectionCharOffset = 0;
                    box.SelectionBackColor = box.BackColor;
                    box.SelectionColor = color;
                    box.SelectionFont = bodyFont;
                    short align = PFA_LEFT;
                    if (justifyPlain && color == Ui.TextMain)
                        align = HasCjk(text) ? PFA_FULL_INTERLETTER : PFA_JUSTIFY;
                    SetAlignment(box, align);
                    box.Select(0, 0);
                }
                if (handle) SendMessage(box.Handle, EM_SETSCROLLPOS, IntPtr.Zero, ref scroll);
            }
            finally
            {
                if (handle)
                {
                    SendMessage(box.Handle, WM_SETREDRAW, (IntPtr)1, IntPtr.Zero);
                    box.Invalidate();
                }
            }
            return hasMarkup;
        }

        // Renders Markdown and/or LaTeX text into an RTF document for RichTextBox.Rtf.
        public static string ToRtf(string raw, float baseFontPt, string fontFamily)
        {
            int baseHalf = Math.Max(14, (int)Math.Round(baseFontPt * 2f));
            List<Block> blocks = ParseBlocks(raw ?? "");

            StringBuilder rtf = new StringBuilder(Math.Max(512, (raw == null ? 0 : raw.Length * 4)));
            rtf.Append(@"{\rtf1\ansi\ansicpg936\deff0\nouicompat\uc1");
            rtf.Append(@"{\fonttbl{\f0\fnil\fcharset134 ");
            AppendRtfEscaped(rtf, string.IsNullOrEmpty(fontFamily) ? "Microsoft YaHei UI" : fontFamily);
            rtf.Append(@";}{\f1\fmodern\fcharset0 Consolas;}}");
            // Color table (1-indexed):
            // 1 = TextMain (#111827), 2 = TextSub (#6B7280), 3 = Accent (#2563EB),
            // 4 = CodeFg (#0F172A), 5 = CodeBg (#F1F5F9), 6 = MathFg (#1E3A8A)
            rtf.Append(@"{\colortbl;\red17\green24\blue39;\red107\green114\blue128;\red37\green99\blue235;\red15\green23\blue42;\red241\green245\blue249;\red30\green58\blue138;}");
            rtf.Append(@"\viewkind4\uc1");

            for (int i = 0; i < blocks.Count; i++)
            {
                Block b = blocks[i];
                if (i > 0) rtf.Append(@"\par ");
                bool isFirst = (i == 0);
                Style baseStyle = new Style
                {
                    Color = 1,
                    HalfPts = baseHalf
                };

                string justTag = HasCjk(b.Text) ? @"\qd" : @"\qj";
                if (b.Kind == "h1")
                {
                    rtf.Append(@"\pard\ql\li0\fi0\sa60");
                    if (!isFirst) rtf.Append(@"\sb120");
                    baseStyle.Bold = true;
                    baseStyle.HalfPts = baseHalf + 4;
                    EmitInline(rtf, b.Text, baseStyle);
                }
                else if (b.Kind == "h2")
                {
                    rtf.Append(@"\pard\ql\li0\fi0\sa50");
                    if (!isFirst) rtf.Append(@"\sb100");
                    baseStyle.Bold = true;
                    baseStyle.HalfPts = baseHalf + 2;
                    EmitInline(rtf, b.Text, baseStyle);
                }
                else if (b.Kind == "h3")
                {
                    rtf.Append(@"\pard\ql\li0\fi0\sa40");
                    if (!isFirst) rtf.Append(@"\sb80");
                    baseStyle.Bold = true;
                    EmitInline(rtf, b.Text, baseStyle);
                }
                else if (b.Kind == "bullet")
                {
                    rtf.Append(@"\pard").Append(justTag).Append(@"\tx300\li300\fi-180\sa50");
                    Style marker = baseStyle;
                    marker.Color = 3;
                    marker.Bold = true;
                    EmitTextRun(rtf, "\u2022\t", marker);
                    EmitInline(rtf, b.Text, baseStyle);
                }
                else if (b.Kind == "number")
                {
                    rtf.Append(@"\pard").Append(justTag).Append(@"\tx340\li340\fi-220\sa50");
                    Style marker = baseStyle;
                    marker.Color = 2;
                    marker.Bold = true;
                    EmitTextRun(rtf, b.Number + ".\t", marker);
                    EmitInline(rtf, b.Text, baseStyle);
                }
                else if (b.Kind == "quote")
                {
                    rtf.Append(@"\pard").Append(justTag).Append(@"\li260\fi0\sa60");
                    baseStyle.Color = 2;
                    EmitInline(rtf, b.Text, baseStyle);
                }
                else if (b.Kind == "code")
                {
                    rtf.Append(@"\pard\ql\li140\fi0\sa60");
                    Style codeStyle = baseStyle;
                    codeStyle.Code = true;
                    codeStyle.Color = 4;
                    codeStyle.HalfPts = Math.Max(14, baseHalf - 2);
                    string[] lines = b.Text.Split('\n');
                    for (int li = 0; li < lines.Length; li++)
                    {
                        if (li > 0) rtf.Append(@"\line ");
                        EmitTextRun(rtf, lines[li], codeStyle);
                    }
                }
                else if (b.Kind == "math")
                {
                    rtf.Append(@"\pard\ql\li200\fi0\sa60");
                    if (!isFirst) rtf.Append(@"\sb40");
                    Style mathStyle = baseStyle;
                    mathStyle.Math = true;
                    mathStyle.Color = 6;
                    EmitMath(rtf, b.Text, mathStyle);
                }
                else
                {
                    rtf.Append(@"\pard").Append(justTag).Append(@"\li0\fi0\sa80");
                    EmitInline(rtf, b.Text, baseStyle);
                }
            }

            // Terminate the final paragraph with \par so RICHEDIT50W applies its paragraph
            // formatting (indents, tab stops, justification) to the last block as well.
            if (blocks.Count > 0) rtf.Append(@"\par");
            rtf.Append("}");
            return rtf.ToString();
        }

        // ---- Block parser (handles fenced code, display math, LaTeX lists/headings, Markdown blocks) ----

        private static List<Block> ParseBlocks(string raw)
        {
            string normalized = raw.Replace("\r\n", "\n").Replace('\r', '\n');
            normalized = PreprocessLatexStructure(normalized);

            List<Block> blocks = new List<Block>();
            string[] lines = normalized.Split('\n');
            StringBuilder para = new StringBuilder();
            Block activeListBlock = null;

            Action flushPara = delegate ()
            {
                string t = para.ToString().Trim();
                para.Length = 0;
                if (t.Length > 0) blocks.Add(new Block { Kind = "p", Text = t });
                activeListBlock = null;
            };

            int i = 0;
            while (i < lines.Length)
            {
                string line = lines[i];
                string trimmed = line.Trim();

                // Fenced code block ```
                if (trimmed.StartsWith("```"))
                {
                    flushPara();
                    StringBuilder cb = new StringBuilder();
                    i++;
                    while (i < lines.Length && !lines[i].Trim().StartsWith("```"))
                    {
                        if (cb.Length > 0) cb.Append('\n');
                        cb.Append(lines[i]);
                        i++;
                    }
                    if (i < lines.Length) i++; // skip closing ```
                    blocks.Add(new Block { Kind = "code", Text = cb.ToString() });
                    continue;
                }

                // Display math block $$...$$ or \[...\]
                if (trimmed.StartsWith("$$") || trimmed.StartsWith(@"\["))
                {
                    bool isBracket = trimmed.StartsWith(@"\[");
                    string closeTok = isBracket ? @"\]" : "$$";
                    string afterOpen = trimmed.Substring(2);
                    int closePos = afterOpen.IndexOf(closeTok, StringComparison.Ordinal);
                    if (closePos >= 0)
                    {
                        flushPara();
                        string expr = afterOpen.Substring(0, closePos).Trim();
                        if (expr.Length > 0) blocks.Add(new Block { Kind = "math", Text = expr });
                        string rest = afterOpen.Substring(closePos + 2).Trim();
                        if (rest.Length > 0) para.Append(rest);
                        i++;
                        continue;
                    }
                    flushPara();
                    StringBuilder mb = new StringBuilder();
                    if (afterOpen.Trim().Length > 0) mb.Append(afterOpen.Trim());
                    i++;
                    while (i < lines.Length)
                    {
                        int endIdx = lines[i].IndexOf(closeTok, StringComparison.Ordinal);
                        if (endIdx >= 0)
                        {
                            string before = lines[i].Substring(0, endIdx).Trim();
                            if (before.Length > 0)
                            {
                                if (mb.Length > 0) mb.Append('\n');
                                mb.Append(before);
                            }
                            i++;
                            break;
                        }
                        if (mb.Length > 0) mb.Append('\n');
                        mb.Append(lines[i].Trim());
                        i++;
                    }
                    if (mb.Length > 0) blocks.Add(new Block { Kind = "math", Text = mb.ToString() });
                    continue;
                }

                // Blank line splits paragraphs
                if (trimmed.Length == 0)
                {
                    flushPara();
                    i++;
                    continue;
                }

                // Internal markers emitted by PreprocessLatexStructure
                if (trimmed == "\u0002/L\u0003")
                {
                    flushPara();
                    i++;
                    continue;
                }
                if (trimmed.StartsWith("\u0002B\u0003"))
                {
                    flushPara();
                    Block b = new Block { Kind = "bullet", Text = trimmed.Substring(3).Trim() };
                    blocks.Add(b);
                    activeListBlock = b;
                    i++;
                    continue;
                }
                if (trimmed.StartsWith("\u0002N"))
                {
                    int sep = trimmed.IndexOf('\u0003', 2);
                    if (sep > 2)
                    {
                        int num;
                        if (int.TryParse(trimmed.Substring(2, sep - 2), out num))
                        {
                            flushPara();
                            Block b = new Block { Kind = "number", Number = num, Text = trimmed.Substring(sep + 1).Trim() };
                            blocks.Add(b);
                            activeListBlock = b;
                            i++;
                            continue;
                        }
                    }
                }
                if (trimmed.StartsWith("\u0002H"))
                {
                    int sep = trimmed.IndexOf('\u0003', 2);
                    if (sep == 3)
                    {
                        flushPara();
                        string hKind = "h" + trimmed[2];
                        blocks.Add(new Block { Kind = hKind, Text = trimmed.Substring(4).Trim() });
                        i++;
                        continue;
                    }
                }
                if (trimmed.StartsWith("\u0002M\u0003"))
                {
                    flushPara();
                    StringBuilder mb = new StringBuilder(trimmed.Substring(3));
                    i++;
                    while (i < lines.Length && lines[i] != "\u0002/M\u0003")
                    {
                        if (mb.Length > 0) mb.Append('\n');
                        mb.Append(lines[i]);
                        i++;
                    }
                    if (i < lines.Length) i++;
                    blocks.Add(new Block { Kind = "math", Text = mb.ToString().Trim() });
                    continue;
                }

                // Markdown headings: #, ##, ###, ####
                Match hm = Regex.Match(trimmed, @"^(#{1,4})\s+(.+)$");
                if (hm.Success)
                {
                    flushPara();
                    int lvl = Math.Min(3, hm.Groups[1].Value.Length);
                    blocks.Add(new Block { Kind = "h" + lvl, Text = hm.Groups[2].Value.Trim() });
                    i++;
                    continue;
                }

                // Markdown horizontal rule
                if (Regex.IsMatch(trimmed, @"^([-*_])\1{2,}$"))
                {
                    flushPara();
                    i++;
                    continue;
                }

                // Markdown bullet list (- / * / + / •)
                Match bm = Regex.Match(trimmed, @"^[-*+\u2022]\s+(.+)$");
                if (bm.Success)
                {
                    flushPara();
                    Block b = new Block { Kind = "bullet", Text = bm.Groups[1].Value.Trim() };
                    blocks.Add(b);
                    activeListBlock = b;
                    i++;
                    continue;
                }

                // Markdown ordered list (1. item)
                Match nm = Regex.Match(trimmed, @"^(\d+)\.\s+(.+)$");
                if (nm.Success)
                {
                    int num;
                    if (int.TryParse(nm.Groups[1].Value, out num))
                    {
                        flushPara();
                        Block b = new Block { Kind = "number", Number = num, Text = nm.Groups[2].Value.Trim() };
                        blocks.Add(b);
                        activeListBlock = b;
                        i++;
                        continue;
                    }
                }

                // Markdown blockquote (> text)
                Match qm = Regex.Match(trimmed, @"^>\s?(.*)$");
                if (qm.Success)
                {
                    flushPara();
                    blocks.Add(new Block { Kind = "quote", Text = qm.Groups[1].Value.Trim() });
                    i++;
                    continue;
                }

                // Wrapped continuation line inside a list item (no blank line between lines)
                if (activeListBlock != null)
                {
                    if (activeListBlock.Text.Length > 0)
                    {
                        char prev = activeListBlock.Text[activeListBlock.Text.Length - 1];
                        char next = trimmed[0];
                        if (!(TextUtil.IsCjk(prev) && TextUtil.IsCjk(next))) activeListBlock.Text += " ";
                    }
                    activeListBlock.Text += trimmed;
                    i++;
                    continue;
                }

                // Regular paragraph line (merge wrapped lines cleanly)
                if (para.Length > 0)
                {
                    char prev = para[para.Length - 1];
                    char next = trimmed[0];
                    if (!(TextUtil.IsCjk(prev) && TextUtil.IsCjk(next))) para.Append(' ');
                }
                para.Append(trimmed);
                i++;
            }
            flushPara();
            return blocks;
        }

        // Expands LaTeX structural environments (\begin{itemize}[...], \item, \section, \paragraph,
        // \begin{equation}, etc.) into clean block lines before Markdown block parsing runs.
        private static string PreprocessLatexStructure(string text)
        {
            if (text.IndexOf('\\') < 0) return text;

            StringBuilder sb = new StringBuilder(text.Length);
            Stack<int> listCounters = new Stack<int>(); // -1 = bullet (itemize/description), >= 0 = enumerate
            int i = 0;
            bool inCodeFence = false;

            while (i < text.Length)
            {
                // Preserve fenced code blocks untouched
                if ((i == 0 || text[i - 1] == '\n') && StartsWithAt(text, i, "```"))
                {
                    inCodeFence = !inCodeFence;
                    int nl = text.IndexOf('\n', i);
                    if (nl < 0) { sb.Append(text.Substring(i)); break; }
                    sb.Append(text, i, nl - i + 1);
                    i = nl + 1;
                    continue;
                }
                if (inCodeFence)
                {
                    sb.Append(text[i++]);
                    continue;
                }

                // Full-line LaTeX comments starting with %
                if ((i == 0 || text[i - 1] == '\n') && text[i] == '%')
                {
                    int nl = text.IndexOf('\n', i);
                    if (nl < 0) break;
                    i = nl + 1;
                    continue;
                }

                if (text[i] != '\\')
                {
                    sb.Append(text[i++]);
                    continue;
                }

                // Read command name
                int cmdStart = i + 1;
                if (cmdStart >= text.Length || !char.IsLetter(text[cmdStart]))
                {
                    sb.Append(text[i++]);
                    continue;
                }
                int cmdEnd = cmdStart;
                while (cmdEnd < text.Length && char.IsLetter(text[cmdEnd])) cmdEnd++;
                string cmd = text.Substring(cmdStart, cmdEnd - cmdStart);
                int afterCmd = cmdEnd;
                if (afterCmd < text.Length && text[afterCmd] == '*') afterCmd++;

                // \begin{env}
                if (cmd == "begin")
                {
                    string env;
                    int nextIdx;
                    if (TryReadBraceArg(text, afterCmd, out env, out nextIdx))
                    {
                        string envClean = env.Trim().TrimEnd('*');
                        // Skip optional [...] layout arguments like [nosep,leftmargin=1.1em,before={...}]
                        nextIdx = SkipOptionalBracketArg(text, nextIdx);

                        if (envClean == "itemize" || envClean == "description")
                        {
                            listCounters.Push(-1);
                            EnsureNewline(sb);
                            i = nextIdx;
                            continue;
                        }
                        if (envClean == "enumerate")
                        {
                            listCounters.Push(0);
                            EnsureNewline(sb);
                            i = nextIdx;
                            continue;
                        }
                        if (envClean == "equation" || envClean == "align" || envClean == "gather" ||
                            envClean == "multline" || envClean == "eqnarray")
                        {
                            string endTag = @"\end{" + env.Trim() + "}";
                            int endPos = text.IndexOf(endTag, nextIdx, StringComparison.Ordinal);
                            EnsureNewline(sb);
                            sb.Append("\u0002M\u0003");
                            if (endPos >= 0)
                            {
                                sb.Append(text, nextIdx, endPos - nextIdx);
                                sb.Append("\n\u0002/M\u0003\n");
                                i = endPos + endTag.Length;
                            }
                            else
                            {
                                sb.Append(text.Substring(nextIdx));
                                sb.Append("\n\u0002/M\u0003\n");
                                i = text.Length;
                            }
                            continue;
                        }
                        if (envClean == "abstract" || envClean == "quote" || envClean == "quotation" ||
                            envClean == "center" || envClean == "figure" || envClean == "table" ||
                            envClean == "minipage" || envClean == "document")
                        {
                            // Skip optional extra {width} arg for minipage/tabular-like wrappers
                            if (envClean == "minipage")
                            {
                                string dummy;
                                TryReadBraceArg(text, nextIdx, out dummy, out nextIdx);
                            }
                            EnsureNewline(sb);
                            i = nextIdx;
                            continue;
                        }
                    }
                }

                // \end{env}
                if (cmd == "end")
                {
                    string env;
                    int nextIdx;
                    if (TryReadBraceArg(text, afterCmd, out env, out nextIdx))
                    {
                        string envClean = env.Trim().TrimEnd('*');
                        if (envClean == "itemize" || envClean == "enumerate" || envClean == "description")
                        {
                            if (listCounters.Count > 0) listCounters.Pop();
                            EnsureNewline(sb);
                            sb.Append("\u0002/L\u0003\n");
                            i = nextIdx;
                            continue;
                        }
                        if (envClean == "abstract" || envClean == "quote" || envClean == "quotation" ||
                            envClean == "center" || envClean == "figure" || envClean == "table" ||
                            envClean == "minipage" || envClean == "document")
                        {
                            EnsureNewline(sb);
                            i = nextIdx;
                            continue;
                        }
                    }
                }

                // \item [optional label]
                if (cmd == "item")
                {
                    EnsureNewline(sb);
                    string optLabel;
                    int nextIdx = afterCmd;
                    bool hasOpt = TryReadBracketArg(text, nextIdx, out optLabel, out nextIdx);
                    if (listCounters.Count > 0 && listCounters.Peek() >= 0)
                    {
                        int n = listCounters.Pop() + 1;
                        listCounters.Push(n);
                        sb.Append("\u0002N").Append(n).Append('\u0003');
                    }
                    else
                    {
                        sb.Append("\u0002B\u0003");
                    }
                    if (hasOpt && optLabel.Trim().Length > 0)
                    {
                        sb.Append(@"\textbf{").Append(optLabel.Trim()).Append("} ");
                    }
                    while (nextIdx < text.Length && (text[nextIdx] == ' ' || text[nextIdx] == '\t')) nextIdx++;
                    i = nextIdx;
                    continue;
                }

                // \section / \subsection / \subsubsection / \title
                if (cmd == "section" || cmd == "subsection" || cmd == "subsubsection" || cmd == "title")
                {
                    int nextIdx = SkipOptionalBracketArg(text, afterCmd);
                    string arg;
                    if (TryReadBraceArg(text, nextIdx, out arg, out nextIdx))
                    {
                        EnsureNewline(sb);
                        int lvl = (cmd == "section" || cmd == "title") ? 1 : (cmd == "subsection" ? 2 : 3);
                        sb.Append("\u0002H").Append(lvl).Append('\u0003').Append(arg.Trim()).Append('\n');
                        i = nextIdx;
                        continue;
                    }
                }

                // \paragraph{...} / \subparagraph{...}: start paragraph with bold lead-in
                if (cmd == "paragraph" || cmd == "subparagraph")
                {
                    int nextIdx = SkipOptionalBracketArg(text, afterCmd);
                    string arg;
                    if (TryReadBraceArg(text, nextIdx, out arg, out nextIdx))
                    {
                        EnsureBlankLine(sb);
                        sb.Append(@"\textbf{").Append(arg.Trim()).Append("} ");
                        while (nextIdx < text.Length && (text[nextIdx] == ' ' || text[nextIdx] == '\t')) nextIdx++;
                        i = nextIdx;
                        continue;
                    }
                }

                // Strip pure layout/penalty commands
                if (StripNoArgCommands.Contains(cmd))
                {
                    i = afterCmd;
                    if (i < text.Length && text[i] == ' ') i++;
                    continue;
                }
                if (StripOneArgCommands.Contains(cmd))
                {
                    int nextIdx = SkipOptionalBracketArg(text, afterCmd);
                    string dummy;
                    if (TryReadBraceArg(text, nextIdx, out dummy, out nextIdx))
                    {
                        if (cmd == "setlength" || cmd == "addtolength")
                        {
                            string dummy2;
                            TryReadBraceArg(text, nextIdx, out dummy2, out nextIdx);
                        }
                        i = nextIdx;
                        continue;
                    }
                }
                if (cmd == "clubpenalty" || cmd == "widowpenalty")
                {
                    int nextIdx = afterCmd;
                    while (nextIdx < text.Length && (text[nextIdx] == ' ' || text[nextIdx] == '=' || char.IsDigit(text[nextIdx]))) nextIdx++;
                    i = nextIdx;
                    continue;
                }

                // Otherwise keep the command for the inline renderer
                sb.Append(text, i, afterCmd - i);
                i = afterCmd;
            }

            return sb.ToString();
        }

        // ---- Recursive inline Markdown + LaTeX renderer ----

        private static void EmitInline(StringBuilder rtf, string text, Style st)
        {
            int i = 0;
            StringBuilder buf = new StringBuilder();
            Action flush = delegate ()
            {
                if (buf.Length > 0) { EmitTextRun(rtf, buf.ToString(), st); buf.Length = 0; }
            };

            while (i < text.Length)
            {
                char c = text[i];

                // 1. LaTeX backslash sequences
                if (c == '\\')
                {
                    if (i + 1 >= text.Length) { buf.Append('\\'); i++; continue; }
                    char n = text[i + 1];

                    // Inline math \( ... \) or display math \[ ... \]
                    if (n == '(' || n == '[')
                    {
                        string close = n == '(' ? @"\)" : @"\]";
                        int end = text.IndexOf(close, i + 2, StringComparison.Ordinal);
                        if (end > i + 2)
                        {
                            flush();
                            Style ms = st;
                            ms.Math = true;
                            ms.Color = 6;
                            EmitMath(rtf, text.Substring(i + 2, end - (i + 2)), ms);
                            i = end + 2;
                            continue;
                        }
                    }

                    // Line break \\ or \\[len]
                    if (n == '\\')
                    {
                        flush();
                        rtf.Append(@"\line ");
                        i = SkipOptionalBracketArg(text, i + 2);
                        while (i < text.Length && text[i] == ' ') i++;
                        continue;
                    }

                    // Spacing and escaped punctuation
                    if (n == ',' || n == ';' || n == ':' || n == ' ')
                    {
                        buf.Append(' ');
                        i += 2;
                        continue;
                    }
                    if (n == '!')
                    {
                        i += 2;
                        continue;
                    }
                    if (n == '%' || n == '&' || n == '_' || n == '$' || n == '#' || n == '{' || n == '}')
                    {
                        buf.Append(n);
                        i += 2;
                        continue;
                    }

                    // Named LaTeX command
                    if (char.IsLetter(n))
                    {
                        int cmdStart = i + 1;
                        int cmdEnd = cmdStart;
                        while (cmdEnd < text.Length && char.IsLetter(text[cmdEnd])) cmdEnd++;
                        string cmd = text.Substring(cmdStart, cmdEnd - cmdStart);
                        int afterCmd = cmdEnd;
                        if (afterCmd < text.Length && text[afterCmd] == '*') afterCmd++;

                        if (cmd == "textbf" || cmd == "bf")
                        {
                            string arg; int nextIdx;
                            if (TryReadBraceArg(text, afterCmd, out arg, out nextIdx))
                            {
                                flush();
                                Style child = st; child.Bold = true;
                                EmitInline(rtf, arg, child);
                                i = nextIdx;
                                continue;
                            }
                        }
                        if (cmd == "textit" || cmd == "emph" || cmd == "it")
                        {
                            string arg; int nextIdx;
                            if (TryReadBraceArg(text, afterCmd, out arg, out nextIdx))
                            {
                                flush();
                                Style child = st; child.Italic = true;
                                EmitInline(rtf, arg, child);
                                i = nextIdx;
                                continue;
                            }
                        }
                        if (cmd == "textsc")
                        {
                            string arg; int nextIdx;
                            if (TryReadBraceArg(text, afterCmd, out arg, out nextIdx))
                            {
                                flush();
                                Style child = st; child.SmallCaps = true;
                                EmitInline(rtf, arg, child);
                                i = nextIdx;
                                continue;
                            }
                        }
                        if (cmd == "texttt" || cmd == "code")
                        {
                            string arg; int nextIdx;
                            if (TryReadBraceArg(text, afterCmd, out arg, out nextIdx))
                            {
                                flush();
                                Style child = st; child.Code = true; child.Color = 4; child.HalfPts = Math.Max(14, st.HalfPts - 2);
                                EmitTextRun(rtf, arg, child);
                                i = nextIdx;
                                continue;
                            }
                        }
                        if (cmd == "underline")
                        {
                            string arg; int nextIdx;
                            if (TryReadBraceArg(text, afterCmd, out arg, out nextIdx))
                            {
                                flush();
                                Style child = st; child.Underline = true;
                                EmitInline(rtf, arg, child);
                                i = nextIdx;
                                continue;
                            }
                        }
                        if (cmd == "sout")
                        {
                            string arg; int nextIdx;
                            if (TryReadBraceArg(text, afterCmd, out arg, out nextIdx))
                            {
                                flush();
                                Style child = st; child.Strike = true;
                                EmitInline(rtf, arg, child);
                                i = nextIdx;
                                continue;
                            }
                        }
                        if (cmd == "text" || cmd == "textrm" || cmd == "mbox" || cmd == "mathrm")
                        {
                            string arg; int nextIdx;
                            if (TryReadBraceArg(text, afterCmd, out arg, out nextIdx))
                            {
                                flush();
                                EmitInline(rtf, arg, st);
                                i = nextIdx;
                                continue;
                            }
                        }
                        if (cmd == "textcolor")
                        {
                            string colorArg, arg; int nextIdx;
                            if (TryReadBraceArg(text, afterCmd, out colorArg, out nextIdx) &&
                                TryReadBraceArg(text, nextIdx, out arg, out nextIdx))
                            {
                                flush();
                                EmitInline(rtf, arg, st);
                                i = nextIdx;
                                continue;
                            }
                        }
                        if (cmd == "href")
                        {
                            string urlArg, labelArg; int nextIdx;
                            if (TryReadBraceArg(text, afterCmd, out urlArg, out nextIdx) &&
                                TryReadBraceArg(text, nextIdx, out labelArg, out nextIdx))
                            {
                                flush();
                                Style child = st; child.Color = 3;
                                EmitInline(rtf, labelArg, child);
                                i = nextIdx;
                                continue;
                            }
                        }
                        if (cmd == "url")
                        {
                            string urlArg; int nextIdx;
                            if (TryReadBraceArg(text, afterCmd, out urlArg, out nextIdx))
                            {
                                flush();
                                Style child = st; child.Color = 3;
                                EmitTextRun(rtf, urlArg, child);
                                i = nextIdx;
                                continue;
                            }
                        }
                        if (cmd == "ref" || cmd == "eqref" || cmd == "autoref" || cmd == "cref" || cmd == "Cref" ||
                            cmd == "cite" || cmd == "citep" || cmd == "citet" || cmd == "citeauthor" || cmd == "citeyear")
                        {
                            int nextIdx = SkipOptionalBracketArg(text, afterCmd);
                            nextIdx = SkipOptionalBracketArg(text, nextIdx);
                            string key;
                            if (TryReadBraceArg(text, nextIdx, out key, out nextIdx))
                            {
                                flush();
                                Style tag = st;
                                tag.Color = 3;
                                tag.HalfPts = Math.Max(14, st.HalfPts - 2);
                                string display = cmd == "eqref" ? "(" + key.Trim() + ")" : "[" + key.Trim() + "]";
                                EmitTextRun(rtf, display, tag);
                                i = nextIdx;
                                continue;
                            }
                        }
                        if (cmd == "footnote")
                        {
                            string arg; int nextIdx;
                            if (TryReadBraceArg(text, afterCmd, out arg, out nextIdx))
                            {
                                flush();
                                Style fn = st; fn.Color = 2; fn.HalfPts = Math.Max(14, st.HalfPts - 2);
                                EmitTextRun(rtf, "（注：", fn);
                                EmitInline(rtf, arg, fn);
                                EmitTextRun(rtf, "）", fn);
                                i = nextIdx;
                                continue;
                            }
                        }
                        if (cmd == "quad" || cmd == "qquad")
                        {
                            buf.Append("  ");
                            i = afterCmd;
                            continue;
                        }
                        if (cmd == "newline")
                        {
                            flush();
                            rtf.Append(@"\line ");
                            i = afterCmd;
                            continue;
                        }
                        if (cmd == "textsuperscript" || cmd == "textsubscript")
                        {
                            string arg; int nextIdx;
                            if (TryReadBraceArg(text, afterCmd, out arg, out nextIdx))
                            {
                                flush();
                                Style child = st;
                                child.Script = cmd == "textsuperscript" ? 1 : -1;
                                child.HalfPts = Math.Max(12, st.HalfPts - 4);
                                EmitInline(rtf, arg, child);
                                i = nextIdx;
                                continue;
                            }
                        }
                        string sym;
                        if (MathSymbols.TryGetValue(cmd, out sym))
                        {
                            buf.Append(sym);
                            i = afterCmd;
                            if (i < text.Length && text[i] == ' ') i++;
                            continue;
                        }
                        // Unknown command with a single brace arg: unwrap cleanly instead of leaking raw \cmd{}
                        if (afterCmd < text.Length && text[afterCmd] == '{')
                        {
                            string arg; int nextIdx;
                            if (TryReadBraceArg(text, afterCmd, out arg, out nextIdx))
                            {
                                flush();
                                EmitInline(rtf, arg, st);
                                i = nextIdx;
                                continue;
                            }
                        }
                    }

                    buf.Append(c);
                    i++;
                    continue;
                }

                // 2. LaTeX non-breaking space ~ (convert to space when joining words/refs, keep in numeric ranges like 10~20)
                if (c == '~')
                {
                    bool prevIsWord = i > 0 && (char.IsLetter(text[i - 1]) || text[i - 1] == '.');
                    bool nextIsRefOrNum = i + 1 < text.Length && (text[i + 1] == '\\' || char.IsDigit(text[i + 1]) || char.IsLetter(text[i + 1]));
                    bool numericRange = i > 0 && char.IsDigit(text[i - 1]) && i + 1 < text.Length && char.IsDigit(text[i + 1]);
                    if (!numericRange && prevIsWord && nextIsRefOrNum)
                    {
                        buf.Append(' ');
                        i++;
                        continue;
                    }
                }

                // 3. Inline math $...$ (or $$...$$ inline)
                if (c == '$')
                {
                    bool dbl = i + 1 < text.Length && text[i + 1] == '$';
                    int start = i + (dbl ? 2 : 1);
                    int end = FindClosingDollar(text, start, dbl);
                    if (end > start)
                    {
                        string expr = text.Substring(start, end - start);
                        if (dbl || LooksLikeMathExpr(expr))
                        {
                            flush();
                            Style ms = st;
                            ms.Math = true;
                            ms.Color = 6;
                            EmitMath(rtf, expr, ms);
                            i = end + (dbl ? 2 : 1);
                            continue;
                        }
                    }
                }

                // 4. Inline code `...`
                if (c == '`')
                {
                    // LaTeX double opening quotes ``...''
                    if (i + 1 < text.Length && text[i + 1] == '`' && text.IndexOf("''", i + 2, StringComparison.Ordinal) > i + 2)
                    {
                        buf.Append('\u201C');
                        i += 2;
                        continue;
                    }
                    int end = text.IndexOf('`', i + 1);
                    if (end > i + 1)
                    {
                        flush();
                        Style cs = st;
                        cs.Code = true;
                        cs.Color = 4;
                        cs.HalfPts = Math.Max(14, st.HalfPts - 2);
                        EmitTextRun(rtf, text.Substring(i + 1, end - (i + 1)), cs);
                        i = end + 1;
                        continue;
                    }
                }

                // LaTeX double closing quotes ''
                if (c == '\'' && i + 1 < text.Length && text[i + 1] == '\'')
                {
                    buf.Append('\u201D');
                    i += 2;
                    continue;
                }

                // LaTeX dashes --- / --
                if (c == '-' && i + 2 < text.Length && text[i + 1] == '-' && text[i + 2] == '-')
                {
                    buf.Append('\u2014');
                    i += 3;
                    continue;
                }
                if (c == '-' && i + 1 < text.Length && text[i + 1] == '-' && (i == 0 || text[i - 1] != '-'))
                {
                    buf.Append('\u2013');
                    i += 2;
                    continue;
                }

                // 5. Markdown bold **...** or __...__
                if ((c == '*' || c == '_') && i + 1 < text.Length && text[i + 1] == c)
                {
                    string marker = c == '*' ? "**" : "__";
                    int end = text.IndexOf(marker, i + 2, StringComparison.Ordinal);
                    if (end > i + 2)
                    {
                        flush();
                        Style bs = st; bs.Bold = true;
                        EmitInline(rtf, text.Substring(i + 2, end - (i + 2)), bs);
                        i = end + 2;
                        continue;
                    }
                }

                // 6. Markdown strikethrough ~~...~~
                if (c == '~' && i + 1 < text.Length && text[i + 1] == '~')
                {
                    int end = text.IndexOf("~~", i + 2, StringComparison.Ordinal);
                    if (end > i + 2)
                    {
                        flush();
                        Style ss = st; ss.Strike = true;
                        EmitInline(rtf, text.Substring(i + 2, end - (i + 2)), ss);
                        i = end + 2;
                        continue;
                    }
                }

                // 7. Markdown italic *...*
                if (c == '*' && i + 1 < text.Length && !char.IsWhiteSpace(text[i + 1]))
                {
                    int end = text.IndexOf('*', i + 1);
                    if (end > i + 1 && !char.IsWhiteSpace(text[end - 1]))
                    {
                        flush();
                        Style it = st; it.Italic = true;
                        EmitInline(rtf, text.Substring(i + 1, end - (i + 1)), it);
                        i = end + 1;
                        continue;
                    }
                }

                // 8. Markdown link [label](url)
                if (c == '[')
                {
                    int rb = text.IndexOf(']', i + 1);
                    if (rb > i + 1 && rb + 1 < text.Length && text[rb + 1] == '(')
                    {
                        int rp = text.IndexOf(')', rb + 2);
                        if (rp > rb + 2)
                        {
                            string url = text.Substring(rb + 2, rp - (rb + 2));
                            if (url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                                url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                            {
                                flush();
                                Style ls = st; ls.Color = 3;
                                EmitInline(rtf, text.Substring(i + 1, rb - (i + 1)), ls);
                                i = rp + 1;
                                continue;
                            }
                        }
                    }
                }

                buf.Append(c);
                i++;
            }
            flush();
        }

        // ---- Lightweight LaTeX math renderer (Greek, operators, super/subscripts, \frac, \sqrt) ----

        private static void EmitMath(StringBuilder rtf, string expr, Style st)
        {
            int i = 0;
            StringBuilder buf = new StringBuilder();
            Action flush = delegate ()
            {
                if (buf.Length > 0) { EmitTextRun(rtf, buf.ToString(), st); buf.Length = 0; }
            };

            while (i < expr.Length)
            {
                char c = expr[i];

                // Alignment & line break inside align/matrix/cases
                if (c == '&')
                {
                    buf.Append("  ");
                    i++;
                    continue;
                }
                if (c == '\n')
                {
                    flush();
                    rtf.Append(@"\line ");
                    i++;
                    continue;
                }

                // Superscript ^ and subscript _
                if ((c == '^' || c == '_') && i + 1 < expr.Length)
                {
                    string arg; int nextIdx;
                    if (TryReadMathAtom(expr, i + 1, out arg, out nextIdx))
                    {
                        flush();
                        Style sc = st;
                        sc.Script = c == '^' ? 1 : -1;
                        sc.HalfPts = Math.Max(12, st.HalfPts - 4);
                        EmitMath(rtf, arg, sc);
                        i = nextIdx;
                        continue;
                    }
                }

                // Grouping braces { ... } inside math
                if (c == '{')
                {
                    string arg; int nextIdx;
                    if (TryReadBraceArg(expr, i, out arg, out nextIdx))
                    {
                        flush();
                        EmitMath(rtf, arg, st);
                        i = nextIdx;
                        continue;
                    }
                }

                if (c == '\\')
                {
                    if (i + 1 >= expr.Length) { i++; continue; }
                    char n = expr[i + 1];
                    if (n == '\\')
                    {
                        flush();
                        rtf.Append(@"\line ");
                        i = SkipOptionalBracketArg(expr, i + 2);
                        continue;
                    }
                    if (n == ',' || n == ';' || n == ':' || n == ' ')
                    {
                        buf.Append(' ');
                        i += 2;
                        continue;
                    }
                    if (n == '!')
                    {
                        i += 2;
                        continue;
                    }
                    if (n == '|')
                    {
                        buf.Append('\u2016');
                        i += 2;
                        continue;
                    }
                    if (n == '{' || n == '}' || n == '%' || n == '_' || n == '&' || n == '#')
                    {
                        buf.Append(n);
                        i += 2;
                        continue;
                    }

                    if (char.IsLetter(n))
                    {
                        int cs = i + 1, ce = cs;
                        while (ce < expr.Length && char.IsLetter(expr[ce])) ce++;
                        string cmd = expr.Substring(cs, ce - cs);
                        int next = ce;

                        if (MathSizingCommands.Contains(cmd))
                        {
                            // \left. or \right. is an invisible delimiter
                            if ((cmd == "left" || cmd == "right") && next < expr.Length && expr[next] == '.') next++;
                            i = next;
                            continue;
                        }
                        if (cmd == "begin" || cmd == "end")
                        {
                            string env; int ni;
                            if (TryReadBraceArg(expr, next, out env, out ni))
                            {
                                string ec = env.Trim();
                                if (cmd == "begin")
                                {
                                    if (ec == "pmatrix") buf.Append('(');
                                    else if (ec == "bmatrix") buf.Append('[');
                                    else if (ec == "Bmatrix" || ec == "cases") buf.Append('{');
                                    else if (ec == "vmatrix") buf.Append('|');
                                    else if (ec == "Vmatrix") buf.Append('\u2016');
                                    else if (ec == "array") { string colSpec; TryReadBraceArg(expr, ni, out colSpec, out ni); }
                                }
                                else
                                {
                                    if (ec == "pmatrix") buf.Append(')');
                                    else if (ec == "bmatrix") buf.Append(']');
                                    else if (ec == "Bmatrix") buf.Append('}');
                                    else if (ec == "vmatrix") buf.Append('|');
                                    else if (ec == "Vmatrix") buf.Append('\u2016');
                                }
                                i = ni;
                                continue;
                            }
                        }
                        if (cmd == "label" || cmd == "tag")
                        {
                            string dummy; int ni;
                            if (TryReadBraceArg(expr, next, out dummy, out ni))
                            {
                                if (cmd == "tag") buf.Append("  (").Append(dummy.Trim()).Append(')');
                                i = ni;
                                continue;
                            }
                        }
                        if (cmd == "frac" || cmd == "dfrac" || cmd == "tfrac")
                        {
                            string num, den; int ni;
                            if (TryReadMathAtom(expr, next, out num, out ni) &&
                                TryReadMathAtom(expr, ni, out den, out ni))
                            {
                                flush();
                                bool wrapNum = NeedsFractionParens(num);
                                bool wrapDen = NeedsFractionParens(den);
                                if (wrapNum) EmitTextRun(rtf, "(", st);
                                EmitMath(rtf, num, st);
                                if (wrapNum) EmitTextRun(rtf, ")", st);
                                EmitTextRun(rtf, "/", st);
                                if (wrapDen) EmitTextRun(rtf, "(", st);
                                EmitMath(rtf, den, st);
                                if (wrapDen) EmitTextRun(rtf, ")", st);
                                i = ni;
                                continue;
                            }
                        }
                        if (cmd == "sqrt")
                        {
                            string optRoot; int ni = next;
                            bool hasRoot = TryReadBracketArg(expr, ni, out optRoot, out ni);
                            string body;
                            if (TryReadMathAtom(expr, ni, out body, out ni))
                            {
                                flush();
                                if (hasRoot && optRoot.Trim().Length > 0)
                                {
                                    Style rs = st; rs.Script = 1; rs.HalfPts = Math.Max(12, st.HalfPts - 4);
                                    EmitMath(rtf, optRoot.Trim(), rs);
                                }
                                EmitTextRun(rtf, "\u221A", st);
                                bool wrap = body.Trim().Length > 1 && !body.Trim().StartsWith("\\");
                                if (wrap) EmitTextRun(rtf, "(", st);
                                EmitMath(rtf, body, st);
                                if (wrap) EmitTextRun(rtf, ")", st);
                                i = ni;
                                continue;
                            }
                        }
                        if (cmd == "mathbb")
                        {
                            string arg; int ni;
                            if (TryReadMathAtom(expr, next, out arg, out ni))
                            {
                                string bb;
                                if (BlackboardChars.TryGetValue(arg.Trim(), out bb)) buf.Append(bb);
                                else { flush(); Style bs = st; bs.Bold = true; EmitMath(rtf, arg, bs); }
                                i = ni;
                                continue;
                            }
                        }
                        if (cmd == "mathbf" || cmd == "boldsymbol" || cmd == "bm" || cmd == "textbf")
                        {
                            string arg; int ni;
                            if (TryReadMathAtom(expr, next, out arg, out ni))
                            {
                                flush();
                                Style bs = st; bs.Bold = true;
                                EmitMath(rtf, arg, bs);
                                i = ni;
                                continue;
                            }
                        }
                        if (cmd == "text" || cmd == "textrm" || cmd == "mathrm" || cmd == "operatorname" || cmd == "mbox")
                        {
                            string arg; int ni;
                            if (TryReadMathAtom(expr, next, out arg, out ni))
                            {
                                flush();
                                EmitInline(rtf, arg, st);
                                i = ni;
                                continue;
                            }
                        }
                        if (cmd == "mathcal" || cmd == "mathit" || cmd == "mathscr")
                        {
                            string arg; int ni;
                            if (TryReadMathAtom(expr, next, out arg, out ni))
                            {
                                flush();
                                Style it = st; it.Italic = true;
                                EmitMath(rtf, arg, it);
                                i = ni;
                                continue;
                            }
                        }
                        if (cmd == "hat" || cmd == "widehat" || cmd == "bar" || cmd == "overline" ||
                            cmd == "tilde" || cmd == "widetilde" || cmd == "vec" || cmd == "dot" || cmd == "ddot")
                        {
                            string arg; int ni;
                            if (TryReadMathAtom(expr, next, out arg, out ni))
                            {
                                flush();
                                EmitMath(rtf, arg, st);
                                char comb = cmd.Contains("hat") ? '\u0302'
                                    : (cmd == "bar" || cmd == "overline") ? '\u0304'
                                    : cmd.Contains("tilde") ? '\u0303'
                                    : cmd == "vec" ? '\u20D7'
                                    : cmd == "ddot" ? '\u0308' : '\u0307';
                                EmitTextRun(rtf, comb.ToString(), st);
                                i = ni;
                                continue;
                            }
                        }
                        if (cmd == "quad" || cmd == "qquad")
                        {
                            buf.Append("  ");
                            i = next;
                            continue;
                        }
                        string sym;
                        if (MathSymbols.TryGetValue(cmd, out sym))
                        {
                            buf.Append(sym);
                            i = next;
                            if (i < expr.Length && expr[i] == ' ' &&
                                (i + 1 >= expr.Length || "^_)],.;:".IndexOf(expr[i + 1]) >= 0))
                                i++;
                            continue;
                        }
                        // Common plain math functions (\sin, \cos, \log, \exp, \min, \max, \arg, \lim, \det, \Pr, ...)
                        buf.Append(cmd);
                        i = next;
                        continue;
                    }
                }

                buf.Append(c);
                i++;
            }
            flush();
        }

        // ---- RTF emission helpers ----

        private static void EmitTextRun(StringBuilder rtf, string text, Style st)
        {
            if (string.IsNullOrEmpty(text)) return;

            if (st.SmallCaps)
            {
                // Emulate LaTeX small caps cleanly in Microsoft YaHei UI: ASCII lowercase letters
                // become uppercase at ~0.85x size, while uppercase/digits/CJK stay at base size.
                Style scSmall = st;
                scSmall.SmallCaps = false;
                scSmall.HalfPts = Math.Max(14, st.HalfPts - 3);
                Style scNormal = st;
                scNormal.SmallCaps = false;
                StringBuilder chunk = new StringBuilder();
                bool chunkIsSmall = false;
                for (int i = 0; i < text.Length; i++)
                {
                    char ch = text[i];
                    bool isLowerAscii = ch >= 'a' && ch <= 'z';
                    char outCh = isLowerAscii ? char.ToUpperInvariant(ch) : ch;
                    if (chunk.Length > 0 && isLowerAscii != chunkIsSmall)
                    {
                        EmitTextRun(rtf, chunk.ToString(), chunkIsSmall ? scSmall : scNormal);
                        chunk.Length = 0;
                    }
                    chunkIsSmall = isLowerAscii;
                    chunk.Append(outCh);
                }
                if (chunk.Length > 0) EmitTextRun(rtf, chunk.ToString(), chunkIsSmall ? scSmall : scNormal);
                return;
            }

            rtf.Append('{');
            rtf.Append(st.Code ? @"\f1" : @"\f0");
            rtf.Append(@"\fs").Append(st.HalfPts);
            rtf.Append(@"\cf").Append(st.Color);
            if (st.Code) rtf.Append(@"\highlight5");
            if (st.Bold) rtf.Append(@"\b");
            if (st.Italic) rtf.Append(@"\i");
            if (st.Underline) rtf.Append(@"\ul");
            if (st.Strike) rtf.Append(@"\strike");
            if (st.Script > 0) rtf.Append(@"\super");
            else if (st.Script < 0) rtf.Append(@"\sub");
            rtf.Append(' ');
            AppendRtfEscaped(rtf, text);
            rtf.Append('}');
        }

        private static void AppendRtfEscaped(StringBuilder rtf, string text)
        {
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (c == '\\') rtf.Append(@"\\");
                else if (c == '{') rtf.Append(@"\{");
                else if (c == '}') rtf.Append(@"\}");
                else if (c == '\t') rtf.Append(@"\tab ");
                else if (c == '\n') rtf.Append(@"\line ");
                else if (c < 128) rtf.Append(c);
                else
                {
                    // RTF \u takes a signed 16-bit integer followed by a 1-char ANSI fallback ('?').
                    short code = unchecked((short)c);
                    rtf.Append(@"\u").Append(code).Append('?');
                }
            }
        }

        // ---- Scanning helpers ----

        private static bool StartsWithAt(string s, int idx, string prefix)
        {
            if (idx + prefix.Length > s.Length) return false;
            for (int j = 0; j < prefix.Length; j++) if (s[idx + j] != prefix[j]) return false;
            return true;
        }

        private static void EnsureNewline(StringBuilder sb)
        {
            if (sb.Length > 0 && sb[sb.Length - 1] != '\n') sb.Append('\n');
        }

        private static void EnsureBlankLine(StringBuilder sb)
        {
            if (sb.Length == 0) return;
            if (sb[sb.Length - 1] != '\n') sb.Append("\n\n");
            else if (sb.Length < 2 || sb[sb.Length - 2] != '\n') sb.Append('\n');
        }

        private static int SkipWhitespace(string s, int idx)
        {
            while (idx < s.Length && (s[idx] == ' ' || s[idx] == '\t' || s[idx] == '\n')) idx++;
            return idx;
        }

        private static bool TryReadBraceArg(string s, int idx, out string content, out int nextIdx)
        {
            content = "";
            nextIdx = idx;
            int p = SkipWhitespace(s, idx);
            if (p >= s.Length || s[p] != '{') return false;
            int depth = 1;
            int start = p + 1;
            p = start;
            while (p < s.Length && depth > 0)
            {
                if (s[p] == '\\' && p + 1 < s.Length) { p += 2; continue; }
                if (s[p] == '{') depth++;
                else if (s[p] == '}') depth--;
                p++;
            }
            if (depth == 0)
            {
                content = s.Substring(start, (p - 1) - start);
                nextIdx = p;
                return true;
            }
            // Streaming partial brace: gracefully show what has arrived so far
            content = s.Substring(start);
            nextIdx = s.Length;
            return true;
        }

        private static bool TryReadBracketArg(string s, int idx, out string content, out int nextIdx)
        {
            content = "";
            nextIdx = idx;
            int p = SkipWhitespace(s, idx);
            if (p >= s.Length || s[p] != '[') return false;
            int bracketDepth = 1;
            int braceDepth = 0;
            int start = p + 1;
            p = start;
            while (p < s.Length && bracketDepth > 0)
            {
                if (s[p] == '\\' && p + 1 < s.Length) { p += 2; continue; }
                if (s[p] == '{') braceDepth++;
                else if (s[p] == '}' && braceDepth > 0) braceDepth--;
                else if (braceDepth == 0 && s[p] == '[') bracketDepth++;
                else if (braceDepth == 0 && s[p] == ']') bracketDepth--;
                p++;
            }
            if (bracketDepth == 0)
            {
                content = s.Substring(start, (p - 1) - start);
                nextIdx = p;
                return true;
            }
            return false;
        }

        private static int SkipOptionalBracketArg(string s, int idx)
        {
            string dummy;
            int nextIdx;
            return TryReadBracketArg(s, idx, out dummy, out nextIdx) ? nextIdx : idx;
        }

        // Reads either a braced {...} group, a single \command, or a single character in math mode.
        private static bool TryReadMathAtom(string s, int idx, out string content, out int nextIdx)
        {
            content = "";
            nextIdx = idx;
            int p = SkipWhitespace(s, idx);
            if (p >= s.Length) return false;
            if (s[p] == '{') return TryReadBraceArg(s, p, out content, out nextIdx);
            if (s[p] == '\\' && p + 1 < s.Length)
            {
                if (char.IsLetter(s[p + 1]))
                {
                    int end = p + 1;
                    while (end < s.Length && char.IsLetter(s[end])) end++;
                    content = s.Substring(p, end - p);
                    nextIdx = end;
                    return true;
                }
                content = s.Substring(p, 2);
                nextIdx = p + 2;
                return true;
            }
            content = s[p].ToString();
            nextIdx = p + 1;
            return true;
        }

        private static int FindClosingDollar(string s, int start, bool dbl)
        {
            for (int i = start; i < s.Length; i++)
            {
                if (s[i] == '\\' && i + 1 < s.Length) { i++; continue; }
                if (s[i] == '$')
                {
                    if (dbl)
                    {
                        if (i + 1 < s.Length && s[i + 1] == '$') return i;
                    }
                    else
                    {
                        return i;
                    }
                }
            }
            return -1;
        }

        private static bool LooksLikeMathExpr(string expr)
        {
            if (string.IsNullOrEmpty(expr)) return false;
            if (char.IsWhiteSpace(expr[0]) || char.IsWhiteSpace(expr[expr.Length - 1])) return false;
            for (int i = 0; i < expr.Length; i++)
            {
                char c = expr[i];
                if (c == '\\' || c == '_' || c == '^' || c == '=' || c == '<' || c == '>' ||
                    c == '+' || c == '-' || c == '*' || c == '/' || c == '{' || c == '}' ||
                    (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z'))
                    return true;
            }
            return false;
        }

        private static bool NeedsFractionParens(string part)
        {
            string t = (part ?? "").Trim();
            if (t.Length <= 1) return false;
            if (t.StartsWith("(") && t.EndsWith(")")) return false;
            for (int i = 0; i < t.Length; i++)
            {
                char c = t[i];
                if (c == '+' || c == '-' || c == ' ') return true;
            }
            return false;
        }

        private static Dictionary<string, string> BuildMathSymbols()
        {
            return new Dictionary<string, string>(StringComparer.Ordinal)
            {
                // Lowercase Greek
                { "alpha", "\u03B1" }, { "beta", "\u03B2" }, { "gamma", "\u03B3" }, { "delta", "\u03B4" },
                { "epsilon", "\u03B5" }, { "varepsilon", "\u03B5" }, { "zeta", "\u03B6" }, { "eta", "\u03B7" },
                { "theta", "\u03B8" }, { "vartheta", "\u03D1" }, { "iota", "\u03B9" }, { "kappa", "\u03BA" },
                { "lambda", "\u03BB" }, { "mu", "\u03BC" }, { "nu", "\u03BD" }, { "xi", "\u03BE" },
                { "pi", "\u03C0" }, { "varpi", "\u03D6" }, { "rho", "\u03C1" }, { "varrho", "\u03F1" },
                { "sigma", "\u03C3" }, { "varsigma", "\u03C2" }, { "tau", "\u03C4" }, { "upsilon", "\u03C5" },
                { "phi", "\u03C6" }, { "varphi", "\u03C6" }, { "chi", "\u03C7" }, { "psi", "\u03C8" }, { "omega", "\u03C9" },
                // Uppercase Greek
                { "Gamma", "\u0393" }, { "Delta", "\u0394" }, { "Theta", "\u0398" }, { "Lambda", "\u039B" },
                { "Xi", "\u039E" }, { "Pi", "\u03A0" }, { "Sigma", "\u03A3" }, { "Upsilon", "\u03A5" },
                { "Phi", "\u03A6" }, { "Psi", "\u03A8" }, { "Omega", "\u03A9" },
                // Relations & operators
                { "times", "\u00D7" }, { "cdot", "\u00B7" }, { "cdots", "\u22EF" }, { "ldots", "\u2026" },
                { "dots", "\u2026" }, { "vdots", "\u22EE" }, { "ddots", "\u22F1" },
                { "pm", "\u00B1" }, { "mp", "\u2213" }, { "div", "\u00F7" }, { "ast", "\u2217" }, { "star", "\u22C6" },
                { "circ", "\u2218" }, { "bullet", "\u2022" }, { "oplus", "\u2295" }, { "otimes", "\u2297" },
                { "le", "\u2264" }, { "leq", "\u2264" }, { "ge", "\u2265" }, { "geq", "\u2265" },
                { "ne", "\u2260" }, { "neq", "\u2260" }, { "approx", "\u2248" }, { "equiv", "\u2261" },
                { "sim", "\u223C" }, { "simeq", "\u2243" }, { "cong", "\u2245" }, { "propto", "\u221D" },
                { "ll", "\u226A" }, { "gg", "\u226B" }, { "triangleq", "\u225C" },
                // Sets & logic
                { "in", "\u2208" }, { "notin", "\u2209" }, { "ni", "\u220B" },
                { "subset", "\u2282" }, { "subseteq", "\u2286" }, { "supset", "\u2283" }, { "supseteq", "\u2287" },
                { "cup", "\u222A" }, { "cap", "\u2229" }, { "setminus", "\u2216" },
                { "emptyset", "\u2205" }, { "varnothing", "\u2205" },
                { "forall", "\u2200" }, { "exists", "\u2203" }, { "neg", "\u00AC" }, { "lnot", "\u00AC" },
                { "land", "\u2227" }, { "wedge", "\u2227" }, { "lor", "\u2228" }, { "vee", "\u2228" },
                // Arrows
                { "to", "\u2192" }, { "rightarrow", "\u2192" }, { "longrightarrow", "\u27F6" },
                { "leftarrow", "\u2190" }, { "longleftarrow", "\u27F5" },
                { "leftrightarrow", "\u2194" }, { "uparrow", "\u2191" }, { "downarrow", "\u2193" },
                { "Rightarrow", "\u21D2" }, { "Leftarrow", "\u21D0" }, { "Leftrightarrow", "\u21D4" }, { "iff", "\u21D4" },
                { "mapsto", "\u21A6" }, { "implies", "\u21D2" },
                // Calculus & misc
                { "infty", "\u221E" }, { "partial", "\u2202" }, { "nabla", "\u2207" },
                { "sum", "\u2211" }, { "prod", "\u220F" }, { "int", "\u222B" }, { "iint", "\u222C" }, { "oint", "\u222E" },
                { "angle", "\u2220" }, { "perp", "\u22A5" }, { "parallel", "\u2225" }, { "degree", "\u00B0" },
                { "dagger", "\u2020" }, { "ddagger", "\u2021" }, { "ell", "\u2113" },
                { "top", "\u22A4" }, { "bot", "\u22A5" }, { "mid", "|" }, { "Vert", "\u2016" },
                { "langle", "\u27E8" }, { "rangle", "\u27E9" },
                { "lceil", "\u2308" }, { "rceil", "\u2309" }, { "lfloor", "\u230A" }, { "rfloor", "\u230B" },
                { "checkmark", "\u2713" }
            };
        }

        private static Dictionary<string, string> BuildBlackboardChars()
        {
            return new Dictionary<string, string>(StringComparer.Ordinal)
            {
                { "R", "\u211D" }, { "N", "\u2115" }, { "Z", "\u2124" }, { "Q", "\u211A" },
                { "C", "\u2102" }, { "H", "\u210D" }, { "P", "\u2119" }, { "E", "E" }
            };
        }
    }
}
