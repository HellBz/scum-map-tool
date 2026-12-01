using System.Globalization;

namespace ScumStudio.Level.Import;

/// <summary>
/// An import refused before Unreal Engine started, or stopped while it ran, so that a drive does not fill up
/// (<see cref="EngineDiskGuard"/>). The message is English; the app words it from the properties.
/// </summary>
public sealed class EngineDiskSpaceException : IOException
{
    /// <summary>Creates the exception.</summary>
    public EngineDiskSpaceException(string message, bool stopped, string drive, long freeBytes, long usedBytes, IReadOnlyList<KeyValuePair<string, long>> largest)
        : base(message)
    {
        Stopped = stopped;
        Drive = drive;
        FreeBytes = freeBytes;
        UsedBytes = usedBytes;
        Largest = largest;
    }

    /// <summary>True when the engine was stopped while it ran; false when the import was refused before it started.</summary>
    public bool Stopped { get; }

    /// <summary>The drive (<c>C:\</c>).</summary>
    public string Drive { get; }

    /// <summary>Free bytes on <see cref="Drive"/> when the guard acted.</summary>
    public long FreeBytes { get; }

    /// <summary>Bytes the watched drives lost since the guard was made.</summary>
    public long UsedBytes { get; }

    /// <summary>The largest folders the engine writes to, largest first, with their sizes (only when <see cref="Stopped"/>).</summary>
    public IReadOnlyList<KeyValuePair<string, long>> Largest { get; }

    /// <summary>True when the engine was stopped because a drive fell below <see cref="UeCook.MinFreeWhileRunning"/>, not because of <see cref="UeCook.MaxJobGrowth"/>.</summary>
    public bool StoppedForFreeSpace => Stopped && FreeBytes < UeCook.MinFreeWhileRunning;
}

/// <summary>
/// Keeps an import from filling the disk (Discord #bug-reports, 2026-10-29: a 109 MB model, 15 minutes, "450 GB of free
/// space ... vanish"): before the engine starts every watched drive needs <see cref="UeCook.MinFreeToStart"/> free; while it
/// runs, it is stopped when a drive falls below <see cref="UeCook.MinFreeWhileRunning"/> or the drives lost more than
/// <see cref="UeCook.MaxJobGrowth"/> since the guard was made. Reading free space is cheap; the folders are measured only
/// when the guard stops the engine, to name what grew.
/// </summary>
internal sealed class EngineDiskGuard
{
    private readonly Dictionary<string, long> _start = new(StringComparer.OrdinalIgnoreCase);
    private readonly IReadOnlyList<string> _folders;
    private readonly Func<string, long> _freeSpace;

    /// <param name="drivesOf">Folders whose drives are watched (the generated project, TEMP, the engine's shared cache).</param>
    /// <param name="folders">Folders the engine writes to, measured and named when the guard stops it.</param>
    /// <param name="freeSpace">Free bytes of the drive holding a path; tests pass a fake.</param>
    public EngineDiskGuard(IEnumerable<string> drivesOf, IEnumerable<string> folders, Func<string, long>? freeSpace = null)
    {
        _freeSpace = freeSpace ?? (drive => new DriveInfo(drive).AvailableFreeSpace);
        _folders = folders.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        foreach (var drive in drivesOf.Select(f => Path.GetPathRoot(Path.GetFullPath(f))).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase))
        {
            _start[drive] = _freeSpace(drive);
        }
    }

    /// <summary>Refuses the import when a watched drive has less than <see cref="UeCook.MinFreeToStart"/> free.</summary>
    /// <exception cref="EngineDiskSpaceException">One has.</exception>
    public void CheckStart()
    {
        foreach (var (drive, free) in _start.Where(d => d.Value < UeCook.MinFreeToStart))
        {
            throw new EngineDiskSpaceException(
                $"Only {Gb(free)} is free on {drive}: importing a 3D model needs at least {Gb(UeCook.MinFreeToStart)} free there (Unreal Engine writes its shader cache, the imported files and the cooked files there while it works).",
                stopped: false, drive, free, 0, []);
        }
    }

    /// <summary>Why the engine must stop now (a drive too full, or too much used), or null.</summary>
    public EngineDiskSpaceException? Check()
    {
        if (_start.Count == 0)
        {
            return null;
        }

        var now = _start.Keys.ToDictionary(d => d, _freeSpace, StringComparer.OrdinalIgnoreCase);
        var used = _start.Sum(d => Math.Max(0, d.Value - now[d.Key]));
        var (drive, free) = now.MinBy(d => d.Value);
        if (free >= UeCook.MinFreeWhileRunning && used <= UeCook.MaxJobGrowth)
        {
            return null;
        }

        var largest = _folders.Select(f => KeyValuePair.Create(f, UeCook.SizeOf(f))).Where(f => f.Value > 0).OrderByDescending(f => f.Value).Take(3).ToList();
        var why = free < UeCook.MinFreeWhileRunning
            ? $"{drive} had only {Gb(free)} free left (an import must leave {Gb(UeCook.MinFreeWhileRunning)} free)"
            : $"it had used {Gb(used)} (an import may use at most {Gb(UeCook.MaxJobGrowth)})";
        return new EngineDiskSpaceException(
            $"Unreal Engine was stopped: {why}. Largest folders it writes to: {string.Join(", ", largest.Select(f => f.Key + " " + Gb(f.Value)))}.",
            stopped: true, drive, free, used, largest);
    }

    /// <summary>"12.3 GB".</summary>
    internal static string Gb(long bytes) => (bytes / (double)(1L << 30)).ToString("0.0", CultureInfo.InvariantCulture) + " GB";
}
