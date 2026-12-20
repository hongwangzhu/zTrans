using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

namespace zTrans
{
    // Flash-card review window. Front: the word only. Space/click flips to phonetic, meaning
    // and example; then rate with 1 (unknown), 2 (fuzzy), 3 (known).
    internal sealed class ReviewForm : Form
    {
        private readonly WordBook wordBook;
        private readonly AppConfig cfg;
        private FlowLayoutPanel audioLinks;
        private readonly Queue<WordEntry> queue = new Queue<WordEntry>();
        private readonly HashSet<string> requeued = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly int total;
        private int known, fuzzy, unknown;
        private WordEntry current;
        private bool currentIsRepeat;
        private bool flipped;

        private readonly Label progress = new Label();
        private readonly Panel card = new Panel();
        private readonly Label wordLabel = new Label();
        private readonly Label phoneticLabel = new Label();
        private readonly RichTextBox detail = new RichTextBox();
        private readonly Label hint = new Label();
        private readonly Button unknownButton = new Button();
        private readonly Button fuzzyButton = new Button();
        private readonly Button knownButton = new Button();

        public ReviewForm(WordBook wordBook, AppConfig cfg)
        {
            this.wordBook = wordBook;
            this.cfg = cfg;
            foreach (WordEntry e in wordBook.DueOn(DateTime.Today)) queue.Enqueue(e);
            total = queue.Count;
            BuildUi();
            Next();
        }

        private void BuildUi()
        {
            Text = "zTrans · 复习单词";
            Icon = Ui.CreateAppIcon(false);
            FormBorderStyle = FormBorderStyle.Sizable;
            MaximizeBox = true;
            StartPosition = FormStartPosition.CenterScreen;
            MinimumSize = new Size(Ui.S(420), Ui.S(360));
            int initW = cfg != null ? cfg.ReviewWidth : AppConfig.DefaultReviewWidth;
            int initH = cfg != null ? cfg.ReviewHeight : AppConfig.DefaultReviewHeight;
            ClientSize = new Size(Ui.S(initW), Ui.S(initH));
            BackColor = Color.FromArgb(249, 250, 251);
            KeyPreview = true;
            Font = Ui.NewFont(10f, FontStyle.Regular);

            progress.ForeColor = Ui.TextSub;
            Controls.Add(progress);

            card.BackColor = Color.White;
            card.BorderStyle = BorderStyle.FixedSingle;
            card.Cursor = Cursors.Hand;
            card.Click += delegate { Flip(); };
            Controls.Add(card);

            wordLabel.TextAlign = ContentAlignment.MiddleCenter;
            wordLabel.Font = Ui.NewFont(24f, FontStyle.Bold);
            wordLabel.ForeColor = Ui.TextMain;
            wordLabel.Click += delegate { Flip(); };
            card.Controls.Add(wordLabel);

            phoneticLabel.TextAlign = ContentAlignment.MiddleCenter;
            phoneticLabel.Font = Ui.NewFont(11f, FontStyle.Regular);
            phoneticLabel.ForeColor = Ui.TextSub;
            phoneticLabel.Click += delegate { Flip(); };
            card.Controls.Add(phoneticLabel);

            detail.ReadOnly = true;
            detail.BorderStyle = BorderStyle.None;
            detail.BackColor = Color.White;
            detail.ScrollBars = RichTextBoxScrollBars.Vertical;
            detail.TabStop = false;
            detail.Font = Ui.NewFont(11f, FontStyle.Regular);
            card.Controls.Add(detail);

            audioLinks = Pronouncer.BuildLinks(Ui.NewFont(10f, FontStyle.Regular),
                () => current == null ? "" : current.Word,
                () => current == null ? "" : current.Example, cfg,
                err => MessageBox.Show(this, err, "zTrans", MessageBoxButtons.OK, MessageBoxIcon.Warning));
            audioLinks.Visible = false;
            card.Controls.Add(audioLinks);

            hint.TextAlign = ContentAlignment.MiddleCenter;
            hint.ForeColor = Ui.TextSub;
            hint.Text = "点击卡片或按空格键查看释义（R 键朗读）";
            hint.Click += delegate { Flip(); };
            card.Controls.Add(hint);

            SetupButton(unknownButton, "不认识 (1)", Color.FromArgb(254, 226, 226), Rating.Unknown);
            SetupButton(fuzzyButton, "模糊 (2)", Color.FromArgb(254, 243, 199), Rating.Fuzzy);
            SetupButton(knownButton, "认识 (3)", Color.FromArgb(220, 252, 231), Rating.Known);

            KeyDown += OnKey;
            Resize += delegate { Relayout(); };
            ResizeEnd += delegate { SaveReviewSize(); };
            FormClosed += delegate { SaveReviewSize(); };
            Relayout();
        }

