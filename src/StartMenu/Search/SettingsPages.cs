namespace Doorstep.Search;

/// <summary>
/// Settings pages that can be found by name or by a related word ("wifi" finds Network). URIs are
/// the documented ms-settings: pages; a page the PC doesn't have opens Settings home instead.
/// </summary>
internal static class SettingsPages
{
    /// <param name="MainWord">A word this page is the first answer to, though another page's name starts with it.</param>
    internal sealed record Page(string Name, string Uri, string Keywords, string Area, string? MainWord = null)
    {
        public string SearchName { get; } = Name.ToLowerInvariant();
        public string SearchKeywords { get; } = Keywords.ToLowerInvariant();
    }

    public static readonly Page[] All =
    [
        // System
        new("Display", "ms-settings:display", "screen monitor resolution brightness scale scaling dpi orientation night light hdr", "System"),
        new("Night light", "ms-settings:nightlight", "blue light warm color temperature evening", "System"),
        new("Sound", "ms-settings:sound", "audio volume speakers output input microphone", "System"),
        new("Volume mixer", "ms-settings:apps-volume", "app volume audio levels", "System"),
        new("Notifications", "ms-settings:notifications", "alerts banners toast do not disturb", "System"),
        new("Focus", "ms-settings:focus", "focus session do not disturb concentration", "System"),
        new("Power & battery", "ms-settings:powersleep", "power sleep battery saver energy screen timeout hibernate lid", "System"),
        new("Storage", "ms-settings:storagesense", "disk space drive storage sense cleanup free up", "System"),
        new("Nearby sharing", "ms-settings:crossdevice", "share nearby send files", "System"),
        new("Multitasking", "ms-settings:multitasking", "snap windows virtual desktops alt tab", "System"),
        new("Activation", "ms-settings:activation", "product key license activate windows edition", "System"),
        new("Troubleshoot", "ms-settings:troubleshoot", "fix problems troubleshooter repair", "System"),
        new("Recovery", "ms-settings:recovery", "reset this pc advanced startup go back restore", "System"),
        new("Projecting to this PC", "ms-settings:project", "miracast wireless display project", "System"),
        new("Remote Desktop", "ms-settings:remotedesktop", "rdp remote access connect", "System"),
        new("Clipboard", "ms-settings:clipboard", "clipboard history copy paste sync", "System"),
        new("About", "ms-settings:about", "pc name rename device specifications system info version ram processor", "System"),
        new("For developers", "ms-settings:developers", "developer mode sudo dev drive", "System"),
        new("Optional features", "ms-settings:optionalfeatures", "add feature capabilities", "System"),

        // Bluetooth & devices
        new("Bluetooth & devices", "ms-settings:bluetooth", "bluetooth pair devices connect headphones", "Bluetooth & devices"),
        new("Printers & scanners", "ms-settings:printers", "printer scanner print queue add printer", "Bluetooth & devices"),
        new("Mouse", "ms-settings:mousetouchpad", "mouse pointer speed scroll wheel buttons", "Bluetooth & devices"),
        new("Touchpad", "ms-settings:devices-touchpad", "touchpad trackpad gestures tap scroll", "Bluetooth & devices"),
        new("Pen & Windows Ink", "ms-settings:pen", "pen stylus ink handwriting", "Bluetooth & devices"),
        new("AutoPlay", "ms-settings:autoplay", "autoplay removable drive usb memory card", "Bluetooth & devices"),
        new("Cameras", "ms-settings:camera", "webcam camera", "Bluetooth & devices"),
        new("Phone Link", "ms-settings:mobile-devices", "phone android iphone link mobile", "Bluetooth & devices"),

        // Network & internet
        new("Network & internet", "ms-settings:network-status", "network internet connection status adapter", "Network & internet"),
        new("Wi-Fi", "ms-settings:network-wifi", "wifi wireless wlan hotspot ssid", "Network & internet"),
        new("Ethernet", "ms-settings:network-ethernet", "ethernet wired lan cable ip dns", "Network & internet"),
        new("VPN", "ms-settings:network-vpn", "vpn virtual private network", "Network & internet"),
        new("Mobile hotspot", "ms-settings:network-mobilehotspot", "hotspot tethering share internet", "Network & internet"),
        new("Airplane mode", "ms-settings:network-airplanemode", "airplane flight mode radios", "Network & internet"),
        new("Proxy", "ms-settings:network-proxy", "proxy server pac", "Network & internet"),
        new("Advanced network settings", "ms-settings:network-advancedsettings", "adapters network reset sharing", "Network & internet"),

        // Personalization
        new("Personalization", "ms-settings:personalization", "customize look appearance", "Personalization"),
        new("Background", "ms-settings:personalization-background", "wallpaper desktop background picture slideshow spotlight", "Personalization"),
        new("Colors", "ms-settings:colors", "dark mode light mode theme accent color transparency", "Personalization"),
        new("Themes", "ms-settings:themes", "theme desktop icons cursor sounds", "Personalization"),
        new("Lock screen", "ms-settings:lockscreen", "lock screen picture status screensaver", "Personalization"),
        new("Text input", "ms-settings:personalization-textinput", "touch keyboard emoji themes", "Personalization"),
        new("Start", "ms-settings:personalization-start", "start menu layout recommended folders", "Personalization"),
        new("Taskbar", "ms-settings:taskbar", "taskbar alignment icons system tray widgets search", "Personalization"),
        new("Fonts", "ms-settings:fonts", "fonts typeface install font", "Personalization"),

        // Apps
        new("Installed apps", "ms-settings:appsfeatures", "uninstall remove programs apps features", "Apps"),
        new("Default apps", "ms-settings:defaultapps", "default browser file associations open with", "Apps"),
        new("Startup apps", "ms-settings:startupapps", "startup run at login boot", "Apps"),
        new("Advanced app settings", "ms-settings:advanced-apps", "app execution aliases install sources", "Apps"),
        new("Offline maps", "ms-settings:maps", "maps download offline", "Apps"),
        new("Video playback", "ms-settings:videoplayback", "hdr video streaming", "Apps"),

        // Accounts
        new("Your info", "ms-settings:yourinfo", "account picture profile microsoft account", "Accounts"),
        new("Sign-in options", "ms-settings:signinoptions", "password pin windows hello face fingerprint security key", "Accounts"),
        new("Email & accounts", "ms-settings:emailandaccounts", "email accounts mail calendar contacts", "Accounts"),
        new("Family & other users", "ms-settings:otherusers", "users family add user account", "Accounts"),
        new("Windows backup", "ms-settings:backup", "backup onedrive sync settings", "Accounts"),
        new("Access work or school", "ms-settings:workplace", "work school mdm enroll", "Accounts"),

        // Time & language
        new("Date & time", "ms-settings:dateandtime", "date time clock timezone time zone sync", "Time & language"),
        new("Language & region", "ms-settings:regionlanguage", "language region country format locale display language", "Time & language"),
        new("Typing", "ms-settings:typing", "autocorrect spelling suggestions keyboard", "Time & language"),
        new("Speech", "ms-settings:speech", "speech voice recognition", "Time & language"),

        // Gaming
        new("Game Mode", "ms-settings:gaming-gamemode", "game mode gaming performance", "Gaming"),
        new("Game Bar", "ms-settings:gaming-gamebar", "xbox game bar capture", "Gaming"),
        new("Captures", "ms-settings:gaming-gamedvr", "record screen capture clips game dvr", "Gaming"),

        // Accessibility
        new("Accessibility", "ms-settings:easeofaccess", "accessibility ease of access", "Accessibility"),
        new("Text size", "ms-settings:easeofaccess-display", "text size bigger larger font", "Accessibility"),
        new("Mouse pointer and touch", "ms-settings:easeofaccess-mousepointer", "cursor size pointer color", "Accessibility"),
        new("Magnifier", "ms-settings:easeofaccess-magnifier", "zoom magnify", "Accessibility"),
        new("Color filters", "ms-settings:easeofaccess-colorfilter", "color blind grayscale invert", "Accessibility"),
        new("Contrast themes", "ms-settings:easeofaccess-highcontrast", "high contrast", "Accessibility"),
        new("Narrator", "ms-settings:easeofaccess-narrator", "screen reader narrator", "Accessibility"),
        new("Captions", "ms-settings:easeofaccess-closedcaptioning", "subtitles live captions", "Accessibility"),
        new("Keyboard (accessibility)", "ms-settings:easeofaccess-keyboard", "sticky keys filter keys on-screen keyboard", "Accessibility"),
        new("Visual effects", "ms-settings:easeofaccess-visualeffects", "animations transparency scrollbars", "Accessibility"),

        // Privacy & security
        new("Privacy & security", "ms-settings:privacy", "privacy permissions security", "Privacy & security"),
        new("Windows Security", "ms-settings:windowsdefender", "antivirus defender firewall virus protection", "Privacy & security"),
        new("Find my device", "ms-settings:findmydevice", "lost device location", "Privacy & security"),
        new("Location", "ms-settings:privacy-location", "location gps permission", "Privacy & security"),
        new("Camera permissions", "ms-settings:privacy-webcam", "camera permission webcam access", "Privacy & security"),
        new("Microphone permissions", "ms-settings:privacy-microphone", "microphone permission mic access", "Privacy & security"),
        new("Diagnostics & feedback", "ms-settings:privacy-feedback", "telemetry diagnostic data feedback", "Privacy & security"),
        new("Search permissions", "ms-settings:search-permissions", "safe search cloud search history", "Privacy & security"),
        new("Searching Windows", "ms-settings:cortana-windowssearch", "indexing index search locations enhanced", "Privacy & security"),

        // Windows Update
        new("Windows Update", "ms-settings:windowsupdate", "update updates patch upgrade check for updates", "Windows Update", MainWord: "update"),
        new("Update history", "ms-settings:windowsupdate-history", "installed updates history uninstall updates", "Windows Update"),
        new("Advanced update options", "ms-settings:windowsupdate-options", "active hours delivery optimization optional updates", "Windows Update"),
        new("Windows Insider Program", "ms-settings:windowsinsider", "insider preview builds", "Windows Update"),
    ];

