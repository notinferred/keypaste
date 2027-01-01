using System.Globalization;

namespace Keypaste.Core.Tests;

/// <summary>A culture that throws where an item's fields are looked up by name, which is by the culture, so a read with no clock can be stopped too.</summary>
/// <param name="within">The methods that must all be running for it to throw; none for always.</param>
internal sealed class FailingCulture(params string[] within) : CultureInfo(string.Empty)
{
    /// <summary>What it throws with, which nothing may show.</summary>
    internal const string Message = "SENTINEL-NO-ORDER";

    public override CompareInfo CompareInfo => IsWithin(within) ? throw new InvalidOperationException(Message) : base.CompareInfo;

    /// <summary>Whether each of these methods is running on this thread.</summary>
    internal static bool IsWithin(string[] methods) => methods.Length == 0 || (Environment.StackTrace is var stack && Array.TrueForAll(methods, method => stack.Contains(method, StringComparison.Ordinal)));

    /// <summary>Does something under this culture.</summary>
    internal void During(Action act)
    {
        var before = CurrentCulture;
        CurrentCulture = this;

        try
        {
            act();
        }
        finally
        {
            CurrentCulture = before;
        }
    }
}
