using Keypaste.Core.Agents;
using Keypaste.Core.Home;
using Keypaste.Core.Projects;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>A made-up vault with projects in environments, and the sentences that decide in it with values read, held in memory and read by the real engine.</summary>
internal sealed class AccessVault : IAccessReader, IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-access-vault-").FullName;
    private readonly VaultIdentity _identity;

    internal AccessVault()
    {
        Vault = ClaimedVault.Create(Path.Combine(_directory, "vault.kdbx"), "a made-up master password");
        _identity = VaultIdentity.Of(_directory, Vault.Path);
        Keep(AccessSentences.Defaults with { Reading = [new ReadingSentence("reading", Who.AllAgents, IsOn: true)] });
    }

    internal Vault Vault { get; }

    /// <inheritdoc/>
    public LinkedAccess Current { get; private set; } = null!;

    /// <inheritdoc/>
    public IReadOnlyList<AskedPlace> Places { get; private set; } = [];

    /// <inheritdoc/>
    public LinkedAccess Read(AccessSentences sentences) => LinkedAccess.Read(Vault, _identity, sentences);

    /// <summary>What sentences mean for one item, read alone.</summary>
    internal LinkedAccess ReadFor(AccessSentences sentences, string item) => LinkedAccess.ReadFor(Vault, _identity, sentences, item);

    /// <summary>A live folder's UUID as hex, lower-case.</summary>
    internal string? Folder(string path) => Vault.ReadAccessPlaces().Folders.FirstOrDefault(folder => folder.Value.Name == path).Key;

    /// <summary>Keeps sentences, as saving them will.</summary>
    internal void Keep(AccessSentences sentences) => Current = Read(Read(sentences).Sentences);

    /// <summary>Keeps what a yes comes to.</summary>
    internal void Keep(YesTerms terms) => Current = terms.Read(this);

    /// <summary>Adds a key to an environment, on an item of its own titled as it is, and gives the project and the environment their IDs.</summary>
    internal AskedKey Key(string project, string environment, string name)
    {
        EntryName item = new(EnvConvention.GroupPath(project) + "/" + environment, name);
        Assert.True(ProjectTag.TryFor(project, environment, out var tag, out var error), error);
        Vault.CreateVariableItem(item, tag, new FieldWrite(name, "made up", Protect: true));
        ProjectRecords.EnsurePlace(Vault, project, environment);
        ReadPlaces();
        return new AskedKey(name, name, Vault.EntryUuid(item), RequestSubject.OfField(name), new RuledType(FieldType.Secret)) { IsOnlySecret = true };
    }

    /// <summary>Adds a login that is in no project.</summary>
    internal AskedKey Login(string folder, string title)
    {
        Vault.AddEntry(new VaultEntry { GroupPath = folder, Title = title, Password = "made up" });
        Keep(Current.Sentences);
        return new AskedKey(title, title, Vault.EntryUuid(new EntryName(folder, title)), RequestSubject.OfField("password"), new RuledType(FieldType.Secret)) { Where = folder, IsOnlySecret = true };
    }

    /// <summary>An environment by its names.</summary>
    internal AskedPlace Place(string project, string environment) =>
        Places.Single(place => place.Project == project && place.Environment == environment);

    public void Dispose()
    {
        Vault.Dispose();
        Directory.Delete(_directory, recursive: true);
    }

    private void ReadPlaces()
    {
        Places =
        [
            .. from project in ProjectMemberships.Read(Vault).Places.Projects
               where project.IsLive
               from stage in project.Stages
               where stage.IsLive
               select new AskedPlace(project.Names[0], stage.Names[0], project.Id, stage.Id),
        ];
        Keep(Current.Sentences);
    }
}
