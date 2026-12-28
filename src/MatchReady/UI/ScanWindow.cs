using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using MatchReady.Config;
using MatchReady.Safety;
using MatchReady.Scan;
using MatchReady.Sys;

namespace MatchReady.UI;

/// <summary>
/// "Scan my PC": explain, measure, then let the user tick what the boost should also close.
/// Nothing is closed from this window. DialogResult true = something was added.
/// </summary>
public sealed class ScanWindow : Window
{
    static readonly TimeSpan Duration = TimeSpan.FromSeconds(30);

    readonly ISystemOps _os;
    readonly AppConfig _cfg;
    readonly StackPanel _content;
    readonly DockPanel _bar;
    readonly CancellationTokenSource _cancel = new();
    readonly List<(CheckBox Box, ScanItem Item)> _boxes = new();
    Button? _add;

    /// <summary>How many programs were added to the boost.</summary>
    public int Added { get; private set; }

    public ScanWindow(Window owner, ISystemOps os, AppConfig cfg)
    {
        _os = os;
        _cfg = cfg;
        Width = 640;
        Height = 720;
        Ui.Prepare(this, "Scan my PC", owner);
        var (root, content, bar) = Ui.Page();
        _content = content;
        _bar = bar;
        Content = root;
        Closed += (_, _) => _cancel.Cancel();
        ShowIntro();
    }

    void Clear()
    {
        _content.Children.Clear();
        _bar.Children.Clear();
        _boxes.Clear();
        _add = null;
    }

    void ShowIntro()
    {
        Clear();
        _content.Children.Add(Ui.Heading("Find what else is slowing your games down", 0));
        _content.Children.Add(Ui.Body("Match Ready watches your PC for 30 seconds and measures how much CPU, memory and graphics power each program uses. Then you pick which ones the boost should also close."));
        _content.Children.Add(Ui.Heading("For the best result"));
        _content.Children.Add(Ui.Body("•  Open what you normally have open when you play.\n•  Close CS2 first.\n•  Leave the PC alone until the scan is done."));
        _content.Children.Add(Ui.Heading("What it doesn't do"));
        _content.Children.Add(Ui.Body("•  It closes nothing by itself. Your picks are closed at the next boost.\n•  CS2, Steam, FACEIT, Discord and your antivirus are never touched.\n•  Nothing leaves your PC."));
        Ui.AddLeft(_bar, Ui.Link("What starts with Windows…", (_, _) => OpenStartup()));
        var start = Ui.Button("Start scan", "PrimaryButton", async (_, _) => await Scan());
        start.IsDefault = true;
        var close = Ui.Button("Close");
        close.IsCancel = true;
        Ui.AddRight(_bar, close, start);
    }

    async Task Scan()
    {
        if (_os.ListProcesses().Any(p => string.Equals(p.Name, "cs2", StringComparison.OrdinalIgnoreCase)))
        {
            Ui.Tell(this, "Close CS2 first", "The scan needs the PC as it is before a game. Close CS2, then try again.");
            return;
        }
        Clear();
        _content.Children.Add(Ui.Heading("Measuring…", 0));
        var left = Ui.Body("30 seconds left. Leave the PC alone for a moment.");
        var progress = new ProgressBar { Height = 6, Minimum = 0, Maximum = 1, Margin = new Thickness(0, 16, 0, 0) };
        _content.Children.Add(left);
        _content.Children.Add(progress);
        var stop = Ui.Button("Cancel");
        stop.IsCancel = true;
        Ui.AddRight(_bar, stop);

        var report = new Progress<double>(p =>
        {
            progress.Value = p;
            left.Text = $"{Math.Max(0, (int)Math.Ceiling(Duration.TotalSeconds * (1 - p)))} seconds left. Leave the PC alone for a moment.";
        });
        try
        {
            var result = await Task.Run(() =>
            {
                using var src = new WindowsScanSource(_os);
                return new PcScanner(src, _cfg).Run(Duration, report, _cancel.Token);
            });
            foreach (var line in PcScanner.Report(result)) if (line.Length > 0) Log.Write(line);
            if (IsVisible) ShowResult(result);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            Log.Write("Scan failed: " + ex);
            if (!IsVisible) return;
            ShowIntro();
            Ui.Tell(this, "The scan didn't finish", "Something went wrong while measuring: " + ex.Message);
        }
    }

