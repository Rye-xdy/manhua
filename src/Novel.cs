using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace Shujian
{
    public sealed class Paragraph
    {
        public int Start, Length;
        public bool Heading;
    }

    public sealed class Chapter
    {
        public int First;
        public string Title, Volume, VolumeKey;
    }

    public sealed class Novel
    {
        public string Text, Path, Stamp;
        public int CodePage;
        public List<Paragraph> Paragraphs = new List<Paragraph>();
        public List<Chapter> Chapters = new List<Chapter>();
        const string Number = @"[零〇一二三四五六七八九十百千万萬两兩廿卅\d]+";
        static readonly Regex Volume = new Regex(@"^(第\s*" + Number + @"\s*[卷部集]|卷\s*" + Number + @")\s*", RegexOptions.Compiled);
        static readonly Regex Numbered = new Regex(@"^(?:第\s*)?" + Number + @"\s*[章回节節篇]", RegexOptions.Compiled);
        static readonly Regex Embedded = new Regex(@"(?:第\s*" + Number + @"\s*[章回节節])", RegexOptions.Compiled);
        static readonly Regex Other = new Regex(@"^(?:序章|序言|楔子|引子|前言|尾声|尾聲|后记|後記|番外|附录|附錄|正文完|Chapter\s+\d+|Prologue\b|Epilogue\b)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        static readonly Regex Divider = new Regex(@"^[-─━═=＊*_—]{3,}$", RegexOptions.Compiled);

        public static Novel Read(string path, int preferredEncoding, Store db, CancellationToken token)
        {
            var book = new Novel { Path = System.IO.Path.GetFullPath(path) };
            byte[] bytes;
            using (var f = new FileStream(book.Path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                book.Stamp = f.Length + "-" + File.GetLastWriteTimeUtc(book.Path).Ticks;
                using (var stream = new BinaryReader(f)) bytes = stream.ReadBytes(checked((int)f.Length));
            }
            token.ThrowIfCancellationRequested();
            var encoding = preferredEncoding == 0 ? Detect(bytes) : Encoding.GetEncoding(preferredEncoding);
            book.CodePage = encoding.CodePage;
            book.Stamp += "/" + book.CodePage;
            book.Text = encoding.GetString(bytes).TrimStart('\uFEFF').Replace("\r\n", "\n").Replace('\r', '\n');
            byte[] cache = db.LoadCache("structure", book.Path, book.Stamp + "/4");
            if (cache == null || !book.Restore(cache))
            {
                book.Parse(token);
                token.ThrowIfCancellationRequested();
                db.Cache("structure", book.Path, book.Stamp + "/4", book.Structure());
            }
            return book;
        }

        public static Encoding Detect(byte[] data)
        {
            if (data.Length >= 2 && data[0] == 0xff && data[1] == 0xfe) return Encoding.Unicode;
            if (data.Length >= 2 && data[0] == 0xfe && data[1] == 0xff) return Encoding.BigEndianUnicode;
            try { new UTF8Encoding(false, true).GetCharCount(data); return Encoding.UTF8; }
            catch (DecoderFallbackException) { }
            // Score a short preview. Both legacy encodings can accept the same byte sequence.
            int length = Math.Min(data.Length, 8192);
            Encoding best = Encoding.GetEncoding(54936);
            int bestScore = int.MinValue;
            foreach (int code in new[] { 54936, 950 })
            {
                var candidate = Encoding.GetEncoding(code);
                string preview = candidate.GetString(data, 0, length);
                int score = 0;
                foreach (char ch in preview)
                {
                    if ("的一了是在我有人不他这這中大来來说說上为為个個国國到着著章第卷她那也之子下道".IndexOf(ch) >= 0) score += 3;
                    if (ch == '\ufffd' || (ch >= '\ue000' && ch <= '\uf8ff')) score -= 8;
                }
                if (score > bestScore) { best = candidate; bestScore = score; }
            }
            return best;
        }

        void Parse(CancellationToken token)
        {
            string volume = "正文", key = "";
            int pendingVolume = -1, line = 0;
            bool afterDivider = false;
            for (int start = 0; start < Text.Length; )
            {
                if ((line++ & 2047) == 0) token.ThrowIfCancellationRequested();
                int end = Text.IndexOf('\n', start);
                if (end < 0) end = Text.Length;
                int a = start, b = end;
                while (a < b && (char.IsWhiteSpace(Text[a]) || Text[a] == '\uFEFF')) a++;
                while (b > a && (char.IsWhiteSpace(Text[b - 1]) || Text[b - 1] == '\uFEFF')) b--;
                start = end + 1;
                if (a == b) continue;
                string s = b - a <= 100 ? Text.Substring(a, b - a) : "";
                if (s.Length > 0 && Divider.IsMatch(s)) { afterDivider = true; continue; }
                var p = new Paragraph { Start = a, Length = b - a };
                int index = Paragraphs.Count;
                Paragraphs.Add(p);
                string title = null;
                var v = Volume.Match(s);
                if (v.Success)
                {
                    string newKey = Regex.Replace(v.Groups[1].Value, @"\s", "");
                    string tail = s.Substring(v.Length).Trim();
                    var ch = Embedded.Match(tail);
                    string label = ch.Success ? tail.Substring(0, ch.Index).Trim() : tail;
                    if (newKey != key || label.Length > 0) volume = (newKey + " " + label).Trim();
                    if (pendingVolume >= 0 && !ch.Success)
                        AddChapter(pendingVolume, TextOf(pendingVolume), key, TextOf(pendingVolume));
                    key = newKey;
                    p.Heading = true;
                    if (ch.Success) title = tail.Substring(ch.Index);
                    else { pendingVolume = index; afterDivider = false; continue; }
                }
                else if (Numbered.IsMatch(s) || Other.IsMatch(s) || (afterDivider && s.Length > 0 && s.Length <= 48))
                    title = s;

                if (title != null)
                {
                    p.Heading = true;
                    AddChapter(pendingVolume >= 0 ? pendingVolume : index, title, key, volume);
                    pendingVolume = -1;
                }
                else if (pendingVolume >= 0)
                {
                    AddChapter(pendingVolume, TextOf(pendingVolume), key, volume);
                    pendingVolume = -1;
                }
                else if (Chapters.Count == 0) AddChapter(0, "正文", key, volume);
                afterDivider = false;
            }
            if (pendingVolume >= 0) AddChapter(pendingVolume, TextOf(pendingVolume), key, volume);
            if (Paragraphs.Count == 0) throw new InvalidDataException("文件中没有可阅读的文字。");
        }

        void AddChapter(int first, string title, string key, string volume)
        {
            Chapters.Add(new Chapter { First = first, Title = title, VolumeKey = key, Volume = volume });
        }
        string TextOf(int index) { var p = Paragraphs[index]; return Text.Substring(p.Start, p.Length); }
        public int StartOf(int chapter) { return Paragraphs[Chapters[chapter].First].Start; }
        public int EndParagraph(int chapter) { return chapter + 1 < Chapters.Count ? Chapters[chapter + 1].First : Paragraphs.Count; }
        public int ChapterAt(int offset) { return Floor(Chapters.Count, i => StartOf(i), offset); }
        public int ParagraphAt(int offset) { return Floor(Paragraphs.Count, i => Paragraphs[i].Start, offset); }
        public static int Floor(int count, Func<int, int> position, int offset)
        {
            int lo = 0, hi = count;
            while (lo < hi) { int mid = lo + (hi - lo) / 2; if (position(mid) <= offset) lo = mid + 1; else hi = mid; }
            return Math.Max(0, lo - 1);
        }
        public List<int> Find(string query, CancellationToken token)
        {
            var matches = new List<int>();
            if (query.Length == 0) return matches;
            for (int start = 0; start <= Text.Length - query.Length; )
            {
                token.ThrowIfCancellationRequested();
                int hit = Text.IndexOf(query, start, StringComparison.OrdinalIgnoreCase);
                if (hit < 0) break;
                var p = Paragraphs[ParagraphAt(hit)];
                if (hit >= p.Start && hit + query.Length <= p.Start + p.Length) matches.Add(hit);
                start = hit + query.Length;
            }
            return matches;
        }
        public int RestorePosition(long previous, string quote)
        {
            int offset = (int)Math.Max(0, Math.Min(Text.Length - 1L, previous));
            if (String.IsNullOrEmpty(quote) || (offset + quote.Length <= Text.Length && String.CompareOrdinal(Text, offset, quote, 0, quote.Length) == 0)) return offset;
            int near = Math.Max(0, offset - 32768), end = Math.Min(Text.Length, offset + 32768);
            int hit = Text.IndexOf(quote, near, end - near, StringComparison.Ordinal);
            if (hit < 0) hit = Text.IndexOf(quote, StringComparison.Ordinal);
            return hit < 0 ? offset : hit;
        }
        byte[] Structure()
        {
            using (var buffer = new MemoryStream())
            using (var w = new BinaryWriter(buffer))
            {
                w.Write(Paragraphs.Count);
                foreach (var p in Paragraphs) { w.Write(p.Start); w.Write(p.Length); w.Write(p.Heading); }
                w.Write(Chapters.Count);
                foreach (var c in Chapters) { w.Write(c.First); w.Write(c.Title); w.Write(c.VolumeKey); w.Write(c.Volume); }
                return buffer.ToArray();
            }
        }
        bool Restore(byte[] data)
        {
            try
            {
                using (var r = new BinaryReader(new MemoryStream(data)))
                {
                    int n = r.ReadInt32();
                    if (n <= 0 || n > Text.Length) return false;
                    for (int i = 0; i < n; i++) Paragraphs.Add(new Paragraph { Start = r.ReadInt32(), Length = r.ReadInt32(), Heading = r.ReadBoolean() });
                    n = r.ReadInt32();
                    if (n <= 0 || n > Paragraphs.Count) throw new InvalidDataException();
                    for (int i = 0; i < n; i++) AddChapter(r.ReadInt32(), r.ReadString(), r.ReadString(), r.ReadString());
                }
                return true;
            }
            catch (IOException) { Paragraphs.Clear(); Chapters.Clear(); return false; }
        }
    }
}
