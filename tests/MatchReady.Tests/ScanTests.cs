using MatchReady.Boost;
using MatchReady.Config;
using MatchReady.Safety;
using MatchReady.Scan;
using MatchReady.Sys;
using Microsoft.Win32;

namespace MatchReady.Tests;

/// <summary>v1.4: "Scan my PC" and the startup list.</summary>
[Collection("engine")]
public class ScanTests
{
    const long MB = 1024 * 1024;

    sealed class FakeSource : IScanSource
    {
        public Dictionary<string, string> Paths = new(), Makers = new();
        public List<string> Opened = new();
        public IReadOnlyList<ProcSample> SampleProcesses() => Array.Empty<ProcSample>();
        public IReadOnlyDictionary<int, GpuSample> SampleGpu() => new Dictionary<int, GpuSample>();
        public IReadOnlyList<ServiceProc> ListServices() => Array.Empty<ServiceProc>();
        public string? GetProcessPath(ProcInfo p)
        {
            Opened.Add(p.Name);
            return Paths.GetValueOrDefault(p.Name) ?? $@"C:\Program Files\{p.Name}\{p.Name}.exe";
        }
        public FileFacts ReadFile(string path) => new(Makers.GetValueOrDefault(Path.GetFileNameWithoutExtension(path)) ?? "Some Maker", "");
    }

    readonly FakeSource _src = new();
    readonly AppConfig _cfg = Defaults.Create();

    ScanResult Sort(params string[] names) => Sort(names.Select((n, i) => (n, 1, new Usage(1, 400 * MB, 0, 0))).ToArray());

    ScanResult Sort((string Name, int Session, Usage Usage)[] procs, params ServiceProc[] services) =>
        new PcScanner(_src, _cfg, sessionId: 1).Sort(
            procs.Select((p, i) => (new ProcSample(p.Name, 100 + i, p.Session, 0, 0), p.Usage)).ToList(), services);

    [Theory]
    [InlineData("cs2")]
    [InlineData("steam")]
    [InlineData("steamwebhelper")]
    [InlineData("faceitclient")]
    [InlineData("Discord")]
    [InlineData("MsMpEng")]
    [InlineData("NortonSvc")]
    [InlineData("AvastSvc")]
    [InlineData("MBAMService")]
    [InlineData("EAAntiCheat.GameService")]
    [InlineData("svchost")]
    [InlineData("msedgewebview2")]
    public void Protected_programs_are_never_opened_or_offered(string name)
    {
        var r = Sort(name);
        Assert.Empty(r.Items);
        Assert.Empty(_src.Opened);
        Assert.Equal(1, r.LeftAlone);
    }

    [Theory]
    [InlineData("Valve Corporation")]
    [InlineData("FACEIT LTD")]
    [InlineData("AO Kaspersky Lab")]
    [InlineData("Advanced Micro Devices, Inc.")]
    [InlineData("Realtek Semiconductor")]
    [InlineData("Malwarebytes Inc.")]
    public void Unknown_programs_from_game_security_and_driver_makers_are_left_alone(string maker)
    {
        _src.Makers["mystery"] = maker;
        Assert.Empty(Sort("mystery").Items);
    }

    [Fact]
    public void Programs_in_the_Windows_folder_are_left_alone()
    {
        _src.Paths["SearchApp"] = Environment.GetFolderPath(Environment.SpecialFolder.Windows) + @"\SystemApps\SearchApp.exe";
        Assert.Empty(Sort("SearchApp").Items);
    }

    [Fact]
    public void Sorts_known_unknown_device_and_already_closed_programs()
    {
        _src.Makers["OddMouseTool"] = "Logitech, Inc.";
        var r = Sort("qbittorrent", "Mystery", "OddMouseTool", "NZXT CAM", "OneDrive", "Voicemod");
        Assert.Equal(Verdict.Safe, One(r, "qbittorrent").Verdict);
        Assert.Equal(Verdict.Choice, One(r, "Mystery").Verdict);
        Assert.Equal(Verdict.Keep, One(r, "OddMouseTool").Verdict);
        Assert.Equal(Verdict.Keep, One(r, "NZXT CAM").Verdict);
        Assert.Equal(Verdict.Keep, One(r, "Voicemod").Verdict);
        Assert.Equal(Verdict.AlreadyClosed, One(r, "OneDrive").Verdict);
    }

    [Fact]
    public void Tiny_unknown_programs_are_counted_not_shown()
    {
        var tiny = new Usage(0, 2 * MB, 0, 0);
        var r = Sort(new[] { ("tinything", 1, tiny), ("FocusritePlayback", 1, tiny), ("qbittorrent", 1, tiny) });
        Assert.Equal(1, r.TooSmall);
        Assert.Equal(Verdict.Keep, One(r, "FocusritePlayback").Verdict); // maker missing from the file: the name is enough
        Assert.Equal(Verdict.Safe, One(r, "qbittorrent").Verdict);
    }

