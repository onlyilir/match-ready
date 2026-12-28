namespace MatchReady.Scan;

/// <summary>Safe: not needed while playing. Choice: up to the user. Keep: probably needed, better left alone.</summary>
public enum Verdict { Safe, Choice, Keep, AlreadyClosed }

public sealed record KnownProgram(string Label, Verdict Verdict, string Why, params string[] Processes);

/// <summary>What the scan knows beyond the built-in close list (Config/Defaults.cs).</summary>
public static class KnownPrograms
{
    const string Unsaved = "Save your work first: it gets closed at every boost.";
    const string Vpn = "Closing a VPN changes your connection, which can disconnect a match.";
    const string Voice = "It may be running your mic or headset sound.";
    const string Fans = "It may control your fans or lighting.";

    public static readonly KnownProgram[] All =
    {
        // Nothing here is needed during a match
        new("CCleaner", Verdict.Safe, "Clean-up tool running in the background.", "CCleaner64", "CCleaner"),
        new("Google updater", Verdict.Safe, "Only looks for updates.", "GoogleUpdate", "GoogleUpdater", "updater_google", "GoogleCrashHandler", "GoogleCrashHandler64"),
        new("Microsoft Edge updater", Verdict.Safe, "Only looks for updates.", "MicrosoftEdgeUpdate"),
        new("Java updater", Verdict.Safe, "Only looks for updates.", "jusched", "jucheck"),
        new("iTunes helper", Verdict.Safe, "Waits for an iPhone or iPod to be plugged in.", "iTunesHelper"),
        new("Adobe background apps", Verdict.Safe, "Creative Cloud sync and helpers. Photoshop and the others open without them.",
            "Creative Cloud", "Creative Cloud Helper", "Adobe Desktop Service", "AdobeIPCBroker", "CoreSync", "CCLibrary", "AdobeNotificationClient", "acrotray"),
        new("Overwolf", Verdict.Safe, "Game overlay platform. It also draws over games, which costs FPS.", "Overwolf", "OverwolfBrowser", "OverwolfHelper", "OverwolfHelper64", "OverwolfTSHelper"),
        new("Riot Client", Verdict.Safe, "Launcher for League of Legends and Valorant.", "RiotClientServices", "RiotClientUx", "RiotClientUxRender", "Riot Client"),
        new("Torrent client", Verdict.Safe, "Downloads and uploads can raise your ping.", "qbittorrent", "uTorrent", "BitTorrent", "deluge", "transmission-qt"),
        new("Lively Wallpaper", Verdict.Safe, "Animated wallpaper: uses the graphics card.", "Lively", "Livelywpf"),
        new("Rainmeter", Verdict.Safe, "Desktop widgets.", "Rainmeter"),
        new("BlueStacks", Verdict.Safe, "Android emulator: heavy on CPU and RAM.", "HD-Player", "BlueStacksServices", "BlueStacksHelper"),
        new("MuMu Player", Verdict.Safe, "Android emulator: heavy on CPU and RAM.", "MuMuPlayer", "MuMuVMMHeadless", "MuMuVMMSVC"),
        new("OneDrive sync helper", Verdict.Safe, "Part of OneDrive.", "OneDrive.Sync.Service"),
        new("Xbox app helper", Verdict.Safe, "Part of the Xbox app.", "XboxPcAppFT"),
        new("Samsung Magician", Verdict.Safe, "SSD tool.", "SamsungMagician"),
        new("Amazon Games", Verdict.Safe, "Game launcher.", "Amazon Games", "Amazon Games UI", "Amazon Games Services"),
        new("itch", Verdict.Safe, "Game launcher.", "itch"),

        // Useful to some people while they play, or may hold unsaved work
        new("Medal", Verdict.Choice, "Records clips. Recording costs FPS, but closing it stops your clips.", "Medal", "MedalEncoder"),
        new("Docker Desktop", Verdict.Choice, "Heavy on RAM. " + Unsaved, "Docker Desktop", "com.docker.backend", "com.docker.build"),
        new("Visual Studio Code", Verdict.Choice, Unsaved, "Code"),
        new("Visual Studio", Verdict.Choice, Unsaved, "devenv"),
        new("Photoshop", Verdict.Choice, Unsaved, "Photoshop"),
        new("Premiere Pro", Verdict.Choice, Unsaved, "Adobe Premiere Pro"),
        new("Blender", Verdict.Choice, Unsaved, "blender"),
        new("Word", Verdict.Choice, Unsaved, "WINWORD"),
        new("Excel", Verdict.Choice, Unsaved, "EXCEL"),
        new("PowerPoint", Verdict.Choice, Unsaved, "POWERPNT"),
        new("Outlook", Verdict.Choice, "Email. " + Unsaved, "OUTLOOK", "olk"),
        new("Notion", Verdict.Choice, Unsaved, "Notion"),
        new("Claude", Verdict.Choice, "Any answer it is working on stops.", "claude"),
        new("ChatGPT", Verdict.Choice, "Any answer it is working on stops.", "ChatGPT"),
        new("Zoom", Verdict.Choice, "Closing it ends a call you are in.", "Zoom"),
        new("Signal", Verdict.Choice, "Messages and calls.", "Signal"),
        new("Viber", Verdict.Choice, "Messages and calls.", "Viber"),
        new("VLC", Verdict.Choice, "Media player.", "vlc"),
        new("iTunes", Verdict.Choice, "Media player.", "iTunes"),
        new("Plex Media Server", Verdict.Choice, "Anyone watching from this PC gets cut off.", "Plex Media Server", "PlexTranscoder"),
        new("Playnite", Verdict.Choice, "Game library.", "Playnite.DesktopApp", "Playnite.FullscreenApp"),
        new("AnyDesk", Verdict.Choice, "Remote access: worth closing during FACEIT matches.", "AnyDesk"),
        new("RustDesk", Verdict.Choice, "Remote access: worth closing during FACEIT matches.", "rustdesk"),
        new("Parsec", Verdict.Choice, "Remote access: worth closing during FACEIT matches.", "parsecd"),
        new("PowerToys", Verdict.Choice, "Shortcuts and window tools. Your remapped keys stop working while it is closed.", "PowerToys", "PowerToys.Settings"),

        // Better left alone
        new("Voicemeeter", Verdict.Keep, Voice, "voicemeeter", "voicemeeter8", "voicemeeterpro", "voicemeeter8x64", "voicemeeter_x64", "voicemeeterpro_x64"),
        new("Voicemod", Verdict.Keep, Voice, "Voicemod", "VoicemodV3", "VoicemodDesktop"),
        new("Krisp", Verdict.Keep, Voice, "krisp"),
        new("Elgato Wave Link", Verdict.Keep, Voice, "WaveLink", "ElgatoAudioControlServer"),
        new("Stream Deck", Verdict.Keep, "Your Stream Deck buttons need it.", "StreamDeck"),
        new("Fan Control", Verdict.Keep, "It controls your fans.", "FanControl"),
        new("SignalRGB", Verdict.Keep, Fans, "SignalRgb", "SignalRgbLauncher"),
        new("OpenRGB", Verdict.Keep, Fans, "OpenRGB"),
        new("ASUS Armoury Crate", Verdict.Keep, Fans, "ArmouryCrate", "ArmouryCrate.UserSessionHelper", "ArmourySwAgent", "ArmourySocketServer", "ArmouryCrate.Service", "LightingService"),
        new("MSI Center", Verdict.Keep, Fans, "MSI Center", "MSI.CentralServer", "MSI.TerminalServer", "MSI_Central_Service"),
        new("PowerChute (UPS)", Verdict.Keep, "Shuts the PC down safely when the power goes out.", "pcss-systray", "mainserv", "apcsystray"),
        new("Camo", Verdict.Keep, "It may be running your webcam.", "CamoStudio"),
        new("NordVPN", Verdict.Keep, Vpn, "NordVPN", "nordvpn-service"),
        new("Proton VPN", Verdict.Keep, Vpn, "ProtonVPN", "ProtonVPN.Client", "ProtonVPNService"),
        new("ExpressVPN", Verdict.Keep, Vpn, "ExpressVPN", "ExpressVPNNotificationService"),
        new("Mullvad VPN", Verdict.Keep, Vpn, "Mullvad VPN", "mullvad-daemon"),
        new("Tailscale", Verdict.Keep, Vpn, "tailscale-ipn", "tailscaled"),
        new("ExitLag", Verdict.Keep, Vpn, "ExitLag"),
    };

