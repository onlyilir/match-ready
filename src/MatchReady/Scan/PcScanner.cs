using System.Diagnostics;
using MatchReady.Config;
using MatchReady.Safety;
using MatchReady.Sys;

namespace MatchReady.Scan;

public enum Impact { Small, Medium, Heavy }

/// <summary>Average use over the scan. CPU and Gpu are percent of the whole PC; memory is in bytes.</summary>
public sealed record Usage(double Cpu, long Ram, double Gpu, long GpuMemory)
{
    public static readonly Usage None = new(0, 0, 0, 0);

    public static Usage operator +(Usage a, Usage b) =>
        new(a.Cpu + b.Cpu, a.Ram + b.Ram, a.Gpu + b.Gpu, a.GpuMemory + b.GpuMemory);

    const long MB = 1024 * 1024;

    public Impact Impact =>
        Cpu >= 2 || Gpu >= 3 || GpuMemory >= 400 * MB || Ram >= 1500 * MB ? Impact.Heavy
        : Cpu >= 0.4 || Gpu >= 0.5 || GpuMemory >= 100 * MB || Ram >= 300 * MB ? Impact.Medium
        : Impact.Small;

    /// <summary>Only for sorting: roughly how much each number matters to a CPU-heavy game.</summary>
    public double Score => Cpu * 10 + Gpu * 8 + GpuMemory / (100.0 * MB) + Ram / (300.0 * MB);
}

public sealed class ScanItem
{
    public required string Label { get; init; }
    public required Verdict Verdict { get; init; }
    public required string Why { get; init; }
    public string Maker { get; init; } = "";
    public Usage Usage { get; init; } = Usage.None;
    public List<string> Processes { get; init; } = new();
    /// <summary>Windows services behind it: these get paused instead of closed.</summary>
    public List<(string Name, string Label)> Services { get; init; } = new();
    /// <summary>The entry it already has in Settings, if any.</summary>
    public AppEntry? Known { get; init; }
    /// <summary>For common names like "launcher": only this folder counts.</summary>
    public string? Folder { get; init; }
    /// <summary>All browsers share one setting ("Always close").</summary>
    public bool IsBrowsers { get; init; }
}

public sealed class ScanResult
{
    public List<ScanItem> Items { get; } = new();
    /// <summary>Programs that are never offered: the game side, security, drivers and Windows itself.</summary>
    public int LeftAlone { get; set; }
    /// <summary>Unknown programs that use next to nothing. Closing them would change nothing.</summary>
    public int TooSmall { get; set; }
    public int Seconds { get; set; }

    public IEnumerable<ScanItem> Of(Verdict v) => Items.Where(i => i.Verdict == v).OrderByDescending(i => i.Usage.Score);
}