    [Fact]
    public void Processes_of_one_program_are_added_together()
    {
        var u = new Usage(1.5, 200 * MB, 1, 50 * MB);
        var r = Sort(new[] { ("Overwolf", 1, u), ("OverwolfBrowser", 1, u), ("OverwolfBrowser", 1, u) });
        var i = Assert.Single(r.Items);
        Assert.Equal(4.5, i.Usage.Cpu, 3);
        Assert.Equal(600 * MB, i.Usage.Ram);
        Assert.Equal(2, i.Processes.Count);
        Assert.Equal(Impact.Heavy, i.Usage.Impact);
    }

    [Fact]
    public void Open_browsers_are_offered_because_auto_mode_leaves_them_open()
    {
        var i = Assert.Single(Sort("chrome", "msedge").Items);
        Assert.True(i.IsBrowsers);
        Assert.Equal(Verdict.Choice, i.Verdict);
        Assert.Equal(1, PcScanner.Apply(_cfg, new[] { i }));
        Assert.Equal(AskMode.AlwaysClose, _cfg.Browsers);
        Assert.Equal(Verdict.AlreadyClosed, Assert.Single(Sort("chrome", "msedge").Items).Verdict);
    }

    [Fact]
    public void Background_services_are_paused_not_closed_and_only_when_allowed()
    {
        var u = new Usage(1, 400 * MB, 0, 0);
        var r = Sort(new[] { ("VendorSvc", 0, u), ("FaceSvc", 0, u), ("Helper", 0, u) },
            new ServiceProc("VendorService", "Vendor Service", 100), new ServiceProc("FACEITService", "FACEIT", 101));
        var i = Assert.Single(r.Items); // the FACEIT service and the helper with no service are left alone
        Assert.Equal("Vendor Service", i.Label);
        Assert.Equal(1, PcScanner.Apply(_cfg, new[] { i }));
        Assert.Contains(_cfg.Services, s => s.Name == "VendorService" && s.Enabled);
        Assert.DoesNotContain(_cfg.Apps, a => a.Processes.Contains("VendorSvc"));
    }

    [Fact]
    public void Ticked_programs_are_closed_by_the_next_boost()
    {
        var r = Sort("Mystery", "qbittorrent");
        Assert.Equal(2, PcScanner.Apply(_cfg, r.Items));
        Assert.All(_cfg.Apps.Where(a => a.Id.StartsWith("scan-")), a => { Assert.False(a.Reopen); Assert.Equal(UI.SettingsWindow.CustomGroup, a.Group); });

        var os = new FakeSystemOps();
        os.Procs.Add(new ProcInfo("Mystery", 7, 1));
        os.Procs.Add(new ProcInfo("cs2", 8, 1));
        var dir = Directory.CreateTempSubdirectory("mr-scan").FullName;
        AppPaths.OverrideDataDir(dir);
        new BoostEngine(os, _cfg, sessionId: 1).Run(new BoostOptions { JournalPath = Path.Combine(dir, "session.json"), GracePeriod = TimeSpan.Zero });
        Assert.Contains("close:Mystery", os.Calls);
        Assert.DoesNotContain("cs2", os.TouchedProcs);

        PcScanner.Apply(_cfg, Sort("cs2", "steam").Items); // nothing to add
        Assert.DoesNotContain(_cfg.Apps, a => a.Processes.Any(ProtectedList.IsProtectedProcess));
    }

