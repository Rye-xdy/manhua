using System;
using System.Collections.Generic;
using System.Linq;

namespace Shujian
{
    public sealed class ComicPair
    {
        public int First;
        public bool FromHere, OriginalSides;
    }

    public sealed class ComicSpread
    {
        public int First, Last;
        public PageSide Side;
        public bool OriginalSides;
        public int Left(bool rightToLeft)
        {
            if (First != Last) return rightToLeft ? Last : First;
            return Side == PageSide.Left ? First : -1;
        }
        public int Right(bool rightToLeft)
        {
            if (First != Last) return rightToLeft ? First : Last;
            return Side == PageSide.Right ? First : -1;
        }
    }

    public sealed class ComicLayout
    {
        public readonly List<ComicSpread> Spreads = new List<ComicSpread>();
        public readonly bool RightToLeft, OriginalRightToLeft;
        readonly int[] byPage;

        public ComicLayout(Comic comic, bool doublePage, bool rightToLeft, IEnumerable<ComicPair> edits)
        {
            OriginalRightToLeft = comic.RightToLeft;
            RightToLeft = rightToLeft;
            int count = comic.Pages.Count;
            for (int i = 0; i < count; )
            {
                var page = comic.Pages[i];
                PageSide leading = comic.RightToLeft ? PageSide.Right : PageSide.Left;
                PageSide trailing = comic.RightToLeft ? PageSide.Left : PageSide.Right;
                if (doublePage && CanAutoPair(comic, i) &&
                    page.Side != trailing && comic.Pages[i + 1].Side != leading)
                {
                    Spreads.Add(Pair(i, false));
                    i += 2;
                    continue;
                }
                var side = doublePage && !page.Centered ? page.Side : PageSide.Center;
                if (comic.RightToLeft != rightToLeft)
                    side = side == PageSide.Left ? PageSide.Right : side == PageSide.Right ? PageSide.Left : side;
                Spreads.Add(Single(i++, side));
            }
            if (doublePage)
                foreach (var edit in edits.Where(x => CanPair(comic, x.First))) Apply(comic, edit);
            byPage = new int[count];
            for (int i = 0; i < Spreads.Count; i++)
                for (int page = Spreads[i].First; page <= Spreads[i].Last; page++) byPage[page] = i;
        }
        public int SpreadAt(int page) { return byPage[page]; }
        public bool RightToLeftFor(ComicSpread spread) { return spread.OriginalSides ? OriginalRightToLeft : RightToLeft; }
        public static bool CanPair(Comic comic, int first)
        {
            return first >= 0 && first + 1 < comic.Pages.Count &&
                !comic.Pages[first].Cover && !comic.Pages[first].Wide &&
                !comic.Pages[first + 1].Cover && !comic.Pages[first + 1].Wide;
        }
        static bool CanAutoPair(Comic comic, int first)
        {
            return CanPair(comic, first) && !comic.Pages[first].Centered && !comic.Pages[first + 1].Centered;
        }
        public static ComicSpread Pair(int first, bool original)
        {
            return new ComicSpread { First = first, Last = first + 1, OriginalSides = original };
        }
        static ComicSpread Single(int index, PageSide side = PageSide.Center)
        {
            return new ComicSpread { First = index, Last = index, Side = side };
        }
        void Apply(Comic comic, ComicPair edit)
        {
            int first = edit.First;
            int left = Spreads.FindIndex(group => group.Last >= first);
            int right = Spreads.FindIndex(left, group => group.Last >= first + 1);
            var replacement = new List<ComicSpread>();
            if (Spreads[left].First < first) replacement.Add(Single(first - 1));
            replacement.Add(Pair(first, edit.OriginalSides));
            if (edit.FromHere)
            {
                Spreads.RemoveRange(left, Spreads.Count - left);
                for (int i = first + 2; i < comic.Pages.Count; )
                {
                    if (CanAutoPair(comic, i)) { replacement.Add(Pair(i, false)); i += 2; }
                    else replacement.Add(Single(i++));
                }
            }
            else
            {
                if (Spreads[right].Last > first + 1) replacement.Add(Single(first + 2));
                Spreads.RemoveRange(left, right - left + 1);
            }
            Spreads.InsertRange(left, replacement);
        }
    }
}