    internal void ShowResult(ScanResult r)
    {
        Clear();
        var safe = r.Of(Verdict.Safe).ToList();
        var choice = r.Of(Verdict.Choice).ToList();
        var big = choice.Where(i => i.Usage.Impact != Impact.Small || i.IsBrowsers).ToList();
        var small = choice.Except(big).ToList();
        var keep = r.Of(Verdict.Keep).ToList();
        var already = r.Of(Verdict.AlreadyClosed).ToList();

        var nothing = safe.Count + big.Count == 0;
        _content.Children.Add(Ui.Heading(nothing ? "Nothing big left to close" : $"Found {safe.Count + big.Count} more to look at", 0));
        _content.Children.Add(Ui.Body(nothing
            ? "Everything else running is small, protected, or already closed by the boost. Closing more won't change your FPS much."
            : "Ticked programs are closed at every boost, so don't tick anything that could hold unsaved work. You can untick them again in Settings."));
        if (_cfg.Profile == BoostProfile.Light)
            _content.Children.Add(Ui.Muted("You're on the Light profile, which only closes heavy apps. Your picks here work with the Full profile (Settings, Options)."));

        Section("Safe to close", null, safe, ticked: true);
        Section("Your choice", null, big, ticked: false);
        Folded(small, $"Show {small.Count} small {(small.Count == 1 ? "program" : "programs")} (little effect on FPS)");
        Folded(keep, $"Show {keep.Count} better left running (mouse, headset, fans, VPN…)");
        if (already.Count > 0)
        {
            _content.Children.Add(Ui.SubHeading("Already closed by the boost"));
            _content.Children.Add(Ui.Muted(string.Join(", ", already.Select(i => i.Label)) + "."));
        }
        _content.Children.Add(Ui.Muted($"{r.LeftAlone} other programs were left alone: Steam, FACEIT, Discord, security, drivers and Windows itself."
            + (r.TooSmall > 0 ? $" {r.TooSmall} more use next to nothing." : ""), new Thickness(0, 14, 0, 0)));

        Ui.AddLeft(_bar,
            Ui.Link("Starts with Windows…", (_, _) => OpenStartup()),
            Ui.Link("Copy report", (_, _) => Copy(r)));
        _add = Ui.Button("Add to boost", "PrimaryButton", (_, _) => AddTicked());
        var close = Ui.Button("Close");
        close.IsCancel = true;
        Ui.AddRight(_bar, close, _add);
        UpdateAdd();
    }

    void Section(string title, string? note, List<ScanItem> items, bool ticked)
    {
        if (items.Count == 0) return;
        _content.Children.Add(Ui.SubHeading(title));
        if (note != null) _content.Children.Add(Ui.Muted(note));
        foreach (var i in items) _content.Children.Add(Row(i, ticked));
    }

    /// <summary>A link that shows the rows when clicked, so the page starts short.</summary>
    void Folded(List<ScanItem> items, string text)
    {
        if (items.Count == 0) return;
        var rows = new StackPanel { Visibility = Visibility.Collapsed };
        foreach (var i in items) rows.Children.Add(Row(i, false));
        var link = Ui.Link(text, (_, _) => { });
        link.HorizontalAlignment = HorizontalAlignment.Left;
        link.Margin = new Thickness(0, 10, 0, 6);
        link.Click += (_, _) => { rows.Visibility = Visibility.Visible; link.Visibility = Visibility.Collapsed; };
        _content.Children.Add(link);
        _content.Children.Add(rows);
    }

    Border Row(ScanItem i, bool ticked)
    {
        var box = Ui.Check(i.Label, ticked, i.Why);
        box.FontWeight = FontWeights.SemiBold;
        box.Checked += (_, _) => UpdateAdd();
        box.Unchecked += (_, _) => UpdateAdd();
        _boxes.Add((box, i));

        var head = new DockPanel();
        if (i.Usage.Impact != Impact.Small)
        {
            var badge = new TextBlock { Text = i.Usage.Impact == Impact.Heavy ? "Heavy" : "Medium", FontSize = 12, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 4, 0) };
            badge.SetResourceReference(TextBlock.ForegroundProperty, i.Usage.Impact == Impact.Heavy ? "WarnBrush" : "MutedBrush");
            DockPanel.SetDock(badge, Dock.Right);
            head.Children.Add(badge);
        }
        head.Children.Add(box);

