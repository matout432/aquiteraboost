using System.Collections.Concurrent;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;

namespace Aquitera.GameBooster.Games;

/// <summary>
/// Detects when installed games start and stop. Every poll lists process IDs (one cheap system call)
/// and resolves the executable path only for processes it has not seen before, with
/// PROCESS_QUERY_LIMITED_INFORMATION: the same read-only access Task Manager uses. It never reads
/// game memory, injects code or opens handles with more rights, so it does not interfere with anti-cheats.
/// A game counts as running while any process started from its install folder is alive.
/// </summary>
public sealed class GameProcessWatcher : IDisposable
{
    private readonly Func<IReadOnlyList<GameInstall>> _games;
    private readonly TimeSpan _interval;
    private readonly object _gate = new();
    private readonly Dictionary<int, string?> _seen = new();                     // pid -> game UniqueId, null = not a game
    private readonly ConcurrentDictionary<string, ConcurrentDictionary<int, byte>> _running = new();
    private readonly Dictionary<string, GameInstall> _runningGames = new();
    private Timer? _timer;
    private int _polling;

    public GameProcessWatcher(Func<IReadOnlyList<GameInstall>> games, TimeSpan interval)
    {
        _games = games;
        _interval = interval;
    }

    public event Action<GameInstall>? GameStarted;
    public event Action<GameInstall>? GameExited;
    public event Action<Exception>? PollFailed;

    public bool IsRunning => _timer is not null;

    /// <summary>Lock-free: called from PresentMon's output thread for every frame.</summary>
    public bool IsGameProcess(string gameUniqueId, int pid) =>
        _running.TryGetValue(gameUniqueId, out var pids) && pids.ContainsKey(pid);

    public IReadOnlyCollection<int> ProcessIds(string gameUniqueId) =>
        _running.TryGetValue(gameUniqueId, out var pids) ? pids.Keys.ToList() : [];

    public void Start() => _timer ??= new Timer(_ => SafePoll(), null, TimeSpan.Zero, _interval);

    public void Stop()
    {
        _timer?.Dispose();
        _timer = null;
    }

    private void SafePoll()
    {
        if (Interlocked.Exchange(ref _polling, 1) == 1) return;
        try { PollOnce(); }
        catch (Exception ex) { PollFailed?.Invoke(ex); }
        finally { Volatile.Write(ref _polling, 0); }
    }

    public void PollOnce()
    {
        var started = new List<GameInstall>();
        var exited = new List<GameInstall>();
        lock (_gate)
        {
            var folders = _games()
                .Select(g => (Folder: NormalizeFolder(g.InstallPath), Game: g))
                .Where(x => x.Folder is not null)
                .OrderByDescending(x => x.Folder!.Length) // most specific folder wins
                .ToList();

            var pids = NativeProcesses.EnumerateIds();
            var alive = new HashSet<int>(pids);

            foreach (var pid in pids)
            {
                if (_seen.ContainsKey(pid)) continue;
                var path = NativeProcesses.TryGetImagePath(pid);
                GameInstall? match = null;
                if (path is not null)
                    foreach (var (folder, game) in folders)
                        if (path.StartsWith(folder!, StringComparison.OrdinalIgnoreCase)) { match = game; break; }

                _seen[pid] = match?.UniqueId;
                if (match is null) continue;
                var set = _running.GetOrAdd(match.UniqueId, _ => new ConcurrentDictionary<int, byte>());
                var first = set.IsEmpty;
                set[pid] = 0;
                if (first)
                {
                    _runningGames[match.UniqueId] = match;
                    started.Add(match);
                }
            }

            foreach (var pid in _seen.Keys.Where(p => !alive.Contains(p)).ToList())
            {
                var id = _seen[pid];
                _seen.Remove(pid);
                if (id is null || !_running.TryGetValue(id, out var set)) continue;
                set.TryRemove(pid, out _);
                if (!set.IsEmpty) continue;
                _running.TryRemove(id, out _);
                if (_runningGames.Remove(id, out var game)) exited.Add(game);
            }
        }

        // Raised outside the lock so handlers can call back into the watcher.
        foreach (var g in started) GameStarted?.Invoke(g);
        foreach (var g in exited) GameExited?.Invoke(g);
    }

    public static string? NormalizeFolder(string installPath)
    {
        if (string.IsNullOrWhiteSpace(installPath) || installPath.Length < 4) return null; // never match a whole drive
        try { return Path.GetFullPath(installPath).TrimEnd('\\') + "\\"; }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return null; }
    }

    public void Dispose() => Stop();
}

public static class NativeProcesses
{
    private const uint ProcessQueryLimitedInformation = 0x1000;

    public static int[] EnumerateIds()
    {
        var buffer = new uint[1024];
        while (true)
        {
            var bytes = (uint)(buffer.Length * sizeof(uint));
            if (!K32EnumProcesses(buffer, bytes, out var needed)) throw new Win32Exception(Marshal.GetLastWin32Error());
            if (needed < bytes) return buffer.Take((int)(needed / sizeof(uint))).Select(u => (int)u).ToArray();
            buffer = new uint[buffer.Length * 2];
        }
    }

    /// <summary>Full executable path, or null if the process is gone or access is denied.</summary>
    public static string? TryGetImagePath(int pid)
    {
        if (pid is 0 or 4) return null; // Idle and System
        var handle = OpenProcess(ProcessQueryLimitedInformation, false, pid);
        if (handle == IntPtr.Zero) return null;
        try
        {
            var sb = new StringBuilder(1024);
            var size = (uint)sb.Capacity;
            return QueryFullProcessImageNameW(handle, 0, sb, ref size) ? sb.ToString(0, (int)size) : null;
        }
        finally { CloseHandle(handle); }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool K32EnumProcesses([Out] uint[] processIds, uint size, out uint needed);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, int pid);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryFullProcessImageNameW(IntPtr process, uint flags, StringBuilder name, ref uint size);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr handle);
}
