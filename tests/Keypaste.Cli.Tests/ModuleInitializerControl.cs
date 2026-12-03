using System.Runtime.CompilerServices;

namespace Keypaste.Cli.Tests;

/// <summary>BridgeClosureTests' positive control: a module initializer this assembly is known to have, so its check can be seen to find one.</summary>
internal static class ModuleInitializerControl
{
    [ModuleInitializer]
    internal static void Run()
    {
    }
}
