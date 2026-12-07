namespace AxePower.Core.Services.Uninstaller;

/// <summary>
/// Squarified treemap layout adapted from BCUninstaller's SimpleTreeMap (Apache-2.0)
/// for visualizing installed application sizes.
/// </summary>
public static class TreemapLayout
{
    public sealed record TreemapItem<T>(T Data, double Value);

    public sealed record TreemapRect<T>(T Data, double X, double Y, double Width, double Height);

    public static IReadOnlyList<TreemapRect<T>> Compute<T>(
        IReadOnlyList<TreemapItem<T>> items,
        double width,
        double height)
    {
        if (items.Count == 0 || width <= 0 || height <= 0)
            return [];

        var valid = items.Where(i => i.Value > 0).OrderByDescending(i => i.Value).ToList();
        if (valid.Count == 0)
            return [];

        double total = valid.Sum(i => i.Value);
        var result = new List<TreemapRect<T>>(valid.Count);
        LayoutRecursive(valid, total, 0, 0, width, height, result);
        return result;
    }

    private static void LayoutRecursive<T>(
        List<TreemapItem<T>> items,
        double totalValue,
        double x,
        double y,
        double width,
        double height,
        List<TreemapRect<T>> output)
    {
        if (items.Count == 0 || totalValue <= 0 || width <= 0.5 || height <= 0.5)
            return;

        if (items.Count == 1)
        {
            output.Add(new TreemapRect<T>(items[0].Data, x, y, width, height));
            return;
        }

        // Split into two balanced halves by value, alternating horizontal/vertical by aspect ratio.
        double halfTarget = totalValue / 2.0;
        double running = 0;
        int splitIndex = 0;
        for (int i = 0; i < items.Count - 1; i++)
        {
            running += items[i].Value;
            splitIndex = i + 1;
            if (running >= halfTarget)
                break;
        }

        var first = items.GetRange(0, splitIndex);
        var second = items.GetRange(splitIndex, items.Count - splitIndex);
        double firstTotal = first.Sum(i => i.Value);
        double secondTotal = totalValue - firstTotal;
        double ratio = firstTotal / totalValue;

        if (width >= height)
        {
            double w1 = width * ratio;
            LayoutRecursive(first, firstTotal, x, y, w1, height, output);
            LayoutRecursive(second, secondTotal, x + w1, y, width - w1, height, output);
        }
        else
        {
            double h1 = height * ratio;
            LayoutRecursive(first, firstTotal, x, y, width, h1, output);
            LayoutRecursive(second, secondTotal, x, y + h1, width, height - h1, output);
        }
    }
}
