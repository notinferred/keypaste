using Keypaste.Core;
using Keypaste.Core.Agents;
using Keypaste.Core.Clients;
using Keypaste.Core.Tests;
using Keypaste.Desktop.ViewModels.Cards;

namespace Keypaste.Desktop.Tests.Views.Cards;

/// <summary>The requests the drawings show, asked of a made-up vault that the real engine reads.</summary>
internal sealed class AgentCardSample : IDisposable
{
    internal const string Project = "keypaste-services";

    internal static readonly TimeSpan Time = TimeSpan.FromSeconds(45);

    private readonly List<AgentCardViewModel> _cards = [];
    private AskedKey? _long;

    internal AgentCardSample()
    {
        Database = Access.Key(Project, "dev", "DATABASE_URL");
        ProductionDatabase = Access.Key(Project, "production", "DATABASE_URL");
        ProductionResend = Access.Key(Project, "production", "RESEND_API_KEY");
        Resend = Access.Key(Project, "dev", "RESEND_API_KEY");
        Site = Access.Key(Project, "dev", "SITE_URL");
        Old = Access.Key(Project, "dev", "resend old");
        Signing = Access.Login("Work", "release signing key") with { Name = "SIGNING_KEY", Kind = new RuledType(FieldType.PrivateKey) };
        Cloudflare = Access.Login("Work", "Cloudflare DNS token");
        CloudflareLogin = Access.Login("Personal", "Cloudflare login");
        GitHub = Access.Login("Personal", "GitHub login");
        Access.Key("shopfront", "dev", "PORT");
        Access.Key("shopfront", "staging", "PORT");
        Access.Key("shopfront", "production", "PORT");
        Password = Access.Key("shopfront", "dev", "DATABASE_PASSWORD");
    }

    internal const string LongProject = "customer-notifications-gateway";
    internal const string LongEnvironment = "integration-testing-europe-west";

    internal AccessVault Access { get; } = new();

    internal ManualClock Clock { get; } = new(new DateTimeOffset(2026, 12, 24, 14, 20, 0, TimeSpan.Zero)) { Zone = TimeZoneInfo.Utc };

    internal AskedKey Database { get; }

    internal AskedKey ProductionDatabase { get; }

    internal AskedKey ProductionResend { get; }

    internal AskedKey Resend { get; }

    internal AskedKey Site { get; }

    internal AskedKey Old { get; }

    internal AskedKey Signing { get; }

    internal AskedKey Cloudflare { get; }

    internal AskedKey CloudflareLogin { get; }

    internal AskedKey GitHub { get; }

    internal AskedKey Password { get; }

    internal AskedPlace Dev => Access.Place(Project, "dev");

    internal AskedPlace Production => Access.Place(Project, "production");

    internal AskedPlace Shop => Access.Place("shopfront", "dev");

    internal AskedPlace ShopProduction => Access.Place("shopfront", "production");

    internal static AskedKey Unsaved(string name) => new(name, name, null, RequestSubject.OfField(name), new RuledType(FieldType.Secret));

    internal AgentAsk Ask(AskedFor what, string reason, AskedPlace? place, string text, params AskedKey[] keys) =>
        new(Who.Agent("Claude Code"), "Claude Code", what, keys) { Tool = McpClient.ClaudeCodeId, In = place, What = text, Reason = reason, At = Clock.GetLocalNow() };

    internal AgentAsk Migrate() => Ask(AskedFor.Command, "Apply the new migration to the local database.", Dev, "npm run migrate", Database);

    internal AgentAsk Deploy() => Ask(AskedFor.Command, "Release the newsletter fix.", Production, "npm run deploy", ProductionDatabase, ProductionResend);

    internal AgentAsk ReadSite() => Ask(AskedFor.Read, "I need the address to write the test.", Dev, string.Empty, Site);

    internal AgentAsk Sign() => Ask(AskedFor.Command, "Sign the build before publishing it.", null, "npm run sign", Signing);

    internal AgentAsk Rename() => Ask(AskedFor.Rename, "So both environments use the same name.", Dev, "Resend", Old);

    internal AgentAsk Trash() => Ask(AskedFor.Trash, "Nothing uses it any more.", Dev, string.Empty, Old);

