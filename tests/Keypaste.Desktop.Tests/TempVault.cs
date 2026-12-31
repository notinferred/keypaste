using Keypaste.Core;
using Keypaste.Core.Agents;
using Keypaste.Core.Home;
using Keypaste.Core.Projects;
using Keypaste.Core.Tests;

namespace Keypaste.Desktop.Tests;

/// <summary>A real KDBX file in a temporary directory, deleted when the test finishes.</summary>
/// <remarks>
/// A real vault rather than a fake, because what these tests assert is that Argon2 either accepted
/// a password or did not, and a fake that returns <c>true</c> would prove nothing about the one
/// path where being wrong matters.
/// </remarks>
internal sealed class TempVault : IDisposable
{
    internal const string Password = "correct-horse-battery-staple";

    /// <summary>The password of the vault's one item, strong and used once, so Security › Findings has nothing to say about it.</summary>
    internal const string ExamplePassword = "entry-secret-7Kq2Vx9mZ4";

    private readonly string _directory;
    private readonly TimeProvider _clock;

    internal TempVault()
        : this(TimeProvider.System)
    {
    }

    /// <summary>A vault whose item, and each save the fixture itself makes, reads the time from <paramref name="clock"/>.</summary>
    internal TempVault(TimeProvider clock)
    {
        _clock = clock;
        _directory = Path.Combine(Path.GetTempPath(), "keypaste-app-tests", Guid.NewGuid().ToString("n"));
        Directory.CreateDirectory(_directory);

        Path_ = Path.Combine(_directory, "test.kdbx");

        using var vault = ClaimedVault.Create(Path_, Password, clock);
        vault.AddEntry(new VaultEntry { Title = "example", Password = ExamplePassword });
        vault.Save();
    }

    /// <summary>The agent a test's requests come from when it names no other.</summary>
    internal const string Agent = "ci-probe";

    /// <summary>The vault file.</summary>
    internal string Path_ { get; }

    /// <summary>Connects agents in <c>agents.toml</c> beside a vault, the home the tests' sessions read, sealed with the vault's key as its owner seals it, with every item in view and values read into the conversation.</summary>
    /// <param name="vault">The vault, whose directory is the home.</param>
    /// <param name="agents">The agents' names.</param>
    internal static void Sees(Vault vault, params string[] agents) => Sees(vault, home: null, agents);

    /// <summary>An agent the person said is theirs whatever program uses its name, so that who asks changes nothing.</summary>
    internal static KnownAgent Theirs(string agent) => new(agent) { Confirmed = AgentConfirmation.Yes, IsAnyProgram = true };

    /// <summary>Connects agents as <see cref="Sees(Vault, string[])"/> does, in the home an app launched in this process reads.</summary>
    /// <param name="vault">The vault.</param>
    /// <param name="agents">The agents' names.</param>
    internal static void SeesInTheApp(Vault vault, params string[] agents) =>
        Sees(vault, KeypasteHome.Resolve(Environment.GetEnvironmentVariable(KeypasteHome.EnvironmentVariable)), agents);

    /// <summary>Connects agents as <see cref="Sees(Vault, string[])"/> does, in a home of its own.</summary>
    /// <param name="vault">The vault.</param>
    /// <param name="home">The home the session reads, or null for the vault's directory.</param>
    /// <param name="agents">The agents' names.</param>
    internal static void Sees(Vault vault, string? home, string[] agents)
    {
        Sets(vault, Connected, home);

        AgentRules Connected(AgentRules rules) => rules with
        {
            Agents = [.. rules.Agents, .. agents.Where(agent => rules.Agents.All(known => known.Name != agent)).Select(Theirs)],
            Sentences = rules.Sentences with { Seen = [.. rules.Sentences.Seen, new SightSentence(AccessStatement.NewId(), Who.AllAgents, AccessPlace.Everywhere, Sight.Shown)], Reading = [new ReadingSentence(AccessStatement.NewId(), Who.AllAgents, IsOn: true)] },
        };
    }

    /// <summary>Changes what is set for agents in a vault, in the home the tests' sessions read, sealed as its owner seals it.</summary>
    /// <param name="vault">The vault, whose directory is the home unless one is named.</param>
    /// <param name="change">The change.</param>
    /// <param name="home">The home, or null for the vault's directory.</param>
    internal static void Sets(Vault vault, Func<AgentRules, AgentRules> change, string? home = null)
    {
        home ??= System.IO.Path.GetDirectoryName(vault.Path)!;
        var sealer = new SealedAgentRules(AgentRulesFile.For(home, VaultIdentity.Of(home, vault.Path)), () => vault, new RulesWrite(), edit =>
        {
            edit(vault);
            vault.Save();
            return AgentSave.Saved;
        });

        if (!sealer.TryChange(change, out var problem))
        {
            throw new InvalidOperationException(problem);
        }
    }

    /// <summary>Refuses agents everything of one environment, which gets its IDs with it.</summary>
    /// <param name="vault">The vault, whose directory is the home.</param>
    /// <param name="project">The project.</param>
    /// <param name="environment">The environment.</param>
    internal static void Refuses(Vault vault, string project, string environment)
    {
        ProjectRecords.EnsurePlace(vault, project, environment);
        vault.Save();
        Sets(vault, rules =>
        {
            var linked = LinkedAccess.Read(vault, VaultIdentity.Of(System.IO.Path.GetDirectoryName(vault.Path)!, vault.Path), rules.Sentences);
            var place = linked.PlaceNamed(project, environment);
            return rules with { Sentences = linked.With(new AccessSentence(AccessStatement.NewId(), Who.AllAgents, AccessActions.Read, new AccessPlace { Vault = linked.Vault, Project = place.ProjectId, Stage = place.EnvironmentId }, null, AccessRule.Block)) };
        });
    }

    /// <summary>Writes this vault's agent rules file in the fixture's home as a program other than keypaste would.</summary>
    /// <param name="text">What the file holds.</param>
    internal void WriteRules(string text)
    {
        var path = AgentRulesFile.For(Home, VaultIdentity.Of(Home, Path_)).Path;
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    /// <summary>Connects agents in this fixture's vault, before anything unlocks it.</summary>
    /// <param name="agents">The agents' names; none gives <see cref="Agent"/>.</param>
    internal void Sees(params string[] agents)
    {
        using var vault = ClaimedVault.Open(Path_, Password, _clock);
        Sees(vault, agents.Length == 0 ? [Agent] : agents);
    }

    /// <summary>
    /// A <c>KEYPASTE_HOME</c> pointing inside this fixture, so a test never touches the real one.
    /// </summary>
    internal string Home => _directory;

    /// <summary>Writes a recent-vaults list containing this vault.</summary>
    internal void RememberSelf() =>
        Core.Recent.RecentVaults.Save(
            KeypasteHome.RecentPath(Home),
            [new Core.Recent.RecentVault(Path_, AppClock.Start)]);

    /// <summary>A path inside the same directory that holds no file at all.</summary>
    internal string MissingPath => Path.Combine(_directory, "absent.kdbx");

    /// <summary>A file with a <c>.kdbx</c> name that was never a vault.</summary>
    internal string ImposterPath
    {
        get
        {
            var path = Path.Combine(_directory, "imposter.kdbx");
            File.WriteAllText(path, "this is not a vault, it is a text file wearing the extension");
            return path;
        }
    }

    /// <summary>A buffer holding <paramref name="text"/>, for handing to the session.</summary>
    internal static SecretBuffer Secret(string text)
    {
        var buffer = new SecretBuffer();
        buffer.Append(text);
        return buffer;
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
            // A test that cannot clean up its temporary directory has still made its point.
        }
    }
}