        var stack = new StackPanel();
        stack.Children.Add(head);
        var indent = new Thickness(28, 0, 0, 2);
        stack.Children.Add(new TextBlock { Text = PcScanner.UsageText(i.Usage), FontSize = 13, Margin = indent });
        stack.Children.Add(Ui.Muted(i.Why, indent));
        var from = string.Join(", ", i.Processes.Take(3).Select(p => p + ".exe")) + (i.Processes.Count > 3 ? "…" : "") +
                   (i.Maker.Length > 0 && !i.IsBrowsers ? "  ·  " + i.Maker : "");
        stack.Children.Add(Ui.Muted(from, indent));
        return new Border { Style = Ui.S("Card"), Padding = new Thickness(14, 8, 10, 8), Margin = new Thickness(0, 0, 0, 6), Child = stack };
    }

    void UpdateAdd()
    {
        if (_add == null) return;
        var n = _boxes.Count(b => b.Box.IsChecked == true);
        _add.Content = n == 0 ? "Add to boost" : $"Add {n} to boost";
        _add.IsEnabled = n > 0;
        System.Windows.Automation.AutomationProperties.SetName(_add, _add.Content.ToString()!);
    }

    void AddTicked()
    {
        var items = _boxes.Where(b => b.Box.IsChecked == true).Select(b => b.Item).ToList();
        Added = PcScanner.Apply(_cfg, items);
        Log.Write("Scan: added to the boost: " + string.Join(", ", items.Select(i => i.Label)));
        DialogResult = true;
    }

    static void Copy(ScanResult r)
    {
        try { Clipboard.SetText(CrashReport.Scrub(string.Join(Environment.NewLine, PcScanner.Report(r)))); }
        catch (Exception ex) { Log.Write("Copy report failed: " + ex.Message); }
    }

    void OpenStartup() => new StartupWindow(this, new StartupItems(p =>
    {
        try
        {
            var v = FileVersionInfo.GetVersionInfo(p);
            return new FileFacts((v.CompanyName ?? "").Trim(), (v.FileDescription ?? "").Trim());
        }
        catch { return new FileFacts("", ""); }
    })).ShowDialog();
}

/// <summary>What starts with Windows, with Task Manager's own on/off switch and an undo.</summary>
public sealed class StartupWindow : Window
{
    readonly StartupItems _items;
    readonly StackPanel _list = new();
    readonly Button _undo;
    bool _filling;

    public StartupWindow(Window owner, StartupItems items)
    {
        _items = items;
        Width = 560;
        Height = 640;
        Ui.Prepare(this, "Starts with Windows", owner);
        var (root, content, bar) = Ui.Page();
        content.Children.Add(Ui.Body("Turn off what you don't need right after signing in. The program stays installed and you can still open it yourself."));
        content.Children.Add(Ui.Muted("Changes count from the next time you start the PC. Task Manager shows the same switches.", new Thickness(0, 4, 0, 14)));
        content.Children.Add(_list);

        _undo = Ui.Link("Undo all my changes", (_, _) =>
        {
            var wanted = _items.UndoCount;
            if (_items.UndoAll() < wanted) Ui.Tell(this, "Not everything was put back", "Windows refused some changes. The details are in the log.");
            Fill();
        });
        Ui.AddLeft(bar, _undo, Ui.Link("Store apps…", (_, _) =>
        {
            try { Process.Start(new ProcessStartInfo("ms-settings:startupapps") { UseShellExecute = true })?.Dispose(); }
            catch (Exception ex) { Log.Write("Could not open Windows Settings: " + ex.Message); }
        }));
        var done = Ui.Button("Done", "PrimaryButton", (_, _) => Close());
        done.IsDefault = true;
        done.IsCancel = true;
        Ui.AddRight(bar, done);
        Content = root;
        Fill();
    }

    void Fill()
    {
        _filling = true;
        _list.Children.Clear();
        var all = _items.List();
        if (all.Count == 0) _list.Children.Add(Ui.Body("Nothing here that's worth turning off."));
        foreach (var item in all)
        {
            var sw = new CheckBox { Style = Ui.S("Switch"), IsChecked = item.Enabled };
            System.Windows.Automation.AutomationProperties.SetName(sw, item.Label + " starts with Windows");
            sw.Checked += (_, _) => Change(item, sw, true);
            sw.Unchecked += (_, _) => Change(item, sw, false);
            var note = item.MayBeNeeded ? "Better left on: your mouse, headset, fans or connection may need it." : item.Maker;
            _list.Children.Add(Ui.Row(item.Label, sw, note.Length > 0 ? note : null));
        }
        _undo.Visibility = _items.UndoCount > 0 ? Visibility.Visible : Visibility.Collapsed;
        _filling = false;
    }

    void Change(StartupItem item, CheckBox sw, bool on)
    {
        if (_filling) return;
        try { _items.Set(item, on); }
        catch (Exception ex)
        {
            Log.Write($"Startup change failed for {item.Label}: {ex.Message}");
            _filling = true;
            sw.IsChecked = !on;
            _filling = false;
            Ui.Tell(this, "Windows refused that change", $"{item.Label} could not be changed: {ex.Message}");
        }
        _undo.Visibility = _items.UndoCount > 0 ? Visibility.Visible : Visibility.Collapsed;
    }
}
