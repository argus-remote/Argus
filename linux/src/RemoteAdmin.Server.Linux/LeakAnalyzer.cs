using RemoteAdmin.Shared;

namespace RemoteAdmin.Server;

// Samples a machine's process list over time and flags processes whose committed memory keeps
// growing (least-squares trend with a good fit) or whose handle count climbs steadily.
public static class LeakAnalyzer
{
    public sealed record Finding(
        int Pid,
        string Name,
        int Samples,
        long FirstBytes,
        long LastBytes,
        double SlopePerSample,
        double R2,
        int HandleGrowth);

    public static async Task<Finding[]> AnalyzeAsync(
        Func<CancellationToken, Task<ProcessListDto>> sample,
        int samples,
        TimeSpan interval,
        CancellationToken cancellationToken)
    {
        samples = Math.Clamp(samples, 4, 30);
        var memory = new Dictionary<int, List<long>>();
        var handles = new Dictionary<int, List<int>>();
        var names = new Dictionary<int, string>();
        for (var index = 0; index < samples; index++)
        {
            if (index > 0)
            {
                await Task.Delay(interval, cancellationToken);
            }

            var list = await sample(cancellationToken);
            foreach (var process in list.Processes)
            {
                names[process.Pid] = process.Name;
                if (!memory.TryGetValue(process.Pid, out var history))
                {
                    memory[process.Pid] = history = new List<long>();
                }

                // Private bytes track committed memory (what actually leaks); fall back to RSS.
                history.Add(process.PrivateBytes > 0 ? process.PrivateBytes : process.WorkingSetBytes);
                if (!handles.TryGetValue(process.Pid, out var handleHistory))
                {
                    handles[process.Pid] = handleHistory = new List<int>();
                }

                handleHistory.Add(process.Handles);
            }
        }

        var findings = new List<Finding>();
        foreach (var (pid, history) in memory)
        {
            if (history.Count < 4 || history.All(value => value == 0))
            {
                continue;
            }

            var handleGrowth = handles.TryGetValue(pid, out var handleHistory) && handleHistory.Count >= 4
                ? handleHistory[^1] - handleHistory[0]
                : 0;
            var netGrowth = history[^1] - history[0];
            var (slope, r2) = LinearTrend(history);
            var memoryLeak = netGrowth >= 16L * 1024 * 1024 && slope > 0 && r2 >= 0.6;
            if (!memoryLeak && handleGrowth < 150)
            {
                continue;
            }

            findings.Add(new Finding(
                pid,
                names.TryGetValue(pid, out var name) ? name : $"PID {pid}",
                history.Count,
                history[0],
                history[^1],
                slope,
                r2,
                handleGrowth));
        }

        return findings.OrderByDescending(finding => finding.SlopePerSample).ToArray();
    }

    // Least-squares slope and coefficient of determination of a sample series.
    public static (double Slope, double R2) LinearTrend(IReadOnlyList<long> values)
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
