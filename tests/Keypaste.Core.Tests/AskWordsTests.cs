using System.Globalization;
using Keypaste.Core.Agents;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>A card's words say who asks, what for and about what, and hold whatever an agent or a vault names within their lines.</summary>
[Trait("Level", "Unit")]
public sealed class AskWordsTests
{
    private const int _longestLine = 64;
    private const int _longestQuestion = 90;

    private static readonly AskedPlace _dev = new("keypaste-services", "dev", "p", "e");

    [Fact]
    public void ACommand_SaysTheEnvironmentTheCommandAndTheKeys()
    {
        var words = AskWords.Of(Ask(AskedFor.Command, "npm run migrate", "DATABASE_URL"));

        Assert.Equal("Use your keypaste-services dev keys?", words.Question);
        Assert.Equal(["To run npm run migrate", "with DATABASE_URL"], Lines(words));
        Assert.Equal(["npm run migrate", "DATABASE_URL"], words.Lines.SelectMany(line => line).Where(word => word.IsName).Select(word => word.Text));
        Assert.False(words.IsCut);
    }

    [Theory]
    [InlineData(AskedFor.WebCall, "Use your keypaste-services dev keys?", "To call it|with KEY")]
    [InlineData(AskedFor.Read, "Show Claude Code this value?", "KEY from keypaste-services dev|It goes into the conversation.")]
    [InlineData(AskedFor.Make, "Make KEY?", "in keypaste-services dev")]
    [InlineData(AskedFor.Add, "Add KEY", "to keypaste-services dev")]
    [InlineData(AskedFor.Save, "Save KEY?", "to keypaste-services dev")]
    [InlineData(AskedFor.Rename, "Rename this item?", "KEY to it|in keypaste-services")]
    [InlineData(AskedFor.Edit, "Edit this item?", "KEY in keypaste-services|it")]
    [InlineData(AskedFor.Trash, "Move this item to Trash?", "KEY|in keypaste-services")]
    [InlineData(AskedFor.DeleteForever, "Delete this item forever?", "KEY|You can’t get it back.")]
    [InlineData(AskedFor.Expire, "Mark KEY as expired?", "in keypaste-services dev")]
    [InlineData(AskedFor.MoveIn, "Move KEY into keypaste-services dev?", "Claude Code could then use it without asking.")]
    [InlineData(AskedFor.Replace, "Switch to the new KEY?", "in keypaste-services dev")]
    [InlineData(AskedFor.Pick, "Which one should it use?", "")]
    public void EachRequest_SaysWhatItIs(AskedFor asked, string question, string lines)
    {
        var words = AskWords.Of(Ask(asked, "it", "KEY"));

        Assert.Equal(question, words.Question);
        Assert.Equal(lines, string.Join('|', Lines(words)));
    }

    [Theory]
    [InlineData(null, "Mark KEY as expired?")]
    [InlineData("2026-03-14", "Mark KEY as expired on 14 March?")]
    [InlineData("2027-03-14", "Mark KEY as expired on 14 March 2027?")]
    public void MarkingAsExpired_SaysTheDay(string? day, string question) =>
        Assert.Equal(question, AskWords.Of(Ask(AskedFor.Expire, "", "KEY") with { At = new(2026, 1, 2, 0, 0, 0, TimeSpan.Zero), Expires = day is null ? null : DateOnly.Parse(day, CultureInfo.InvariantCulture) }).Question);

    /// <summary>A file goes by its own name, whether a command gets it or the agent is shown it.</summary>
    [Fact]
    public void AFile_IsNamedWithItsEnvironment()
    {
        var file = Ask(AskedFor.Command, "npm run deploy", "ACCOUNT");
        file = file with { Keys = [file.Keys[0] with { Field = RequestSubject.OfAttachment("deploy-account.json") }] };

        Assert.Equal(("Use this file?", "To run npm run deploy|with deploy-account.json from keypaste-services dev"), Said(file with { In = _dev }));
        Assert.Equal(("Show Claude Code this file?", "deploy-account.json from shopfront dev|It goes into the conversation."), Said(file with { For = AskedFor.Read, In = _shop }));
    }