/// <summary>
/// "Scan my PC": measures every program for a while, then sorts them. It only reads.
/// Protected programs are dropped by name before anything looks at their files, so the game, Steam, FACEIT
/// and security software are never opened.
/// </summary>
public sealed class PcScanner
{
    readonly IScanSource _src;
    readonly AppConfig _cfg;
    readonly int _session;
    static readonly string Windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows) + "\\";

    public PcScanner(IScanSource src, AppConfig cfg, int? sessionId = null)
    {
        _src = src;
        _cfg = cfg;
        _session = sessionId ?? Process.GetCurrentProcess().SessionId;
    }

    /// <summary>Takes the whole duration. Call it off the UI thread.</summary>
    public ScanResult Run(TimeSpan duration, IProgress<double>? progress = null, CancellationToken ct = default)
    {
        const int stepMs = 1000;
        var watch = Stopwatch.StartNew();
        var meter = new UsageMeter();
        meter.Add(_src.SampleProcesses(), _src.SampleGpu());
        while (watch.Elapsed < duration)
        {
            if (ct.WaitHandle.WaitOne(stepMs)) ct.ThrowIfCancellationRequested();
            meter.Add(_src.SampleProcesses(), _src.SampleGpu());
            progress?.Report(Math.Min(1, watch.Elapsed / duration));
        }
        var usage = meter.Finish(watch.Elapsed, Environment.ProcessorCount);
        var result = Sort(usage, _src.ListServices());
        result.Seconds = (int)Math.Round(watch.Elapsed.TotalSeconds);
        return result;
    }

    public ScanResult Sort(IReadOnlyList<(ProcSample Proc, Usage Usage)> procs, IReadOnlyList<ServiceProc> services)
    {
        var result = new ScanResult();
        var groups = new Dictionary<string, Draft>(StringComparer.OrdinalIgnoreCase);
        var leftAlone = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var files = new Dictionary<string, FileFacts>(StringComparer.OrdinalIgnoreCase);
        var byPid = services.ToLookup(s => s.Pid);

        foreach (var (p, usage) in procs)
        {
            if (p.Pid is 0 or 4) continue;
            if (ProtectedList.IsProtectedProcess(p.Name) || KnownPrograms.IsPartOfAnotherProgram(p.Name))
            {
                leftAlone.Add(p.Name);
                continue;
            }
            var own = p.SessionId == _session;
            var svcs = byPid[p.Pid].ToList();
            if (!own && svcs.Count == 0) { leftAlone.Add(p.Name); continue; } // another user's program, or a service's helper
            if (svcs.Any(s => ProtectedList.IsProtectedService(s.Name))) { leftAlone.Add(p.Name); continue; }

            string? path;
            try { path = _src.GetProcessPath(new ProcInfo(p.Name, p.Pid, p.SessionId)); }
            catch (ProtectedTargetException) { path = null; }
            if (string.IsNullOrEmpty(path) || path.StartsWith(Windows, StringComparison.OrdinalIgnoreCase))
            {
                leftAlone.Add(p.Name);
                continue;
            }

            // Services already in the pause list (Windows Update and so on) are handled by the boost.
            if (svcs.Count > 0 && svcs.All(s => _cfg.Services.Any(c => c.Enabled && Same(c.Name, s.Name)))) continue;

            var entry = own && svcs.Count == 0
                ? _cfg.Apps.FirstOrDefault(a => a.Processes.Any(n => Same(n, p.Name)) &&
                                                (a.PathContains == null || path.Contains(a.PathContains, StringComparison.OrdinalIgnoreCase)))
                : null;
            var known = KnownPrograms.Find(p.Name);
            if (!files.TryGetValue(path, out var facts)) files[path] = facts = _src.ReadFile(path);
            if (entry == null && KnownPrograms.MakerIsProtected(facts.Company)) { leftAlone.Add(p.Name); continue; }

            var key = entry?.Kind == AppKind.Browser ? "browsers"
                : (svcs.Count > 0 ? "svc:" : "app:") + (entry?.Id ?? known?.Label ?? p.Name);
            if (!groups.TryGetValue(key, out var d))
                groups[key] = d = new Draft { First = p.Name, Path = path, Facts = facts, Entry = entry, Known = known };
            d.Usage += usage;
            if (!d.Processes.Contains(p.Name, StringComparer.OrdinalIgnoreCase)) d.Processes.Add(p.Name);
            if (entry != null && !d.Entries.Contains(entry)) d.Entries.Add(entry);
            foreach (var s in svcs.Where(s => !d.Services.Any(x => Same(x.Name, s.Name)))) d.Services.Add((s.Name, s.Label));
        }

        foreach (var item in groups.Values.Select(Judge))
        {
            if (item is { Verdict: Verdict.Choice, Known: null, IsBrowsers: false } && item.Usage is { Cpu: < 0.05, Gpu: < 0.5, Ram: < 15 * 1024 * 1024, GpuMemory: < 15 * 1024 * 1024 })
                result.TooSmall++;
            else
                result.Items.Add(item);
        }
        result.LeftAlone = leftAlone.Count;
        return result;
    }

    ScanItem Judge(Draft d)
    {
        if (d.Entry?.Kind == AppKind.Browser)
        {
            var names = string.Join(", ", d.Entries.Select(e => e.Label));
            var always = _cfg.Browsers == AskMode.AlwaysClose;
            var open = d.Entries.Any(e => !e.Enabled);
            return Make(d, "Web browsers (" + names + ")", always && !open ? Verdict.AlreadyClosed : Verdict.Choice,
                _cfg.Browsers == AskMode.NeverClose
                    ? "You chose to never close browsers. Tick to always close them."
                    : "In Auto mode browsers stay open now. Tick to always close them. " + "Unsaved forms are lost.", browsers: true);
        }
        if (d.Entry is AppEntry e)
        {
            if (e.Enabled) return Make(d, e.Label, Verdict.AlreadyClosed, "");
            return Make(d, e.Label, e.Group == "Keep running" ? Verdict.Keep : Verdict.Choice,
                e.Note ?? "Unticked in your Settings, so it stays open.");
        }
        var service = d.Services.Count > 0;
        if (d.Known is KnownProgram k)
            return Make(d, k.Label + (service ? " (background service)" : ""), k.Verdict, k.Why);

        var label = Name(d);
        if (service) label += label.Contains("service", StringComparison.OrdinalIgnoreCase) ? "" : " (background service)";
        if (KnownPrograms.MakerMakesDevices(d.Facts.Company) || KnownPrograms.MakerMakesDevices(d.First))
            return Make(d, label, Verdict.Keep, "The maker sells mice, keyboards, headsets or PC parts, so one of yours may need it.");
        return Make(d, label, Verdict.Choice, service
            ? "Not a program Match Ready knows. It would be paused during games and started again after."
            : "Not a program Match Ready knows. Only tick it if you know you don't need it while playing.");
    }

    static ScanItem Make(Draft d, string label, Verdict v, string why, bool browsers = false) => new()
    {
        Label = label, Verdict = v, Why = why, Maker = d.Facts.Company, Usage = d.Usage, Processes = d.Processes, Services = d.Services,
        Known = browsers ? null : d.Entry, IsBrowsers = browsers,
        Folder = GenericNames.Contains(d.First) ? Path.GetDirectoryName(d.Path) + "\\" : null,
    };

    /// <summary>The program's own description, unless it's missing or useless.</summary>
    static string Name(Draft d)
    {
        var text = d.Services.Count == 1 ? d.Services[0].Label : d.Facts.Description;
        return text.Length is 0 or > 60 || GenericNames.Contains(text) ? d.First : text;
    }

    // Names many different programs use. For these the folder is remembered too, so only the ticked one is closed.
    static readonly HashSet<string> GenericNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "launcher", "node", "python", "pythonw", "java", "javaw", "update", "updater", "app", "helper", "electron", "client", "service", "agent", "server", "main", "tray",
    };

    static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    sealed class Draft
    {
        public required string First, Path;
        public required FileFacts Facts;
        public AppEntry? Entry;
        public KnownProgram? Known;
        public Usage Usage = Usage.None;
        public readonly List<string> Processes = new();
        public readonly List<AppEntry> Entries = new();
        public readonly List<(string Name, string Label)> Services = new();
    }

    // ---------------- Applying the ticks ----------------

    /// <summary>
    /// Puts the ticked programs on the boost's list. Nothing is closed here: that happens at the next boost,
    /// through the same guarded path as everything else. Returns how many were added.
    /// </summary>
    public static int Apply(AppConfig cfg, IEnumerable<ScanItem> ticked)
    {
        var added = 0;
        foreach (var item in ticked)
        {
            if (item.IsBrowsers)
            {
                cfg.Browsers = AskMode.AlwaysClose;
                foreach (var b in cfg.Apps.Where(a => a.Kind == AppKind.Browser && a.Processes.Any(p => item.Processes.Contains(p, StringComparer.OrdinalIgnoreCase))))
                    b.Enabled = true;
                added++;
                continue;
            }
            if (item.Known != null)
            {
                item.Known.Enabled = true;
                added++;
                continue;
            }
            if (item.Services.Count > 0)
            {
                var ok = item.Services.Where(s => !ProtectedList.IsProtectedService(s.Name)).ToList();
                foreach (var (name, label) in ok)
                {
                    var old = cfg.Services.FirstOrDefault(s => Same(s.Name, name));
                    if (old != null) old.Enabled = true;
                    else cfg.Services.Add(new ServiceEntry { Name = name, Label = label });
                }
                if (ok.Count > 0) added++;
                continue;
            }

            var names = KnownPrograms.Find(item.Processes[0])?.Processes ?? item.Processes.ToArray();
            names = names.Where(n => !ProtectedList.IsProtectedProcess(n)).ToArray();
            if (names.Length == 0) continue;
            var id = "scan-" + item.Label.ToLowerInvariant();
            cfg.Apps.RemoveAll(a => a.Id == id);
            cfg.Apps.Add(new AppEntry
            {
                Id = id, Label = item.Label, Group = UI.SettingsWindow.CustomGroup, Processes = names.ToList(),
                PathContains = item.Folder, Enabled = true, Reopen = false,
            });
            added++;
        }
        return added;
    }

    // ---------------- Text report ----------------

    public static string UsageText(Usage u)
    {
        var parts = new List<string>();
        if (u.Cpu >= 0.05) parts.Add($"CPU {u.Cpu:0.0}%");
        if (u.Gpu >= 0.5) parts.Add($"Graphics {u.Gpu:0}%");
        parts.Add("RAM " + UI.Ui.FormatBytes(u.Ram));
        if (u.GpuMemory >= 20L * 1024 * 1024) parts.Add("Graphics memory " + UI.Ui.FormatBytes(u.GpuMemory));
        return string.Join("  ·  ", parts);
    }

    public static readonly (Verdict Verdict, string Title)[] Titles =
    {
        (Verdict.Safe, "Safe to close"), (Verdict.Choice, "Your choice"),
        (Verdict.Keep, "Better left running"), (Verdict.AlreadyClosed, "Already closed by the boost"),
    };

    public static IEnumerable<string> Report(ScanResult r)
    {
        yield return $"Match Ready scan ({DateTime.Now:yyyy-MM-dd HH:mm}, {r.Seconds} seconds). Nothing was closed or changed.";
        foreach (var (verdict, title) in Titles)
        {
            var items = r.Of(verdict).ToList();
            if (items.Count == 0) continue;
            yield return "";
            yield return $"{title}:";
            foreach (var i in items)
                yield return $"  [{i.Usage.Impact}] {i.Label}  -  {UsageText(i.Usage)}" +
                             $"  ({string.Join(", ", i.Processes)}{(i.Maker.Length > 0 ? "; " + i.Maker : "")})";
        }
        yield return "";
        yield return $"Left alone: {r.LeftAlone} programs (the game side, security, drivers and Windows).";
        if (r.TooSmall > 0) yield return $"Not shown: {r.TooSmall} that use next to nothing.";
        if (!WindowsInfo.IsAdmin()) yield return "Not run as admin, so other makers' background services are missing from this list.";
    }
}