    public static KnownProgram? Find(string process) =>
        All.FirstOrDefault(k => k.Processes.Any(p => string.Equals(p, process, StringComparison.OrdinalIgnoreCase)));

    /// <summary>Windows drawn by one of these belong to another program: closing them breaks that program.</summary>
    static readonly string[] PartOfOthers =
    {
        "msedgewebview2", "CefSharp.BrowserSubprocess", "QtWebEngineProcess", "crashpad_handler", "WindowsTerminal", "OpenConsole", "wslhost", "wslservice", "vmmem", "vmmemWSL",
    };

    public static bool IsPartOfAnotherProgram(string process) => PartOfOthers.Contains(process, StringComparer.OrdinalIgnoreCase);

    // Makers whose programs the scan never offers: the game side, security, and the drivers for graphics, sound and chipset.
    static readonly string[] NeverOffer =
    {
        "Valve", "FACEIT", "ESL ", "Discord", "BattlEye", "EasyAntiCheat", "Even Balance", "ESEA",
        "NortonLifeLock", "Norton", "Symantec", "Gen Digital", "Avast", "AVG ", "Avira", "Kaspersky", "ESET", "Bitdefender", "Malwarebytes",
        "McAfee", "Trend Micro", "Sophos", "Webroot", "F-Secure", "WithSecure", "Panda Security", "G DATA", "CrowdStrike", "SentinelOne", "Comodo", "Check Point",
        "Advanced Micro Devices", "AMD", "NVIDIA", "Intel Corporation", "Intel(R)", "Realtek", "Synaptics", "Microsoft Windows",
    };