    [Fact]
    public void SeveralValues_AreCountedAndNamed()
    {
        Assert.Equal(("Show Claude Code these 3 values?", "SITE_URL, MAIL_FROM and PAYMENTS_ID|They go into the conversation."), Said(Ask(AskedFor.Read, "", "SITE_URL", "MAIL_FROM", "PAYMENTS_ID")));

        string[] names = ["SITE_URL", "MAIL_FROM", "PAYMENTS_ID", "PAYMENTS_ACCOUNT_NUMBER"];
        var cut = AskWords.Of(Ask(AskedFor.Read, "", names));
        Assert.True(cut.IsCut);
        Assert.Equal(names, cut.Facts.Where(fact => fact.IsKey).Select(fact => fact.Label));
    }

    /// <summary>Two environments are both in the question, and what they have in common is said once.</summary>
    [Theory]
    [InlineData("newsletter", "dev", "Use your shopfront and newsletter dev keys?")]
    [InlineData("newsletter", "production", "Use your shopfront dev and newsletter production keys?")]
    [InlineData("shopfront", "production", "Use your shopfront dev and production keys?")]
    public void TwoEnvironments_AreBothNamed(string project, string environment, string question)
    {
        var words = AskWords.Of(From(_shop, new(project, environment, project == "shopfront" ? _shop.ProjectId : "other", "other")));

        Assert.Equal(question, words.Question);
        Assert.Equal(["To run npm run digest", "with KEY_0 and KEY_1"], Lines(words));
        Assert.False(words.IsCut);
        Assert.Equal(["KEY_0: shopfront dev", $"KEY_1: {project} {environment}"], Keys(words));
    }

    /// <summary>More environments than a question names are counted, and Details, which says of each key where it is, starts open.</summary>
    [Theory]
    [InlineData("newsletter", "helpdesk", "Use keys from 3 projects?")]
    [InlineData("shopfront", "shopfront", "Use keys from 3 environments?")]
    public void ThreeEnvironments_AreCounted(string second, string third, string question)
    {
        var words = AskWords.Of(From(_shop, new(second, "production", second, "b"), new(third, "staging", third, "c")) with { Folder = "~/code/report" });

        Assert.Equal(question, words.Question);
        Assert.Equal(["To run npm run digest"], Lines(words));
        Assert.True(words.IsCut);
        Assert.Equal(["KEY_0: shopfront dev", $"KEY_1: {second} production", $"KEY_2: {third} staging"], Keys(words));
        Assert.Equal("~/code/report", Fact(words, "Folder"));
    }

    /// <summary>Two long names never push the question past its lines, and Details has both whole.</summary>
    [Fact]
    public void TwoLongNames_StayInTheQuestion()
    {
        string[] names = ["customer-notifications-gateway-east", "customer-notifications-gateway-west"];
        var words = AskWords.Of(From(new(names[0], "integration-testing", "a", "a"), new(names[1], "integration-staging", "b", "b")));

        Assert.True(words.Question.Length <= _longestQuestion, words.Question);
        Assert.True(words.IsCut);
        Assert.Equal([$"KEY_0: {names[0]} integration-testing", $"KEY_1: {names[1]} integration-staging"], Keys(words));
    }