        private void Relayout()
        {
            int pad = Ui.S(16);
            int w = ClientSize.Width;
            int h = ClientSize.Height;
            int contentW = Math.Max(Ui.S(200), w - pad * 2);
            int btnH = Ui.S(44);
            int btnY = Math.Max(Ui.S(160), h - btnH - Ui.S(18));
            int cardTop = Ui.S(38);
            int cardH = Math.Max(Ui.S(160), btnY - cardTop - Ui.S(14));

            progress.SetBounds(pad, Ui.S(10), contentW, Ui.S(24));
            card.SetBounds(pad, cardTop, contentW, cardH);

            int cw = card.ClientSize.Width;
            int ch = card.ClientSize.Height;
            wordLabel.SetBounds(Ui.S(10), Ui.S(22), Math.Max(Ui.S(100), cw - Ui.S(20)), Ui.S(52));
            phoneticLabel.SetBounds(Ui.S(10), Ui.S(76), Math.Max(Ui.S(100), cw - Ui.S(20)), Ui.S(24));
            if (audioLinks != null)
                audioLinks.Location = new Point(Math.Max(Ui.S(10), (cw - audioLinks.PreferredSize.Width) / 2), Ui.S(104));
            int detailTop = Ui.S(134);
            int detailH = Math.Max(Ui.S(60), ch - detailTop - Ui.S(12));
            detail.SetBounds(Ui.S(24), detailTop, Math.Max(Ui.S(100), cw - Ui.S(48)), detailH);
            int hintH = current == null ? Ui.S(54) : Ui.S(30);
            int hintY = Math.Max(Ui.S(120), (ch - hintH) / 2 + Ui.S(20));
            hint.SetBounds(Ui.S(10), hintY, Math.Max(Ui.S(100), cw - Ui.S(20)), hintH);

            int gap = Ui.S(14);
            int btnW = Math.Max(Ui.S(90), (contentW - gap * 2) / 3);
            unknownButton.SetBounds(pad, btnY, btnW, btnH);
            fuzzyButton.SetBounds(pad + btnW + gap, btnY, btnW, btnH);
            knownButton.SetBounds(pad + (btnW + gap) * 2, btnY, contentW - (btnW + gap) * 2, btnH);
        }

        private void SaveReviewSize()
        {
            if (cfg == null || !cfg.RememberWindowSize || WindowState != FormWindowState.Normal) return;
            cfg.ReviewWidth = Math.Max(420, Math.Min(AppConfig.MaxWindowWidth, Ui.UnS(ClientSize.Width)));
            cfg.ReviewHeight = Math.Max(360, Math.Min(AppConfig.MaxWindowHeight, Ui.UnS(ClientSize.Height)));
            try { cfg.Save(); } catch (Exception) { }
        }

        private void SetupButton(Button b, string text, Color back, Rating rating)
        {
            b.Text = text;
            b.FlatStyle = FlatStyle.Flat;
            b.FlatAppearance.BorderColor = Ui.Border;
            b.BackColor = back;
            b.Font = Ui.NewFont(11f, FontStyle.Regular);
            b.TabStop = false;
            b.Click += delegate { Rate(rating); };
            Controls.Add(b);
        }

