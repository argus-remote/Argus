namespace RemoteAdmin.Server;

/// <summary>
/// Presence of the operators working on the same machine (one entry per open dashboard tab),
/// used to show their cursors in the remote desktop view with a distinct color.
/// </summary>
internal static class OperatorPresence
{
    public sealed class Entry
    {
        public required string Id { get; init; }
        public required string Machine { get; init; }
        public required string Operator { get; init; }
        public required Color Color { get; init; }
        public double X { get; set; } = 0.5;
        public double Y { get; set; } = 0.5;
        public long LastSeen { get; set; }
    }

    private static readonly List<Entry> Entries = new();
    private static readonly Color[] Palette =
    {
        Color.DodgerBlue,
        Color.Orange,
        Color.MediumSeaGreen,
        Color.MediumPurple,
        Color.DeepPink,
        Color.Goldenrod
    };
    private static int _nextColor;

    /// <summary>Raised when another operator moved, so every open view repaints.</summary>
    public static event Action? Changed;

    public static Entry Register(string machine)
    {
        lock (Entries)
        {
            var entry = new Entry
            {
                Id = Guid.NewGuid().ToString("N"),
                Machine = machine,
                Operator = Environment.UserName,
                Color = Palette[_nextColor++ % Palette.Length],
                LastSeen = Environment.TickCount64
            };
            Entries.Add(entry);
            return entry;
        }
    }

    public static void Update(Entry entry, double x, double y)
    {
        lock (Entries)
        {
            entry.X = x;
            entry.Y = y;
            entry.LastSeen = Environment.TickCount64;
        }

        Changed?.Invoke();
    }

    public static void Unregister(Entry entry)
    {
        lock (Entries)
        {
            Entries.Remove(entry);
        }

        Changed?.Invoke();
    }

    /// <summary>Other operators on the same machine, seen in the last 5 seconds.</summary>
    public static Entry[] Others(Entry entry)
    {
        lock (Entries)
        {
            var now = Environment.TickCount64;
            return Entries
                .Where(other => !ReferenceEquals(other, entry)
                                && other.Machine == entry.Machine
                                && now - other.LastSeen < 5000)
                .ToArray();
        }
    }
}