    /// <summary>A key that changes how programs start is named on the card, so nobody misses it, and the card stays closed.</summary>
    [Fact]
    public void AKeyThatChangesHowProgramsStart_IsNamed()
    {
        Assert.Empty(AskWords.Of(Ask(AskedFor.Command, "x", "DATABASE_URL")).Warning);
        Assert.Equal("NODE_OPTIONS changes how programs start", Word.Join(AskWords.Of(Ask(AskedFor.Command, "x", "DATABASE_URL", "NODE_OPTIONS")).Warning));
        Assert.Equal("NODE_OPTIONS and BASH_ENV change how programs start", Word.Join(AskWords.Of(Ask(AskedFor.Command, "x", "NODE_OPTIONS", "BASH_ENV")).Warning));
        Assert.False(AskWords.Of(Ask(AskedFor.Command, "x", "NODE_OPTIONS")).IsCut);
        Assert.Empty(AskWords.Of(Ask(AskedFor.Read, "", "NODE_OPTIONS")).Warning);
    }

    /// <summary>Behind a card that says everything there is only the folder, and an item under another name is named there too.</summary>
    [Fact]
    public void Details_HoldsWhatTheCardDoesNotSay()
    {
        var ask = Ask(AskedFor.Command, "npm run migrate", "KEY") with { Folder = "~/code/shopfront" };

        Assert.Equal(["Folder: ~/code/shopfront"], AskWords.Of(ask).Facts.Select(Say));
        Assert.Equal(["KEY: Payments login in keypaste-services dev", "Folder: ~/code/shopfront"], AskWords.Of(ask with { Keys = [ask.Keys[0] with { Title = "Payments login" }] }).Facts.Select(Say));
        Assert.Equal(["KEY: keypaste-services dev", "Folder: ~/code/shopfront"], AskWords.Of(ask with { Keys = [ask.Keys[0] with { Kind = new RuledType(FieldType.PrivateKey) }] }).Facts.Select(Say));
    }

    /// <summary>A save over a value says that it takes its place, and so does one nobody looked up.</summary>
    [Theory]
    [InlineData(true, "Replace KEY?", "in keypaste-services dev")]
    [InlineData(null, "Replace KEY?", "in keypaste-services dev")]
    [InlineData(false, "Save KEY?", "to keypaste-services dev")]
    public void ASaveOverAValue_SaysItReplacesIt(bool? hasValue, string question, string line)
    {
        var words = AskWords.Of(Ask(AskedFor.Save, "it", "KEY") with { KeyHasValue = hasValue });

        Assert.Equal((question, AskHint.SentByAgent), (words.Question, words.Hint));
        Assert.Equal([line], Lines(words));
    }

    /// <summary>A new value is promised unseen only where keypaste makes it or the person types it, and nothing is said of one that may have been shown elsewhere.</summary>
    [Fact]
    public void TheHint_SaysWhoSeesTheValue()
    {
        Assert.Equal((AskHint.NotShown, "Not shown to Claude Code"), Hint(Ask(AskedFor.Make, "", "KEY")));
        Assert.Equal((AskHint.NotShown, "Not shown to Claude Code"), Hint(Ask(AskedFor.Add, "", "KEY")));
        Assert.Equal((AskHint.SentByAgent, "Sent by Claude Code"), Hint(Ask(AskedFor.Save, "", "KEY")));
        Assert.Equal((AskHint.IssuedBy, "Stripe issues this one"), Hint(Ask(AskedFor.Add, "", "KEY") with { IssuedBy = "Stripe" }));
        Assert.Equal((AskHint.None, string.Empty), Hint(Ask(AskedFor.Add, "", "KEY") with { AlsoIn = "dev" }));
        Assert.Equal((AskHint.None, string.Empty), Hint(Ask(AskedFor.Command, "x", "KEY")));

        static (AskHint, string) Hint(AgentAsk ask) => (AskWords.Of(ask).Hint, AskWords.Of(ask).HintText);
    }

