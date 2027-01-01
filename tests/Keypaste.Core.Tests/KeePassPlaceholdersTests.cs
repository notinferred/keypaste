using System.Text.Json;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// A value's KeePass placeholders fill in from its own item's fields wherever it leaves keypaste, and anything
/// keypaste cannot fill in refuses the value whole, naming the placeholder and never a value.
/// </summary>
[Trait("Level", "Unit")]
public sealed class KeePassPlaceholdersTests
{
    private const string _password = "s3cret-pw";
    private const string _apiKey = "sk-live-key";
    private const string _recovery = "rc-1234";
    private const string _refused = "holds the KeePass placeholder ";

    private static readonly PlaceholderFields _stripe = Fields(
        new VaultEntry { Title = "Stripe", Username = "alice", Password = _password, Url = "https://stripe.example", Notes = "line one" },
        ("API_KEY", _apiKey),
        ("Recovery codes", _recovery),
        ("EMPTY_KEY", string.Empty));

    /// <summary>The extension runs its tests on its own, so it carries a copy of the cases both checks use.</summary>
    [Fact]
    public void The_pinned_extension_tests_the_same_values_as_keypaste()
    {
        var root = VendoredWordList.RepoRoot();
        using var app = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "tests", "vectors", "refused-values.json")));
        using var extension = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "extension", "tests", "refused-values.json")));

        Assert.True(JsonElement.DeepEquals(app.RootElement, extension.RootElement), "tests/vectors/refused-values.json differs from extension/tests/refused-values.json");
    }

    [Theory]
    [InlineData("refused", true)]
    [InlineData("allowed", false)]
    [InlineData("refusedByTheExtensionAlone", false)]
    public void A_reference_or_a_text_holding_a_placeholder_stands_for_another_value(string list, bool stands)
    {
        using var vectors = JsonDocument.Parse(File.ReadAllText(Path.Combine(VendoredWordList.RepoRoot(), "tests", "vectors", "refused-values.json")));
        var values = vectors.RootElement.GetProperty(list).EnumerateArray().Select(value => value.GetString()!).ToList();

        Assert.NotEmpty(values);
        Assert.All(values, value => Assert.Equal((value, stands), (value, KeePassPlaceholders.StandsForAnotherValue(value))));
    }

    [Theory]
    [InlineData("{PASSWORD}", _password)]
    [InlineData("a{password}b", "a" + _password + "b")]
    [InlineData("{USERNAME}:{URL}", "alice:https://stripe.example")]
    [InlineData("{Title}/{notes}", "Stripe/line one")]
    [InlineData("{s:API_KEY}", _apiKey)]
    [InlineData("{S:Password}", _password)]
    [InlineData("[{S:EMPTY_KEY}]", "[]")]
    [InlineData("{a{PASSWORD}", "{a" + _password)]
    [InlineData("{PASSWORD}{", _password + "{")]
    [InlineData("{\"a\":{\"b\":1}}", "{\"a\":{\"b\":1}}")]
    [InlineData("{}", "{}")]
    [InlineData("{PASSWORDS}", "{PASSWORDS}")]
    [InlineData("${HOME}", "${HOME}")]
    [InlineData("{PASSWORD", "{PASSWORD")]
    public void A_placeholder_fills_in_in_any_case_and_other_braces_are_text(string value, string filled)
    {
        var fill = KeePassPlaceholders.Fill(value, () => _stripe);

        Assert.Null(fill.Refusal);
        Assert.Equal(filled, fill.Value);
    }

    [Theory]
    [InlineData("{PASSWORD}", true)]
    [InlineData("a{password}b", true)]
    [InlineData("{USERNAME}:{URL}", true)]
    [InlineData("{S:API Key}", true)]
    [InlineData("{REF:P@I:0123}", true)]
    [InlineData("{DT_SIMPLE}", true)]
    [InlineData("{t-conv:/x/upper/}", true)]
    [InlineData("{T-CONV:/{Foo}/upper/}", true)]
    [InlineData("{T-REPLACE-RX:/a/(.{8})/b/}", true)]
    [InlineData("{dt_hunter}", true)]
    [InlineData("{T-CONV:/{x", false)]
    [InlineData("{\"a\":{\"b\":1}}", false)]
    [InlineData("{}", false)]
    [InlineData("{PASSWORDS}", false)]
    [InlineData("${HOME}", false)]
    [InlineData("{PASSWORD", false)]
    public void A_placeholder_is_held_by_name_and_other_braces_are_not(string value, bool holds) =>
        Assert.Equal(holds, KeePassPlaceholders.Holds(value));

    [Theory]
    [InlineData("{REF:P@I:0123}", "{REF:…}, which keypaste does not fill in")]
    [InlineData("{t-conv:/x/upper/}", "{T-CONV:…}, which keypaste does not fill in")]
    [InlineData("{T-Replace-RX:/a/b/}", "{T-REPLACE-RX:…}, which keypaste does not fill in")]
    [InlineData("{T-CONV:/{USERNAME}/Upper/}", "{T-CONV:…}, which keypaste does not fill in")]
    [InlineData("{t-replace-rx:/{PASSWORD}/a/b/}", "{T-REPLACE-RX:…}, which keypaste does not fill in")]
    [InlineData("{T-REPLACE-RX:/{S:API_KEY}/^(.{8}).*$/$1/}", "{T-REPLACE-RX:…}, which keypaste does not fill in")]
    [InlineData("{url:rmvscm}", "{URL:…}, which keypaste does not fill in")]
    [InlineData("{DT_SIMPLE}", "{DT_SIMPLE}, which keypaste does not fill in")]
    [InlineData("{dt_utc_year}", "{DT_UTC_YEAR}, which keypaste does not fill in")]
    [InlineData("x{dt_hunter}y", "{DT_…}, which keypaste does not fill in")]
    [InlineData("{totp}", "{TOTP}, which keypaste does not fill in")]
    [InlineData("{TimeOtp}", "{TIMEOTP}, which keypaste does not fill in")]
    [InlineData("{uuid}", "{UUID}, which keypaste does not fill in")]
    [InlineData("{Db_Dir}", "{DB_DIR}, which keypaste does not fill in")]
    [InlineData("{S:Recovery codes}", "{S:Recovery codes}, which names a field keypaste never releases")]
    [InlineData("{S:API Key}", "{S:…}, which names no field of its item")]
    [InlineData("{S:password}", "{S:…}, which names no field of its item")]
    [InlineData("{S:}", "{S:…}, which names no field of its item")]
    [InlineData("postgres://{USERNAME}:{PASSWORD}@{REF:T@I:0}", "{REF:…}, which keypaste does not fill in")]
    public void Anything_keypaste_cannot_fill_in_refuses_the_value_whole_naming_the_placeholder(string value, string refusal)
    {
        var fill = KeePassPlaceholders.Fill(value, () => _stripe);

        Assert.Null(fill.Value);
        Assert.Equal(_refused + refusal, fill.Refusal);
        Assert.Equal(fill.Refusal, fill.ToString());

        foreach (var secret in new[] { _password, _apiKey, _recovery, "alice", "line one" })
        {
            Assert.DoesNotContain(secret, fill.ToString(), StringComparison.Ordinal);
        }
    }

    [Fact]
    public void A_placeholder_that_leads_back_to_itself_is_refused()
    {
        var direct = Fields(new VaultEntry { Title = "Loop", Password = "x{password}" });
        var indirect = Fields(new VaultEntry { Title = "Loop" }, ("A_KEY", "{S:B_KEY}"), ("B_KEY", "x{S:A_KEY}"));

        Assert.Equal(_refused + "{PASSWORD}, which leads back to itself", KeePassPlaceholders.Fill("{PASSWORD}", () => direct).Refusal);
        Assert.Equal(_refused + "{S:A_KEY}, which leads back to itself", KeePassPlaceholders.Fill("{S:A_KEY}", () => indirect).Refusal);
    }

    [Fact]
    public void Ten_nested_placeholders_fill_in_and_an_eleventh_is_refused()
    {
        Assert.Equal("end", KeePassPlaceholders.Fill("{S:F1}", () => Chain(10)).Value);
        Assert.Equal(_refused + "{S:F11}, which nests more than 10 deep", KeePassPlaceholders.Fill("{S:F1}", () => Chain(11)).Refusal);
    }

    [Fact]
    public void A_field_filled_in_once_still_counts_its_depth_where_it_is_reached_again()
    {
        // G nests one more level, and F1 reaches it through a chain ending in F9.
        var fields = Fields(
            new VaultEntry { Title = "Depth" },
            [("G", "{S:H}"), ("H", "end"), .. Enumerable.Range(1, 9).Select(n => ($"F{n}", n == 9 ? "{S:G}" : $"{{S:F{n + 1}}}"))]);

        Assert.Equal("endend", KeePassPlaceholders.Fill("{S:G}{S:F2}", () => fields).Value);
        Assert.Equal(_refused + "{S:G}, which nests more than 10 deep", KeePassPlaceholders.Fill("{S:G}{S:F1}", () => fields).Refusal);
    }

    [Fact]
    public void A_wide_fan_out_is_refused_at_the_cap_without_being_filled_out()
    {
        // Each field holds 64 of the next, so A_KEY would fill in to 256 times the cap.
        var fields = Fields(
            new VaultEntry { Title = "Fan" },
            ("A_KEY", Repeated("{S:B_KEY}", 64)),
            ("B_KEY", Repeated("{S:C_KEY}", 64)),
            ("C_KEY", Repeated("{S:D_KEY}", 64)),
            ("D_KEY", Repeated("{S:E_KEY}", 64)),
            ("E_KEY", "0123456789abcdef"));

        Assert.Equal(_refused + "{S:C_KEY}, which fills it past 1 MiB", KeePassPlaceholders.Fill("{S:A_KEY}", () => fields).Refusal);
    }

    [Fact]
    public void A_value_filled_in_to_1_MiB_leaves_and_one_character_more_is_refused()
    {
        var fields = Fields(new VaultEntry { Title = "Big", Password = new string('p', KeePassPlaceholders.MaximumLength - 2) });

        Assert.Equal(KeePassPlaceholders.MaximumLength, KeePassPlaceholders.Fill("{PASSWORD}xy", () => fields).Value!.Length);
        Assert.Equal(_refused + "{PASSWORD}, which fills it past 1 MiB", KeePassPlaceholders.Fill("{PASSWORD}xyz", () => fields).Refusal);
    }

    [Fact]
    public void Each_text_filled_in_at_any_depth_is_a_part_once_and_an_empty_one_is_none()
    {
        var fields = Fields(
            new VaultEntry { Title = "Database", Username = "dbuser", Password = "pw-{S:DB_PASS}" },
            ("DB_PASS", "inner-secret"),
            ("EMPTY_KEY", string.Empty));

        var fill = KeePassPlaceholders.Fill("postgres://{USERNAME}:{PASSWORD}@db/{PASSWORD}{S:EMPTY_KEY}", () => fields);

        Assert.Equal("postgres://dbuser:pw-inner-secret@db/pw-inner-secret", fill.Value);
        Assert.Equal(["dbuser", "inner-secret", "pw-inner-secret"], fill.Parts);
        Assert.DoesNotContain("secret", fill.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void Fields_are_read_once_and_only_for_a_placeholder_that_could_fill_in()
    {
        var reads = 0;

        PlaceholderFields Read()
        {
            reads++;
            return _stripe;
        }

        Assert.Equal("no placeholder {here}", KeePassPlaceholders.Fill("no placeholder {here}", Read).Value);
        Assert.NotNull(KeePassPlaceholders.Fill("{REF:P@I:0123}{PASSWORD}", Read).Refusal);
        Assert.Equal(0, reads);

        Assert.Equal($"alice:{_password}:{_apiKey}", KeePassPlaceholders.Fill("{USERNAME}:{PASSWORD}:{S:API_KEY}", Read).Value);
        Assert.Equal(1, reads);
    }

    [Fact]
    public void A_planted_value_names_what_fills_in_or_the_first_placeholder_that_refuses_it()
    {
        var planted = Planted("{USERNAME}@{url}/{USERNAME}/{S:NEW_KEY}", ["NEW_KEY"]);

        Assert.Equal(["{USERNAME}", "{URL}", "{S:NEW_KEY}"], planted.Fills);
        Assert.Null(planted.Refused);
        Assert.Empty(Planted("{\"json\":true}", []).Fills);
        Assert.Equal(new PlaceholderRefusal("{REF:…}", "keypaste does not fill in"), Planted("a{PASSWORD}{REF:T@I:0}", []).Refused);
        Assert.Equal(new PlaceholderRefusal("{T-CONV:…}", "keypaste does not fill in"), Planted("{T-CONV:/{USERNAME}/Upper/}", []).Refused);
        Assert.Equal(new PlaceholderRefusal("{S:…}", "names no field of its item"), Planted("{S:NEW_KEY}", []).Refused);
        Assert.Equal(
            new PlaceholderRefusal("{S:Recovery codes}", "names a field keypaste never releases"),
            Planted("{S:Recovery codes}", ["Recovery codes"]).Refused);
        Assert.Equal(new PlaceholderRefusal("{PASSWORD}", "leads back to itself"), Planted("x{PASSWORD}", [], "Password").Refused);
    }

    /// <summary>
    /// KeePassXC's escape, as 2.7.11's <c>Entry::resolveMultiplePlaceholdersRecursive</c> reads it: a text wholly
    /// wrapped in <c>\{</c> and <c>\}</c> has those two made braces and nothing in it filled in; an escape that does
    /// not wrap the whole text is text.
    /// </summary>
    [Theory]
    [InlineData(@"\{PASSWORD\}", "{PASSWORD}")]
    [InlineData(@"\{S:API_KEY\}", "{S:API_KEY}")]
    [InlineData(@"\{REF:P@I:0123\}", "{REF:P@I:0123}")]
    [InlineData(@"\{a{PASSWORD}b\}", "{a{PASSWORD}b}")]
    [InlineData(@"\{\}", "{}")]
    [InlineData(@"\{x\}\}", @"{x\}}")]
    [InlineData(@"x\{PASSWORD\}", @"x\{PASSWORD\}")]
    [InlineData(@"\{PASSWORD\}x", @"\{PASSWORD\}x")]
    [InlineData(@"{\{}\}}", @"{\{}\}}")]
    public void An_escape_fills_in_as_itself_with_its_escapes_made_braces_reading_no_field(string value, string filled)
    {
        var reads = 0;

        PlaceholderFields Read()
        {
            reads++;
            return _stripe;
        }

        var fill = KeePassPlaceholders.Fill(value, Read);

        Assert.Null(fill.Refusal);
        Assert.Equal(filled, fill.Value);
        Assert.Empty(fill.Parts);
        Assert.Equal(0, reads);
        Assert.Equal(!string.Equals(value, filled, StringComparison.Ordinal), KeePassPlaceholders.Holds(value));
        Assert.False(KeePassPlaceholders.HoldsPlaceholder(value));
    }

    [Fact]
    public void A_backslash_before_a_placeholder_that_is_no_escape_leaves_it_to_fill_in() =>
        Assert.Equal(@"\" + _password, KeePassPlaceholders.Fill(@"\{PASSWORD}", () => _stripe).Value);

    /// <summary>
    /// A placeholder or escape inside braces that name no placeholder refuses the value, which is read no further:
    /// KeePassXC 2.7.11 fills in the inside, and 2.8 leaves such braces as written or, around one placeholder,
    /// drops them. Braces holding neither, and a <c>{S:…}</c>, which both read as a field's name, are not;
    /// a <c>{s:…}</c>, which KeePassXC reads as no placeholder, is.
    /// </summary>
    [Theory]
    [InlineData("{{PASSWORD}}", "{PASSWORD}")]
    [InlineData("{x{PASSWORD}y}", "{PASSWORD}")]
    [InlineData("a{b{c{USERNAME}}}", "{USERNAME}")]
    [InlineData("{s:a{PASSWORD}b}", "{PASSWORD}")]
    [InlineData("{x{S:a{b}c}y}", "{S:…}")]
    [InlineData(@"{\{PASSWORD\}}", @"\{…\}")]
    [InlineData(@"{\{REF:P@I:0123\}}x", @"\{…\}")]
    [InlineData(@"a{\{S:API_KEY\}}b{PASSWORD}", @"\{…\}")]
    [InlineData(@"{\{x\}}{REF:P@I:0123}", @"\{…\}")]
    public void A_placeholder_or_escape_inside_braces_that_name_none_refuses_the_value(string value, string shown)
    {
        const string Differs = "KeePassXC 2.7 and 2.8 fill in differently inside braces that name no placeholder";

        Assert.Equal(_refused + shown + ", which " + Differs, KeePassPlaceholders.Fill(value, () => _stripe).Refusal);
        Assert.Equal(new PlaceholderRefusal(shown, Differs), Planted(value, ["API_KEY"]).Refused);
        Assert.True(KeePassPlaceholders.HoldsPlaceholder(value));
    }

    [Theory]
    [InlineData("{a{b}c}")]
    [InlineData("{a{}b{PASSWORD}}")]
    [InlineData("{a{PASSWORD}")]
    public void Braces_KeePassXC_does_not_match_whole_or_that_hold_no_placeholder_refuse_nothing(string value) =>
        Assert.Null(KeePassPlaceholders.Fill(value, () => _stripe).Refusal);

    /// <summary>
    /// A <c>{S:…}</c> names one field by all of its inside, up to the brace KeePassXC's pattern pairs with its own, as
    /// KeePassXC 2.7.11 and 2.8 read it, so nothing in the name fills in, and a field the item lacks refuses the value.
    /// </summary>
    [Theory]
    [InlineData("{S:a{PASSWORD}b}")]
    [InlineData("x{S:a{b}c}y")]
    [InlineData("{S:{S:API_KEY}}")]
    [InlineData("{S:a{x{PASSWORD}y}b}")]
    [InlineData(@"{S:\{PASSWORD\}}")]
    public void A_named_field_whose_name_holds_braces_is_one_field_and_one_the_item_lacks_refuses_the_value(string value)
    {
        var planted = Planted(value, ["API_KEY"]);

        Assert.Equal(_refused + "{S:…}, which names no field of its item", KeePassPlaceholders.Fill(value, () => _stripe).Refusal);
        Assert.Equal(new PlaceholderRefusal("{S:…}", "names no field of its item"), planted.Refused);
        Assert.Empty(planted.Fills);
        Assert.False(KeePassPlaceholders.Names(value, "API_KEY"));
    }

    [Fact]
    public void A_field_whose_name_holds_braces_is_named_and_never_released()
    {
        const string Value = "{S:a{PASSWORD}b}";
        var fields = Fields(new VaultEntry { Title = "Braced", Password = _password }, ("a{PASSWORD}b", "braced-value"));

        var fill = KeePassPlaceholders.Fill(Value, () => fields);

        Assert.Equal(_refused + "{S:a PASSWORD b}, which names a field keypaste never releases", fill.Refusal);
        Assert.Equal(
            new PlaceholderRefusal("{S:a PASSWORD b}", "names a field keypaste never releases"),
            Planted(Value, ["a{PASSWORD}b"]).Refused);
        Assert.True(KeePassPlaceholders.Names(Value, "a{PASSWORD}b"));
    }

    /// <summary>
    /// A <c>{S:</c> ends at the brace KeePassXC's pattern pairs with its own, and one it pairs with none, or only around
    /// an empty pair, is text up to the next brace, from which KeePassXC 2.7.11 and 2.8 read on.
    /// </summary>
    [Theory]
    [InlineData("{S:API_KEY}b}", _apiKey + "b}")]
    [InlineData("{S:a{PASSWORD}", "{S:a" + _password)]
    [InlineData("{S:a{b}", "{S:a{b}")]
    [InlineData("{S:a{}{PASSWORD}b}", "{S:a{}" + _password + "b}")]
    public void A_named_field_ends_where_KeePassXC_pairs_its_brace_and_an_unpaired_one_is_text(string value, string filled) =>
        Assert.Equal(filled, KeePassPlaceholders.Fill(value, () => _stripe).Value);

    [Fact]
    public void A_field_that_is_an_escape_fills_in_with_its_escapes_made_braces()
    {
        var fields = Fields(new VaultEntry { Title = "Escape", Password = @"\{S:NOPE\}" }, ("RAW_KEY", @"\{USERNAME\}"));

        var fill = KeePassPlaceholders.Fill("a{PASSWORD}b{S:RAW_KEY}", () => fields);

        Assert.Equal("a{S:NOPE}b{USERNAME}", fill.Value);
        Assert.Equal(["{S:NOPE}", "{USERNAME}"], fill.Parts);
    }

    [Fact]
    public void An_escape_plants_nothing_and_names_no_field()
    {
        var whole = Planted(@"\{S:NEW_KEY\}", []);

        Assert.Empty(whole.Fills);
        Assert.Null(whole.Refused);
        Assert.False(KeePassPlaceholders.Names(@"\{S:API_KEY}\}", "API_KEY"));
        Assert.True(KeePassPlaceholders.Names(@"x\{S:API_KEY}\}", "API_KEY"));
    }

    /// <summary>A name only one kind's set keeps plain, such as an identity's Company, fills in as plain only on that kind's item, so a project's variable of that name stays a secret.</summary>
    [Fact]
    public void A_kinds_own_plain_name_is_plain_only_on_an_item_of_that_kind()
    {
        KeyValuePair<string, string>[] plain = [KeyValuePair.Create("Company", "Acme"), KeyValuePair.Create("Host", "db.example")];

        var project = PlaceholderFields.Of(new VaultEntry { Title = "billing", Kind = ItemKind.Project }, [], ["Company", "Host"], new Dictionary<string, FieldType>(StringComparer.Ordinal) { ["Company"] = FieldType.Text, ["Host"] = FieldType.Text }, plain);
        var identity = PlaceholderFields.Of(new VaultEntry { Title = "Me", Kind = ItemKind.Identity }, [], ["Company", "Host"], new Dictionary<string, FieldType>(StringComparer.Ordinal) { ["Company"] = FieldType.Text, ["Host"] = FieldType.Text }, plain);

        Assert.Equal((false, true), (project.IsPlain("Company"), project.IsPlain("Host")));
        Assert.Equal((true, true), (identity.IsPlain("Company"), identity.IsPlain("Host")));
    }

    [Theory]
    [InlineData("{REF:P@I:46C9B1FFBD4ABC4BBB260C6190BAD20C}")]
    [InlineData("{ref:p@t:Stripe}")]
    [InlineData("postgres://u:{REF:P@I:46C9B1FFBD4ABC4BBB260C6190BAD20C}@db")]
    [InlineData("{REF:P@I:46C9B1FFBD4ABC4BBB260C6190BAD20C}\n")]
    [InlineData(" {password} ")]
    [InlineData("{S:API_KEY}")]
    [InlineData("{TOTP}")]
    [InlineData("kp:///work/Stripe#password")]
    [InlineData("kp:///work/Stripe?id=46C9B1FFBD4ABC4BBB260C6190BAD20C#STRIPE_KEY")]
    [InlineData("kp://acme-api/dev/STRIPE_KEY")]
    [InlineData(@"\{REF:P@I:46C9B1FFBD4ABC4BBB260C6190BAD20C\}")]
    [InlineData(@"\{PASSWORD\}")]
    [InlineData(@"{\{PASSWORD\}}")]
    [InlineData("{PASS\u0001WORD}")]
    [InlineData("\\\u0001{PASSWORD\\\uFFFE}")]
    [InlineData("{S:\U0001F511}")]
    [InlineData("a\u0001{b}")]
    [InlineData("sk-live\uFFFE-1")]
    public void A_reference_a_placeholder_or_a_text_the_vault_cant_hold_whole_is_no_value_of_its_own(string value) =>
        Assert.True(KeePassPlaceholders.StandsForAnotherValue(value));

    /// <summary>Half an emoji, written here because an attribute can't carry one, is a character the vault can't hold.</summary>
    [Fact]
    public void Half_an_emoji_is_refused_where_a_whole_one_is_taken()
    {
        Assert.True(KeePassPlaceholders.StandsForAnotherValue("key-" + '\uD83D'));
        Assert.True(KeePassPlaceholders.StandsForAnotherValue('\uDD11' + "-key"));
        Assert.False(KeePassPlaceholders.StandsForAnotherValue("key-\U0001F511"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("sk-live-1")]
    [InlineData("p{a}ss}w{rd")]
    [InlineData("{}{x}")]
    [InlineData("${HOME}/bin")]
    [InlineData("{\"type\":\"service_account\",\"key\":{\"id\":\"1\"}}")]
    [InlineData(@"\{x\}")]
    [InlineData(@"\{\}")]
    [InlineData(@"\{}")]
    [InlineData("kp:///x?id=abc")]
    [InlineData("see kp:///work/Stripe#password")]
    [InlineData("pass \U0001F511 word")]
    public void A_text_whose_braces_name_nothing_is_its_own_value(string value) =>
        Assert.False(KeePassPlaceholders.StandsForAnotherValue(value));

    /// <summary>What KeePass 2 carries out, or fills in with what was last copied, as its source finds it: in any case, with no closing brace, inside other braces or an escape, and split by a comment it takes out first.</summary>
    [Theory]
    [InlineData("{CMD:/tool/}")]
    [InlineData("pre{cmd:!tool --flag!W=0!}post")]
    [InlineData("{CMD:/tool/")]
    [InlineData("{x{CMD:/tool/}}")]
    [InlineData("{C{C:note}MD:/tool/}")]
    [InlineData("{CLIPBOARD-SET:/text/}")]
    [InlineData("{NEWPASSWORD}")]
    [InlineData("{NewPassword:/Profile/}")]
    [InlineData("{HMACOTP}")]
    [InlineData("{PICKCHARS}")]
    [InlineData("{PICKCHARS:Password:C=3}")]
    [InlineData("{PICKPASSWORDCHARS3}")]
    [InlineData("{PICKFIELD}")]
    [InlineData("a{Clipboard}b")]
    public void A_text_another_KeePass_app_would_act_on_is_no_value_of_its_own(string value)
    {
        Assert.True(KeePassPlaceholders.Acts(value));
        Assert.True(KeePassPlaceholders.LeadsElsewhere(value));
        Assert.True(KeePassPlaceholders.StandsForAnotherValue(@"\" + value + @"\}"));
        Assert.Equal(value, KeePassPlaceholders.Fill(value, () => _stripe).Value);
    }

    /// <summary>What KeePass 2 fills in from around the item is refused to an agent or a page, and is an ordinary setting in a file.</summary>
    [Theory]
    [InlineData("{BASE}")]
    [InlineData("{BASE:HOST}")]
    [InlineData("{PASSWORD_ENC}")]
    [InlineData("{GROUP}")]
    [InlineData("{GROUP_PATH}")]
    [InlineData("{GROUPPATH}")]
    [InlineData("{GROUP_NOTES}")]
    [InlineData("{GROUP_SEL}")]
    [InlineData("{GROUP_SEL_PATH}")]
    [InlineData("{GROUP_SELPATH}")]
    [InlineData("{GROUP_SEL_NOTES}")]
    [InlineData("{DB_PATH}")]
    [InlineData("{DB_NAME}")]
    [InlineData("{DB_BASENAME}")]
    [InlineData("{DB_EXT}")]
    [InlineData("{DOCDIR}")]
    [InlineData("{APPDIR}")]
    [InlineData("{ENV_DIRSEP}")]
    [InlineData("{ENV_PROGRAMFILES_X86}")]
    [InlineData("{INTERNETEXPLORER}")]
    [InlineData("{FIREFOX}")]
    [InlineData("{OPERA}")]
    [InlineData("{GOOGLECHROME}")]
    [InlineData("{SAFARI}")]
    [InlineData("{EDGE}")]
    [InlineData("%PATH%")]
    [InlineData("x%username%y")]
    [InlineData("50%off%Api_Key%")]
    public void A_text_KeePass_fills_in_from_around_the_item_is_no_value_of_an_agents_or_a_pages(string value)
    {
        Assert.True(KeePassPlaceholders.StandsForAnotherValue(value));
        Assert.False(KeePassPlaceholders.LeadsElsewhere(value));
        Assert.Equal(value, KeePassPlaceholders.Fill(value, () => _stripe).Value);
    }

    [Theory]
    [InlineData("{\"cmd\":\"npm start\",\"c\":1}")]
    [InlineData("{CMD}")]
    [InlineData("cmd://tool")]
    [InlineData("CMD:/tool/")]
    [InlineData("{ CMD:/tool/}")]
    [InlineData("${CMD}{c}{newpasswords}")]
    [InlineData("{group_id}/{clipboards}/{\"base\":1}")]
    [InlineData("%Y%m%d-%H%M%S")]
    [InlineData("caf%C3%A9t%C3%A9%20au%20lait")]
    [InlineData("%{MESSAGE}%n %d%s")]
    [InlineData("x%Kq7vT%9%aB%")]
    [InlineData("100%")]
    public void A_secret_that_only_looks_like_a_command_is_its_own_value(string value)
    {
        Assert.False(KeePassPlaceholders.Acts(value));
        Assert.False(KeePassPlaceholders.StandsForAnotherValue(value));
    }

    [Fact]
    public void A_value_that_holds_a_placeholder_is_never_taken_for_one_that_cannot()
    {
        string[] pieces = ["{", "}", "{", "}", "\\", "\\{", "\\}", "x", " ", "S:", "s:", "password", "URL", "url:", "TITLE", "Notes", "UserName", "UUID", "totp", "DT_", "dt_year", "DB_DIR", "REF:", "ref:P@I:", "T-CONV:", "T-REPLACE-RX:", "TIMEOTP", "é"];
        var random = new Random(20270101);
        var held = 0;

        for (var i = 0; i < 200_000; i++)
        {
            var value = string.Concat(Enumerable.Range(0, random.Next(2, 9)).Select(_ => pieces[random.Next(pieces.Length)]));

            if (KeePassPlaceholders.HoldsPlaceholder(value))
            {
                held++;
                Assert.True(KeePassPlaceholders.MayHoldPlaceholder(value), value);
            }
        }

        Assert.InRange(held, 1_000, 199_000);
        Assert.False(KeePassPlaceholders.MayHoldPlaceholder("{\"json\": {\"a\": 1}} ${HOME} { }"));
    }

    private static PlaceholderFields Fields(VaultEntry entry, params (string Name, string Value)[] custom) =>
        PlaceholderFields.Of(entry, custom.Select(field => KeyValuePair.Create(field.Name, field.Value)), custom.Select(field => field.Name), new Dictionary<string, FieldType>(StringComparer.Ordinal));

    // F1 holds {S:F2}, and so on, until the last holds "end".
    private static PlaceholderFields Chain(int length) =>
        Fields(
            new VaultEntry { Title = "Chain" },
            [.. Enumerable.Range(1, length).Select(n => ($"F{n}", n == length ? "end" : $"{{S:F{n + 1}}}"))]);

    private static string Repeated(string text, int count) => string.Concat(Enumerable.Repeat(text, count));

    /// <summary>Judges a value against an item whose custom fields are all protected, so only the names decide.</summary>
    private static PlantedPlaceholders Planted(string value, string[] held, string? field = null) =>
        KeePassPlaceholders.Planted(value, held.Select(name => new EntryField(name, IsProtected: true, IsReadOnly: false)), field);
}
