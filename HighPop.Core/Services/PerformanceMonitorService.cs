using System.Diagnostics;

namespace HighPop.Services;

/// <summary>A total over several processes. <see cref="CpuPercent"/> is of the whole machine, <see cref="CpuCores"/> of one core.</summary>
public sealed record ProcessTotals(
    int Processes,
    double CpuPercent,
    double CpuCores,
    long MemoryMb,
    long PrivateMb,
    int Threads);

/// <summary>
/// Samples one process. CPU is reported two ways because they answer different questions:
/// <see cref="CurrentCpu"/> is the share of the whole machine (all logical cores = 100), and
/// <see cref="CurrentCpuCore"/> is the share of a single core (a Rust server whose main thread is
/// saturated reads about 100 here, which is the number that matters for tick rate).
/// </summary>
public class ProcessMonitor : IDisposable
{
    private readonly int _pid;
    private Process? _proc;
    private TimeSpan _lastCpu;
    private DateTime _lastCpuTime;

    public int Pid => _pid;
    public double CurrentCpu { get; private set; }
    public double CurrentCpuCore { get; private set; }
    /// <summary>Working set: the memory the process holds in RAM right now.</summary>
    public long CurrentMemMb { get; private set; }
    /// <summary>Private bytes: memory the process has committed for itself.</summary>
    public long PrivateMb { get; private set; }
    public int Threads { get; private set; }
    public bool Alive { get; private set; } = true;

    public ProcessMonitor(int pid)
    {
        _pid         = pid;
        _proc        = Process.GetProcessById(pid);
        _lastCpu     = _proc.TotalProcessorTime;
        _lastCpuTime = DateTime.UtcNow;
    }

    public void Dispose()
    {
        _proc?.Dispose();
        _proc = null;
    }

    public void Sample()
    {
        try
        {
            _proc ??= Process.GetProcessById(_pid);
            _proc.Refresh();
            if (_proc.HasExited) { Clear(); return; }

            var now     = DateTime.UtcNow;
            var cpuNow  = _proc.TotalProcessorTime;
            var elapsed = (now - _lastCpuTime).TotalSeconds;

            if (elapsed > 0)
            {
                var core = (cpuNow - _lastCpu).TotalSeconds / elapsed * 100.0;
                CurrentCpuCore = Math.Max(0, core);
                CurrentCpu     = Math.Clamp(core / Environment.ProcessorCount, 0, 100);
            }

            _lastCpu     = cpuNow;
            _lastCpuTime = now;

            CurrentMemMb = _proc.WorkingSet64 / (1024 * 1024);
            PrivateMb    = _proc.PrivateMemorySize64 / (1024 * 1024);
            Threads      = _proc.Threads.Count;
            Alive        = true;
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or ArgumentException)
        {
            // The process ended between samples. Show zero rather than the last busy reading.
            Clear();
        }
    }

    private void Clear()
    {
        Alive = false;
        CurrentCpu = CurrentCpuCore = 0;
        CurrentMemMb = PrivateMb = 0;
        Threads = 0;
    }
}

public class PerformanceMonitorService : IDisposable
{
    private readonly System.Timers.Timer _timer;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, ProcessMonitor> _monitors = new();
    private readonly ProcessMonitor? _self;
    private readonly DateTime _startedUtc = DateTime.UtcNow;
    private int _sampling;

    public PerformanceMonitorService()
    {
        try { _self = new ProcessMonitor(Environment.ProcessId); }
        catch { /* the manager's own numbers are a convenience; never block start-up on them */ }

        _timer = new System.Timers.Timer(2000);
        _timer.Elapsed += (_, _) => SampleAll();
        _timer.Start();
        SampleAll();
    }

    /// <summary>HighPop's own process (the desktop app or the headless host).</summary>
    public ProcessMonitor? Self => _self;

    public TimeSpan ManagerUptime => DateTime.UtcNow - _startedUtc;

    public void Track(string serverId, int pid)
    {
        try
        {
            var next = new ProcessMonitor(pid);
            Untrack(serverId);
            _monitors[serverId] = next;
        }
        catch { }
    }

    /// <summary>Tracks the server only if it is not already followed on this PID, so the baseline is not reset.</summary>
    public void EnsureTracked(string serverId, int pid)
    {
        if (_monitors.TryGetValue(serverId, out var existing) && existing.Pid == pid) return;
        Track(serverId, pid);
    }

    /// <summary>Follows exactly these running servers and drops the rest. Used by the headless host.</summary>
    public void Sync(IEnumerable<(string ServerId, int Pid)> running)
    {
        var live = running.ToDictionary(r => r.ServerId, r => r.Pid);
        foreach (var id in _monitors.Keys.Where(id => !live.ContainsKey(id)).ToList()) Untrack(id);
        foreach (var (id, pid) in live) EnsureTracked(id, pid);
    }

    public void Untrack(string serverId)
    {
        if (_monitors.TryRemove(serverId, out var monitor)) monitor.Dispose();
    }

    public ProcessMonitor? Get(string serverId)
        => _monitors.TryGetValue(serverId, out var m) ? m : null;

    /// <summary>Everything RustDedicated is using right now, added up across the managed servers.</summary>
    public ProcessTotals GetServerTotals()
    {
        var alive = _monitors.Values.Where(m => m.Alive).ToList();
        return new ProcessTotals(
            alive.Count,
            Math.Round(alive.Sum(m => m.CurrentCpu), 1),
            Math.Round(alive.Sum(m => m.CurrentCpuCore), 1),
            alive.Sum(m => m.CurrentMemMb),
            alive.Sum(m => m.PrivateMb),
            alive.Sum(m => m.Threads));
    }

    public ProcessTotals GetSelfTotals() => _self is { Alive: true } s
        ? new ProcessTotals(1, Math.Round(s.CurrentCpu, 1), Math.Round(s.CurrentCpuCore, 1), s.CurrentMemMb, s.PrivateMb, s.Threads)
        : new ProcessTotals(0, 0, 0, 0, 0, 0);

    private void SampleAll()
    {
        if (Interlocked.Exchange(ref _sampling, 1) != 0) return;
        try
        {
            _self?.Sample();
            foreach (var m in _monitors.Values) m.Sample();
        }
        finally
        {
            Volatile.Write(ref _sampling, 0);
        }
    }

    public void Dispose()
    {
        _timer.Stop();
        _timer.Dispose();
        foreach (var id in _monitors.Keys) Untrack(id);
        _self?.Dispose();
    }
}
