namespace RemoteAdmin.Server;

// Least-squares trend over evenly spaced samples, used by the process leak detector.
public static class LeakTrend
{
    /// <summary>Slope (per sample) and coefficient of determination of a sample series.</summary>
    public static (double Slope, double R2) Linear(IReadOnlyList<long> values)
    {
        var count = values.Count;
        if (count < 2)
        {
            return (0, 0);
        }

        var meanX = (count - 1) / 2.0;
        var meanY = values.Average(value => (double)value);
        double sxy = 0, sxx = 0, syy = 0;
        for (var index = 0; index < count; index++)
        {
            var dx = index - meanX;
            var dy = values[index] - meanY;
            sxy += dx * dy;
            sxx += dx * dx;
            syy += dy * dy;
        }

        if (sxx <= 0 || syy <= 0)
        {
            return (0, 0);
        }

        return (sxy / sxx, sxy * sxy / (sxx * syy));
    }
}
