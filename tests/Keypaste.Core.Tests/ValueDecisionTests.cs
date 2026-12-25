using Keypaste.Core.Agents;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// What a value counts as once the whole decision is on: every secret here, all made up, stays hidden under every kind of name but for a web
/// address, which the owner chose to show; a setting shows only when the whole value fits.
/// </summary>
[Trait("Level", "Unit")]
public sealed class ValueDecisionTests
{
    // Cut in two, so no scanner takes a made-up token in this file for a leaked one.
    private static readonly string[] _secrets =
    [
        "gh" + "p_1a2B3c4D5e6F7g8H9i0J1k2L3m4N5o6P7q8R",
        "github" + "_pat_11ABCDEFG0aBcDeFgHiJkL_mNoPqRsTuVwXyZ0123456789",
        "gl" + "pat-aB3dE6gH9jK2mN5pQ8sT",
        "sk" + "_live_51H8aBcDeFgHiJkLmNoPqRsT",
        "rk" + "_live_51H8aBcDeFgHiJkLmNoPqRsT",
        "wh" + "sec_9aBcDeFgHiJkLmNoPqRsTuVwXyZ01234",
        "sk" + "-proj-aBcDeFgHiJkLmNoPqRsTuVwXyZ0123456789",
        "sk" + "-ant-api03-aBcDeFgHiJkLmNoPqRsTuVwXyZ",
        "AK" + "IA2B3C4D5E6F7G8H9I",
        "wJalr7XUtnFEMI/K7MDENG+bPxRfiCYzEXAMPLEKEY",
        "AI" + "zaSyA1b2C3d4E5f6G7h8I9j0K1l2M3n4O5p6Q",
        "xo" + "xb-1234567890-1234567890123-aBcDeFgHiJkLmNoPqRsTuVwX",
        "SG" + ".aBcDeFgHiJkLmNoPqRsTuV.wXyZ0123456789aBcDeFgHiJkLmNoPqRsTuVwXyZ01234",
        "np" + "m_aBcDeFgHiJkLmNoPqRsTuVwXyZ0123456789",
        "py" + "pi-AgEIcHlwaS5vcmcCJGFiY2RlZg",
        "dop" + "_v1_0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef",
        "hv" + "s.CAESIJ1a2B3c4D5e6F7g8H9i0J",
        "key" + "-0123456789abcdef0123456789abcdef",
        "0123456789abcdef0123456789abcdef",
        "0123456789abcdef0123456789abcdef" + "-us21",
        "eyJhbGciOiJIUzI1NiIsInR5cCI6IkpXVCJ9.eyJzdWIiOiIxIn0.c2lnbmF0dXJl",
        "123456789:AAF1a2B3c4D5e6F7g8H9i0J1k2L3m4N5o6P",
        "MADEUPmadeup0123456789Ab" + ".MaDeUp." + "aBcDeFgHiJkLmNoPqRsTuVwXyZ0",
        "550e8400-e29b-41d4-a716-446655440000",
        "JBSWY3DPEHPK3PXP",
        "otpauth://totp/Example:sam?secret=JBSWY3DPEHPK3PXP&issuer=Example",
        "-----BEGIN PRIVATE KEY-----\nMIIEvQ\n-----END PRIVATE KEY-----",
        "postgres://shop:hunter2@db.example/shop",
        "mongodb+srv://shop:hunter2@cluster.example/shop",
        "redis://:hunter2@cache.example:6379/0",
        "Server=db;User Id=app;Password=hunter2;",
        "shop:hunter2@db.example.com",
        "https://sam:hunter2@example.com/",
        "https://sam@example.com/",
        "https://1a2b3c4d5e6f@o1.ingest.example/1",
        "HTTPS://sam:hunter2@example.com/",
        "https://web.example/open?to=https://sam:hunter2@example.com/",
        "https://web.example/open?to=https%3A%2F%2Fsam%3Ahunter2%40example.com",
        "https://web.example/open?to=https%253A%252F%252Fsam%253Ahunter2%2540example.com",
        "https://example.com/login?user=sam&password=hunter2",
        "https://example.com/#pwd=hunter2",
        "https://example.com/login?user_password=hunter2",
        "https://example.com/login?dbPassword=hunter2",
        "https://example.com/login?pw=hunter2",
        "https://example.com/login?user[password]=hunter2",
        "https://example.com/login?user%5Bpw%5D=hunter2",
        "https://sam:2024/hunter@example.com/",
        "https:\\\\sam:hunter2@example.com",
        "https:/sam:hunter2@example.com",
        "0123456789abcdef0123456789abcdef@o1.ingest.example",
        "hunter2",
        "correct horse battery staple",
        "Tr0ub4dor&3",
        "x7Kq9!mZ2#pL",
        "ZGVidWc=",
        "aW5mbw==",
        "48151623",
        "482913",
        "2024-01-31-9f8e7d",
        "20240131",
        "2024-01-31T09f8e7d",
        "31/01/2024",
        "2024-02-31",
        "２０２４-01-31",
        "true ",
        " true",
        "true\n",
        "TRUE",
        "truе",
        "ｔｒｕｅ",
        "true\u200b",
        "sam@example.com\n",
        " sam@example.com",
        "sam@exаmple.com",
        "sam@example.com,hunter2",
        "2024-01-31\n",
        "2024-01-31 ",
        "https://example.com/ hunter2",
        " https://example.com/",
        "https://example.com/\n",
        "https://exаmple.com/",
        "https://example.com/\u200b",
        "https://{S:API_TOKEN}.example.com/",
        "production hunter2",
        "production\n",
        "prоduction",
        "3000\n",
        " 3000",
        "03000",
        "65536",
        "3000;hunter2",
        "٣٠٠٠",
        "UTC hunter2",
        "Europe/9f8e7d6c5b",
        "us-east-1a2b3c",
        "us-east-1\n",
        "debug,hunter2",
    ];

