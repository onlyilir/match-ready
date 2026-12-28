using System.Text.Json;
using MatchReady.Safety;
using MatchReady.Sys;
using Microsoft.Win32;

namespace MatchReady.Scan;

public sealed class StartupItem
{
    public required string Name { get; init; }
    public required string Label { get; init; }
    public string Maker { get; init; } = "";
    public string Command { get; init; } = "";
    public bool Enabled { get; set; }
    /// <summary>Better left on: it may run a mouse, headset, mic, fans or a VPN.</summary>
    public bool MayBeNeeded { get; init; }
    /// <summary>Where Windows keeps this item's on/off switch.</summary>
    public required bool Machine { get; init; }
    public required string ApprovedKey { get; init; }
}

/// <summary>
/// Programs that start with Windows, and their on/off switch. This is the switch Task Manager's Startup page uses
/// (the "StartupApproved" value), so nothing is deleted and Task Manager shows the same state.
/// The first change to an item saves what was there, so "Undo" puts back exactly that.
/// Security, drivers, Steam, Discord and Match Ready itself are not listed.
/// </summary>
public sealed class StartupItems
{
    const string Run = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string Run32 = @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Run";
    const string Approved = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\";

    readonly RegistryKey _user, _machine;
    readonly string _userFolder, _commonFolder, _undoFile;
    readonly Func<string, FileFacts> _readFile;

    /// <summary>What an item's switch was before Match Ready first changed it. Value null = there was none.</summary>
    sealed record Undo(bool Machine, string Key, string Name, byte[]? Value);

