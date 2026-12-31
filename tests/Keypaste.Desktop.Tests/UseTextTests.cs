using System.Globalization;
using System.Reflection;
using Keypaste.Core.Upgrades;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Session;
using Xunit;

namespace Keypaste.Desktop.Tests;

/// <summary>
/// Every sentence the text layer builds round a count takes its one-form at one, so nothing reads "1 items", and zero takes the
/// other form or words of its own, never the one-form.
/// </summary>
/// <remarks>
/// It walks every <see cref="UseText"/> method that takes a whole number, so a new count sentence is checked without being listed
/// here; a number no word agrees with, such as a slot, a line or a count after a heading, is listed in <see cref="_noForms"/> with why. The mutation each
/// must fail: a count sentence written once for every count, or a one-form used for zero. It walks only UseText, only whole-number
/// parameters, and asks of zero only that it is not the one-form, so a zero that reads wrongly some other way, or a sentence a caller
/// builds on <see cref="UseText.Plural"/> with forms of its own, such as a request card's, is left to review.
/// </remarks>
[Trait("Level", "Unit")]
public sealed class UseTextTests
{
    [Fact]
    public void The_menu_names_every_place_that_would_stop_asking()
    {
        var names = new[] { "Shop", "Blog", "Orders", "Support", "Billing" };
        var words = UseText.FirstPlaces([.. names.Select(name => (IReadOnlyList<Word>)[new Word(name, IsName: true)])]);

        Assert.Equal(names, words.Where(word => word.IsName).Select(word => word.Text));
    }

    // Each whole number UseText takes that no word of its sentence agrees with, by method and parameter, and why.
    private static readonly Dictionary<string, string> _noForms = new(StringComparer.Ordinal)
    {
        ["HardwareKey.slot"] = "a hardware key's slot, named as Slot 1 or Slot 2",
        ["YubiKeySlot.slot"] = "a hardware key's slot, named as Slot 1 or Slot 2",
        ["SharePassphraseLength.least"] = "the shortest passphrase a link takes, a limit far above one",
        ["Line.line"] = "a line's number in a file",
        ["SecondsShort.seconds"] = "an abbreviation, the same for every count: 1s, 2s",
        ["ClipboardClearsIn.seconds"] = "an abbreviation, the same for every count: 1 s, 2 s",
        ["Count.count"] = "the number alone, which the sentence round it puts in its form",
        ["Plural.count"] = "the helper itself, whose forms its callers give; each sentence built on it is walked as its own method",
        ["NotKeypastesCounted.count"] = "said only past the few files a line names, so never of one",
        ["SavedRulesNeedLength.needed"] = "said only of a password too short for its rules, whose length is at least 8, so never of one",
        ["SameSecret.count"] = "the filter's name before the number, which counts its keys: Same secret 1",
        ["CountIn.count"] = "how many of the changes named beside it, with no noun: 1 in staging, 2 in prod",
        ["MoreEnvironments.count"] = "the environments left out of the row, with no noun after the number: 1 more, 2 more",
        ["Plus.count"] = "the number alone, where a cell has no room for its noun: +1",
        ["CountMissing.count"] = "an adjective after the number, the same for every count: 1 missing, 2 missing",
        ["OnItems.count"] = "never one: said only of a key held by several items",
        ["More.count"] = "never one: a list names three keys in full, so at least two are left out",
        ["AndMore.count"] = "the lines left out, with no noun after the number: and 1 more, and 2 more; said only when some are left out",
        ["SomeOf.some"] = "the ones ticked of a total, with no noun after either number: 1 of 7",
        ["SomeOf.all"] = "the total itself, with no noun after it: 1 of 1",
        ["FolderNamedMoreThanOnce.count"] = "never one: said only of a folder path the vault holds more than once",
        ["VaultsOpen.count"] = "a count before open, a word that is the same for every count: 1 open, 2 open",
        ["UpToUntilAllowed.most"] = "a limit with no noun after it",
    };

    // Each count whose sentence says none as it says one, and why.
    private static readonly Dictionary<string, string> _noneReadsAsOne = new(StringComparer.Ordinal)
    {
        ["ShareOpensWarning.left"] = "a link the server still serves opens at least once, so a count of none it reports reads as once",
    };

    // The count every other whole number holds while one is walked, so the walked one's digits stand alone.
    private const int _held = 7;