    private static readonly string[] _names =
    [
        "PORT", "NODE_ENV", "LOG_LEVEL", "APP_ENV", "RAILS_ENV", "RACK_ENV", "TZ", "AWS_REGION", "AWS_DEFAULT_REGION",
        "BASE_URL", "WEBHOOK_URL", "SUPPORT_EMAIL", "DEBUG", "STARTS_ON", "RATE_LIMIT", "SMTP_PORT", "Region", "Notes to self", "API_TOKEN", "STRIPE_SECRET_KEY",
    ];

    public static TheoryData<string, string, FieldType> Settings => new()
    {
        { "BASE_URL", "https://example.com", FieldType.Url },
        { "BASE_URL", "http://localhost:3000/", FieldType.Url },
        { "BASE_URL", "HTTPS://EXAMPLE.COM/", FieldType.Url },
        { "PROFILE", "https://medium.example/@sam/post", FieldType.Url },
        { "CALLBACK_URL", "https://example.com/oauth/callback?state=abc&next=%2Fhome#top", FieldType.Url },
        { "Report", "https://bucket.example/report.pdf?X-Amz-Signature=0123456789abcdef0123456789abcdef", FieldType.Url },
        { "SLACK_WEBHOOK_URL", "https://hooks.example/services/T0EXAMPLE/B0EXAMPLE/test_1234_EFGH_5678_ijkl_example", FieldType.Url },
        { "SUPPORT_EMAIL", "help@example.com", FieldType.Email },
        { "SUPPORT_EMAIL", "first.last+tag@mail.example.co.uk", FieldType.Email },
        { "DEBUG", "true", FieldType.Checkbox },
        { "DEBUG", "false", FieldType.Checkbox },
        { "STARTS_ON", "2027-01-31", FieldType.Date },
        { "NODE_ENV", "production", FieldType.Text },
        { "NODE_ENV", "development", FieldType.Text },
        { "NODE_ENV", "test", FieldType.Text },
        { "APP_ENV", "staging", FieldType.Text },
        { "RAILS_ENV", "production", FieldType.Text },
        { "RACK_ENV", "development", FieldType.Text },
        { "PORT", "3000", FieldType.Text },
        { "PORT", "65535", FieldType.Text },
        { "LOG_LEVEL", "debug", FieldType.Text },
        { "LOG_LEVEL", "WARN", FieldType.Text },
        { "TZ", "UTC", FieldType.Text },
        { "TZ", "America/Argentina/Buenos_Aires", FieldType.Text },
        { "TZ", "Etc/GMT+5", FieldType.Text },
        { "AWS_REGION", "us-east-1", FieldType.Text },
        { "AWS_DEFAULT_REGION", "ap-southeast-2", FieldType.Text },
        { "AWS_REGION", "us-gov-west-1", FieldType.Text },
    };

