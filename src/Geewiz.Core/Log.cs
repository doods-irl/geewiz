namespace Geewiz.Core;

public enum LogLevel { Info, Warning, Error }

/// <param name="Id">Increases by one per entry, across Clear().</param>
public readonly record struct LogEntry(long Id, DateTime Time, LogLevel Level, string Message);

/// <summary>
/// The editor log. Writes to stdout and keeps the most recent entries in memory for the Console panel.
/// Thread-safe. Readers poll <see cref="Version"/> instead of subscribing, so nothing holds on to them.
/// </summary>
public static class Log
{
    public const int Capacity = 5000;

    static readonly Lock Gate = new();
    static readonly Queue<LogEntry> Entries = new();
    static long _nextId;

    /// <summary>Changes whenever entries are added or cleared.</summary>
    public static long Version { get; private set; }

    public static void Info(string message) => Write(LogLevel.Info, message);
    public static void Warning(string message) => Write(LogLevel.Warning, message);
    public static void Error(string message) => Write(LogLevel.Error, message);

    public static void Write(LogLevel level, string message)
    {
        LogEntry entry;
        lock (Gate)
        {
            entry = new LogEntry(_nextId++, DateTime.Now, level, message);
            Entries.Enqueue(entry);
            if (Entries.Count > Capacity) Entries.Dequeue();
            Version++;
        }
        Console.WriteLine($"[{entry.Time:HH:mm:ss}] {level,-7} {message}");
    }

    /// <summary>Copies the kept entries, oldest first, into <paramref name="into"/> (replacing its contents).</summary>
    public static void CopyTo(List<LogEntry> into)
    {
        lock (Gate)
        {
            into.Clear();
            into.AddRange(Entries);
        }
    }

    public static void Clear()
    {
        lock (Gate)
        {
            Entries.Clear();
            Version++;
        }
    }
}
