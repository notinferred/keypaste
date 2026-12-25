using System.Reflection;
using System.Runtime.CompilerServices;
using Keypaste.Core.Home;
using Xunit;

namespace Keypaste.Desktop.Tests;

/// <summary>Points every session this process opens at a throwaway home, so vault claims never land in a real one.</summary>
internal static class IsolatedHome
{
    // The uninstall mark, the opened vaults and the settings. The account, the rules for agents, paired browsers and the log stay.
    private static readonly string[] _cleared = [KeypasteHome.UninstalledFileName, KeypasteHome.RecentFileName, KeypasteHome.SettingsFileName];

    // None when whoever runs the tests named a home, whose files are theirs.
    private static string? _own;

    [ModuleInitializer]
    internal static void Apply()
    {
        var home = Environment.GetEnvironmentVariable(KeypasteHome.EnvironmentVariable);
        var prefix = Prefix(typeof(IsolatedHome).Assembly);

        if (string.IsNullOrEmpty(home))
        {
            home = Directory.CreateTempSubdirectory(prefix).FullName;
            Environment.SetEnvironmentVariable(KeypasteHome.EnvironmentVariable, home);
        }

        // With a hang dump asked for, the runner starts the tests in a second process, which is handed the home the first one made.
        _own = Path.GetFileName(home).StartsWith(prefix, StringComparison.Ordinal) ? home : null;
    }

    /// <summary>Clears the uninstall mark, the opened vaults and the settings an earlier test's app left, since the next one starts from this same home.</summary>
    internal static void StartAfresh()
    {
        foreach (var file in _own is null ? [] : _cleared)
        {
            var path = Path.Combine(_own!, file);

            // Windows deletes no file a test beside this one is reading.
            if (!SpinWait.SpinUntil(() => Deleted(path), TimeSpan.FromSeconds(10)))
            {
                File.Delete(path);
            }
        }
    }

    private static bool Deleted(string path)
    {
        try
        {
            File.Delete(path);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>A module initializer takes no arguments, so the assembly compiling this file names its home.</summary>
    private static string Prefix(Assembly suite) => $"{suite.GetName().Name!.Replace('.', '-').ToLowerInvariant()}-home-";
}

// An app a test launches signs in, and opens shares as, this one home's account, so tests that rely on it take turns.
[CollectionDefinition(nameof(ProcessHomeAccount))]
public sealed class ProcessHomeAccount;
