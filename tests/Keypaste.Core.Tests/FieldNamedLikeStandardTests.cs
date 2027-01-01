using KeePassLib.Security;
using Keypaste.Core.Agents;
using Keypaste.Core.Online;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// A custom field another program called <c>username</c>, <c>password</c>, <c>url</c> or <c>notes</c> keeps the stricter type this computer
/// recorded when that program loosens it, and no share or run gives it for the standard field.
/// </summary>
[Trait("Level", "Integration")]
public sealed class FieldNamedLikeStandardTests : IDisposable
{
    private const string _held = "SENTINEL-HELD-LIKE-STANDARD";
    private const string _standard = "the standard value";

    private readonly ShareFixture _fixture = new();

    public static TheoryData<string> Names => [.. CredentialFields.All];

    public void Dispose() => _fixture.Dispose();

    [Theory]
    [MemberData(nameof(Names))]
    public void A_loosened_type_stays_the_one_recorded(string name)
    {
        using var vault = Loosened(name, out var item);
        var records = new Dictionary<string, FieldType>(StringComparer.Ordinal) { [AgentRules.RecordKey(vault.EntryUuid(item)!, name)] = FieldType.PrivateKey };

        vault.Types.Load(records, full: false);

        Assert.Equal(FieldType.PrivateKey, vault.TypeOfCustom(item, name));
    }

    [Theory]
    [MemberData(nameof(Names))]
    public async Task A_share_gives_the_standard_field_alone(string name)
    {
        using var vault = Loosened(name, out var item);

        foreach (var field in new[] { name, ShareContents.WholeWord })
        {
            var outcome = await _fixture.Service().CreateAsync(vault, ShareFixture.Request(item, field), CancellationToken.None);
            Assert.True(outcome.Ok, outcome.Message);
            Assert.True(ShareAddress.TryRead(outcome.Link!, out var address));
            var opened = await new ShareOpener(new ShareClient(_fixture.Server, ShareEndpoint.Default)).OpenAsync(address, null, null, CancellationToken.None);

            Assert.Contains(opened.Payload!.Fields, shared => shared.Name == name);
            Assert.All(opened.Payload.Fields, shared => Assert.Equal(_standard, shared.Value));
        }
    }

    [Theory]
    [MemberData(nameof(Names))]
    public void A_run_an_export_and_a_reference_never_give_it(string name)
    {
        using var vault = Loosened(name, out var item);
        var document = ReferenceDocuments.Of($"A=kp:///{item.GroupPath}/{item.Title}#{name}\n");

        var run = EnvResolution.Resolve(vault, "acme", "dev", _fixture.Clock);
        var export = EnvResolution.ListFilled(vault, "acme", "dev", _fixture.Clock, out _);
        var reference = EnvReferenceResolution.Resolve(vault, document, _fixture.Clock);

        Assert.DoesNotContain(run.Variables.Concat(export.Variables), variable => variable.Value.Contains(_held, StringComparison.Ordinal));
        Assert.Equal(_standard, Assert.Single(reference.Variables).Value);
    }

    /// <summary>A request can't tell the two apart, so an answer for a field either includes has to count.</summary>
    [Fact]
    public void What_either_of_the_two_fields_includes_is_what_the_name_fills_in_from()
    {
        using (var created = _fixture.Open())
        {
            created.AddEntry(new VaultEntry { GroupPath = "work", Title = "db", Password = "{S:HOST}" });
            created.Save();
        }

        ForeignEdit.Apply(_fixture.VaultPath, ShareFixture.Master, "db", _fixture.Clock.GetUtcNow().UtcDateTime, entry =>
        {
            entry.Strings.Set("HOST", new ProtectedString(true, "h"));
            entry.Strings.Set("PORT", new ProtectedString(true, "1"));
            entry.Strings.Set("password", new ProtectedString(true, "{S:PORT}"));
        });

        using var vault = _fixture.Open();
        var item = Assert.Single(vault.ReadAccessPlaces().Items, held => held.Name?.Title == "db");

        Assert.Equal(["HOST", "PORT"], item.Fills[RequestSubject.OfField("password")].Select(field => field.Name).Order(StringComparer.Ordinal));
    }

    /// <summary>A vault whose item, titled with the name and in acme's dev stage, holds its standard fields and a custom field of that name another program saved as a private key, then as a secret.</summary>
    private Vault Loosened(string name, out EntryName item)
    {
        item = new EntryName("env/acme-api", name);

        using (var created = _fixture.Open())
        {
            created.CreateEntry(
                new VaultEntry { GroupPath = item.GroupPath, Title = item.Title, Username = _standard, Password = _standard, Url = _standard, Notes = _standard },
                [],
                ["env:acme:dev"]);
            created.Save();
        }

        foreach (var type in new[] { "private-key", "secret" })
        {
            ForeignEdit.Apply(_fixture.VaultPath, ShareFixture.Master, name, _fixture.Clock.GetUtcNow().UtcDateTime, entry =>
            {
                entry.Strings.Set(name, new ProtectedString(true, _held));
                entry.CustomData.Set("keypaste.fields", $$"""[{"name":"{{name}}","type":"{{type}}"}]""");
            });
        }

        return _fixture.Open();
    }
}