        private void OnKey(object sender, KeyEventArgs e)
        {
            switch (e.KeyCode)
            {
                case Keys.Space:
                case Keys.Enter:
                    if (current != null) Flip();
                    else Close();
                    break;
                case Keys.D1: case Keys.NumPad1: Rate(Rating.Unknown); break;
                case Keys.D2: case Keys.NumPad2: Rate(Rating.Fuzzy); break;
                case Keys.D3: case Keys.NumPad3: Rate(Rating.Known); break;
                case Keys.R:
                    if (current != null) Pronouncer.Speak(current.Word, cfg.PreferredAccent, cfg, null);
                    break;
                case Keys.Escape: Close(); break;
                default: return;
            }
            e.Handled = true;
            e.SuppressKeyPress = true;
        }

        private void Next()
        {
            flipped = false;
            SetRateButtons(false);
            detail.Clear();
            detail.Visible = false;
            audioLinks.Visible = false;
            phoneticLabel.Text = "";
            if (queue.Count == 0)
            {
                current = null;
                wordLabel.Text = total == 0 ? "今天没有要复习的单词" : "今天的单词复习完了";
                wordLabel.Font = Ui.NewFont(18f, FontStyle.Bold);
                hint.Text = total == 0 ? "在查词弹窗中点“☆ 加入单词本”即可添加单词。" :
                    "认识 " + known + "  ·  模糊 " + fuzzy + "  ·  不认识 " + unknown + "\n按空格或 Esc 关闭";
                progress.Text = "";
                card.Cursor = Cursors.Default;
                Relayout();
                return;
            }
            current = queue.Dequeue();
            // A word re-shown after "unknown" is practice only: its schedule was already reset.
            currentIsRepeat = requeued.Contains(current.Word);
            wordLabel.Text = current.Word;
            hint.Visible = true;
            int remaining = queue.Count + 1;
            progress.Text = "剩余 " + remaining + " 个" + (currentIsRepeat ? "（再看一遍，不影响复习计划）" : "") +
                "    今日共 " + total + " 个";
        }

        internal void Flip()
        {
            if (current == null || flipped) return;
            flipped = true;
            hint.Visible = false;
            phoneticLabel.Text = current.Phonetic;
            audioLinks.Controls["example"].Enabled = current.Example.Length > 0;
            audioLinks.Visible = true;
            Relayout();
            if (cfg.AutoPronounce) Pronouncer.Speak(current.Word, cfg.PreferredAccent, cfg, null);
            detail.Visible = true;
            detail.Clear();
            Append(current.Meaning.Replace("\r", ""), Ui.NewFont(11f, FontStyle.Regular), Ui.TextMain);
            if (current.Example.Length > 0)
            {
                Append("\n\n" + current.Example, Ui.NewFont(10.5f, FontStyle.Italic), Color.FromArgb(55, 65, 81));
                if (current.ExampleZh.Length > 0) Append("\n" + current.ExampleZh, Ui.NewFont(10f, FontStyle.Regular), Ui.TextSub);
            }
            detail.Select(0, 0);
            SetRateButtons(true);
        }

        private void Append(string text, Font font, Color color)
        {
            detail.SelectionStart = detail.TextLength;
            detail.SelectionLength = 0;
            detail.SelectionFont = font;
            detail.SelectionColor = color;
            detail.SelectedText = text;
        }

        private void Rate(Rating rating)
        {
            if (current == null || !flipped) return;
            if (!currentIsRepeat)
            {
                try
                {
                    wordBook.Rate(current.Word, rating, DateTime.Today);
                }
                catch (IOException)
                {
                    MessageBox.Show(this, "单词本文件被占用（可能正在 Excel 中打开），请关闭后再评分。",
                        "zTrans", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
                if (rating == Rating.Known) known++;
                else if (rating == Rating.Fuzzy) fuzzy++;
                else unknown++;
            }
            // "Unknown" words come back once more at the end of today's session.
            if (rating == Rating.Unknown && !requeued.Contains(current.Word))
            {
                requeued.Add(current.Word);
                queue.Enqueue(current);
            }
            Next();
        }

        private void SetRateButtons(bool enabled)
        {
            unknownButton.Enabled = enabled;
            fuzzyButton.Enabled = enabled;
            knownButton.Enabled = enabled;
        }
    }
}
