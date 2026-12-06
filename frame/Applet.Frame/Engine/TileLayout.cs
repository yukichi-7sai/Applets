namespace at365.Frame;

internal readonly record struct TilePlacement(TileImage Image, Rectangle Bounds);

internal static class TileLayout
{
    // Length runs along a row (or column), thickness runs across it.
    private struct Band
    {
        public int Count;
        public double AspectSum;
        public double Thickness;
        public double Across;
        public double Gap;
        public double Along;
        public int NextSlot;
    }

    internal static TilePlacement[] Arrange(IReadOnlyList<TileImage> images, Rectangle bounds,
        TileDirection direction, double margin, int shuffleSeed)
    {
        int count = images.Count;
        if (count == 0 || bounds.Width <= 0 || bounds.Height <= 0) return [];

        // Restricting one permutation to each band shuffles its tiles and keeps
        // scoring, rendering and a file-replacement retry in the same order.
        var shuffled = Enumerable.Range(0, count).ToArray();
        new Random(shuffleSeed).Shuffle(shuffled);
        var bands = new Band[count];
        var membership = new int[count];
        var candidate = new TilePlacement[count];
        var best = new TilePlacement[count];
        int bestVisible = -1;
        long bestArea = 0;

        if (direction != TileDirection.Columns) Evaluate(columns: false);
        if (direction != TileDirection.Rows) Evaluate(columns: true);
        return best;

        void Evaluate(bool columns)
        {
            int span = columns ? bounds.Height : bounds.Width;
            int depth = columns ? bounds.Width : bounds.Height;
            var aspects = images.Select(image => columns
                ? (double)image.Height / image.Width
                : (double)image.Width / image.Height).ToArray();
            var ranked = Enumerable.Range(0, count).OrderByDescending(index => aspects[index]).ToArray();
            for (int bandCount = 1; bandCount <= count; bandCount++)
            {
                var active = bands.AsSpan(0, bandCount);
                AssignBands(active, aspects, ranked, membership);
                PositionBands(active, span, depth);
                int visible = 0;
                long area = 0;
                foreach (int index in shuffled)
                {
                    ref var band = ref bands[membership[index]];
                    double aspect = aspects[index];
                    double end = band.Along + aspect * band.Thickness;
                    var target = FitTile(band, end, aspect, margin, columns);
                    band.Along = end + band.Gap;
                    if (!target.IsEmpty)
                    {
                        target.Offset(bounds.Location);
                        visible++;
                        area += (long)target.Width * target.Height;
                    }
                    candidate[band.NextSlot++] = new(images[index], target);
                }
                // Rows are evaluated first and win exact ties in Auto.
                if (visible > bestVisible || (visible == bestVisible && area > bestArea))
                {
                    bestVisible = visible;
                    bestArea = area;
                    (best, candidate) = (candidate, best);
                }
            }
        }
    }

    private static void AssignBands(Span<Band> bands, double[] aspects, int[] ranked, int[] membership)
    {
        // The first tiles always go into distinct empty bands.
        for (int i = 0; i < bands.Length; i++)
        {
            int index = ranked[i];
            bands[i] = new Band { Count = 1, AspectSum = aspects[index] };
            membership[index] = i;
        }
        for (int i = bands.Length; i < ranked.Length; i++)
        {
            int lightest = 0;
            for (int j = 1; j < bands.Length; j++)
                if (bands[j].AspectSum < bands[lightest].AspectSum) lightest = j;
            int index = ranked[i];
            bands[lightest].AspectSum += aspects[index];
            bands[lightest].Count++;
            membership[index] = lightest;
        }
    }

    private static void PositionBands(Span<Band> bands, int span, int depth)
    {
        double total = 0;
        foreach (ref var band in bands)
        {
            band.Thickness = span / band.AspectSum;
            total += band.Thickness;
        }
        double scale = Math.Min(1, depth / total);
        double crossGap = Math.Max(0, depth - total) / (bands.Length + 1);
        double unusedSpan = span * (1 - scale);
        double across = crossGap;
        int slot = 0;
        foreach (ref var band in bands)
        {
            band.Thickness *= scale;
            band.Across = across;
            band.Gap = unusedSpan / (band.Count + 1);
            band.Along = band.Gap;
            band.NextSlot = slot;
            across += band.Thickness + crossGap;
            slot += band.Count;
        }
    }

    private static Rectangle FitTile(in Band band, double end, double aspect, double margin, bool columns)
    {
        // Shrink both dimensions proportionally until both tile margins fit.
        double crossInset = Math.Max(margin, margin / aspect);
        if (crossInset >= band.Thickness) return Rectangle.Empty;
        double alongInset = crossInset * aspect;
        int start = (int)Math.Round(band.Along + alongInset / 2);
        int finish = (int)Math.Round(end - alongInset / 2);
        int top = (int)Math.Round(band.Across + crossInset / 2);
        int bottom = (int)Math.Round(band.Across + band.Thickness - crossInset / 2);
        if (start >= finish || top >= bottom) return Rectangle.Empty;
        return columns ? Rectangle.FromLTRB(top, start, bottom, finish)
                       : Rectangle.FromLTRB(start, top, finish, bottom);
    }
}