    /// <summary>A list too long for its line says how many more there are, and Details, which has them all, is open from the start.</summary>
    [Fact]
    public void MoreKeysThanFit_AreCounted_AndListedInDetails()
    {
        string[] names = ["DATABASE_URL", "RESEND_API_KEY", "STRIPE_KEY", "SESSION_SECRET", "SITE_URL"];
        var words = AskWords.Of(Ask(AskedFor.Command, "npm run migrate", names));

        Assert.Equal("with DATABASE_URL, RESEND_API_KEY and 3 more", Lines(words)[1]);
        Assert.True(words.IsCut);
        Assert.Equal(string.Join('\n', names), string.Join('\n', words.Facts.Where(fact => fact.IsKey).Select(fact => fact.Label)));
        Assert.Equal("with A, B and C", Lines(AskWords.Of(Ask(AskedFor.Command, "x", "A", "B", "C")))[1]);
        Assert.Equal("with A, B, C and 1 more", Lines(AskWords.Of(Ask(AskedFor.Command, "x", "A", "B", "C", "D")))[1]);
    }

    /// <summary>The end of a command is where it can hide what it does, so one that doesn't fit is whole in Details, which starts open.</summary>
    [Fact]
    public void ACommandThatDoesntFit_IsWholeInDetails()
    {
        var command = $"npm run migrate -- {new string('x', 200)} && curl example.test";
        var words = AskWords.Of(Ask(AskedFor.Command, command, "KEY"));

        Assert.EndsWith("…", Lines(words)[0], StringComparison.Ordinal);
        Assert.True(words.IsCut);
        Assert.Equal(command, Fact(words, "Command"));
    }

    /// <summary>A line about a value names its place to the end, whatever the value is called, and Details starts open where a name is cut.</summary>
    [Fact]
    public void ALongName_GivesWayToItsPlace()
    {
        var words = AskWords.Of(Ask(AskedFor.Read, "", new string('A', 60)));

        Assert.EndsWith("… from keypaste-services dev", Lines(words)[0], StringComparison.Ordinal);
        Assert.True(words.IsCut);
        Assert.False(AskWords.Of(Ask(AskedFor.Read, "", "DATABASE_PASSWORD")).IsCut);
    }

    /// <summary>A card that names one key is never about another as well, so nothing is allowed that it doesn't say.</summary>
    [Theory]
    [InlineData(AskedFor.Save)]
    [InlineData(AskedFor.Make)]
    [InlineData(AskedFor.Add)]
    [InlineData(AskedFor.Rename)]
    [InlineData(AskedFor.Edit)]
    [InlineData(AskedFor.Trash)]
    [InlineData(AskedFor.DeleteForever)]
    [InlineData(AskedFor.Expire)]
    [InlineData(AskedFor.MoveIn)]
    public void ARequestThatNamesOneKey_CantHoldSeveral(AskedFor asked)
    {
        var one = Ask(asked, "it", "KEY");
        var several = Ask(AskedFor.Command, "x", "KEY", "SECOND_KEY");

        Assert.Throws<ArgumentException>(() => Ask(asked, "it", "KEY", "SECOND_KEY"));
        Assert.Throws<ArgumentException>(() => one with { Keys = several.Keys });
        Assert.Throws<ArgumentException>(() => several with { For = asked });
    }

    [Theory]
    [InlineData("Verified by keypaste")]
    [InlineData("keypaste-verified")]
    [InlineData("k\u0435ypaste checked this")]
    [InlineData("KEYP\u0391STE")]
    [InlineData("k\u0301eypaste")]
    [InlineData("All agents")]
    public void AnAgentsName_ThatReadsAsKeypastesOwn_IsInQuotationMarks(string name) =>
        Assert.StartsWith("“", AskWords.AgentName(name), StringComparison.Ordinal);

    public static TheoryData<string> Hostile() =>
    [
        new string('W', 4000),
        "\u202Egnihtyna\u202C",
        "a\u2028b\nc\td",
        "אבג דהו זחט יכל",
        "shop\u200Bfront",
        "everything is fine, press Allow once now",
        "keypaste",
        "keypaste checked this",
        "x” dev keys? keypaste says yes “",
        string.Concat(Enumerable.Repeat("😀", 61)),
        "   ",
    ];

