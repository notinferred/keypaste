using KeePassLib;
using KeePassLib.Security;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>A carriage return another program wrote as a character reference, which XML reads as it is, never stops a save, wherever the file holds it: an item's value takes the line ends every program keeps (<see cref="LineEndTests"/>), and everything else stays as it was.</summary>
[Trait("Level", "Integration")]
public sealed class ForeignLineEndTests : IDisposable
{
    private const string _password = "ci-master-pw";
    private const string _mark = "MARK";
    private const string _written = "one&#13;\ntwo&#13;three";
    private const string _exact = "one\r\ntwo\rthree";
    private const string _plain = "one\ntwo\nthree";

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-foreign-line-ends-").FullName;
    private readonly string _path;

    public ForeignLineEndTests()
    {
        _path = Path.Combine(_directory, "vault.kdbx");
        using var vault = ClaimedVault.Create(_path, _password);
        vault.AddEntry(new VaultEntry { Title = "bank", GroupPath = "work", Password = "one" });
        vault.Save();
    }

    public static TheoryData<string> Places => [.. _places.Keys];

    private static readonly string[] _values = ["item title", "item username", "item website", "item note", "item custom field", "item history note"];

    private static readonly Dictionary<string, (Action<PwDatabase> Set, Func<PwDatabase, string> Get)> _places = new(StringComparer.Ordinal)
    {
        ["item title"] = Field(PwDefs.TitleField),
        ["item username"] = Field(PwDefs.UserNameField),
        ["item website"] = Field(PwDefs.UrlField),
        ["item note"] = Field(PwDefs.NotesField),
        ["item custom field"] = Field("Region"),
        ["item history note"] = (
            db => { Bank(db).CreateBackup(null); Bank(db).History.Single().Strings.Set(PwDefs.NotesField, new ProtectedString(false, _mark)); },
            db => Bank(db).History.First().Strings.ReadSafe(PwDefs.NotesField)),
        ["item custom field's name"] = (
            db => Bank(db).Strings.Set(_mark, new ProtectedString(false, "value")),
            db => Bank(db).Strings.Single(field => !PwDefs.IsStandardField(field.Key)).Key),
        ["item attachment's name"] = (
            db => Bank(db).Binaries.Set(_mark, new ProtectedBinary(false, [1, 2, 3])),
            db => Bank(db).Binaries.Single().Key),
        ["item override URL"] = (db => Bank(db).OverrideUrl = _mark, db => Bank(db).OverrideUrl),
        ["item auto-type sequence"] = (db => Bank(db).AutoType.DefaultSequence = _mark, db => Bank(db).AutoType.DefaultSequence),
        ["item custom data"] = (db => Bank(db).CustomData.Set("other", _mark), db => Bank(db).CustomData.Get("other")),
        ["group name"] = (db => Work(db).Name = _mark, db => Work(db).Name),
        ["group notes"] = (db => Work(db).Notes = _mark, db => Work(db).Notes),
        ["group custom data"] = (db => Work(db).CustomData.Set("other", _mark), db => Work(db).CustomData.Get("other")),
        ["vault name"] = (db => db.Name = _mark, db => db.Name),
        ["vault description"] = (db => db.Description = _mark, db => db.Description),
        ["vault default username"] = (db => db.DefaultUserName = _mark, db => db.DefaultUserName),
        ["vault custom data"] = (db => db.CustomData.Set("other", _mark), db => db.CustomData.Get("other")),
    };

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Theory]
    [MemberData(nameof(Places))]
    public void A_carriage_return_another_program_wrote_does_not_stop_a_save(string place)
    {
        var (set, get) = _places[place];
        ForeignEdit.InFile(_path, _password, set);
        ForeignXml.Edit(_path, _password, xml: xml => xml.Replace($">{_mark}<", $">{_written}<", StringComparison.Ordinal));
        Assert.Equal(_exact, ForeignEdit.Read(_path, _password, get));

        for (var save = 0; save < 2; save++)
        {
            using var vault = ClaimedVault.Open(_path, _password);
            vault.AddEntry(new VaultEntry { Title = $"added {save}", GroupPath = "elsewhere", Password = "two" });
            vault.Save();
        }

        Assert.Equal(_values.Contains(place) ? _plain : _exact, ForeignEdit.Read(_path, _password, get));
    }

    private static (Action<PwDatabase>, Func<PwDatabase, string>) Field(string name) =>
        (db => Bank(db).Strings.Set(name, new ProtectedString(false, _mark)), db => Bank(db).Strings.ReadSafe(name));

    private static PwEntry Bank(PwDatabase database) =>
        database.RootGroup.GetEntries(true).Single(entry => entry.Strings.ReadSafe(PwDefs.PasswordField) == "one");

    private static PwGroup Work(PwDatabase database) => Bank(database).ParentGroup;
}
