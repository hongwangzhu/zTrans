using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Text;
using System.Threading.Tasks;

namespace zTrans
{
    internal sealed class OcrWordBox
    {
        public string Text = "";
        public double X, Y, W, H;
    }

    internal sealed class OcrLineBox
    {
        public List<OcrWordBox> Words = new List<OcrWordBox>();
    }

    internal sealed class OcrOutput
    {
        public string Text = "";       // lines joined with \n, paragraphs with a blank line
        public string Language = "";   // language tag of the engine whose result was used
    }

    internal sealed class OcrException : Exception
    {
        public OcrException(string message) : base(message) { }
    }

    // Text recognition with the OCR engine built into Windows 10/11 (Windows.Media.Ocr).
    // All WinRT types are confined to WinRtOcr so that a missing API only fails the call,
    // not the whole program.
    internal static class OcrService
    {
        public static List<string> LanguageTags()
        {
            try { return WinRtOcr.LanguageTags(); }
            catch (Exception) { return new List<string>(); }
        }

        public static bool HasEnglish()
        {
            foreach (string t in LanguageTags()) if (t.StartsWith("en", StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        // e.g. "中文（简体）、英文（美国）"; used by the settings window.
        public static string DescribeLanguages()
        {
            List<string> names = new List<string>();
            try { names = WinRtOcr.LanguageNames(); }
            catch (Exception) { }
            return names.Count == 0 ? "无（Windows OCR 不可用）" : string.Join("、", names.ToArray());
        }

        // Runs on a worker thread; the bitmap is copied first, so the caller keeps ownership.
        public static Task<OcrOutput> RecognizeAsync(Bitmap image)
        {
            Bitmap prepared = Prepare(image);
            return Task.Run(delegate ()
            {
                try { return WinRtOcr.Recognize(prepared); }
                finally { prepared.Dispose(); }
            });
        }

        // Small crops are upscaled 2x (Windows OCR misses text under ~10 px) and padded, because
        // characters touching the image edge are often dropped.
        private static Bitmap Prepare(Bitmap src)
        {
            int factor = (src.Width < 1600 && src.Height < 1000) ? 2 : 1;
            int maxDim = 9000;
            while (factor > 1 && Math.Max(src.Width, src.Height) * factor > maxDim) factor--;
            int pad = 12 * factor;
            Bitmap dst = new Bitmap(src.Width * factor + pad * 2, src.Height * factor + pad * 2, PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(dst))
            {
                Color edge = src.GetPixel(0, 0);
                g.Clear(Color.FromArgb(255, edge.R, edge.G, edge.B));
                g.InterpolationMode = factor > 1 ? InterpolationMode.HighQualityBicubic : InterpolationMode.NearestNeighbor;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.DrawImage(src, new Rectangle(pad, pad, src.Width * factor, src.Height * factor),
                    new Rectangle(0, 0, src.Width, src.Height), GraphicsUnit.Pixel);
            }
            return dst;
        }

        // Turns engine lines into text. Within a line, words are joined with a space except
        // around CJK characters. With repairLatinGaps (the Chinese engine reading English), the
        // engine sometimes splits one word into pieces ("stu dy"), so a space is only inserted
        // when the visual gap is wider than 0.3 x the text height or 0.55 x the line's median
        // word gap (split pieces sit much closer than real word spaces). A vertical gap larger than
        // 0.8 x the line height starts a new paragraph.
        public static string Assemble(List<OcrLineBox> lines, bool repairLatinGaps)
        {
            List<double> lineHeights = new List<double>();
            foreach (OcrLineBox l in lines) if (l.Words.Count > 0) lineHeights.Add(TextHeight(l));
            double typicalLine = Median(lineHeights);

            StringBuilder sb = new StringBuilder();
            double prevBottom = double.NaN;
            foreach (OcrLineBox line in lines)
            {
                if (line.Words.Count == 0) continue;
                double top = double.MaxValue, bottom = double.MinValue;
                foreach (OcrWordBox w in line.Words)
                {
                    top = Math.Min(top, w.Y);
                    bottom = Math.Max(bottom, w.Y + w.H);
                }
                double h = TextHeight(line);
                double medianGap = MedianLatinGap(line);
                StringBuilder ls = new StringBuilder();
                OcrWordBox prev = null;
                foreach (OcrWordBox w in line.Words)
                {
                    string t = (w.Text ?? "").Trim();
                    if (t.Length == 0) continue;
                    if (prev != null && ls.Length > 0)
                    {
                        char a = ls[ls.Length - 1];
                        char b = t[0];
                        bool space;
                        if (TextUtil.IsCjk(a) || TextUtil.IsCjk(b)) space = false;
                        else if ("([{".IndexOf(a) >= 0 || ")]},.;:!?".IndexOf(b) >= 0) space = false; // "[ 12 ]" -> "[12]"
                        else if (repairLatinGaps)
                        {
                            double gap = w.X - (prev.X + prev.W);
                            space = gap > 0.3 * h || (medianGap > 0 && gap > 0.55 * medianGap);
                        }
                        else space = true;
                        if (space) ls.Append(' ');
                    }
                    ls.Append(t);
                    prev = w;
                }
                if (ls.Length == 0) continue;
                if (sb.Length > 0)
                {
                    bool paragraph = !double.IsNaN(prevBottom) && typicalLine > 0 && top - prevBottom > 0.8 * typicalLine;
                    sb.Append(paragraph ? "\n\n" : "\n");
                }
                sb.Append(ls.ToString());
                prevBottom = bottom;
            }
            string text = sb.ToString();
            if (repairLatinGaps) text = AsciiPunctuation(text);
            return text;
        }

        // Median horizontal gap between neighbouring non-CJK words (0 with fewer than 3 gaps,
        // where a median says nothing about which gaps are real spaces).
        private static double MedianLatinGap(OcrLineBox line)
        {
            List<double> gaps = new List<double>();
            for (int i = 1; i < line.Words.Count; i++)
            {
                OcrWordBox a = line.Words[i - 1], b = line.Words[i];
                string at = (a.Text ?? "").Trim(), bt = (b.Text ?? "").Trim();
                if (at.Length == 0 || bt.Length == 0) continue;
                if (TextUtil.IsCjk(at[at.Length - 1]) || TextUtil.IsCjk(bt[0])) continue;
                gaps.Add(b.X - (a.X + a.W));
            }
            return gaps.Count >= 3 ? Median(gaps) : 0;
        }

        // Height of the letters in a line: median over words that contain a letter or digit,
        // so that tiny punctuation boxes do not drag it down.
        private static double TextHeight(OcrLineBox line)
        {
            List<double> hs = new List<double>();
            double max = 0;
            foreach (OcrWordBox w in line.Words)
            {
                max = Math.Max(max, w.H);
                foreach (char c in w.Text ?? "")
                {
                    if (char.IsLetterOrDigit(c)) { hs.Add(w.H); break; }
                }
            }
            return hs.Count > 0 ? Median(hs) : max;
        }

        private static double Median(List<double> values)
        {
            if (values.Count == 0) return 0;
            List<double> v = new List<double>(values);
            v.Sort();
            return v[v.Count / 2];
        }

        // The Chinese engine emits full-width punctuation even inside English text. Only
        // punctuation that directly follows a non-space ASCII character is converted, so Chinese
        // sentences keep their own punctuation.
        private static string AsciiPunctuation(string text)
        {
            StringBuilder sb = new StringBuilder(text.Length);
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                char prev = i > 0 ? text[i - 1] : ' ';
                bool afterLatin = prev < 128 && !char.IsWhiteSpace(prev);
                if (afterLatin && c >= '\uFF01' && c <= '\uFF5E') sb.Append((char)(c - 0xFEE0));
                else if (afterLatin && c == '\u3002') sb.Append('.');
                else if (afterLatin && c == '\u3001') sb.Append(',');
                else sb.Append(c);
            }
            return sb.ToString();
        }
    }

    internal static class WinRtOcr
    {
        public static List<string> LanguageTags()
        {
            List<string> tags = new List<string>();
            foreach (Windows.Globalization.Language l in Windows.Media.Ocr.OcrEngine.AvailableRecognizerLanguages) tags.Add(l.LanguageTag);
            return tags;
        }

        public static List<string> LanguageNames()
        {
            List<string> names = new List<string>();
            foreach (Windows.Globalization.Language l in Windows.Media.Ocr.OcrEngine.AvailableRecognizerLanguages) names.Add(l.DisplayName);
            return names;
        }

        private static Windows.Media.Ocr.OcrEngine Create(string prefix)
        {
            foreach (Windows.Globalization.Language l in Windows.Media.Ocr.OcrEngine.AvailableRecognizerLanguages)
            {
                if (l.LanguageTag.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    return Windows.Media.Ocr.OcrEngine.TryCreateFromLanguage(l);
            }
            return null;
        }

        // Prefers the Chinese engine when the text is mostly Chinese, otherwise the English one;
        // with only the Chinese engine installed, English is read by it with gap repair.
        public static OcrOutput Recognize(Bitmap bmp)
        {
            Windows.Media.Ocr.OcrEngine zh = Create("zh");
            Windows.Media.Ocr.OcrEngine en = Create("en");
            Windows.Graphics.Imaging.SoftwareBitmap sb = ToSoftwareBitmap(bmp);
            try
            {
                OcrOutput o = new OcrOutput();
                if (zh != null)
                {
                    o.Text = OcrService.Assemble(Lines(Wait(zh.RecognizeAsync(sb))), true);
                    o.Language = zh.RecognizerLanguage.LanguageTag;
                    if (en == null || TextUtil.IsMostlyChinese(o.Text)) return o;
                }
                if (en == null)
                {
                    Windows.Media.Ocr.OcrEngine any = Windows.Media.Ocr.OcrEngine.TryCreateFromUserProfileLanguages();
                    if (any == null) throw new OcrException("本机没有可用的 Windows OCR 语言包。");
                    en = any;
                }
                o.Text = OcrService.Assemble(Lines(Wait(en.RecognizeAsync(sb))), false);
                o.Language = en.RecognizerLanguage.LanguageTag;
                return o;
            }
            finally
            {
                sb.Dispose();
            }
        }

        private static List<OcrLineBox> Lines(Windows.Media.Ocr.OcrResult r)
        {
            List<OcrLineBox> lines = new List<OcrLineBox>();
            foreach (Windows.Media.Ocr.OcrLine line in r.Lines)
            {
                OcrLineBox lb = new OcrLineBox();
                foreach (Windows.Media.Ocr.OcrWord w in line.Words)
                {
                    OcrWordBox wb = new OcrWordBox();
                    wb.Text = w.Text;
                    wb.X = w.BoundingRect.X;
                    wb.Y = w.BoundingRect.Y;
                    wb.W = w.BoundingRect.Width;
                    wb.H = w.BoundingRect.Height;
                    lb.Words.Add(wb);
                }
                lines.Add(lb);
            }
            return lines;
        }

        private static Windows.Graphics.Imaging.SoftwareBitmap ToSoftwareBitmap(Bitmap bmp)
        {
            byte[] png;
            using (MemoryStream ms = new MemoryStream())
            {
                bmp.Save(ms, ImageFormat.Png);
                png = ms.ToArray();
            }
            using (Windows.Storage.Streams.InMemoryRandomAccessStream ras = new Windows.Storage.Streams.InMemoryRandomAccessStream())
            {
                using (Windows.Storage.Streams.DataWriter dw = new Windows.Storage.Streams.DataWriter(ras))
                {
                    dw.WriteBytes(png);
                    Wait(dw.StoreAsync());
                    Wait(dw.FlushAsync());
                    dw.DetachStream();
                }
                ras.Seek(0);
                Windows.Graphics.Imaging.BitmapDecoder dec = Wait(Windows.Graphics.Imaging.BitmapDecoder.CreateAsync(ras));
                return Wait(dec.GetSoftwareBitmapAsync(Windows.Graphics.Imaging.BitmapPixelFormat.Bgra8,
                    Windows.Graphics.Imaging.BitmapAlphaMode.Premultiplied));
            }
        }

        // The in-box C# 5 compiler cannot await WinRT operations directly (the awaiter extension
        // lives in a reference assembly that is not installed), so block on a completion handler.
        // Only ever called on worker threads.
        private static T Wait<T>(Windows.Foundation.IAsyncOperation<T> op)
        {
            TaskCompletionSource<T> tcs = new TaskCompletionSource<T>();
            op.Completed = delegate (Windows.Foundation.IAsyncOperation<T> o, Windows.Foundation.AsyncStatus st)
            {
                if (st == Windows.Foundation.AsyncStatus.Completed) tcs.TrySetResult(o.GetResults());
                else if (st == Windows.Foundation.AsyncStatus.Error) tcs.TrySetException(o.ErrorCode);
                else tcs.TrySetCanceled();
            };
            try
            {
                return tcs.Task.Result;
            }
            catch (AggregateException ex)
            {
                throw new OcrException("文字识别失败：" + ex.InnerException.Message);
            }
        }
    }
}