    internal AgentAsk Send() => Ask(AskedFor.WebCall, "Send one test email.", Dev, "POST api.resend.com/emails", Resend);

    internal AgentAsk AddWebhook() => Ask(AskedFor.Add, "Needed to verify webhooks from Resend.", Dev, string.Empty, Unsaved("RESEND_WEBHOOK_SECRET"));

    internal AgentAsk Pick() => Ask(AskedFor.Pick, "A Cloudflare token that can edit DNS.", null, string.Empty, Cloudflare, CloudflareLogin);

    internal AgentAsk Save() => Ask(AskedFor.Save, "I created it for the newsletter.", Dev, string.Empty, Unsaved("RESEND_API_KEY")) with { KeyHasValue = false };

    internal AgentAsk SaveOver() => Ask(AskedFor.Save, "The old one was revoked.", Dev, string.Empty, Resend) with { KeyHasValue = true };

    /// <summary>A command in a project and an environment whose names are each as long as a line shows.</summary>
    internal AgentAsk LongNames()
    {
        if (_long is null)
        {
            _long = Access.Key(LongProject, LongEnvironment, "DATABASE_URL");
            Access.Key(LongProject, "production", "DATABASE_URL");
        }

        return Migrate() with { Keys = [_long], In = Access.Place(LongProject, LongEnvironment) };
    }

    internal AgentAsk MoveIn() => Ask(AskedFor.MoveIn, "The deploy script needs it.", Dev, string.Empty, GitHub);

    internal AgentAsk Seed() => Ask(AskedFor.Command, "Fill the local database.", Dev, "npm run seed", Database) with { At = Clock.GetLocalNow().AddMinutes(-12) };

    /// <summary>A command with a key that expires, or expired, some days from now.</summary>
    internal AgentAsk SeedExpiring(int days) => Ask(AskedFor.Command, "Fill the local database.", Dev, "npm run seed", Database with { Expires = Clock.GetLocalNow().AddDays(days) });

    internal AgentAsk Make() => Ask(AskedFor.Make, "Sign the login sessions.", Shop, string.Empty, Unsaved("SESSION_SECRET"));

    internal AgentAsk AddStripe() => Ask(AskedFor.Add, "Take test payments.", Shop, string.Empty, Unsaved("STRIPE_KEY")) with { IssuedBy = "Stripe" };

    internal AgentAsk AddCron() => Ask(AskedFor.Add, "Needed to run the nightly job.", Shop, string.Empty, Unsaved("CRON_SECRET"));

    internal AgentAsk AddCronAlsoInDev() => AddCron() with { In = Access.Place("shopfront", "staging"), AlsoIn = "dev" };

    internal AgentAsk Switch() => Ask(
        AskedFor.Replace,
        "The database accepts the new one.",
        Shop,
        string.Empty,
        Password with { LastUsed = Clock.GetLocalNow().AddMinutes(-3) },
        Password with { LastUsed = Clock.GetLocalNow().AddMinutes(-1) });

    /// <summary>A card for a setting the agent suggests, with its time started.</summary>
    internal AgentCardViewModel Suggest(string reason, AccessRule answer, YesSize size, AskedPlace? place) =>
        Started(new(AgentSuggestion.Of(Ask(AskedFor.Setting, reason, place, string.Empty), answer, size), Access, Clock));

    /// <summary>A card for a request, with its time started.</summary>
    internal AgentCardViewModel Card(AgentAsk ask, Func<string?>? other = null) => Started(new(ask, Access, Clock, otherValue: other));

    /// <summary>A card opened again from the waiting list.</summary>
    internal AgentCardViewModel CardAgain(AgentAsk ask, string askedAgo, string afterwards)
    {
        AgentCardViewModel card = new(ask, Access, Clock);
        card.NobodyWaits(askedAgo, afterwards);
        return Started(card);
    }

    private AgentCardViewModel Started(AgentCardViewModel card)
    {
        _cards.Add(card);
        card.Tick(Time);
        return card;
    }

    public void Dispose()
    {
        foreach (var card in _cards)
        {
            card.Dispose();
        }

        Access.Dispose();
    }
}