    public StartupItems(Func<string, FileFacts> readFile) : this(Registry.CurrentUser, Registry.LocalMachine,
        Environment.GetFolderPath(Environment.SpecialFolder.Startup),
        Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup),
        Path.Combine(AppPaths.DataDir, "startup-undo.json"), readFile) { }

    internal StartupItems(RegistryKey user, RegistryKey machine, string userFolder, string commonFolder, string undoFile, Func<string, FileFacts> readFile)
    {
        (_user, _machine, _userFolder, _commonFolder, _undoFile, _readFile) = (user, machine, userFolder, commonFolder, undoFile, readFile);
    }

    public List<StartupItem> List()
    {
        var list = new List<StartupItem>();
        FromKey(list, false, Run, "Run");
        FromKey(list, true, Run, "Run");
        FromKey(list, true, Run32, "Run32");
        FromFolder(list, false, _userFolder);
        FromFolder(list, true, _commonFolder);
        return list.OrderBy(i => i.Label, StringComparer.OrdinalIgnoreCase).ToList();
    }

    void FromKey(List<StartupItem> list, bool machine, string key, string approved)
    {
        try
        {
            using var k = Root(machine).OpenSubKey(key);
            if (k == null) return;
            foreach (var name in k.GetValueNames())
            {
                if (name.Length > 0 && k.GetValue(name) is string { Length: > 0 } command)
                    Add(list, name, name, command, ExeOf(command), machine, approved);
            }
        }
        catch (Exception ex) { Log.Write($"Startup list: could not read {key}: {ex.Message}"); }
    }

    void FromFolder(List<StartupItem> list, bool machine, string folder)
    {
        try
        {
            if (!Directory.Exists(folder)) return;
            foreach (var file in Directory.GetFiles(folder))
            {
                var name = Path.GetFileName(file);
                if (name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)) continue;
                var target = name.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) ? StartupShortcut.TargetOf(file) : file;
                Add(list, name, Path.GetFileNameWithoutExtension(name), target ?? file, target, machine, "StartupFolder");
            }
        }
        catch (Exception ex) { Log.Write($"Startup list: could not read {folder}: {ex.Message}"); }
    }

    void Add(List<StartupItem> list, string name, string label, string command, string? exe, bool machine, string approved)
    {
        var process = exe == null ? "" : Path.GetFileNameWithoutExtension(exe);
        if (label is "Match Ready" or "CS2 Booster" || ProtectedList.IsProtectedProcess(label)) return;
        if (process.Length > 0 && ProtectedList.IsProtectedProcess(process)) return;
        var facts = exe != null && File.Exists(exe) ? _readFile(exe) : new FileFacts("", "");
        if (KnownPrograms.MakerIsProtected(facts.Company)) return;
        // Things in the Windows folder (security icon, sound drivers) stay as they are.
        if (exe != null && exe.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.Windows) + "\\", StringComparison.OrdinalIgnoreCase)) return;

        var known = KnownPrograms.Find(process);
        list.Add(new StartupItem
        {
            Name = name,
            Label = known?.Label ?? (facts.Description.Length is > 0 and <= 60 ? facts.Description : label),
            Maker = facts.Company,
            Command = command,
            Enabled = IsOn(ReadSwitch(machine, approved, name)),
            MayBeNeeded = known != null ? known.Verdict == Verdict.Keep : KnownPrograms.MakerMakesDevices(facts.Company),
            Machine = machine,
            ApprovedKey = approved,
        });
    }

    /// <summary>No value = on. Otherwise the lowest bit of the first byte means "off" (2 = on, 3 = off).</summary>
    static bool IsOn(byte[]? value) => value is not { Length: > 0 } || (value[0] & 1) == 0;

    RegistryKey Root(bool machine) => machine ? _machine : _user;

    byte[]? ReadSwitch(bool machine, string key, string name)
    {
        using var k = Root(machine).OpenSubKey(Approved + key);
        return k?.GetValue(name) as byte[];
    }

    void WriteSwitch(bool machine, string key, string name, byte[]? value)
    {
        using var k = Root(machine).CreateSubKey(Approved + key, writable: true);
        if (value == null) k.DeleteValue(name, throwOnMissingValue: false);
        else k.SetValue(name, value, RegistryValueKind.Binary);
    }

    public void Set(StartupItem item, bool on)
    {
        var before = ReadSwitch(item.Machine, item.ApprovedKey, item.Name);
        if (IsOn(before) == on) { item.Enabled = on; return; }

        // Remember first, change second (same order as the boost).
        var undo = LoadUndo();
        if (!undo.Any(u => u.Machine == item.Machine && u.Key == item.ApprovedKey && u.Name == item.Name))
        {
            undo.Add(new Undo(item.Machine, item.ApprovedKey, item.Name, before));
            SaveUndo(undo);
        }
        var value = new byte[12];
        value[0] = (byte)(on ? 2 : 3);
        if (!on) BitConverter.GetBytes(DateTime.UtcNow.ToFileTimeUtc()).CopyTo(value, 4); // when it was turned off, as Task Manager writes it
        WriteSwitch(item.Machine, item.ApprovedKey, item.Name, value);
        item.Enabled = on;
        Log.Write($"Starts with Windows: {item.Label} turned {(on ? "on" : "off")}.");
    }

    public int UndoCount => LoadUndo().Count;

    /// <summary>Puts every switch Match Ready changed back to what it was. Returns how many.</summary>
    public int UndoAll()
    {
        var done = 0;
        var left = new List<Undo>();
        foreach (var u in LoadUndo())
        {
            try { WriteSwitch(u.Machine, u.Key, u.Name, u.Value); done++; }
            catch (Exception ex) { left.Add(u); Log.Write($"Startup undo failed for {u.Name}: {ex.Message}"); }
        }
        SaveUndo(left);
        if (done > 0) Log.Write($"Starts with Windows: {done} items put back.");
        return done;
    }

    List<Undo> LoadUndo()
    {
        try { return File.Exists(_undoFile) ? JsonSerializer.Deserialize<List<Undo>>(File.ReadAllText(_undoFile)) ?? new() : new(); }
        catch (Exception ex) { Log.Write("startup-undo.json could not be read: " + ex.Message); return new(); }
    }

    void SaveUndo(List<Undo> undo)
    {
        if (undo.Count == 0) { if (File.Exists(_undoFile)) File.Delete(_undoFile); return; }
        Directory.CreateDirectory(Path.GetDirectoryName(_undoFile)!);
        File.WriteAllText(_undoFile, JsonSerializer.Serialize(undo));
    }

    /// <summary>The program in a command line such as <c>"C:\A b\x.exe" --tray</c> or <c>C:\A b\x.exe -s</c>.</summary>
    internal static string? ExeOf(string command)
    {
        var c = Environment.ExpandEnvironmentVariables(command).Trim();
        if (c.StartsWith('"'))
        {
            var end = c.IndexOf('"', 1);
            return end > 1 ? c[1..end] : null;
        }
        var exe = c.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
        return exe > 0 ? c[..(exe + 4)] : null;
    }
}
