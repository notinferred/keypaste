using System.Text.RegularExpressions;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>Only <c>keypaste lock</c> takes a pipe that <c>CurrentUserOnly</c> refuses and the person's own account owns (THREATS.md T-10).</summary>
/// <remarks>A text scan of every program's source, since a new caller of the connection would compile. Comments are left out.</remarks>
[Trait("Level", "Rules")]
public sealed class PersonsPipeSourceRulesTests
{
    [Theory]
    [InlineData(".LockOnPersonsPipeAsync(", "Keypaste.Cli/Commands/LockCommand.cs")]
    [InlineData("LockedAppEndpoint.LockAsync(", "Keypaste.Cli/LockedVault.cs")]
    [InlineData(".EndUnlockAsync(", "Keypaste.Cli/Commands/LockCommand.cs")]
    [InlineData("PersonsPipe.Check(", "Keypaste.Messages/Ipc/ApproverClient.cs")]
    public void Only_the_lock_reaches_the_persons_own_pipe(string call, params string[] callers)
    {
        var found = Sources().SelectMany(file => Regex.Matches(file.Code, Regex.Escape(call)).Select(_ => file.Name));

        // Each caller once: a second call in one of these files is as new as one elsewhere.
        Assert.Equal(callers, found);
    }

    /// <summary>Every call is read whole, so the exception is found whether it is passed by name, in its place, or through a reference to the method.</summary>
    [Theory]
    [InlineData("ConnectPipeAsync", 3, "Keypaste.Core/Ownership/EndpointLines.cs orPersonsOwn", "Keypaste.Messages/Ipc/ApproverClient.cs orPersonsOwn: true")]
    [InlineData("EndpointLines.ExchangeAsync", 5, "Keypaste.Core/Ownership/LockedAppEndpoint.cs orPersonsOwn: true")]
    public void No_other_call_passes_the_exception_by_name_or_by_place(string method, int required, params string[] passing)
    {
        // A declaration follows its return type's closing bracket.
        var found = Sources().SelectMany(file => Regex.Matches(file.Code, $@"(?<!> )\b{Regex.Escape(method)}\b")
            .SelectMany(call => Excepting(file.Code, call.Index + call.Length, required))
            .Select(passed => $"{file.Name} {passed}"));

        Assert.Equal(passing, found);
    }

    [Theory]
    [InlineData("(a, b, c)")]
    [InlineData("(a, F(b, x), c, sent: () => G(1, 2))")]
    [InlineData("(a, b, c, true)", "true")]
    [InlineData("(a, b,\n    c, orPersonsOwn: true)", "orPersonsOwn: true")]
    [InlineData("(orPersonsOwn: true, a: a, b: b, c: c)", "orPersonsOwn: true")]
    [InlineData(";", "is referred to without a call")]
    public void The_scan_reads_each_way_to_pass_it(string after, params string[] passed) => Assert.Equal(passed, Excepting(after, 0, 3));

    /// <summary>The arguments after a method's name that are the exception by name, or are passed in place beyond the required ones.</summary>
    private static IEnumerable<string> Excepting(string code, int from, int required)
    {
        if (code[from] != '(')
        {
            return ["is referred to without a call"];
        }

        List<string> arguments = [];
        var (depth, start) = (0, from + 1);

        for (var at = from; ; at++)
        {
            depth += code[at] is '(' or '[' or '{' ? 1 : code[at] is ')' or ']' or '}' ? -1 : 0;

            if (depth == 0 || (depth == 1 && code[at] == ','))
            {
                arguments.Add(code[start..at].Trim());
                start = at + 1;
            }

            if (depth == 0)
            {
                return arguments.Where((argument, place) => argument.StartsWith("orPersonsOwn", StringComparison.Ordinal)
                    || (place >= required && !Regex.IsMatch(argument, @"^\w+:")));
            }
        }
    }

    private static IEnumerable<(string Name, string Code)> Sources()
    {
        var source = Path.Combine(VendoredWordList.RepoRoot(), "src");

        return Directory.EnumerateFiles(source, "*.cs", SearchOption.AllDirectories)
            .Select(path => (Name: Path.GetRelativePath(source, path).Replace('\\', '/'), Path: path))
            .Where(file => !file.Name.Contains("/obj/", StringComparison.Ordinal))
            .OrderBy(file => file.Name, StringComparer.Ordinal)
            .Select(file => (file.Name, string.Join('\n', File.ReadLines(file.Path).Where(line => !line.TrimStart().StartsWith("//", StringComparison.Ordinal)))));
    }
}
