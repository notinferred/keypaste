namespace Keypaste.Core.Login;

/// <summary>
/// Makes Linux hand <c>keypaste:</c> links to this app: a hidden desktop entry naming the program, and the scheme's default
/// in <c>mimeapps.list</c>, which GNOME, KDE and <c>xdg-open</c> read.
/// </summary>
/// <remarks>
/// An AppImage is never installed, so nothing else registers its scheme, and it moves; every start rewrites the entry for the
/// program that is running. The default is set only while no other app holds the scheme, so a person's own choice stays.
/// </remarks>
/// <param name="dataHome">The data directory, from <see cref="DataHomeFor"/>, whose <c>applications</c> holds the entry.</param>
/// <param name="configHome">The config directory, from <see cref="ConfigHomeFor"/>, which holds <c>mimeapps.list</c>.</param>
/// <param name="program">The executable a link starts.</param>
public sealed class XdgLinkHandler(string dataHome, string configHome, string program)
{
    /// <summary>The entry's file name.</summary>
    public const string FileName = "com.keypaste.app.links.desktop";

    /// <summary>The MIME type a <c>keypaste:</c> link is opened as.</summary>
    public const string SchemeType = "x-scheme-handler/keypaste";

    private const string _defaults = "[Default Applications]";

    /// <summary>Where the entry is written.</summary>
    public string EntryPath { get; } = Path.Combine(dataHome, "applications", FileName);

    /// <summary>Where the default is kept.</summary>
    public string DefaultsPath { get; } = Path.Combine(configHome, "mimeapps.list");

    /// <summary>The desktop entry the file holds.</summary>
    public string Document { get; } = string.Join(
        '\n',
        "[Desktop Entry]",
        "Type=Application",
        "Name=keypaste",
        "Comment=Opens keypaste share links and sign-in links",
        $"Exec={XdgAutostart.Quoted(program)} %u",
        "Terminal=false",
        "NoDisplay=true",
        $"MimeType={SchemeType};",
        string.Empty);

    /// <summary>The handler for the running app, or null where it is not Linux or there is no program path.</summary>
    public static XdgLinkHandler? ForThisProcess()
    {
        if (!OperatingSystem.IsLinux()
            || LoginItems.ProgramPath(Environment.ProcessPath, AppContext.BaseDirectory, Environment.GetEnvironmentVariable("APPIMAGE"), Environment.GetEnvironmentVariable("APPDIR")) is not { } program
            || program.IndexOfAny(['\n', '\r']) >= 0)
        {
            return null;
        }

        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return new XdgLinkHandler(DataHomeFor(Environment.GetEnvironmentVariable("XDG_DATA_HOME"), home), ConfigHomeFor(Environment.GetEnvironmentVariable("XDG_CONFIG_HOME"), home), program);
    }

    /// <summary><c>$XDG_DATA_HOME</c>, or <c>~/.local/share</c> when that is unset or relative.</summary>
    public static string DataHomeFor(string? dataHome, string home) =>
        dataHome is { Length: > 0 } && Path.IsPathRooted(dataHome) ? dataHome : Path.Combine(home, ".local", "share");

    /// <summary><c>$XDG_CONFIG_HOME</c>, or <c>~/.config</c> when that is unset or relative.</summary>
    public static string ConfigHomeFor(string? configHome, string home) =>
        configHome is { Length: > 0 } && Path.IsPathRooted(configHome) ? configHome : Path.Combine(home, ".config");

    /// <summary>Writes the entry for this program, and the scheme's default where no app holds it.</summary>
    /// <returns>Whether the entry names this program and the scheme goes to it or to an app the person chose.</returns>
    public bool KeepCurrent()
    {
        if (!string.Equals(LoginItems.ReadFile(EntryPath), Document, StringComparison.Ordinal) && !LoginItems.WriteFile(EntryPath, Document))
        {
            return false;
        }

        var held = LoginItems.ReadFile(DefaultsPath) ?? string.Empty;
        return WithDefault(held) is not { } changed || LoginItems.WriteFile(DefaultsPath, changed);
    }

