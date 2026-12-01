using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.TextFormatting;

namespace Shujian
{
    public sealed class Pagination
    {
        public readonly Novel Book;
        public readonly int Width, Height, Size;
        public readonly int[][] Pages;
        public readonly string Stamp;
        public int[] Prefix;
        readonly double left, top, bodyWidth, bottom;
        public Pagination(Novel book, int width, int height, int size)
        {
            Book = book; Width = width; Height = height; Size = size;
            int columnWidth = Math.Min(width, 960);
            left = (width - columnWidth) / 2.0 + Math.Round(Math.Min(66, columnWidth * .085));
            top = Math.Round(Math.Min(38, height * .055));
            bodyWidth = Math.Max(36, width - left * 2); bottom = height - top;
            Pages = new int[book.Chapters.Count][];
            Stamp = book.Stamp + "/layout7/" + columnWidth + "/" + height + "/" + size;
        }
        public int[] ChapterPages(int chapter, CancellationToken token)
        {
            var ready = Volatile.Read(ref Pages[chapter]);
            if (ready != null) return ready;
            var starts = new List<int>();
            using (var formatter = TextFormatter.Create(TextFormattingMode.Ideal))
            {
                var types = new Styles(Size, Brushes.Black);
                int start = Book.StartOf(chapter);
                while (start >= 0)
                {
                    token.ThrowIfCancellationRequested();
                    starts.Add(start);
                    start = Compose(chapter, start, formatter, types, null, -1, 0);
                }
            }
            return Interlocked.CompareExchange(ref Pages[chapter], starts.ToArray(), null) ?? Pages[chapter];
        }
        public DrawingGroup Draw(int chapter, int start, Brush ink, int hit, int length, out int next)
        {
            var group = new DrawingGroup();
            using (var dc = group.Open())
            using (var formatter = TextFormatter.Create(TextFormattingMode.Ideal))
                next = Compose(chapter, start, formatter, new Styles(Size, ink), dc, hit, length);
            group.Freeze();
            return group;
        }
        int Compose(int chapter, int start, TextFormatter formatter, Styles types, DrawingContext dc, int hit, int length)
        {
            int last = Book.EndParagraph(chapter);
            double y = top;
            bool empty = true;
            for (int i = Book.ParagraphAt(start); i < last; i++)
            {
                var p = Book.Paragraphs[i];
                int pos = Math.Max(0, start - p.Start);
                var style = p.Heading ? types.Title : types.Body;
                var source = new LineSource(Book.Text, p, style.Run);
                while (pos < p.Length)
                {
                    double indent = pos == 0 && !p.Heading ? Math.Min(2 * Size, bodyWidth / 4) : 0;
                    using (var line = formatter.FormatLine(source, pos, bodyWidth - indent, style, null))
                    {
                        if (!empty && y + line.Height > bottom) return p.Start + pos;
                        int count = Math.Max(1, Math.Min(line.Length, p.Length - pos));
                        if (dc != null)
                        {
                            double x = left + indent;
                            int a = Math.Max(hit, p.Start + pos), b = Math.Min(hit + length, p.Start + pos + count);
                            if (hit >= 0 && b > a)
                            {
                                foreach (var bounds in line.GetTextBounds(a - p.Start, b - a))
                                {
                                    Rect rect = bounds.Rectangle; rect.Offset(x, y);
                                    dc.DrawRoundedRectangle(types.Highlight, null, rect, 2, 2);
                                }
                            }
                            line.Draw(dc, new Point(x, y), InvertAxes.None);
                        }
                        y += line.Height + Size * .36;
                        pos += count; empty = false;
                    }
                }
                y += p.Heading ? Size * .75 : Size * .30;
            }
            return -1;
        }
        public void Finish(CancellationToken token)
        {
            var prefix = new int[Pages.Length + 1];
            for (int i = 0; i < Pages.Length; i++) prefix[i + 1] = prefix[i] + ChapterPages(i, token).Length;
            Volatile.Write(ref Prefix, prefix);
        }
        public byte[] ToBytes()
        {
            using (var b = new MemoryStream())
            using (var w = new BinaryWriter(b))
            {
                foreach (var chapter in Pages) { w.Write(chapter.Length); foreach (int p in chapter) w.Write(p); }
                return b.ToArray();
            }
        }
        public bool Load(byte[] bytes)
        {
            if (bytes == null) return false;
            try
            {
                using (var r = new BinaryReader(new MemoryStream(bytes)))
                    for (int i = 0; i < Pages.Length; i++)
                    {
                        int n = r.ReadInt32();
                        if (n < 1 || n > (r.BaseStream.Length - r.BaseStream.Position) / 4) return false;
                        var a = new int[n];
                        for (int j = 0; j < n; j++) a[j] = r.ReadInt32();
                        if (a[0] != Book.StartOf(i)) return false;
                        Interlocked.CompareExchange(ref Pages[i], a, null);
                    }
                return true;
            }
            catch (IOException) { return false; }
        }