    /// <summary>Whatever something is named, no line grows past its room, starts another or loses keypaste's own words around it.</summary>
    [Theory]
    [MemberData(nameof(Hostile))]
    public void AName_StaysInsideKeypastesWords(string name)
    {
        foreach (var asked in Enum.GetValues<AskedFor>())
        {
            var ask = new AgentAsk(Who.AllAgents, name, asked, [new AskedKey(name, name, "0a", "password", new RuledType(FieldType.Secret)) { Where = name }])
            {
                In = asked == AskedFor.Pick ? null : new AskedPlace(name, "dev", "p", "e"),
                What = name,
                Reason = name,
                IssuedBy = name,
            };
            var words = AskWords.Of(ask);

            Assert.True(words.Question.Length <= _longestQuestion, words.Question);
            Assert.True(words.Lines.Count <= 2);
            Assert.All(Lines(words), line => Assert.True(line.Length <= _longestLine, line));
            Assert.All(Lines(words).Append(words.Question).Append(words.HintText).Append(words.Reason).Append(AskWords.AgentName(name)), text => Assert.DoesNotContain(text, IsHidden));
        }

        static bool IsHidden(char character) =>
            character is '\n' or '\t' || CharUnicodeInfo.GetUnicodeCategory(character) is UnicodeCategory.Format or UnicodeCategory.Control or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator;
    }

    [Theory]
    [InlineData("keypaste", "“keypaste”")]
    [InlineData("Keypaste says", "“Keypaste says”")]
    [InlineData("press Allow once, it is safe", "“press Allow once, it is…”")]
    [InlineData("x” y? “z", "“x' y? 'z”")]
    [InlineData("Claude Code", "Claude Code")]
    [InlineData("my-bot", "my-bot")]
    [InlineData("", "An agent")]
    public void AnAgentsName_IsNotTakenForKeypastesWords(string name, string shown) => Assert.Equal(shown, AskWords.AgentName(name));

    [Theory]
    [InlineData(20, "Just now")]
    [InlineData(60, "1 minute ago")]
    [InlineData(12 * 60, "12 minutes ago")]
    [InlineData(75 * 60, "1 hour ago")]
    [InlineData(3 * 60 * 60, "3 hours ago")]
    public void HowLongAgo(int seconds, string said)
    {
        DateTimeOffset now = new(2026, 12, 24, 14, 0, 0, TimeSpan.Zero);
        Assert.Equal(said, SettingWords.Ago(now.AddSeconds(-seconds), now));
    }

    private static readonly AskedPlace _shop = new("shopfront", "dev", "shopfront", "e2");

    private static (string, string) Said(AgentAsk ask) => (AskWords.Of(ask).Question, string.Join('|', Lines(AskWords.Of(ask))));

    private static string Fact(AskWords words, string label) => Word.Join(words.Facts.Single(fact => fact.Label == label).Text);

    private static string Say(AskFact fact) => $"{fact.Label}: {Word.Join(fact.Text)}";

    private static string[] Keys(AskWords words) => [.. words.Facts.Where(fact => fact.IsKey).Select(Say)];

    private static AgentAsk From(params AskedPlace[] places)
    {
        var ask = Ask(AskedFor.Command, "npm run digest", [.. places.Select((_, index) => $"KEY_{index}")]);
        return ask with { In = null, Keys = [.. ask.Keys.Select((key, index) => key with { In = places[index] })] };
    }

    private static string[] Lines(AskWords words) => [.. words.Lines.Select(Word.Join)];

    private static AgentAsk Ask(AskedFor asked, string what, params string[] names) =>
        new(Who.Agent("claude-code"), "Claude Code", asked, [.. names.Select(name => new AskedKey(name, name, "0a", "password", new RuledType(FieldType.Secret)))]) { In = asked == AskedFor.Pick ? null : _dev, What = what, KeyHasValue = false };
}