    /// <summary>Whose entry and default are there, as removing keypaste from this computer asks.</summary>
    /// <remarks>The entry is keypaste's only while it is exactly what keypaste writes for the program it names, and the default only while it names that entry alone.</remarks>
    public LoginEntry Entry
    {
        get
        {
            var entry = EntryState();

            return entry == LoginEntry.None && NamesEntry(LoginItems.ReadFile(DefaultsPath)) ? LoginEntry.Keypaste : entry;
        }
    }

    /// <summary>Removes the entry while it is keypaste's, and the scheme's default while it names keypaste's entry; leaves anything else.</summary>
    /// <returns>Whether nothing of keypaste's is left.</returns>
    public bool Remove()
    {
        var entry = EntryState();

        // A default naming the person's own entry under keypaste's file name is the person's.
        if (entry == LoginEntry.NotKeypaste)
        {
            return true;
        }

        if (entry == LoginEntry.Keypaste && !LoginItems.DeleteFile(EntryPath))
        {
            return false;
        }

        return LoginItems.ReadFile(DefaultsPath) is not { } held || WithoutDefault(held) is not { } changed || LoginItems.WriteFile(DefaultsPath, changed);
    }

    /// <summary><c>mimeapps.list</c> without the scheme's default where it names keypaste's entry alone, or null where it names none or another.</summary>
    internal static string? WithoutDefault(string held)
    {
        var lines = held.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n').ToList();
        var ours = DefaultLine(lines);

        if (ours < 0)
        {
            return null;
        }

        lines.RemoveAt(ours);
        return string.Join('\n', lines);
    }

    private static bool NamesEntry(string? held) =>
        held is not null && DefaultLine([.. held.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n')]) >= 0;

    // The line under [Default Applications] that hands the scheme to keypaste's entry and nothing else; -1 when there is none.
    private static int DefaultLine(List<string> lines)
    {
        var section = lines.FindIndex(line => line.Trim() == _defaults);

        for (var i = section + 1; section >= 0 && i < lines.Count && !lines[i].TrimStart().StartsWith('[', StringComparison.Ordinal); i++)
        {
            var line = lines[i].Trim();

            if (line.StartsWith(SchemeType + "=", StringComparison.Ordinal))
            {
                var named = line[(SchemeType.Length + 1)..].Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                return named is [FileName] ? i : -1;
            }
        }

        return -1;
    }

    private LoginEntry EntryState() => LoginItems.ReadFile(EntryPath) switch
    {
        null => File.Exists(EntryPath) ? LoginEntry.NotKeypaste : LoginEntry.None,
        var written when XdgAutostart.ProgramOf(written, "%u") is { } named
            && string.Equals(written, new XdgLinkHandler(dataHome, configHome, named).Document, StringComparison.Ordinal) => LoginEntry.Keypaste,
        _ => LoginEntry.NotKeypaste,
    };

    /// <summary><c>mimeapps.list</c> with the scheme's default set to this entry, or null where the file already sets one.</summary>
    internal static string? WithDefault(string held)
    {
        var lines = held.Length == 0 ? [] : held.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n').ToList();
        var section = lines.FindIndex(line => line.Trim() == _defaults);

        if (section >= 0)
        {
            for (var i = section + 1; i < lines.Count && !lines[i].TrimStart().StartsWith('[', StringComparison.Ordinal); i++)
            {
                if (lines[i].TrimStart().StartsWith(SchemeType + "=", StringComparison.Ordinal))
                {
                    return null;
                }
            }

            lines.Insert(section + 1, $"{SchemeType}={FileName}");
        }
        else
        {
            if (lines.Count > 0 && lines[^1].Length > 0)
            {
                lines.Add(string.Empty);
            }

            lines.Add(_defaults);
            lines.Add($"{SchemeType}={FileName}");
            lines.Add(string.Empty);
        }

        return string.Join('\n', lines);
    }
}