        sealed class Styles
        {
            public readonly ParagraphStyle Body, Title;
            public readonly Brush Highlight;
            public Styles(int size, Brush ink)
            {
                Body = new ParagraphStyle(new RunStyle(size, ink, false));
                Title = new ParagraphStyle(new RunStyle(size + 5, ink, true));
                Highlight = new SolidColorBrush(Color.FromArgb(140, 226, 159, 56));
                Highlight.Freeze();
            }
        }
        sealed class LineSource : TextSource
        {
            readonly string text; readonly Paragraph paragraph; readonly RunStyle style;
            public LineSource(string t, Paragraph p, RunStyle s) { text = t; paragraph = p; style = s; }
            public override TextRun GetTextRun(int index)
            {
                if (index >= paragraph.Length) return new TextEndOfParagraph(1);
                return new TextCharacters(text, paragraph.Start + index, paragraph.Length - index, style);
            }
            public override TextSpan<CultureSpecificCharacterBufferRange> GetPrecedingText(int limit)
            {
                int n = Math.Min(limit, paragraph.Length);
                return new TextSpan<CultureSpecificCharacterBufferRange>(n, new CultureSpecificCharacterBufferRange(style.CultureInfo, new CharacterBufferRange(text, paragraph.Start, n)));
            }
            public override int GetTextEffectCharacterIndexFromTextSourceCharacterIndex(int index) { return index; }
        }
        sealed class ParagraphStyle : TextParagraphProperties
        {
            internal readonly RunStyle Run;
            public ParagraphStyle(RunStyle run) { Run = run; }
            public override FlowDirection FlowDirection { get { return FlowDirection.LeftToRight; } }
            public override TextAlignment TextAlignment { get { return TextAlignment.Left; } }
            public override double LineHeight { get { return 0; } }
            public override bool FirstLineInParagraph { get { return true; } }
            public override TextRunProperties DefaultTextRunProperties { get { return Run; } }
            public override TextWrapping TextWrapping { get { return TextWrapping.Wrap; } }
            public override TextMarkerProperties TextMarkerProperties { get { return null; } }
            public override double Indent { get { return 0; } }
        }
        sealed class RunStyle : TextRunProperties
        {
            readonly Typeface face; readonly double size; readonly Brush brush;
            static readonly CultureInfo Chinese = CultureInfo.GetCultureInfo("zh-CN");
            public RunStyle(double s, Brush ink, bool bold)
            {
                size = s; brush = ink;
                face = new Typeface(new FontFamily("SimSun, Microsoft YaHei"), FontStyles.Normal, bold ? FontWeights.Bold : FontWeights.Normal, FontStretches.Normal);
            }
            public override Typeface Typeface { get { return face; } }
            public override double FontRenderingEmSize { get { return size; } }
            public override double FontHintingEmSize { get { return size; } }
            public override TextDecorationCollection TextDecorations { get { return null; } }
            public override Brush ForegroundBrush { get { return brush; } }
            public override Brush BackgroundBrush { get { return null; } }
            public override CultureInfo CultureInfo { get { return Chinese; } }
            public override TextEffectCollection TextEffects { get { return null; } }
        }
    }
}