    /// <summary>Best first. ByName: every word was found in the page's name, not only among its related words.</summary>
    public static List<(Page Page, bool ByName)> Rank(string query, int max)
    {
        string q = query.Trim().ToLowerInvariant();
        if (q.Length < 2)
            return [];
        string[] tokens = q.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        // "Mouse settings" is the Mouse page; "settings" is in few names. Also while it's being typed.
        string[] telling = tokens.Where(t => t.Length < 3 || !"settings".StartsWith(t, StringComparison.Ordinal)).ToArray();
        if (telling.Length > 0)
            tokens = telling;

        var scored = new List<(Page Page, int Score, bool ByName)>();
        foreach (var page in All)
        {
            int score = 0;
            bool byName = true;
            foreach (string token in tokens)
            {
                int s = ScoreToken(page, token);
                if (s == 0)
                {
                    score = 0;
                    break;
                }
                score += s;
                byName &= s >= NameScore;
            }
            if (score > 0)
                scored.Add((page, score, byName));
        }
        return scored
            .OrderByDescending(s => s.Score)
            .ThenBy(s => s.Page.Name.Length)
            .Take(max)
            .Select(s => (s.Page, s.ByName))
            .ToList();
    }

    private const int NameScore = 800;

    private static int ScoreToken(Page page, string token)
    {
        if (page.MainWord?.StartsWith(token, StringComparison.Ordinal) == true)
            return 1100;
        if (page.SearchName.StartsWith(token, StringComparison.Ordinal))
            return 1000;
        if (IsWordStart(page.SearchName, token))
            return NameScore;
        if (IsWordStart(page.SearchKeywords, token))
            return 500;
        if (token.Length >= 3 && page.SearchName.Contains(token, StringComparison.Ordinal))
            return 300;
        return 0;
    }

    private static bool IsWordStart(string text, string token)
    {
        int index = text.IndexOf(token, StringComparison.Ordinal);
        while (index >= 0)
        {
            if (index == 0 || !char.IsLetterOrDigit(text[index - 1]))
                return true;
            index = text.IndexOf(token, index + 1, StringComparison.Ordinal);
        }
        return false;
    }
}