    public static TheoryData<string> CountSentences()
    {
        var data = new TheoryData<string>();
        foreach (var (method, parameter) in Counts())
        {
            data.Add($"{method.Name}.{parameter.Name}");
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(CountSentences))]
    public void A_count_takes_its_one_form_at_one_and_never_at_zero(string sentence)
    {
        var (method, parameter) = Counts().Single(count => $"{count.Method.Name}.{count.Parameter.Name}" == sentence);
        var previous = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("en-US");
        try
        {
            var zero = Say(method, parameter, 0);
            var one = Say(method, parameter, 1);
            var two = Say(method, parameter, 2);

            Assert.NotEqual(two.Replace("2", "1", StringComparison.Ordinal), one);
            if (!_noneReadsAsOne.ContainsKey(sentence))
            {
                Assert.NotEqual(one.Replace("1", "0", StringComparison.Ordinal), zero);
            }
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    [Fact]
    public void Search_and_the_sidebar_share_the_grouped_count_and_search_names_one_item()
    {
        var previous = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("en-US");
        try
        {
            Assert.Equal("Search 1 item", UseText.SearchItems(1));
            Assert.Equal("Search 1,234 items", UseText.SearchItems(1234));
            Assert.Equal("1,234", UseText.Count(1234, hideZero: true));
            Assert.Empty(UseText.Count(0, hideZero: true));
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    /// <summary>The notice after an upgrade has a line for each thing it changed and none for what it didn't; rules reset alone are the notice.</summary>
    [Theory]
    [InlineData(14, 5, 3, "Vault upgraded. Update keypaste on your other devices.\n14 fields got a type: check the guesses.\n5 project variables became items of their own.\n3 agent permissions were reset.")]
    [InlineData(1, 1, 1, "Vault upgraded. Update keypaste on your other devices.\n1 field got a type: check the guess.\n1 project variable became an item of its own.\n1 agent permission was reset.")]
    [InlineData(0, 0, 0, "Vault upgraded. Update keypaste on your other devices.")]
    [InlineData(null, 0, 2, "2 agent permissions were reset.")]
    [InlineData(null, 0, 2, "2 agent permissions were reset. Your Blocks stayed, as Never.", true)]
    [InlineData(null, 0, 1, "1 agent permission was reset. Your Blocks stayed, as Never.", true)]
    [InlineData(null, 0, 0, null, true)]
    [InlineData(null, 0, 0, null)]
    public void An_upgrade_is_told_in_a_line_for_each_change(int? fields, int variables, int rules, string? said, bool blocks = false) =>
        Assert.Equal(said, UseText.Upgraded(new UnlockUpgrade(fields is { } typed ? new VaultUpgradeReport(typed, variables, null) : null, rules, blocks)));

    [Fact]
    public void Every_count_sentence_is_walked()
    {
        var walked = WholeNumbers().Select(number => $"{number.Method.Name}.{number.Parameter.Name}").ToList();
        Assert.Empty(_noForms.Keys.Concat(_noneReadsAsOne.Keys).Except(walked));
        Assert.NotEmpty(Counts());
    }

    private static IEnumerable<(MethodInfo Method, ParameterInfo Parameter)> WholeNumbers() =>
        from method in typeof(UseText).GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
        where method.ReturnType == typeof(string) && !method.IsSpecialName && (method.IsAssembly || method.IsPublic)
        from parameter in method.GetParameters()
        where IsWholeNumber(parameter.ParameterType)
        select (method, parameter);

    private static IEnumerable<(MethodInfo Method, ParameterInfo Parameter)> Counts() =>
        WholeNumbers().Where(number => !_noForms.ContainsKey($"{number.Method.Name}.{number.Parameter.Name}"));

    private static bool IsWholeNumber(Type type) => (Nullable.GetUnderlyingType(type) ?? type) is var bare
        && (bare == typeof(int) || bare == typeof(long) || bare == typeof(uint));

    // The sentence with the walked number at count, every other number held, and a word in every other place.
    private static string Say(MethodInfo method, ParameterInfo walked, int count)
    {
        var arguments = method.GetParameters().Select(parameter => parameter == walked ? Number(parameter.ParameterType, count) : Sample(method, parameter)).ToArray();
        return (string)method.Invoke(null, arguments)!;
    }

    private static object Number(Type type, int count) => (Nullable.GetUnderlyingType(type) ?? type) switch
    {
        var bare when bare == typeof(long) => (object)(long)count,
        var bare when bare == typeof(uint) => (object)(uint)count,
        _ => (object)count,
    };

    private static object? Sample(MethodInfo method, ParameterInfo parameter) => parameter.ParameterType switch
    {
        var type when IsWholeNumber(type) => Number(type, _held),
        var type when type == typeof(string) => "acme",
        var type when type == typeof(bool) => false,
        var type when type == typeof(TimeSpan) => TimeSpan.FromHours(3),
        var type when type == typeof(ScopeSwitch) => new ScopeSwitch(ScopeKind.Everything, SwitchState.On, 1, 1),
        var type => throw new InvalidOperationException($"{method.Name} takes a {type.Name} as {parameter.Name}, which this walk has no sample for; add one"),
    };
}
