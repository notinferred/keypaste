using System.Reflection;
using System.Runtime.CompilerServices;
using Keypaste.Core.Audit;
using Xunit;

namespace Keypaste.Desktop.Tests;

/// <summary>Points every session this process opens at a throwaway home, so vault claims never land in a real one.</summary>
internal static class IsolatedHome
{
    [ModuleInitializer]
    internal static void Apply()
    {
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable(KeypasteHome.EnvironmentVariable)))
        {
            Environment.SetEnvironmentVariable(
                KeypasteHome.EnvironmentVariable,
                Directory.CreateTempSubdirectory(Prefix(typeof(IsolatedHome).Assembly)).FullName);
        }
    }

    /// <summary>A module initializer takes no arguments, so the assembly compiling this file names its home.</summary>
    private static string Prefix(Assembly suite) => $"{suite.GetName().Name!.Replace('.', '-').ToLowerInvariant()}-home-";
}

// An app a test launches signs in, and opens shares as, this one home's account, so tests that rely on it take turns.
[CollectionDefinition(nameof(ProcessHomeAccount))]
public sealed class ProcessHomeAccount;