    // Makers of mice, keyboards, headsets, mics, coolers and motherboards: unknown programs of theirs are "better left running".
    static readonly string[] DeviceMakers =
    {
        "Razer", "Logitech", "Corsair", "SteelSeries", "NZXT", "ASUS", "Micro-Star", "MSI", "GIGABYTE", "GIGA-BYTE", "ASRock", "HyperX", "Kingston", "HP Inc", "ROCCAT",
        "Turtle Beach", "Elgato", "Wooting", "Glorious", "Focusrite", "Shure", "RODE", "Sennheiser", "EPOS", "Creative Technology", "Nahimic", "A-Volute", "DTS", "Dolby",
        "Cooler Master", "Lian Li", "Thermaltake", "Arctic", "ELAN", "Wacom", "Finalmouse", "Pulsar", "Endgame Gear", "ZOWIE", "BenQ", "Audeze", "Astro",
    };

    public static bool MakerIsProtected(string company) => Has(NeverOffer, company);
    public static bool MakerMakesDevices(string company) => Has(DeviceMakers, company);

    /// <summary>Matches at the start of the company name, or as a whole word later on.</summary>
    static bool Has(string[] makers, string company) =>
        company.Length > 0 && makers.Any(m => (" " + company + " ").Contains(" " + m.Trim() + " ", StringComparison.OrdinalIgnoreCase)
                                              || company.StartsWith(m, StringComparison.OrdinalIgnoreCase));
}
