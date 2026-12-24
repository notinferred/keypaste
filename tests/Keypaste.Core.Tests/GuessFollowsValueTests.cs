using Keypaste.Core.Approval;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>A guessed type belongs to the value it was guessed from: a value replaced inside keypaste is guessed again, and one that no longer fits becomes a protected Secret.</summary>
[Trait("Level", "Integration")]
public sealed class GuessFollowsValueTests : IDisposable
{
    private const string _master = "correct horse battery staple";
    private const string _token = "kJ8sLq0vBn2xRt77";

    private static readonly EntryName _item = new("api", "Mailer");

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-guess-follows-").FullName;
    private readonly Vault _vault;

    public GuessFollowsValueTests() => _vault = ClaimedVault.Create(Path.Combine(_directory, "vault.kdbx"), _master);

    public static TheoryData<string, FieldType, Write> Guesses
    {
        get
        {
            TheoryData<string, FieldType, Write> rows = [];

            foreach (var write in Enum.GetValues<Write>())
            {
                rows.Add("https://app.acme.dev", FieldType.Url, write);
                rows.Add("support@acme.dev", FieldType.Email, write);
                rows.Add("2026-11-02", FieldType.Date, write);
                rows.Add("true", FieldType.Checkbox, write);
            }

            return rows;
        }
    }

    public enum Write
    {
        Terminal,
        Edit,
        Variable,
    }

    public void Dispose()
    {
        _vault.Dispose();
        Directory.Delete(_directory, recursive: true);
    }

    [Theory]
    [MemberData(nameof(Guesses))]
    public void A_replaced_value_is_a_protected_secret(string value, FieldType guessed, Write write)
    {
        Replace(value, guessed, write);

        Assert.Equal(new EntryField("FOLLOWS", true, false) { Type = FieldType.Secret, IsTypeGuessed = true }, Held());
    }

    [Theory]
    [MemberData(nameof(Guesses))]
    public void A_replaced_value_is_hidden_on_the_page(string value, FieldType guessed, Write write)
    {
        Replace(value, guessed, write);

        Assert.False(FieldTypes.ShowsValue(Held(), ItemKind.None));
    }

    [Theory]
    [MemberData(nameof(Guesses))]
    public void A_replaced_value_is_not_found_by_search(string value, FieldType guessed, Write write)
    {
        Replace(value, guessed, write);

        Assert.Empty(_vault.SearchShown(_token));
    }

    [Theory]
    [MemberData(nameof(Guesses))]
    public async Task A_replaced_value_goes_to_an_agent_only_once_the_person_is_asked(string value, FieldType guessed, Write write)
    {
        Replace(value, guessed, write);
        FakeChannel channel = new() { Answer = ApprovalAnswer.Denied };
        using ApprovalGate gate = new(channel, new ManualClock(), ApprovalLimits.Default);
        ApproverHandler handler = new(new VaultCredentialSource(() => _vault), new VaultEntryNameLister(() => _vault), gate, new FakeAgentRules());

        var released = await handler.RequestAsync(
            new CredentialRequest { Entry = $"{Name().GroupPath}/{Name().Title}", Field = "FOLLOWS", Reason = "send mail", Exposure = ["**"], ClientName = "claude-code", ClientLabel = "claude-code" },
            "conn-1",
            TestContext.Current.CancellationToken);

        Assert.Null(released.Value);
        Assert.Equal(1, channel.Asked);
    }

    private void Replace(string value, FieldType guessed, Write write)
    {
        if (write == Write.Variable)
        {
            Assert.Null(new EnvStore(_vault).Set("shop", "dev", "FOLLOWS", value).Refusal);
        }
        else
        {
            _vault.CreateEntry(new VaultEntry { GroupPath = _item.GroupPath, Title = _item.Title }, [new FieldWrite("FOLLOWS", value, Type: guessed, TypeGuessed: true)], []);
        }

        Assert.Equal(new EntryField("FOLLOWS", false, false) { Type = guessed, IsTypeGuessed = true }, Held());

        switch (write)
        {
            case Write.Terminal:
                Assert.True(_vault.SetFields(_item, [new FieldWrite("FOLLOWS", _token)]));
                break;
            case Write.Edit:
                Assert.Equal(ItemEditOutcome.Edited, _vault.EditItem(_item, new ItemEdit { Fields = [new FieldEdit("FOLLOWS", "FOLLOWS", _token)] }).Outcome);
                break;
            default:
                Assert.Null(new EnvStore(_vault).Set("shop", "dev", "FOLLOWS", _token).Refusal);
                break;
        }

        _vault.Save();
    }

    private EntryName Name() => EntryName.Of(Assert.Single(_vault.ReadEntries()));

    private EntryField Held() => Assert.Single(_vault.Fields(Name())!);
}