/// <summary>Turns snapshots into averages. Programs that start or stop during the scan count for the time they ran.</summary>
public sealed class UsageMeter
{
    sealed class Track
    {
        public required ProcSample Last;
        public long Cpu, Ram;
        public int Seen;
        public double Gpu;
        public long GpuMemory;
    }

    readonly Dictionary<(int, string), Track> _tracks = new();
    int _samples;

    public void Add(IReadOnlyList<ProcSample> procs, IReadOnlyDictionary<int, GpuSample> gpu)
    {
        _samples++;
        foreach (var p in procs)
        {
            if (!_tracks.TryGetValue((p.Pid, p.Name), out var t)) _tracks[(p.Pid, p.Name)] = t = new Track { Last = p };
            t.Cpu += Math.Max(0, p.CpuTicks - t.Last.CpuTicks);
            t.Last = p;
            t.Ram += p.RamBytes;
            t.Seen++;
            if (gpu.TryGetValue(p.Pid, out var g))
            {
                t.Gpu += g.Percent;
                t.GpuMemory = Math.Max(t.GpuMemory, g.MemoryBytes);
            }
        }
    }

    public IReadOnlyList<(ProcSample Proc, Usage Usage)> Finish(TimeSpan elapsed, int cores)
    {
        var whole = Math.Max(1.0, elapsed.Ticks * (double)Math.Max(1, cores));
        return _tracks.Values
            .Select(t => (t.Last, new Usage(100.0 * t.Cpu / whole, t.Ram / t.Seen, t.Gpu / _samples, t.GpuMemory)))
            .ToList();
    }
}