    [Fact]
    public void Common_names_only_match_their_own_folder()
    {
        _src.Paths["node"] = @"C:\Tools\Thing\node.exe";
        PcScanner.Apply(_cfg, Sort("node").Items);
        Assert.Equal(@"C:\Tools\Thing\", _cfg.Apps.Single(a => a.Processes.Contains("node")).PathContains);
    }

    [Fact]
    public void Usage_is_averaged_over_the_scan()
    {
        var m = new UsageMeter();
        var second = TimeSpan.TicksPerSecond;
        m.Add(new[] { new ProcSample("a", 1, 1, 50 * second, 100 * MB) }, new Dictionary<int, GpuSample> { [1] = new(10, 300 * MB) });
        m.Add(new[] { new ProcSample("a", 1, 1, 54 * second, 300 * MB), new ProcSample("late", 2, 1, 9 * second, MB) },
            new Dictionary<int, GpuSample> { [1] = new(30, 200 * MB) });
        var all = m.Finish(TimeSpan.FromSeconds(10), cores: 4);
        var a = all.Single(x => x.Proc.Name == "a").Usage;
        Assert.Equal(10, a.Cpu, 3);              // 4 s of work in 10 s on 4 cores
        Assert.Equal(200 * MB, a.Ram);
        Assert.Equal(20, a.Gpu, 3);
        Assert.Equal(300 * MB, a.GpuMemory);
        Assert.Equal(0, all.Single(x => x.Proc.Name == "late").Usage.Cpu, 3); // time from before the scan doesn't count
    }

    [Fact]
    public void The_real_snapshot_matches_the_process_list()
    {
        using var src = new WindowsScanSource(new WindowsSystemOps());
        using var me = System.Diagnostics.Process.GetCurrentProcess();
        var mine = src.SampleProcesses().Single(p => p.Pid == Environment.ProcessId);
        Assert.Equal(me.ProcessName, mine.Name);
        Assert.Equal(me.SessionId, mine.SessionId);
        Assert.InRange(mine.CpuTicks, 1, me.TotalProcessorTime.Ticks + TimeSpan.TicksPerSecond);
        Assert.InRange(mine.RamBytes, 5 * MB, 8000 * MB);
        Assert.Contains(src.ListServices(), s => s.Name.Equals("RpcSs", StringComparison.OrdinalIgnoreCase) && s.Pid > 0);
    }

    [Theory]
    [InlineData("pid_1234_luid_0x0_0x1_phys_0", 1234)]
    [InlineData("luid_0x0", null)]
    public void Graphics_counter_names_give_the_process_id(string name, int? pid) => Assert.Equal(pid, WindowsScanSource.PidOf(name));

    [Fact]
    public void Scan_can_be_cancelled()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.Throws<OperationCanceledException>(() => new PcScanner(_src, _cfg).Run(TimeSpan.FromSeconds(30), null, cts.Token));
    }

    // ---------------- Startup list (on throw-away registry keys, never the real ones) ----------------

    [Theory]
    [InlineData("\"C:\\A b\\x.exe\" --tray", @"C:\A b\x.exe")]
    [InlineData(@"C:\A b\x.exe -s", @"C:\A b\x.exe")]
    [InlineData("rundll32", null)]
    public void Finds_the_program_in_a_command_line(string command, string? exe) => Assert.Equal(exe, StartupItems.ExeOf(command));

    [Fact]
    public void Startup_switches_turn_off_and_undo_exactly()
    {
        const string approved = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
        var root = @"Software\MatchReadyTests-" + Guid.NewGuid().ToString("N");
        var dir = Directory.CreateTempSubdirectory("mr-startup").FullName;
        AppPaths.OverrideDataDir(dir);
        try
        {
            using var user = Registry.CurrentUser.CreateSubKey(root + @"\user");
            using var machine = Registry.CurrentUser.CreateSubKey(root + @"\machine");
            using (var run = user.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run"))
            {
                run.SetValue("Mystery", @"""C:\Apps\mystery.exe"" -q");
                run.SetValue("WasOff", @"C:\Apps\wasoff.exe");
                run.SetValue("Steam", @"""C:\Steam\steam.exe"" -silent");
                run.SetValue("Discord", @"C:\Discord\Update.exe --processStart Discord.exe");
                run.SetValue("SecurityHealth", @"%windir%\system32\SecurityHealthSystray.exe");
            }
            var offBytes = new byte[] { 3, 0, 0, 0, 1, 2, 3, 4, 5, 6, 7, 8 };
            using (var k = user.CreateSubKey(approved)) k.SetValue("WasOff", offBytes, RegistryValueKind.Binary);

            var items = new StartupItems(user, machine, Path.Combine(dir, "none"), Path.Combine(dir, "none2"), Path.Combine(dir, "undo.json"), _ => new FileFacts("", ""));
            var list = items.List();
            Assert.Equal(new[] { "Mystery", "WasOff" }, list.Select(i => i.Name)); // Steam, Discord and security aren't listed
            Assert.True(list[0].Enabled);
            Assert.False(list[1].Enabled);

            items.Set(list[0], false);
            items.Set(list[1], true);
            items.Set(list[1], false);
            Assert.Equal(new[] { false, false }, items.List().Select(i => i.Enabled));
            Assert.Equal(2, items.UndoCount);

            Assert.Equal(2, items.UndoAll());
            using var after = user.OpenSubKey(approved)!;
            Assert.Null(after.GetValue("Mystery"));                       // there was no value before
            Assert.Equal(offBytes, (byte[])after.GetValue("WasOff")!);    // the exact old bytes
            Assert.Equal(0, items.UndoCount);
            Assert.Equal(0, items.UndoAll());
        }
        finally { Registry.CurrentUser.DeleteSubKeyTree(root, false); }
    }

    ScanItem One(ScanResult r, string process) => r.Items.Single(i => i.Processes.Contains(process));
}
