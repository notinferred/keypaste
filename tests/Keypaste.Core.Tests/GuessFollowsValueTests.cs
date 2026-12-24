using Keypaste.Core.Approval;
using Keypaste.Core.Requests;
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

        // Replace searched while the value was still shown, so what that search kept must not answer this one.
        Assert.Empty(_vault.SearchShown(_token));
    }

    [Theory]
    [MemberData(nameof(Guesses))]
    public async Task A_replaced_value_goes_to_an_agent_only_once_the_person_is_asked(string value, FieldType guessed, Write write)
    {
        Replace(value, guessed, write);
        _vault.Save();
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

    [Theory]
    [InlineData("https://docs.acme.dev", FieldType.Url)]
    [InlineData("ops@acme.dev", FieldType.Email)]
    public void A_replaced_value_shown_as_another_type_takes_that_type(string next, FieldType type)
    {
        Create("SUPPORT", "support@acme.dev", FieldType.Email);

        Assert.True(_vault.SetFields(_item, [new FieldWrite("SUPPORT", next)]));

        Assert.Equal(new EntryField("SUPPORT", false, false) { Type = type, IsTypeGuessed = true }, Held());
    }

    /// <summary>A guess never uncovers by itself what the person has seen hidden.</summary>
    [Theory]
    [InlineData("https://app.acme.dev")]
    [InlineData("support@acme.dev")]
    [InlineData("3000")]
    [InlineData("one\ntwo")]
    public void A_guessed_secret_stays_a_secret_whatever_its_next_value(string next)
    {
        Create("PORT", _token, FieldType.Secret);

        Assert.True(_vault.SetFields(_item, [new FieldWrite("PORT", next)]));

        Assert.Equal(new EntryField("PORT", true, false) { Type = FieldType.Secret, IsTypeGuessed = true }, Held());
    }

    [Theory]
    [InlineData(FieldType.PrivateKey, "-----BEGIN PRIVATE KEY-----\nAAAA\n-----END PRIVATE KEY-----", _token, FieldType.Secret)]
    [InlineData(FieldType.Note, "one\ntwo", _token, FieldType.Secret)]
    [InlineData(FieldType.Note, "one\ntwo", "three\nfour", FieldType.Note)]
    [InlineData(FieldType.Note, "one\ntwo", "https://app.acme.dev", FieldType.Note)]
    [InlineData(FieldType.Secret, _token, "-----BEGIN PRIVATE KEY-----\nAAAA\n-----END PRIVATE KEY-----", FieldType.PrivateKey)]
    public void Any_other_guess_is_made_again_and_never_becomes_one_shown_in_the_clear(FieldType guessed, string value, string next, FieldType type)
    {
        Create("Remarks", value, guessed);

        Assert.True(_vault.SetFields(_item, [new FieldWrite("Remarks", next)]));

        Assert.Equal(new EntryField("Remarks", true, false) { Type = type, IsTypeGuessed = true }, Held());
    }

    [Fact]
    public void A_type_the_person_picked_or_confirmed_stays()
    {
        Create("SUPPORT", "support@acme.dev", FieldType.Email);
        _vault.EditItem(_item, new ItemEdit { Fields = [new FieldEdit("SUPPORT", "SUPPORT", Type: FieldType.Email)] });

        Assert.True(_vault.SetFields(_item, [new FieldWrite("SUPPORT", _token)]));
        Assert.Equal(new EntryField("SUPPORT", false, false) { Type = FieldType.Email }, Held());

        _vault.EditItem(_item, new ItemEdit { Fields = [new FieldEdit("SUPPORT", "API_KEY", _token + "2")] });
        Assert.Equal(new EntryField("API_KEY", false, false) { Type = FieldType.Email }, Held());
    }

    [Fact]
    public void A_new_name_guesses_again_too()
    {
        Create("PORT", "3000", FieldType.Text);

        _vault.EditItem(_item, new ItemEdit { Fields = [new FieldEdit("PORT", "DOOR_CODE")] });

        Assert.Equal(new EntryField("DOOR_CODE", true, false) { Type = FieldType.Secret, IsTypeGuessed = true }, Held());
    }

    [Fact]
    public void An_emptied_value_keeps_its_type_until_the_next_one()
    {
        Create("SUPPORT", "support@acme.dev", FieldType.Email);

        _vault.SetFields(_item, [new FieldWrite("SUPPORT", string.Empty)]);
        Assert.Equal(FieldType.Email, Held().Type);

        _vault.SetFields(_item, [new FieldWrite("SUPPORT", _token)]);
        Assert.Equal(FieldType.Secret, Held().Type);
    }

    [Fact]
    public void An_edit_that_changes_neither_its_name_nor_its_value_leaves_a_guess_alone()
    {
        Create("Remarks", _token, FieldType.Text);

        _vault.EditItem(_item, new ItemEdit { Username = "maya", Fields = [new FieldEdit("Remarks", "Remarks", _token)] });

        Assert.Equal(new EntryField("Remarks", false, false) { Type = FieldType.Text, IsTypeGuessed = true }, Held());
    }

    /// <summary>An older version comes back with the type its own value had, and the token replaced by it stays hidden in history.</summary>
    [Fact]
    public void A_restored_value_brings_back_the_guess_made_from_it()
    {
        Create("SUPPORT", "support@acme.dev", FieldType.Email);
        _vault.SetFields(_item, [new FieldWrite("SUPPORT", _token)]);

        Assert.True(_vault.RestoreRevision(_item, _vault.ReadHistory(_item)![0].Index));
        Assert.Equal(new EntryField("SUPPORT", false, false) { Type = FieldType.Email, IsTypeGuessed = true }, Held());

        Assert.True(_vault.RestoreRevision(_item, _vault.ReadHistory(_item)![0].Index));
        Assert.Equal(new EntryField("SUPPORT", true, false) { Type = FieldType.Secret, IsTypeGuessed = true }, Held());
    }

    /// <summary>A build from before the guess followed its value could keep a version whose guess its value no longer fits.</summary>
    [Fact]
    public void A_restored_version_whose_guess_its_value_does_not_fit_is_a_protected_secret()
    {
        Create("SUPPORT", _token, FieldType.Email);
        _vault.SetFields(_item, [new FieldWrite("SUPPORT", "support@acme.dev")]);

        Assert.True(_vault.RestoreRevision(_item, _vault.ReadHistory(_item)![0].Index));

        Assert.Equal(new EntryField("SUPPORT", true, false) { Type = FieldType.Secret, IsTypeGuessed = true }, Held());
    }

    private void Create(string field, string value, FieldType guessed) =>
        _vault.CreateEntry(new VaultEntry { GroupPath = _item.GroupPath, Title = _item.Title }, [new FieldWrite(field, value, Type: guessed, TypeGuessed: true)], []);

    private void Replace(string value, FieldType guessed, Write write)
    {
        if (write == Write.Variable)
        {
            Assert.Null(new EnvStore(_vault).Set("shop", "dev", "FOLLOWS", value).Refusal);
        }
        else
        {
            Create("FOLLOWS", value, guessed);
        }

        Assert.Equal(new EntryField("FOLLOWS", false, false) { Type = guessed, IsTypeGuessed = true }, Held());

        Assert.NotEmpty(_vault.SearchShown("FOLLOWS"));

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
    }

    private EntryName Name() => EntryName.Of(Assert.Single(_vault.ReadEntries()));

    private EntryField Held() => Assert.Single(_vault.Fields(Name())!);
}
