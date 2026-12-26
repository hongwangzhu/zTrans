using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace zTrans
{
    // Logic checks runnable without UI: zTrans.exe --selftest [apiKeyFile]
    // Results go to selftest.log next to the exe; the exit code is the number of failures.
    // With an API key file, also performs two live streaming requests (key is never logged).
    internal static class SelfTest
    {
        private static int failures;
        private static StringBuilder log = new StringBuilder();

        public static int Run(string apiKeyFile)
        {
            failures = 0;
            log = new StringBuilder();
            try
            {
                TestTextUtil();
                TestDoubleTap();
                TestWordBook();
                TestCache();
                TestConfig();
                TestHotKey();
                TestOcrAssembly();
                TestVisionHelpers();
                TestOcrLive();
                TestScreenCapture();
                TestManualInput();
                TestCustomLanguages();
                TestMarkupRenderer();
                TestWindowSizer();
                if (!string.IsNullOrEmpty(apiKeyFile)) TestLiveApi(apiKeyFile);
            }
            catch (Exception ex)
            {
                Fail("unexpected exception: " + ex);
            }
            log.AppendLine(failures == 0 ? "ALL PASSED" : failures + " FAILED");
            File.WriteAllText(Path.Combine(AppConfig.AppDir, "selftest.log"), log.ToString(), new UTF8Encoding(true));
            return failures;
        }

        private static void Check(bool ok, string name)
        {
            if (ok) log.AppendLine("PASS " + name);
            else Fail(name);
        }

        private static void Eq(string expected, string actual, string name)
        {
            if (expected == actual) log.AppendLine("PASS " + name);
            else Fail(name + "\n  expected: [" + expected + "]\n  actual:   [" + actual + "]");
        }

        private static void Fail(string msg)
        {
            failures++;
            log.AppendLine("FAIL " + msg);
        }

        // Visual check: renders each window with sample data and saves screenshots to outDir.
        // zTrans.exe --preview <outDir>
        public static int Preview(string outDir)
        {
            Directory.CreateDirectory(outDir);
            Pronouncer.Init();
            Point anchor = new Point(200, 200);

            PopupRequest s = new PopupRequest();
            s.Anchor = anchor;
            s.Kind = PromptKind.EnToZh;
            s.Query = "Transformers have become the de facto architecture for sequence modeling, owing to their ability to capture long-range dependencies [12].";
            s.Truncated = true;
            s.MaxChars = 5000;
            Shot(PopupForm.ShowWithResult(s, null,
                "由于能够捕捉长程依赖关系 [12]，Transformer 已成为序列建模事实上的标准架构（de facto architecture）。"), outDir, "popup_sentence.png");

            string tmp = Path.Combine(Path.GetTempPath(), "qt_preview_" + Guid.NewGuid().ToString("N") + ".csv");
            PopupRequest longReq = new PopupRequest();
            longReq.Anchor = new Point(200, 900);
            longReq.Kind = PromptKind.EnToZh;
            longReq.Query = "long";
            StringBuilder longText = new StringBuilder();
            for (int i = 0; i < 4; i++)
                longText.Append("近年来，大语言模型（Large Language Model, LLM）在自然语言处理的诸多任务上取得了显著进展。然而，这些模型的推理开销巨大，限制了其在资源受限设备上的部署。为此，我们提出了一种轻量级的注意力机制，在保持精度的同时显著降低了计算量。\n\n");
            Shot(PopupForm.ShowWithResult(longReq, null, longText.ToString()), outDir, "popup_long.png");

            // Preview wide rounded shape and tall sidebar shape
            AppConfig roundCfg = new AppConfig();
            roundCfg.PopupWidth = 680;
            roundCfg.PopupHeight = 260;
            roundCfg.WindowCorner = WindowCornerStyle.Round;
            PopupRequest wideReq = new PopupRequest();
            wideReq.Anchor = new Point(160, 200);
            wideReq.Kind = PromptKind.EnToZh;
            wideReq.Query = "wide";
            Shot(PopupForm.ShowWithResult(wideReq, roundCfg, null, longText.ToString()), outDir, "popup_wide_round.png");

            AppConfig sideCfg = new AppConfig();
            sideCfg.PopupWidth = 360;
            sideCfg.PopupHeight = 560;
            sideCfg.WindowCorner = WindowCornerStyle.SmallRound;
            PopupRequest sideReq = new PopupRequest();
            sideReq.Anchor = new Point(160, 200);
            sideReq.Kind = PromptKind.EnToZh;
            sideReq.Query = "sidebar";
            Shot(PopupForm.ShowWithResult(sideReq, sideCfg, null, longText.ToString()), outDir, "popup_sidebar.png");
            try
            {
                WordBook wb = new WordBook(tmp);
                PopupRequest w = new PopupRequest();
                w.Anchor = anchor;
                w.Kind = PromptKind.Word;
                w.Query = "ablation";
                string reply = "音标：英 /əˈbleɪʃn/  美 /əˈbleɪʃn/\n释义：\nn. 消融（实验）；去除（通过移除模型组件评估其贡献）\nn. 烧蚀；切除\n例句：We performed an ablation study by removing the multi-head attention mechanism.\n译文：我们通过移除多头注意力机制进行了消融实验。";
                Shot(PopupForm.ShowWithResult(w, wb, reply), outDir, "popup_word.png");

                Shot(PopupForm.ShowNotice("未检测到选中文字", anchor, 60000), outDir, "popup_notice.png");

                wb.Add(TextUtil.ParseWordEntry("ablation", reply));
                ReviewForm rf = new ReviewForm(wb, new AppConfig());
                rf.StartPosition = FormStartPosition.Manual;
                rf.Location = new Point(100, 100);
                rf.Show();
                Shot(rf, outDir, "review_front.png", false);
                rf.Flip();
                Shot(rf, outDir, "review_back.png");
            }
            finally
            {
                if (File.Exists(tmp)) File.Delete(tmp);
            }

            SettingsForm sf = new SettingsForm(new AppConfig());
            sf.StartPosition = FormStartPosition.Manual;
            sf.Location = new Point(100, 100);
            sf.Show();
            // Rendered off-screen: a screen grab of this large window could include other apps' windows.
            for (int i = 0; i < 30; i++) { Application.DoEvents(); Thread.Sleep(20); }
            using (Bitmap bmp = new Bitmap(sf.Width, sf.Height))
            {
                sf.DrawToBitmap(bmp, new Rectangle(0, 0, sf.Width, sf.Height));
                bmp.Save(Path.Combine(outDir, "settings.png"), System.Drawing.Imaging.ImageFormat.Png);
            }
            sf.Close();

            PreviewScreenshot(outDir);
            PreviewManualInput(outDir);
            return 0;
        }

        private static void PreviewManualInput(string outDir)
        {
            Point loc = new Point(200, 200);
            InputForm empty = InputForm.ShowForPreview("", loc);
            DrawToFile(empty, outDir, "input_empty.png");

            InputForm sentence = InputForm.ShowResultForPreview(
                "我们提出了一种轻量级的注意力机制，在保持精度的同时显著降低了计算量。",
                PromptKind.ZhToEn,
                "We propose a lightweight attention mechanism that significantly reduces computational overhead while preserving accuracy.",
                null, loc);
            Shot(sentence, outDir, "input_result_sentence.png");

            InputForm word = InputForm.ShowResultForPreview(
                "ablation",
                PromptKind.Word,
                "音标：英 /əˈbleɪʃn/  美 /əˈbleɪʃn/\n释义：\nn. 消融（实验）；去除（通过移除模型组件评估其贡献）\n例句：We conducted an ablation study.\n译文：我们进行了消融实验。",
                null, loc);
            Shot(word, outDir, "input_result_word.png");
        }

        private static void DrawToFile(Form f, string dir, string name)
        {
            for (int i = 0; i < 20; i++) { Application.DoEvents(); Thread.Sleep(15); }
            using (Bitmap bmp = new Bitmap(f.Width, f.Height))
            {
                f.DrawToBitmap(bmp, new Rectangle(0, 0, f.Width, f.Height));
                bmp.Save(Path.Combine(dir, name), System.Drawing.Imaging.ImageFormat.Png);
            }
            f.Close();
        }

        // Screenshot-translation visuals: the selection overlay (rendered into a bitmap from a
        // synthetic "page"), an OCR popup with the editable original expanded, and a vision popup.
        private static void PreviewScreenshot(string outDir)
        {
            using (Bitmap page = new Bitmap(900, 420))
            {
                using (Graphics g = Graphics.FromImage(page))
                {
                    g.Clear(Color.White);
                    g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
                    using (Font f = new Font("Times New Roman", 15f))
                    {
                        string[] lines = {
                            "3.2 Ablation Study",
                            "To verify the contribution of each module, we conduct an ablation study on",
                            "the validation set. Removing the gated attention reduces the F1 score by",
                            "2.3 points, while the loss L = ∑ᵢ αᵢ ‖xᵢ − yᵢ‖² remains stable [12]." };
                        for (int i = 0; i < lines.Length; i++) g.DrawString(lines[i], f, Brushes.Black, 40, 60 + i * 34);
                    }
                }
                using (Bitmap overlay = new Bitmap(page.Width, page.Height))
                using (Graphics g = Graphics.FromImage(overlay))
                using (SolidBrush dim = new SolidBrush(Color.FromArgb(120, 0, 0, 0)))
                {
                    Rectangle label;
                    SnipForm.Render(g, page, new Rectangle(0, 0, page.Width, page.Height), new Rectangle(30, 90, 780, 112),
                        null, Ui.Scale, dim, out label);
                    overlay.Save(Path.Combine(outDir, "snip_overlay.png"), System.Drawing.Imaging.ImageFormat.Png);
                    g.Clear(Color.Black);
                    SnipForm.Render(g, page, new Rectangle(0, 0, page.Width, page.Height), Rectangle.Empty,
                        "拖动鼠标框选要翻译的区域    Esc / 右键取消    识别方式：Windows OCR", Ui.Scale, dim, out label);
                    overlay.Save(Path.Combine(outDir, "snip_hint.png"), System.Drawing.Imaging.ImageFormat.Png);
                }

                PopupRequest o = new PopupRequest();
                o.Kind = PromptKind.EnToZh;
                o.FromScreenshot = true;
                o.Image = new Bitmap(page);
                o.AnchorRect = new Rectangle(150, 150, 600, 90);
                o.Anchor = new Point(150, 240);
                o.OcrText = "To verify the contribution of each module, we conduct an ablation study on\nthe validation set. Removing the gated attention reduces the F1 score by\n2.3 points.";
                o.Query = TextUtil.CleanSelection(o.OcrText);
                PopupForm pf = PopupForm.ShowWithResult(o, null,
                    "为验证每个模块的贡献，我们在验证集上进行了消融实验（ablation study）。移除门控注意力（gated attention）后，F1 分数下降了 2.3 个百分点。");
                pf.ExpandOriginalForPreview();
                Shot(pf, outDir, "popup_screenshot_ocr.png");

                PopupRequest v = new PopupRequest();
                v.Kind = PromptKind.Screenshot;
                v.FromScreenshot = true;
                v.Image = new Bitmap(page);
                v.AnchorRect = new Rectangle(150, 150, 600, 90);
                v.Anchor = new Point(150, 240);
                Shot(PopupForm.ShowWithResult(v, null,
                    "3.2 消融实验（Ablation Study）\n\n为验证每个模块的贡献，我们在验证集上进行了消融实验。移除门控注意力后 F1 分数下降 2.3 个百分点，而损失 L = ∑ᵢ αᵢ ‖xᵢ − yᵢ‖² 保持稳定 [12]。"),
                    outDir, "popup_screenshot_vision.png");
            }
        }

        // A white strip with one line of black text, for OCR / vision checks.
        public static Bitmap RenderTextImage(string text, float pt)
        {
            using (Font f = new Font(TextUtil.IsMostlyChinese(text) ? Ui.FontFamilyName : "Segoe UI", pt))
            {
                Size s = TextRenderer.MeasureText(text, f);
                Bitmap b = new Bitmap(s.Width + 24, s.Height + 20);
                using (Graphics g = Graphics.FromImage(b))
                {
                    g.Clear(Color.White);
                    g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
                    g.DrawString(text, f, Brushes.Black, 12, 10);
                }
                return b;
            }
        }

        private static void Shot(Form f, string dir, string name)
        {
            Shot(f, dir, name, true);
        }

        private static void Shot(Form f, string dir, string name, bool close)
        {
            for (int i = 0; i < 30; i++) { Application.DoEvents(); Thread.Sleep(20); }
            Rectangle r = f.Bounds;
            using (Bitmap bmp = new Bitmap(r.Width, r.Height))
            {
                using (Graphics g = Graphics.FromImage(bmp)) g.CopyFromScreen(r.Location, Point.Empty, r.Size);
                bmp.Save(Path.Combine(dir, name), System.Drawing.Imaging.ImageFormat.Png);
            }
            if (close) f.Close();
        }

        private static void TestTextUtil()
        {
            Eq("This is a translation test of PDF text.\n\nNew paragraph here.",
                TextUtil.CleanSelection("This is a trans-\r\nlation test\r\nof PDF text.\r\n\r\nNew paragraph\nhere."), "clean: hyphen + line join + paragraph");
            Eq("A fine flow", TextUtil.CleanSelection("A \uFB01ne \uFB02ow"), "clean: ligatures");
            Eq("中文断行测试", TextUtil.CleanSelection("中文断行\n测试"), "clean: CJK join without space");
            Eq("state-of-the-art", TextUtil.CleanSelection("state-of-the-art"), "clean: keep inline hyphens");
            Eq("Self-Attention", TextUtil.CleanSelection("Self-\nAttention"), "clean: keep hyphen before capital");
            Eq("attached geometry", TextUtil.CleanSelection("at\u2010\ntached\ngeometry"), "clean: unicode hyphen U+2010 break");
            Eq("", TextUtil.CleanSelection(" \r\n \t "), "clean: whitespace only");

            Check(TextUtil.IsMostlyChinese("我们使用Transformer模型进行实验"), "zh: mixed Chinese sentence");
            Check(!TextUtil.IsMostlyChinese("We use the 模型 here in this paper to evaluate"), "zh: English with one term");
            Check(!TextUtil.IsMostlyChinese("Hello world"), "zh: plain English");

            Check(TextUtil.IsWordQuery("transformer"), "word: single");
            Check(TextUtil.IsWordQuery("\"Ablation,\""), "word: punctuation trimmed");
            Check(TextUtil.IsWordQuery("state-of-the-art"), "word: hyphenated");
            Check(TextUtil.IsWordQuery("large language model"), "word: 3-word phrase");
            Check(!TextUtil.IsWordQuery("a large language model"), "word: 4 words is a sentence");
            Check(!TextUtil.IsWordQuery("We propose a method."), "word: sentence");
            Check(!TextUtil.IsWordQuery("x_t = 3"), "word: formula");

            bool truncated;
            Eq("abc", TextUtil.Truncate("abcdef", 3, out truncated), "truncate: cut");
            Check(truncated, "truncate: flag");
            string emoji = "ab\uD83D\uDE00cd";
            Eq("ab", TextUtil.Truncate(emoji, 3, out truncated), "truncate: no split surrogate");

            WordEntry e = TextUtil.ParseWordEntry("ablation",
                "音标：/əˈbleɪʃn/\n释义：\nn. 消融（实验）；切除\nn. （冰川）消融\n例句：We conduct an ablation study to verify each module.\n译文：我们进行消融实验以验证每个模块。");
            Eq("/əˈbleɪʃn/", e.Phonetic, "parse: phonetic");
            Eq("n. 消融（实验）；切除\nn. （冰川）消融", e.Meaning, "parse: meaning lines");
            Eq("We conduct an ablation study to verify each module.", e.Example, "parse: example");
            Eq("我们进行消融实验以验证每个模块。", e.ExampleZh, "parse: example translation");
            WordEntry e2 = TextUtil.ParseWordEntry("in terms of", "**音标:** \n**释义:** prep. 就……而言\n**例句:** Good in terms of accuracy.\n**译文:** 在准确率方面表现好。");
            Eq("", e2.Phonetic, "parse: empty phonetic, ascii colon, markdown");
            Eq("prep. 就……而言", e2.Meaning, "parse: inline meaning");
            WordEntry e3 = TextUtil.ParseWordEntry("data", "音标：英 /ˈdeɪtə/  美 /ˈdeɪtə, ˈdætə/\n释义：\nn. 数据\n例句：The data are noisy.\n译文：数据带有噪声。");
            Eq("英 /ˈdeɪtə/  美 /ˈdeɪtə, ˈdætə/", e3.Phonetic, "parse: UK + US phonetic");
        }

        private static bool Feed(DoubleTapDetector d, string script)
        {
            // script items: "d162@0" key down vk at t, "u162@50" key up.
            bool triggered = false;
            foreach (string item in script.Split(' '))
            {
                bool down = item[0] == 'd';
                int at = item.IndexOf('@');
                uint vk = uint.Parse(item.Substring(1, at - 1));
                uint t = uint.Parse(item.Substring(at + 1));
                if (down) d.OnKeyDown(vk, t);
                else if (d.OnKeyUp(vk, t)) triggered = true;
            }
            return triggered;
        }

        private static void TestDoubleTap()
        {
            Check(Feed(new DoubleTapDetector(300), "d162@0 u162@60 d162@180 u162@230"), "tap: double left ctrl");
            Check(Feed(new DoubleTapDetector(300), "d163@0 u163@60 d162@180 u162@230"), "tap: right then left");
            Check(!Feed(new DoubleTapDetector(300), "d162@0 u162@60 d162@400 u162@450"), "tap: too slow");
            Check(!Feed(new DoubleTapDetector(300), "d162@0 d67@20 u67@40 u162@60 d162@150 u162@200"), "tap: ctrl+c then ctrl");
            Check(Feed(new DoubleTapDetector(300), "d162@0 d67@20 u67@40 u162@60 d162@150 u162@200 d162@300 u162@350"), "tap: after ctrl+c, clean double tap");
            Check(!Feed(new DoubleTapDetector(300), "d162@0 u162@500 d162@600 u162@650"), "tap: long hold is not a tap");
            Check(Feed(new DoubleTapDetector(300), "d162@0 d162@30 u162@80 d162@200 u162@250"), "tap: auto-repeat ignored");
            Check(!Feed(new DoubleTapDetector(300), "d162@0 u162@50 d65@100 u65@120 d162@150 u162@200"), "tap: other key between taps");
            DoubleTapDetector triple = new DoubleTapDetector(300);
            Check(Feed(triple, "d162@0 u162@50 d162@150 u162@200"), "tap: triple part 1");
            Check(!Feed(triple, "d162@300 u162@350"), "tap: third tap does not re-trigger");
            Check(Feed(new DoubleTapDetector(300), "d162@4294967200 u162@4294967250 d162@50 u162@100"), "tap: tick wrap-around");
            Check(Feed(new DoubleTapDetector(300), "d162@0 d162@2000 u162@2050 d162@2150 u162@2200"), "tap: recovers after missed key-up");
            Check(Feed(new DoubleTapDetector(300), "d162@0 d67@20 u67@40 d162@2000 u162@2050 d162@2150 u162@2200"), "tap: recovers after Ctrl+C with missed key-up");
            Check(Native.SelfInputExtraInfo != IntPtr.Zero, "tap: SelfInputExtraInfo tag non-zero");
        }

        private static void TestWordBook()
        {
            DateTime d0 = new DateTime(2026, 12, 14);
            WordEntry w = new WordEntry();
            w.Word = "ablation";
            int[] expectedDays = { 1, 2, 4, 7, 15, 30 };
            DateTime day = d0;
            for (int i = 0; i < expectedDays.Length; i++)
            {
                WordBook.ApplyRating(w, Rating.Known, day);
                DateTime due = WordBook.ParseDate(w.NextDue, DateTime.MinValue);
                Check((due - day).Days == expectedDays[i] && w.Stage == i + 1, "srs: known step " + (i + 1) + " -> +" + expectedDays[i] + "d");
                day = due;
            }
            WordBook.ApplyRating(w, Rating.Known, day);
            Eq(WordBook.MasteredMark, w.NextDue, "srs: mastered after 30-day interval");
            Check(!WordBook.IsDue(w, day.AddYears(1)), "srs: mastered never due");

            WordEntry f = new WordEntry();
            f.Stage = 3; // last interval was 4 days
            WordBook.ApplyRating(f, Rating.Fuzzy, d0);
            Check(f.Stage == 3 && WordBook.ParseDate(f.NextDue, DateTime.MinValue) == d0.AddDays(4), "srs: fuzzy repeats interval");
            WordBook.ApplyRating(f, Rating.Unknown, d0);
            Check(f.Stage == 0 && WordBook.ParseDate(f.NextDue, DateTime.MinValue) == d0.AddDays(1), "srs: unknown resets");

            Check(WordBook.ParseDate("2026/12/9", DateTime.MinValue) == new DateTime(2026, 12, 9), "date: Excel slash format");
            Check(WordBook.ParseDate("garbage", d0) == d0, "date: fallback");

            WordEntry tricky = new WordEntry();
            tricky.Word = "trade-off";
            tricky.Phonetic = "/ˈtreɪd ɒf/";
            tricky.Meaning = "n. 权衡，取舍\nn. 交换";
            tricky.Example = "There is a \"trade-off\" between speed, accuracy and memory.";
            tricky.ExampleZh = "速度、准确率和内存之间存在权衡。";
            tricky.Stage = 2;
            tricky.NextDue = "2026-12-20";
            List<WordEntry> list = new List<WordEntry>();
            list.Add(tricky);
            List<WordEntry> back = WordBook.Parse(WordBook.Serialize(list));
            Check(back.Count == 1, "csv: one row");
            if (back.Count == 1)
            {
                Eq(tricky.Meaning, back[0].Meaning, "csv: newline in field");
                Eq(tricky.Example, back[0].Example, "csv: quotes and commas");
                Check(back[0].Stage == 2 && back[0].NextDue == "2026-12-20", "csv: schedule columns");
            }

            string tmp = Path.Combine(Path.GetTempPath(), "qt_selftest_" + Guid.NewGuid().ToString("N") + ".csv");
            try
            {
                WordBook wb = new WordBook(tmp);
                WordEntry a = new WordEntry(); a.Word = "alpha"; a.Meaning = "n. 甲";
                WordEntry b = new WordEntry(); b.Word = "beta"; b.Meaning = "n. 乙";
                Check(wb.Add(a), "book: add new");
                Check(wb.Add(b), "book: add second");
                WordEntry dup = new WordEntry(); dup.Word = "ALPHA";
                Check(!wb.Add(dup), "book: duplicate rejected (case-insensitive)");
                Check(wb.DueCount(DateTime.Today) == 2, "book: new words due today");
                wb.Rate("alpha", Rating.Known, DateTime.Today);
                WordBook reopened = new WordBook(tmp);
                Check(reopened.DueCount(DateTime.Today) == 1 && reopened.Contains("beta"), "book: persisted after reopen");
                string text = File.ReadAllText(tmp, Encoding.UTF8);
                Check(text.StartsWith("单词,音标,释义,例句,例句译文,复习阶段,下次复习日"), "book: header");
                byte[] raw = File.ReadAllBytes(tmp);
                Check(raw.Length > 3 && raw[0] == 0xEF && raw[1] == 0xBB && raw[2] == 0xBF, "book: UTF-8 BOM for Excel");
            }
            finally
            {
                if (File.Exists(tmp)) File.Delete(tmp);
            }
        }

        private static void TestCache()
        {
            TranslationCache c = new TranslationCache(2);
            c.Put("a", "1"); c.Put("b", "2");
            string v;
            c.TryGet("a", out v);  // a becomes most recent
            c.Put("c", "3");       // evicts b
            Check(c.TryGet("a", out v) && v == "1", "cache: recent kept");
            Check(!c.TryGet("b", out v), "cache: LRU evicted");
            Check(c.Count == 2, "cache: capacity");
        }

        private static void TestConfig()
        {
            AppConfig c = new AppConfig();
            c.SetApiKey("sk-test-123");
            Check(c.ApiKeyEncrypted.Length > 0 && !c.ApiKeyEncrypted.Contains("sk-test"), "config: key not stored in plain text");
            Eq("sk-test-123", c.GetApiKey(), "config: DPAPI round trip");
            c.ApiKeyEncrypted = "bm90LWEta2V5";
            Eq("", c.GetApiKey(), "config: bad ciphertext -> empty");
            c.BaseUrl = "https://api.deepseek.com/";
            Eq("https://api.deepseek.com/chat/completions", c.ChatEndpoint(), "config: endpoint from base");
            c.BaseUrl = "https://x.example/v1/chat/completions";
            Eq("https://x.example/v1/chat/completions", c.ChatEndpoint(), "config: full endpoint kept");
            Check(c.IsBlacklisted("pycharm64") && c.IsBlacklisted("IDEA64.EXE") && !c.IsBlacklisted("chrome"), "config: blacklist");

            AppConfig v = new AppConfig();
            v.SetApiKey("sk-text");
            Eq("sk-text", v.GetVisionApiKey(), "config: vision reuses text key");
            Eq(v.Model, v.ForVision().Model, "config: vision reuses text model");
            v.VisionSameAsText = false;
            v.VisionBaseUrl = "https://dashscope.example/v1";
            v.VisionModel = "qwen-vl-max";
            v.SetVisionApiKey("sk-vision");
            Eq("sk-vision", v.GetVisionApiKey(), "config: separate vision key");
            AppConfig fv = v.ForVision();
            Check(fv.Model == "qwen-vl-max" && fv.ChatEndpoint() == "https://dashscope.example/v1/chat/completions" && fv.ExtraBody == "" && v.Model == AppConfig.DefaultModel,
                "config: separate vision endpoint, original untouched");
            Check(c.AutoCopy == AutoCopyMode.Source, "config: default AutoCopy is Source");
            Check(c.PopupWidth == AppConfig.DefaultPopupWidth && c.PopupHeight == 0 &&
                  c.InputWidth == AppConfig.DefaultInputWidth && c.InputHeight == 0 &&
                  c.WindowCorner == WindowCornerStyle.Sharp && c.RememberWindowSize,
                  "config: default window size & shape");
        }

        private static void TestWindowSizer()
        {
            Size s = new Size(440, 300);
            Check(WindowSizer.HitTestEdges(s, new Point(2, 150), 6, 12) == ResizeEdges.Left, "sizer: left edge");
            Check(WindowSizer.HitTestEdges(s, new Point(438, 150), 6, 12) == ResizeEdges.Right, "sizer: right edge");
            Check(WindowSizer.HitTestEdges(s, new Point(220, 2), 6, 12) == ResizeEdges.Top, "sizer: top edge");
            Check(WindowSizer.HitTestEdges(s, new Point(220, 298), 6, 12) == ResizeEdges.Bottom, "sizer: bottom edge");
            Check(WindowSizer.HitTestEdges(s, new Point(4, 4), 6, 12) == (ResizeEdges.Left | ResizeEdges.Top), "sizer: top-left corner");
            Check(WindowSizer.HitTestEdges(s, new Point(436, 4), 6, 12) == (ResizeEdges.Right | ResizeEdges.Top), "sizer: top-right corner");
            Check(WindowSizer.HitTestEdges(s, new Point(4, 296), 6, 12) == (ResizeEdges.Left | ResizeEdges.Bottom), "sizer: bottom-left corner");
            Check(WindowSizer.HitTestEdges(s, new Point(430, 290), 6, 12) == (ResizeEdges.Right | ResizeEdges.Bottom), "sizer: bottom-right grip");
            Check(WindowSizer.HitTestEdges(s, new Point(220, 150), 6, 12) == ResizeEdges.None, "sizer: center none");

            Check(WindowSizer.CursorForEdges(ResizeEdges.Left) == Cursors.SizeWE, "sizer: cursor WE");
            Check(WindowSizer.CursorForEdges(ResizeEdges.Bottom) == Cursors.SizeNS, "sizer: cursor NS");
            Check(WindowSizer.CursorForEdges(ResizeEdges.Right | ResizeEdges.Bottom) == Cursors.SizeNWSE, "sizer: cursor NWSE");
            Check(WindowSizer.CursorForEdges(ResizeEdges.Right | ResizeEdges.Top) == Cursors.SizeNESW, "sizer: cursor NESW");

            Rectangle wa = new Rectangle(0, 0, 1920, 1080);
            Rectangle start = new Rectangle(300, 200, 440, 300);
            Size minS = new Size(320, 160);
            Size maxS = new Size(1200, 900);

            Rectangle rRight = WindowSizer.ComputeResizedBounds(start, ResizeEdges.Right, 100, 50, minS, maxS, wa);
            Check(rRight == new Rectangle(300, 200, 540, 300), "sizer: drag right widens only");

            Rectangle rLeftMin = WindowSizer.ComputeResizedBounds(start, ResizeEdges.Left, 500, 0, minS, maxS, wa);
            Check(rLeftMin.Right == start.Right && rLeftMin.Width == 320, "sizer: drag left clamps at minWidth with anchored right");

            Rectangle rTopMin = WindowSizer.ComputeResizedBounds(start, ResizeEdges.Top, 0, 500, minS, maxS, wa);
            Check(rTopMin.Bottom == start.Bottom && rTopMin.Height == 160, "sizer: drag top clamps at minHeight with anchored bottom");

            Rectangle rSE = WindowSizer.ComputeResizedBounds(start, ResizeEdges.Right | ResizeEdges.Bottom, 200, 150, minS, maxS, wa);
            Check(rSE == new Rectangle(300, 200, 640, 450), "sizer: drag SE resizes both");

            Rectangle rNWWorkArea = WindowSizer.ComputeResizedBounds(start, ResizeEdges.Left | ResizeEdges.Top, -1000, -1000, minS, maxS, wa);
            Check(rNWWorkArea.Left == 0 && rNWWorkArea.Top == 0 && rNWWorkArea.Right == start.Right && rNWWorkArea.Bottom == start.Bottom,
                "sizer: drag NW stops at workArea");

            Eq("440 × 自适应", WindowSizer.FormatSizeText(440, 0), "sizer: format auto height");
            Eq("620 × 520", WindowSizer.FormatSizeText(620, 520), "sizer: format fixed height");
        }

        private static void TestHotKey()
        {
            HotKeySpec a = HotKeySpec.Parse("Alt+Q");
            Check(a != null && a.Modifiers == Native.MOD_ALT && a.Key == Keys.Q, "hotkey: Alt+Q");
            HotKeySpec g = HotKeySpec.Parse(AppConfig.DefaultCleanCopyHotkey);
            Check(g != null && g.Modifiers == Native.MOD_ALT && g.Key == Keys.C, "hotkey: default clean-copy Alt+C");
            Check(HotKeySpec.Parse("Ctrl+C") == null && HotKeySpec.Parse("Ctrl+V") == null, "hotkey: reserved Ctrl+C/V rejected");
            HotKeySpec b = HotKeySpec.Parse(" ctrl + shift + f1 ");
            Check(b != null && b.Modifiers == (Native.MOD_CONTROL | Native.MOD_SHIFT) && b.Key == Keys.F1, "hotkey: ctrl+shift+f1");
            Eq("Ctrl+Shift+F1", b == null ? "" : b.ToString(), "hotkey: canonical format");
            Eq("Ctrl+Alt+1", HotKeySpec.Parse("Alt+Ctrl+1").ToString(), "hotkey: digit, modifier order");
            Check(HotKeySpec.Parse("Q") == null, "hotkey: bare letter rejected");
            Check(HotKeySpec.Parse("F8") != null, "hotkey: bare F-key allowed");
            Check(HotKeySpec.Parse("Alt+") == null && HotKeySpec.Parse("Hyper+Q") == null && HotKeySpec.Parse("Alt+Shift") == null, "hotkey: malformed rejected");
            HotKeySpec e = HotKeySpec.Parse("");
            Check(e != null && e.IsEmpty, "hotkey: empty = disabled");
        }

        private static OcrLineBox Line(double y, double h, params object[] words)
        {
            // words: text, x, width, text, x, width, ...
            OcrLineBox l = new OcrLineBox();
            for (int i = 0; i < words.Length; i += 3)
            {
                OcrWordBox w = new OcrWordBox();
                w.Text = (string)words[i];
                w.X = Convert.ToDouble(words[i + 1]);
                w.W = Convert.ToDouble(words[i + 2]);
                w.Y = y;
                w.H = h;
                l.Words.Add(w);
            }
            return l;
        }

        private static void TestOcrAssembly()
        {
            // Word boxes as returned by the Chinese engine for "We conduct an ablation study to verify".
            List<OcrLineBox> en = new List<OcrLineBox>();
            en.Add(Line(10, 15, "We", 9, 29, "conduct", 46, 74, "a", 127, 8, "n", 138, 10, "ablation", 156, 73,
                "stu", 237, 25, "dy", 265, 21, "to", 292, 18, "verify", 317, 50));
            Eq("We conduct an ablation study to verify", OcrService.Assemble(en, true), "ocr: zh engine split words re-joined");
            Eq("We conduct a n ablation stu dy to verify", OcrService.Assemble(en, false), "ocr: en engine trusts word boundaries");

            // Small font: real spaces are only ~0.2 x the text height, but much wider than splits.
            List<OcrLineBox> tight = new List<OcrLineBox>();
            tight.Add(Line(0, 20, "Transformers", 0, 100, "capture", 104, 56, "long-range", 164, 80, "depend", 248, 50, "encies", 299, 46));
            Eq("Transformers capture long-range dependencies", OcrService.Assemble(tight, true), "ocr: tight spacing uses the line's median gap");

            List<OcrLineBox> zh = new List<OcrLineBox>();
            zh.Add(Line(10, 18, "我", 9, 19, "们", 28, 18, "用", 47, 19, "Transformer", 70, 90, "模", 165, 18, "型", 184, 18, "。", 204, 5));
            Eq("我们用Transformer模型。", OcrService.Assemble(zh, true), "ocr: CJK joined without spaces, CJK punctuation kept");

            List<OcrLineBox> paras = new List<OcrLineBox>();
            paras.Add(Line(0, 12, "First", 0, 30, "line", 34, 24));
            paras.Add(Line(16, 12, "second", 0, 40, "line，", 44, 28));
            paras.Add(Line(50, 12, "New", 0, 24, "paragraph", 28, 60));
            string p = OcrService.Assemble(paras, true);
            Eq("First line\nsecond line,\n\nNew paragraph", p, "ocr: line vs paragraph gaps, full-width comma normalized");
            Eq("First line second line,\n\nNew paragraph", TextUtil.CleanSelection(p), "ocr: lines merged by CleanSelection");
        }

        private static void TestVisionHelpers()
        {
            Check(Vision.LooksLikeImageUnsupported("HTTP 400：请求参数有误\nFailed to deserialize: unknown variant `image_url`, expected `text`"), "vision: unknown variant -> unsupported");
            Check(Vision.LooksLikeImageUnsupported("HTTP 400：请求参数有误\nThis model does not support image input"), "vision: 'does not support image' -> unsupported");
            Check(!Vision.LooksLikeImageUnsupported("HTTP 401：API Key 无效"), "vision: auth error is not 'unsupported'");
            Check(!Vision.LooksLikeImageUnsupported("请求超时，请检查网络或代理设置。"), "vision: timeout is not 'unsupported'");

            using (Bitmap big = new Bitmap(5000, 1000))
            {
                string url = Vision.DataUrl(big);
                Check(url.StartsWith("data:image/png;base64,"), "vision: PNG data URL");
                using (MemoryStream ms = new MemoryStream(Convert.FromBase64String(url.Substring(22))))
                using (Image back = Image.FromStream(ms))
                    Check(back.Width == Vision.MaxSide && back.Height == 409, "vision: large capture scaled to " + back.Width + "x" + back.Height);
            }
            using (Bitmap small = new Bitmap(10, 10))
            {
                object[] content = Vision.Content("hi", small);
                string json = new System.Web.Script.Serialization.JavaScriptSerializer().Serialize(content);
                Check(json.StartsWith("[{\"type\":\"text\",\"text\":\"hi\"},{\"type\":\"image_url\",\"image_url\":{\"url\":\"data:image/png;base64,"), "vision: OpenAI content array");
            }
            Check(Prompts.BuildUserMessage(PromptKind.Screenshot, "", "paper.pdf").Contains("paper.pdf"), "vision: window title passed as context");
        }

        private static void TestManualInput()
        {
            Eq("输入翻译", InputForm.ModeHint(""), "input: empty mode hint");
            Eq("输入翻译", InputForm.ModeHint("   \r\n\t "), "input: whitespace mode hint");
            Eq("输入翻译 · 词典", InputForm.ModeHint("ablation"), "input: single word mode hint");
            Eq("输入翻译 · 词典", InputForm.ModeHint("large language model"), "input: 3-word phrase mode hint");
            Eq("输入翻译 · 英 → 中", InputForm.ModeHint("We propose a lightweight attention mechanism."), "input: English sentence mode hint");
            Eq("输入翻译 · 中 → 英", InputForm.ModeHint("我们提出了一种轻量级的注意力机制。"), "input: Chinese sentence mode hint");
            Eq("输入翻译 · 自动 → 中文", InputForm.ModeHint("これはテストです。"), "input: Japanese under auto mode hint");
            Eq("中文 → 日语", InputForm.ModeHint("", "简体中文", "日语"), "input: custom pair mode hint");

            AppConfig c = new AppConfig();
            PopupRequest r = PopupRequest.ForText(TextUtil.CleanSelection("  ablation  "), c, new Point(10, 20), "Attention Is All You Need.pdf");
            Check(r.Kind == PromptKind.Word && r.Query == "ablation" && r.WindowTitle == "Attention Is All You Need.pdf", "input: word request with context");
        }

        private static void TestCustomLanguages()
        {
            Check(!TextUtil.IsMostlyChinese("機械学習のテストです"), "lang: Japanese with Kana is not Chinese");
            Check(TextUtil.HasNonLatinLetters("Привет мир"), "lang: Cyrillic detected as non-Latin");
            Check(!TextUtil.HasNonLatinLetters("Bonjour tout le monde"), "lang: Latin sentence");

            string es, et;
            Check(Prompts.Resolve("ablation", Prompts.AutoSource, Prompts.AutoTarget, out es, out et) == PromptKind.Word, "lang: auto->auto word = Word");
            Check(Prompts.Resolve("We propose a method.", Prompts.AutoSource, Prompts.AutoTarget, out es, out et) == PromptKind.EnToZh, "lang: auto->auto en = EnToZh");
            Check(Prompts.Resolve("我们提出了一种方法。", Prompts.AutoSource, Prompts.AutoTarget, out es, out et) == PromptKind.ZhToEn, "lang: auto->auto zh = ZhToEn");
            Check(Prompts.Resolve("これは日本語です。", Prompts.AutoSource, Prompts.AutoTarget, out es, out et) == PromptKind.Custom && et == "简体中文", "lang: auto->auto ja = Custom->zh");
            Check(Prompts.Resolve("ablation", "英语", "日语", out es, out et) == PromptKind.Custom, "lang: en->ja word is Custom (not en-zh dict)");
            Check(Prompts.Resolve("你好", "简体中文", "法语", out es, out et) == PromptKind.Custom, "lang: zh->fr = Custom");
            Check(Prompts.Resolve("我们提出了一种方法。", Prompts.AutoSource, "英语", out es, out et) == PromptKind.ZhToEn, "lang: auto->en on zh = ZhToEn");
            Check(Prompts.Resolve("Bonjour", "法语", Prompts.AutoTarget, out es, out et) == PromptKind.Custom && et == "简体中文", "lang: fr->auto = Custom->zh");

            string sys = Prompts.Load(PromptKind.Custom, "简体中文", "日语");
            Check(sys.Contains("简体中文") && sys.Contains("日语") && !sys.Contains("{source}") && !sys.Contains("{target}"), "lang: custom prompt placeholders replaced");
            string autoSys = Prompts.Load(PromptKind.Custom, Prompts.AutoSource, "德语");
            Check(autoSys.Contains("德语") && !autoSys.Contains("自动检测"), "lang: auto source omitted cleanly in custom prompt");
            string shotMsg = Prompts.BuildUserMessage(PromptKind.Screenshot, "", "doc.pdf", "日语", "英语");
            Check(shotMsg.Contains("日语") && shotMsg.Contains("英语"), "lang: screenshot vision message includes custom direction");

            string s = "英语", t = "日语";
            Ui.SwapLanguages(ref s, ref t);
            Check(s == "日语" && t == "英语", "lang: swap en/ja");
            s = Prompts.AutoSource; t = "法语";
            Ui.SwapLanguages(ref s, ref t);
            Check(s == "法语" && t == "简体中文", "lang: swap auto/fr -> fr/zh");
            s = Prompts.AutoSource; t = "简体中文";
            Ui.SwapLanguages(ref s, ref t);
            Check(s == "简体中文" && t == "英语", "lang: swap auto/zh -> zh/en");
        }

        private static void TestMarkupRenderer()
        {
            // Negative cases: plain prose must not trigger markup rendering.
            Check(!MarkupRenderer.HasMarkup("这是一段普通的中文翻译，没有任何标记。"), "markup: plain zh is false");
            Check(!MarkupRenderer.HasMarkup("The cost is $50 and $60 for 10~20 items (Smith et al., 2020) [12]."), "markup: currency & range & citation is false");
            Check(!MarkupRenderer.HasMarkup("1. Only a single numbered sentence."), "markup: single numbered sentence is false");

            // Positive cases: LaTeX & Markdown.
            string sampleLatex =
                @"\paragraph{贡献。} 在此框架基础上，我们做出两项贡献。" +
                @"\begin{itemize}[nosep,leftmargin=1.1em,before={\clubpenalty=10000\widowpenalty=10000}] " +
                @"\item \textbf{\textsc{HeldSafe-Bench} 与形式化。} 第~\ref{sec:benchmark} 节证明了界，20\,Hz（vs.\ 10.0\%）。 " +
                @"\item \textbf{\textsc{DA-Safe} 滤波器。} 在 24 个 $\pi_0$ 和 $\pi_{0.5}$ 检查点上，满足 $\alpha \le \frac{a+b}{c}$ 与 $\sqrt{x}$。 " +
                @"\end{itemize}";
            Check(MarkupRenderer.HasMarkup(sampleLatex), "markup: detects LaTeX snippet");
            Check(MarkupRenderer.HasMarkup("### 标题\n- **粗体** 与 `code`"), "markup: detects Markdown snippet");
            Check(MarkupRenderer.HasMarkup(@"公式 $\pi_{0.5}$ 与 $\alpha \to \beta$"), "markup: detects inline math");

            using (RichTextView rtb = new RichTextView())
            using (Font f = Ui.NewFont(11f, FontStyle.Regular))
            {
                bool has = MarkupRenderer.ApplyTo(rtb, sampleLatex, f, Ui.TextMain, true);
                string plain = MarkupRenderer.CleanCopyText(rtb.Text);
                Check(has, "markup: ApplyTo returns hasMarkup=true");
                Check(!plain.Contains(@"\paragraph") && !plain.Contains(@"\begin{itemize}") &&
                      !plain.Contains("clubpenalty") && !plain.Contains(@"\textbf") &&
                      !plain.Contains(@"\textsc") && !plain.Contains(@"\ref"),
                      "markup: LaTeX commands stripped from rendered text -> [" + plain + "]");
                Check(plain.Contains("贡献。") && plain.Contains("\u2022 ") &&
                      plain.Contains("HELDSAFE-BENCH") && plain.Contains("[sec:benchmark]") &&
                      plain.Contains("20 Hz") && plain.Contains("10.0%") &&
                      plain.Contains("\u03C00.5") && plain.Contains("\u03B1 \u2264 (a+b)/c") &&
                      plain.Contains("\u221Ax"),
                      "markup: LaTeX content, symbols, and math preserved cleanly");

                // Switching back to raw mode restores exact source text cleanly.
                MarkupRenderer.ApplyTo(rtb, sampleLatex, f, Ui.TextMain, false);
                Check(rtb.Text.Contains(@"\paragraph{贡献。}") && rtb.Text.Contains(@"\begin{itemize}"),
                      "markup: raw mode restores exact LaTeX source");

                // Markdown rendering check
                string sampleMd = "### 核心贡献\n- **DA-Safe**：用于 `VLA` 策略的免训练安全滤波器\n- 查看 [项目页](https://example.com) 了解 $\\mathbb{R}^3$ 轨迹";
                MarkupRenderer.ApplyTo(rtb, sampleMd, f, Ui.TextMain, true);
                string mdPlain = MarkupRenderer.CleanCopyText(rtb.Text);
                Check(!mdPlain.Contains("###") && !mdPlain.Contains("**") && !mdPlain.Contains("`") &&
                      !mdPlain.Contains("https://example.com") && mdPlain.Contains("核心贡献") &&
                      mdPlain.Contains("\u2022 DA-Safe") && mdPlain.Contains("VLA") &&
                      mdPlain.Contains("项目页") && mdPlain.Contains("\u211D3"),
                      "markup: Markdown rendered cleanly -> [" + mdPlain + "]");
            }
        }

        // The capture path used by the screenshot overlay (kept in memory only, never saved).
        private static void TestScreenCapture()
        {
            try
            {
                Rectangle r = new Rectangle(Screen.PrimaryScreen.Bounds.Location, new Size(64, 64));
                using (Bitmap b = SnipSession.Capture(r))
                {
                    Color c = b.GetPixel(32, 32);
                    Check(b.Width == 64 && b.Height == 64 && c.A == 255, "capture: BitBlt with CAPTUREBLT gives an opaque 64x64 image");
                }
            }
            catch (Exception ex)
            {
                Fail("capture: " + ex.Message);
            }
        }

        // Real Windows OCR on rendered text (no network).
        private static void TestOcrLive()
        {
            List<string> langs = OcrService.LanguageTags();
            log.AppendLine("INFO ocr languages: " + (langs.Count == 0 ? "(none)" : string.Join(", ", langs.ToArray())));
            if (langs.Count == 0) { Fail("ocr: no Windows OCR language available"); return; }
            OcrCase("We conduct an ablation study to verify each module.", 11f, new string[] { "conduct", "ablation study", "verify each module" });
            OcrCase("Transformers capture long-range dependencies [12].", 9f, new string[] { "Transformers capture", "dependencies" });
            OcrCase("我们提出了一种轻量级的注意力机制。", 12f, new string[] { "提出", "注意力机制" });
        }

        private static void OcrCase(string text, float pt, string[] mustContain)
        {
            string name = "ocr live: '" + text + "' @" + pt + "pt";
            try
            {
                Stopwatch sw = Stopwatch.StartNew();
                OcrOutput o;
                using (Bitmap b = RenderTextImage(text, pt)) o = OcrService.RecognizeAsync(b).Result;
                string got = TextUtil.CleanSelection(o.Text);
                bool ok = true;
                foreach (string m in mustContain) if (!got.Contains(m)) ok = false;
                Check(ok, name + " -> [" + got + "] via " + o.Language + " in " + sw.ElapsedMilliseconds + " ms");
            }
            catch (Exception ex)
            {
                Fail(name + ": " + (ex.InnerException ?? ex).Message);
            }
        }

        private static void TestLiveApi(string keyFile)
        {
            string key = File.ReadAllText(keyFile).Trim();
            AppConfig c = new AppConfig();
            LiveCase(c, key, PromptKind.EnToZh,
                "Transformers have become the de facto architecture for sequence modeling, owing to their ability to capture long-range dependencies [12].",
                "", "live: en->zh");
            string word = LiveCase(c, key, PromptKind.Word, "ablation",
                "Attention Is All You Need - arXiv 1706.03762.pdf - Adobe Acrobat", "live: word");
            if (word != null)
            {
                WordEntry e = TextUtil.ParseWordEntry("ablation", word);
                Check(e.Meaning.Length > 0 && e.Example.Length > 0, "live: word reply parses (meaning + example)");
            }
            LiveCase(c, key, PromptKind.ZhToEn, "我们提出了一种轻量级的注意力机制。", "", "live: zh->en");
            LiveVision(c, key);

            foreach (string text in new string[] { "ablation", "large language model", "We conduct an ablation study to verify each module." })
            {
                foreach (Accent a in new Accent[] { Accent.UK, Accent.US })
                {
                    string name = "audio: " + a + " '" + text + "'";
                    try
                    {
                        string path = Pronouncer.Download(text, a, c);
                        int ms = Pronouncer.ProbeLengthMs(path);
                        Check(ms > 200 && ms < 20000, name + " -> " + new FileInfo(path).Length + " bytes, MCI length " + ms + " ms");
                    }
                    catch (Exception ex)
                    {
                        Fail(name + ": " + ex.Message);
                    }
                }
            }
        }

        private static void LiveVision(AppConfig c, string key)
        {
            string name = "live: vision screenshot";
            StringBuilder sb = new StringBuilder();
            string err = null;
            Stopwatch sw = Stopwatch.StartNew();
            ManualResetEvent doneEvt = new ManualResetEvent(false);
            object content;
            using (Bitmap img = RenderTextImage("Removing the gated attention reduces the F1 score by 2.3 points.", 12f))
                content = Vision.Content(Prompts.BuildUserMessage(PromptKind.Screenshot, "", "Attention Is All You Need.pdf"), img);
            LlmClient client = new LlmClient(c.ForVision(), key);
            client.StartStream(Prompts.Default(PromptKind.Screenshot), content,
                delegate (string d) { lock (sb) sb.Append(d); },
                delegate (string e) { err = e; doneEvt.Set(); });
            if (!doneEvt.WaitOne(90000)) { client.Cancel(); Fail(name + ": timeout"); return; }
            if (err != null) { Fail(name + ": " + err); return; }
            string result;
            lock (sb) result = sb.ToString().Trim();
            Check(TextUtil.IsMostlyChinese(result) && result.Contains("2.3"), name + " -> [" + result + "] in " + sw.ElapsedMilliseconds + " ms");
        }

        private static string LiveCase(AppConfig c, string key, PromptKind kind, string text, string title, string name)
        {
            StringBuilder sb = new StringBuilder();
            string err = null;
            int chunks = 0;
            long firstChunkMs = -1;
            Stopwatch sw = Stopwatch.StartNew();
            ManualResetEvent doneEvt = new ManualResetEvent(false);
            LlmClient client = new LlmClient(c, key);
            client.StartStream(Prompts.Default(kind), Prompts.BuildUserMessage(kind, text, title),
                delegate (string d)
                {
                    lock (sb) { if (firstChunkMs < 0) firstChunkMs = sw.ElapsedMilliseconds; sb.Append(d); chunks++; }
                },
                delegate (string e) { err = e; doneEvt.Set(); });
            if (!doneEvt.WaitOne(90000)) { client.Cancel(); Fail(name + ": timeout"); return null; }
            if (err != null) { Fail(name + ": " + err); return null; }
            string result;
            lock (sb) result = sb.ToString();
            Check(chunks > 1, name + " streamed in " + chunks + " chunks, first after " + firstChunkMs + " ms, total " + sw.ElapsedMilliseconds + " ms");
            log.AppendLine("----- " + name + " output -----\n" + result.Trim() + "\n-----");
            return result;
        }
    }
}