    /// <summary>Ordinary settings that stay hidden: the price of showing nothing in doubt.</summary>
    private static readonly (string Name, string Value)[] _ordinaryHidden =
    [
        ("SMTP_PORT", "587"),
        ("RATE_LIMIT", "100"),
        ("DB_NAME", "shop"),
        ("DB_HOST", "db.internal"),
        ("REDIS_URL", "redis://cache.internal:6379/0"),
        ("NEXT_PUBLIC_APP_NAME", "Shop"),
        ("LOG_FORMAT", "json"),
        ("LOG_LEVEL", "app=debug,db=info"),
        ("NODE_ENV", "blue"),
        ("LOCALE", "en_US"),
        ("CURRENCY", "USD"),
        ("TIMEOUT_MS", "5000"),
        ("ENABLE_CACHE", "yes"),
        ("ENABLE_CACHE", "1"),
        ("AUTH_ENABLED", "true"),
        ("TOKEN_EXPIRES_ON", "2027-01-31"),
        ("PASSWORD_RESET_EMAIL", "help@example.com"),
        ("API_KEY_URL", "https://example.com/keys"),
        ("AWS_REGION", "eu-moon-1"),
        ("port", "3000"),
        ("Region", "eu-west-1"),
    ];

    [Fact]
    public void No_secret_is_shown_under_any_name()
    {
        List<string> shown = [];

        foreach (var name in _names)
        {
            foreach (var secret in _secrets)
            {
                if (IsShown(FieldTypeGuesser.Guess(name, secret, isProtected: false, showsKnownValues: true)))
                {
                    shown.Add($"{name}={secret}");
                }
            }
        }

        // 48151623 and 482913 are no port, and nothing else here is what one of the nine names takes.
        Assert.Empty(shown);
        Assert.Equal((20, 97), (_names.Length, _secrets.Length));
    }

    [Theory]
    [MemberData(nameof(Settings))]
    public void A_setting_whose_whole_value_fits_is_shown_as_its_type(string name, string value, FieldType type) =>
        Assert.Equal(type, FieldTypeGuesser.Guess(name, value, isProtected: false, showsKnownValues: true));

    [Fact]
    public void Everything_else_stays_hidden_however_ordinary()
    {
        Assert.All(_ordinaryHidden, setting => Assert.False(IsShown(FieldTypeGuesser.Guess(setting.Name, setting.Value, isProtected: false, showsKnownValues: true)), setting.Name));
        Assert.Equal((28, 21), (Settings.Count, _ordinaryHidden.Length));
    }

    /// <summary>The names that show by themselves are the ones the owner recorded, no more.</summary>
    [Fact]
    public void Nine_names_show_by_themselves_and_only_with_their_own_values()
    {
        Assert.Equal(
            ["APP_ENV", "AWS_DEFAULT_REGION", "AWS_REGION", "LOG_LEVEL", "NODE_ENV", "PORT", "RACK_ENV", "RAILS_ENV", "TZ"],
            KnownSettings.Names.Order(StringComparer.Ordinal));
        Assert.All(KnownSettings.Names, name => Assert.False(IsShown(FieldTypeGuesser.Guess(name, "hunter", isProtected: false, showsKnownValues: true))));
    }

    /// <summary>A name that says secret hides everything that would show, spelled plainly or to be overlooked.</summary>
    [Theory]
    [InlineData("CLIENT_SECRET")]
    [InlineData("Api Key")]
    [InlineData("ACCESS_TOKEN")]
    [InlineData("db_password")]
    [InlineData("WEBHOOK_SECRET_URL")]
    [InlineData("pass\u200bword")]
    [InlineData("tоken")]
    [InlineData("ＫＥＹ")]
    [InlineData(" ")]
    public void A_name_that_says_secret_hides_all(string name)
    {
        Assert.All(["help@example.com", "2027-01-31", "true", "https://example.com/?q=1", "https://hooks.example/services/T0EXAMPLE/B0EXAMPLE/one"], value => Assert.Equal(FieldType.Secret, FieldTypeGuesser.Guess(name, value, isProtected: false, showsKnownValues: true)));
    }

