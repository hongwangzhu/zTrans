using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace zTrans
{
    internal enum Rating { Unknown, Fuzzy, Known }

    // Word book stored as a CSV file (UTF-8 with BOM, so Excel opens it correctly and Anki can
    // import it). The file is re-read before every change, so edits made in Excel are kept.
    internal sealed class WordBook
    {
        public const string MasteredMark = "已掌握";
        public static readonly int[] Intervals = { 1, 2, 4, 7, 15, 30 };
        public static readonly string[] Header = { "单词", "音标", "释义", "例句", "例句译文", "复习阶段", "下次复习日" };
        private const string DateFormat = "yyyy-MM-dd";

        private readonly string path;
        private List<WordEntry> entries = new List<WordEntry>();
        private DateTime loadedStamp = DateTime.MinValue;

        public WordBook(string path)
        {
            this.path = path;
        }

        public string FilePath { get { return path; } }

        public List<WordEntry> Entries
        {
            get { ReloadIfChanged(); return entries; }
        }

        public bool Contains(string word)
        {
            ReloadIfChanged();
            return Find(word) != null;
        }

        // Returns false when the word is already in the book.
        public bool Add(WordEntry e)
        {
            ReloadIfChanged();
            if (Find(e.Word) != null) return false;
            e.Stage = 0;
            e.NextDue = DateTime.Today.ToString(DateFormat, CultureInfo.InvariantCulture);
            entries.Add(e);
            Save();
            return true;
        }

        public List<WordEntry> DueOn(DateTime day)
        {
            ReloadIfChanged();
            List<WordEntry> due = new List<WordEntry>();
            foreach (WordEntry e in entries)
            {
                if (IsDue(e, day)) due.Add(e);
            }
            // Stable sort by due date: the most overdue words first.
            List<KeyValuePair<int, WordEntry>> indexed = new List<KeyValuePair<int, WordEntry>>();
            for (int i = 0; i < due.Count; i++) indexed.Add(new KeyValuePair<int, WordEntry>(i, due[i]));
            indexed.Sort(delegate (KeyValuePair<int, WordEntry> a, KeyValuePair<int, WordEntry> b)
            {
                int c = ParseDate(a.Value.NextDue, day).CompareTo(ParseDate(b.Value.NextDue, day));
                return c != 0 ? c : a.Key.CompareTo(b.Key);
            });
            due.Clear();
            foreach (KeyValuePair<int, WordEntry> kv in indexed) due.Add(kv.Value);
            return due;
        }

        public int DueCount(DateTime day)
        {
            ReloadIfChanged();
            int n = 0;
            foreach (WordEntry e in entries) if (IsDue(e, day)) n++;
            return n;
        }

        // Applies a rating and writes the schedule back to the file.
        public void Rate(string word, Rating rating, DateTime today)
        {
            ReloadIfChanged();
            WordEntry e = Find(word);
            if (e == null) return; // removed from the file in the meantime
            ApplyRating(e, rating, today);
            Save();
        }

        // Spaced repetition rules:
        //   Known   -> wait 1, 2, 4, 7, 15, 30 days in turn; known again after the 30-day wait = mastered.
        //   Fuzzy   -> repeat the current interval.
        //   Unknown -> back to the start (due tomorrow); the review window also re-shows it today.
        public static void ApplyRating(WordEntry e, Rating rating, DateTime today)
        {
            int stage = Math.Max(0, Math.Min(e.Stage, Intervals.Length));
            switch (rating)
            {
                case Rating.Known:
                    if (stage >= Intervals.Length)
                    {
                        e.Stage = Intervals.Length;
                        e.NextDue = MasteredMark;
                        return;
                    }
                    e.NextDue = today.AddDays(Intervals[stage]).ToString(DateFormat, CultureInfo.InvariantCulture);
                    e.Stage = stage + 1;
                    break;
                case Rating.Fuzzy:
                    int interval = stage == 0 ? Intervals[0] : Intervals[stage - 1];
                    e.NextDue = today.AddDays(interval).ToString(DateFormat, CultureInfo.InvariantCulture);
                    e.Stage = stage;
                    break;
                default:
                    e.Stage = 0;
                    e.NextDue = today.AddDays(1).ToString(DateFormat, CultureInfo.InvariantCulture);
                    break;
            }
        }

        public static bool IsDue(WordEntry e, DateTime day)
        {
            if (e.NextDue == MasteredMark) return false;
            return ParseDate(e.NextDue, day).Date <= day.Date;
        }

        // Accepts yyyy-MM-dd and the formats Excel may write back (e.g. 2026/12/14). Unparseable or
        // empty dates count as due today so the word is not lost.
        public static DateTime ParseDate(string s, DateTime fallback)
        {
            DateTime d;
            s = (s ?? "").Trim();
            if (DateTime.TryParseExact(s, new string[] { DateFormat, "yyyy/M/d", "yyyy-M-d", "yyyy.M.d" },
                CultureInfo.InvariantCulture, DateTimeStyles.None, out d)) return d;
            if (DateTime.TryParse(s, CultureInfo.CurrentCulture, DateTimeStyles.None, out d)) return d;
            return fallback.Date;
        }

        private WordEntry Find(string word)
        {
            string w = (word ?? "").Trim();
            foreach (WordEntry e in entries)
            {
                if (string.Equals(e.Word.Trim(), w, StringComparison.OrdinalIgnoreCase)) return e;
            }
            return null;
        }

        private void ReloadIfChanged()
        {
            if (!File.Exists(path))
            {
                entries = new List<WordEntry>();
                loadedStamp = DateTime.MinValue;
                return;
            }
            DateTime stamp = File.GetLastWriteTimeUtc(path);
            if (stamp == loadedStamp) return;
            entries = Parse(ReadText(path));
            loadedStamp = stamp;
        }

        private void Save()
        {
            string tmp = path + ".tmp";
            File.WriteAllText(tmp, Serialize(entries), new UTF8Encoding(true));
            if (File.Exists(path)) File.Replace(tmp, path, null);
            else File.Move(tmp, path);
            loadedStamp = File.GetLastWriteTimeUtc(path);
        }

        // UTF-8 (with or without BOM); falls back to GB18030 if Excel re-saved it as ANSI.
        private static string ReadText(string file)
        {
            byte[] bytes = File.ReadAllBytes(file);
            int offset = (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF) ? 3 : 0;
            try
            {
                return new UTF8Encoding(false, true).GetString(bytes, offset, bytes.Length - offset);
            }
            catch (DecoderFallbackException)
            {
                return Encoding.GetEncoding(54936).GetString(bytes);
            }
        }

        public static List<WordEntry> Parse(string text)
        {
            List<WordEntry> list = new List<WordEntry>();
            List<List<string>> rows = Csv.Parse(text);
            for (int i = 0; i < rows.Count; i++)
            {
                List<string> r = rows[i];
                if (r.Count == 0 || (r.Count == 1 && r[0].Trim().Length == 0)) continue;
                if (i == 0 && r[0].Trim() == Header[0]) continue;
                WordEntry e = new WordEntry();
                e.Word = Col(r, 0).Trim();
                if (e.Word.Length == 0) continue;
                e.Phonetic = Col(r, 1);
                e.Meaning = Col(r, 2).Replace("\r\n", "\n");
                e.Example = Col(r, 3);
                e.ExampleZh = Col(r, 4);
                int stage;
                e.Stage = int.TryParse(Col(r, 5).Trim(), out stage) ? Math.Max(0, Math.Min(stage, Intervals.Length)) : 0;
                e.NextDue = Col(r, 6).Trim();
                list.Add(e);
            }
            return list;
        }

        public static string Serialize(List<WordEntry> list)
        {
            StringBuilder sb = new StringBuilder();
            sb.Append(Csv.Line(Header));
            foreach (WordEntry e in list)
            {
                sb.Append(Csv.Line(new string[] { e.Word, e.Phonetic, e.Meaning, e.Example, e.ExampleZh,
                    e.Stage.ToString(CultureInfo.InvariantCulture), e.NextDue }));
            }
            return sb.ToString();
        }

        private static string Col(List<string> r, int i)
        {
            return i < r.Count ? (r[i] ?? "") : "";
        }
    }

    internal static class Csv
    {
        public static string Line(string[] fields)
        {
            StringBuilder sb = new StringBuilder();
            for (int i = 0; i < fields.Length; i++)
            {
                if (i > 0) sb.Append(',');
                string f = fields[i] ?? "";
                if (f.IndexOfAny(new char[] { ',', '"', '\n', '\r' }) >= 0)
                    sb.Append('"').Append(f.Replace("\"", "\"\"")).Append('"');
                else
                    sb.Append(f);
            }
            sb.Append("\r\n");
            return sb.ToString();
        }

        // RFC 4180 parser: quoted fields may contain commas, quotes ("") and newlines.
        public static List<List<string>> Parse(string text)
        {
            List<List<string>> rows = new List<List<string>>();
            List<string> row = new List<string>();
            StringBuilder field = new StringBuilder();
            bool inQuotes = false;
            bool any = false;
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (inQuotes)
                {
                    if (c == '"')
                    {
                        if (i + 1 < text.Length && text[i + 1] == '"') { field.Append('"'); i++; }
                        else inQuotes = false;
                    }
                    else field.Append(c);
                    continue;
                }
                if (c == '"') { inQuotes = true; any = true; }
                else if (c == ',') { row.Add(field.ToString()); field.Length = 0; any = true; }
                else if (c == '\r' || c == '\n')
                {
                    if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++;
                    row.Add(field.ToString());
                    field.Length = 0;
                    rows.Add(row);
                    row = new List<string>();
                    any = false;
                }
                else { field.Append(c); any = true; }
            }
            if (any || field.Length > 0 || row.Count > 0)
            {
                row.Add(field.ToString());
                rows.Add(row);
            }
            return rows;
        }
    }
}
