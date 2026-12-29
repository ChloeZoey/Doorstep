namespace Doorstep.Apps;

/// <summary>
/// Knows Windows' own programs by what they start. Their names, and the words installers use for
/// uninstallers and readmes, are different in every language Windows comes in.
/// </summary>
internal static class KnownPrograms
{
    // In Windows Tools or a folder on Windows 11. (Any .msc is one too.)
    private static readonly HashSet<string> Tools = new(StringComparer.OrdinalIgnoreCase)
    {
        "regedit.exe", "odbcad32.exe", "iscsicpl.exe", "mdsched.exe", "recoverydrive.exe", "dfrgui.exe", "cleanmgr.exe",
        "psr.exe", "charmap.exe", "perfmon.exe", "resmon.exe", "msconfig.exe", "msinfo32.exe", "powershell_ise.exe",
        "wfs.exe", "xpsrchvw.exe", "mip.exe", "wordpad.exe", "wmplayer.exe",
        "setlang.exe", "msoev.exe", "msotd.exe", "ocpubmgr.exe", // Office's.
    };

    // Started through a helper, so only the app's ID says what they are.
    private static readonly string[] ToolIds = ["Microsoft.Office.SPREADSHEETCOMPARE.", "Microsoft.Office.DATABASECOMPARE."];

    private static readonly HashSet<string> Accessibility = new(StringComparer.OrdinalIgnoreCase)
    {
        "magnify.exe", "narrator.exe", "osk.exe", "voiceaccess.exe", "livecaptions.exe", "sapisvr.exe",
    };

    // For Windows' few without a file of their own, or on versions that name it otherwise.
    private static readonly HashSet<string> AccessibilityNames = new(StringComparer.CurrentCultureIgnoreCase)
    {
        "Magnifier", "Narrator", "On-Screen Keyboard", "Voice access", "Live captions", "Speech Recognition",
        "Windows Speech Recognition", "Color filters", "Mouse pointer", "Text cursor",
    };

    /// <summary>The file it starts, without its folder; "" for a link or an app without one.</summary>
    private static string Program(AppEntry app) =>
        app.HasFileTarget ? Path.GetFileName(app.Record.TargetPath!) : "";

    public static bool IsTool(AppEntry app) =>
        Tools.Contains(Program(app)) || ToolIds.Any(id => app.ParsingName.StartsWith(id, StringComparison.OrdinalIgnoreCase));

    public static bool IsAccessibility(AppEntry app) =>
        Accessibility.Contains(Program(app)) || AccessibilityNames.Contains(app.Name);

    /// <summary>
    /// "uninstall.exe", "unins000.exe", "Uninst.exe"; or Windows Installer, which shortcuts only
    /// start to repair or remove something. Not a program for uninstalling others, like
    /// "BCUninstaller.exe".
    /// </summary>
    public static bool IsUninstaller(AppEntry app)
    {
        string program = Path.GetFileNameWithoutExtension(Program(app));
        return program.StartsWith("unins", StringComparison.OrdinalIgnoreCase) || program.Equals("msiexec", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Words in the names of readmes, manuals, licences, websites and uninstallers, in the languages
    /// Windows is most used in. Whole words, in lower case.
    /// </summary>
    public static readonly string[] ExtraWords =
    [
        "uninstall", "readme", "read me", "license", "licence", "licenses", "licences", "eula",
        "help", "documentation", "website", "web site", "homepage", "release notes", "user guide",
        "user manual", "manual", "getting started", "changelog", "change log", "what's new", "on the web",
        "third-party", "faq",
        // German
        "deinstallieren", "deinstallation", "entfernen", "liesmich", "lies mich", "lizenz", "lizenzen", "lizenzvertrag",
        "lizenzvereinbarung", "hilfe", "handbuch", "benutzerhandbuch", "dokumentation", "webseite", "versionshinweise",
        "erste schritte",
        // French
        "désinstaller", "désinstallation", "supprimer", "lisez-moi", "lisezmoi", "aide", "manuel", "guide de l'utilisateur",
        "site web", "notes de version",
        // Spanish and Portuguese
        "desinstalar", "desinstalación", "desinstalação", "léame", "leame", "licencia", "ayuda", "documentación",
        "sitio web", "página web", "notas de la versión", "leia-me", "leiame", "licença", "ajuda", "documentação",
        "guia do usuário", "notas de versão",
        // Italian
        "disinstalla", "disinstallare", "disinstallazione", "rimuovi", "leggimi", "licenza", "guida", "manuale",
        "documentazione", "sito web", "note di rilascio",
        // Dutch
        "verwijderen", "deïnstalleren", "leesmij", "licentie", "handleiding", "documentatie",
        // Swedish, Danish, Norwegian, Finnish
        "avinstallera", "avinstaller", "afinstaller", "läs mig", "viktigt", "licens", "lisens", "hjälp", "hjælp", "hjelp",
        "användarhandbok", "brugervejledning", "brukerveiledning", "poista asennus", "käyttöopas", "käyttöohje", "ohje",
        "lisenssi",
        // Polish, Czech, Slovak, Hungarian, Romanian
        "odinstaluj", "dezinstalacja", "przeczytaj", "licencja", "pomoc", "podręcznik", "dokumentacja", "odinstalovat",
        "odinštalovať", "odebrat", "nápověda", "příručka", "příručka uživatele", "dokumentace", "eltávolítás",
        "eltávolítása", "súgó", "kézikönyv", "licenc", "dezinstalare", "dezinstalează", "ajutor", "licență",
        // Turkish, Greek
        "kaldır", "yardım", "lisans", "kılavuz", "kılavuzu", "απεγκατάσταση", "βοήθεια", "άδεια", "εγχειρίδιο",
        // Russian and Ukrainian
        "удалить", "удаление", "деинсталлировать", "деинсталляция", "справка", "помощь", "руководство", "лицензия",
        "лицензионное соглашение", "документация", "веб-сайт", "сайт", "видалити", "видалення", "довідка", "допомога",
        "посібник", "ліцензія",
    ];

    /// <summary>The same in languages that don't put spaces between words.</summary>
    public static readonly string[] ExtraParts =
    [
        "アンインストール", "ヘルプ", "マニュアル", "説明書", "ライセンス", "使用許諾", "お読みください", "リリースノート", "ウェブサイト",
        "卸载", "帮助", "说明", "手册", "许可", "自述", "官方网站", "解除安裝", "卸載", "說明", "手冊", "授權", "讀我",
        "제거", "도움말", "설명서", "라이선스", "라이센스", "읽어보기", "웹사이트",
    ];
}