    [Fact]
    public void A_very_long_value_is_never_shown()
    {
        var tail = new string('a', 9000);

        Assert.All(
            ["https://example.com/" + tail, tail + "@example.com", tail, "2027-01-31" + tail],
            value => Assert.False(IsShown(FieldTypeGuesser.Guess("BASE_URL", value, isProtected: false, showsKnownValues: true))));
    }

    [Fact]
    public void A_protected_value_and_lines_stay_hidden()
    {
        Assert.All(Settings, setting => Assert.False(IsShown(FieldTypeGuesser.Guess(setting.Data.Item1, setting.Data.Item2, isProtected: true, showsKnownValues: true))));
        Assert.Equal(FieldType.Note, FieldTypeGuesser.Guess("Remarks", "line one\nline two", isProtected: false, showsKnownValues: true));
        Assert.True(FieldTypes.StartsHidden(new EntryField("Remarks", false, false) { Type = FieldType.Note, IsTypeGuessed = true }, ItemKind.Login));
    }

    /// <summary>A token under a name a template keeps for a plain value stays hidden too.</summary>
    [Theory]
    [InlineData("Host")]
    [InlineData("Port")]
    [InlineData("Database")]
    [InlineData("Email")]
    public void A_generated_value_under_a_template_name_is_hidden(string name) =>
        Assert.Equal(FieldType.Secret, FieldTypeGuesser.Guess(name, "0123456789abcdef0123456789abcdef", isProtected: false));

    /// <summary>An address still being typed under a name kept for plain values doesn't hide its field; a password in it does.</summary>
    [Theory]
    [InlineData("https:", FieldType.Text)]
    [InlineData("https://", FieldType.Text)]
    [InlineData("https://eu.example.com and https://us.example.com", FieldType.Text)]
    [InlineData("https://eu.example.com", FieldType.Url)]
    [InlineData("https://sam:hunter2@example.com and more", FieldType.Secret)]
    [InlineData("https:\\\\sam:hunter2@example.com", FieldType.Secret)]
    public void An_unfinished_address_is_decided_as_any_other_value(string value, FieldType type)
    {
        Assert.Equal(type, FieldTypeGuesser.Guess("Host", value, isProtected: false));
        Assert.Equal(type is FieldType.Text ? FieldType.Secret : type, FieldTypeGuesser.Guess("BASE", value, isProtected: false));
    }

    /// <summary>While the switch is off, nothing is shown that the whole decision would hide, and what only the whole decision shows stays hidden.</summary>
    [Fact]
    public void With_the_switch_off_only_what_was_shown_before_is_shown()
    {
        foreach (var (name, value) in Settings.Select(setting => (setting.Data.Item1, setting.Data.Item2)).Concat(_ordinaryHidden).Concat(_names.SelectMany(name => _secrets.Select(secret => (name, secret)))))
        {
            var off = FieldTypeGuesser.Guess(name, value, isProtected: false, showsKnownValues: false);
            Assert.True(!IsShown(off) || off == FieldTypeGuesser.Guess(name, value, isProtected: false, showsKnownValues: true), name);
        }

        Assert.Equal(FieldType.Secret, FieldTypeGuesser.Guess("PORT", "3000", isProtected: false, showsKnownValues: false));
        Assert.Equal(FieldType.Secret, FieldTypeGuesser.Guess("Report", "https://example.com/?q=1", isProtected: false, showsKnownValues: false));
        Assert.Equal(FieldType.Secret, FieldTypeGuesser.Guess("PROFILE", "https://medium.example/@sam/post", isProtected: false, showsKnownValues: false));
    }

    /// <summary>The switch turns on only with agent defaults that ask for every type it shows, so the two cannot be released apart.</summary>
    [Fact]
    public void The_switch_is_on_only_once_agents_ask_for_what_it_shows()
    {
        var givenUnasked = FieldTypes.All
            .Where(type => type.Group == FieldMenuGroup.CanBeShown)
            .Any(type => AgentRules.Defaults.Decide("claude-code", null, "FIELD", type.Type, []).Rule == AccessRule.Allow);

        Assert.False(
            FieldTypeGuesser.ShowsKnownValues && givenUnasked,
            "agents still get plain types without asking, so FieldTypeGuesser.ShowsKnownValues stays off until their defaults ask");
    }

    private static bool IsShown(FieldType type) => FieldTypes.Of(type).Group == FieldMenuGroup.CanBeShown;
}
