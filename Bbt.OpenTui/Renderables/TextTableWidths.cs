namespace Bbt.OpenTui.Renderables;

// OpenTUI 0.8.4 text-table-width.ts and TextTable.ts. Inputs are native display columns.
internal static class TextTableWidths
{
    internal static int[] Fit(int[] intrinsic, int minimum, long available, bool fill, bool wrap, TextTableColumnFitter fitter)
    {
        long total = intrinsic.Sum(width => (long)width);
        if (available == total || available > total && !fill || available < total && !wrap) return intrinsic;
        if (available > total)
        {
            long extra = available - total;
            return intrinsic.Select((width, index) => checked(width + (int)(extra / intrinsic.Length) +
                (index < extra % intrinsic.Length ? 1 : 0))).ToArray();
        }

        long floor = (long)intrinsic.Length * minimum;
        if (available <= floor) return intrinsic.Select(_ => minimum).ToArray();
        return fitter == TextTableColumnFitter.Balanced
            ? Balanced(intrinsic, minimum, available, total)
            : Proportional(intrinsic, minimum, available - floor);
    }

    private static int[] Proportional(int[] intrinsic, int minimum, long available)
    {
        int[] capacity = intrinsic.Select(width => width - minimum).ToArray();
        int[] growth = new int[capacity.Length];
        if (capacity.All(width => width == capacity[0]))
            return growth.Select((_, index) => minimum + (int)(available / capacity.Length) +
                (index < available % capacity.Length ? 1 : 0)).ToArray();

        var active = capacity.Select((width, index) => (Width: width, Index: index, Weight: Math.Sqrt(width)))
            .Where(column => column.Width > 0).OrderBy(column => column.Width).ToArray();
        long remaining = available;
        double totalWeight = active.Sum(column => column.Weight);
        // Water-fill in bulk, capping short columns before distributing individual remainder cells.
        foreach (var column in active)
        {
            if (remaining / totalWeight <= column.Weight) break;
            growth[column.Index] = column.Width;
            remaining -= column.Width;
            totalWeight -= column.Weight;
        }

        double level = remaining / totalWeight;
        foreach (var column in active)
            if (growth[column.Index] != column.Width)
                growth[column.Index] = Math.Min(column.Width, (int)Math.Floor(level * column.Weight));

        long allocated = growth.Sum(width => (long)width);
        while (allocated > available)
        {
            int worst = -1;
            for (int index = 0; index < growth.Length; index++)
                if (growth[index] > 0 && (worst < 0 || Compare(index, worst, 0) >= 0)) worst = index;
            growth[worst]--;
            allocated--;
        }
        while (allocated < available)
        {
            int best = -1;
            for (int index = 0; index < growth.Length; index++)
                if (growth[index] < capacity[index] && (best < 0 || Compare(index, best, 1) < 0)) best = index;
            growth[best]++;
            allocated++;
        }
        return growth.Select(width => width + minimum).ToArray();

        // Exact squared cross products also give the pinned lower-index tie break.
        int Compare(int left, int right, int next)
        {
            Int128 a = (Int128)growth[left] + next, b = (Int128)growth[right] + next;
            return (a * a * capacity[right]).CompareTo(b * b * capacity[left]);
        }
    }

    private static int[] Balanced(int[] intrinsic, int minimum, long available, long total)
    {
        long evenShare = Math.Max(minimum, available / intrinsic.Length);
        int[] floors = intrinsic.Select(width => (int)Math.Min(width, evenShare)).ToArray();
        int[] capacity = intrinsic.Select((width, index) => width - floors[index]).ToArray();
        double[] weights = capacity.Select(width => Math.Sqrt(width)).ToArray();
        double totalWeight = weights.Sum();
        long targetShrink = total - available;
        double[] fractions = new double[intrinsic.Length];
        int[] shrink = new int[intrinsic.Length];
        long remaining = targetShrink;
        for (int index = 0; index < shrink.Length; index++)
        {
            double exact = weights[index] / totalWeight * targetShrink;
            shrink[index] = Math.Min(capacity[index], (int)Math.Floor(exact));
            fractions[index] = exact - shrink[index];
            remaining -= shrink[index];
        }

        while (remaining > 0)
        {
            int best = -1;
            for (int index = 0; index < shrink.Length; index++)
            {
                if (shrink[index] >= capacity[index]) continue;
                if (best < 0 || fractions[index] > fractions[best] ||
                    (fractions[index] == fractions[best] && capacity[index] > capacity[best])) best = index;
            }
            if (fractions[best] > 0)
            {
                shrink[best]++;
                fractions[best] = 0;
                remaining--;
            }
            else
            {
                // After fractions are spent, upstream picks the same largest-capacity column
                // until it reaches its floor. Apply that run in one operation.
                int extra = (int)Math.Min(remaining, capacity[best] - shrink[best]);
                shrink[best] += extra;
                remaining -= extra;
            }
        }
        return intrinsic.Select((width, index) => width - shrink[index]).ToArray();
    }
}
