using System.Globalization;
using Keypaste.Core;
using Keypaste.Core.Projects;
using Keypaste.Desktop.Session;
using Xunit;

namespace Keypaste.Desktop.Tests.Rendering;

/// <summary>The projects the drawings show, in a vault: shopfront with three environments, billing with two and mobile-api with five. Every value is made up.</summary>
internal static class ProjectTableSample
{
    internal const string Shopfront = "shopfront";
    internal const string Billing = "billing";
    internal const string MobileApi = "mobile-api";

    internal static readonly EntryName Stripe = new(string.Empty, "Stripe");
    internal static readonly EntryName Resend = new(string.Empty, "Resend");

    internal const string SeveralLines = "-----BEGIN MADE-UP KEY-----\nbm90IGEgcmVhbCBrZXk\nanVzdCBhIGRyYXdpbmc\nb2YgdGhyZWUgbGluZXM\n-----END MADE-UP KEY-----";

    private static readonly string[] _three = ["dev", "staging", "prod"];
    private static readonly string[] _five = ["dev", "test", "staging", "prod-eu", "prod-us"];

    internal static void Fill(Vault vault)
    {
        AddLogin(vault, "Stripe", "https://dashboard.stripe.com", "made-up-stripe-password", ("Secret key", "made-up-stripe-secret"), ("Webhook secret", "made-up-stripe-webhook"));
        AddLogin(vault, "Resend", "https://resend.com", "made-up-resend-password", ("API key", "made-up-resend-key"));
        AddLogin(vault, "Shop database", "https://db.acme.dev", "made-up-db-password", ("Address", Database("db.acme.dev")));
        AddLogin(vault, "GitHub", "https://github.com", "made-up-github-password", ("Token", "made-up-github-token"));

        Apply(vault, Shopfront,
        [
            .. Key(_three, "DATABASE_URL", Database("localhost"), Database("staging.acme.dev"), Database("old-db.acme.dev")),
            .. Key(_three, "EMAIL_FROM", "shop@acme.dev", "shop@acme.dev", "shop@acme.dev"),
            .. Key(_three, "JWT_SIGNING_KEY", SeveralLines, SeveralLines.Replace("bm90", "c3Rn", StringComparison.Ordinal), SeveralLines.Replace("bm90", "cHJk", StringComparison.Ordinal)),
            .. Key(_three, "NEXT_PUBLIC_SITE_URL", "http://localhost:3000", "https://staging.acme.dev", "https://shop.acme.dev"),
            .. Key(_three, "NODE_ENV", "development", "production", "production"),
            From("RESEND_API_KEY", "dev", Resend, "API key"),
            From("RESEND_API_KEY", "staging", Resend, "API key"),
            .. Key(["prod"], "RESEND_API_KEY", "made-up-resend-prod"),
            .. Key(_three, "REVIEWS_ENABLED", "true", "true", "false"),
            .. Key(_three, "SENTRY_AUTH_TOKEN", "made-up-sentry-dev", "made-up-sentry-staging", "made-up-sentry-prod"),
            .. Key(_three, "SESSION_SECRET", "made-up-session-older", "made-up-session-shared", "made-up-session-shared"),
            From("STRIPE_SECRET_KEY", "dev", Stripe, "Secret key"),
            .. Key(["staging"], "STRIPE_SECRET_KEY", "made-up-stripe-staging"),
            .. Key(["dev", "prod"], "STRIPE_WEBHOOK_SECRET", "made-up-stripe-webhook-dev", "made-up-stripe-webhook-prod"),
        ]);
        Apply(vault, Shopfront, [.. Key(["dev"], "SESSION_SECRET", "made-up-session-old")]);
        Apply(vault, Shopfront,
        [
            .. Key(["prod"], "DATABASE_URL", Database("db.acme.dev")),
            .. Key(["dev"], "SESSION_SECRET", "made-up-session-dev"),
        ]);
        Apply(vault, Billing,
        [
            .. Key(["dev", "prod"], "DATABASE_URL", Database("localhost"), Database("billing.acme.dev")),
            .. Key(["dev", "prod"], "INVOICE_DAY", "1", "28"),
            From("STRIPE_SECRET_KEY", "dev", Stripe, "Secret key"),
            .. Key(["prod"], "STRIPE_SECRET_KEY", "made-up-stripe-billing"),
        ]);
        Apply(vault, MobileApi,
        [
            .. Key(_five, "API_URL", "http://localhost:8080", "https://test.acme.dev", "https://staging.acme.dev", "https://eu.acme.dev", "https://us.acme.dev"),
            .. Key(_five, "DATABASE_URL", [.. new[] { "localhost", "test", "staging", "eu", "us" }.Select(Database)]),
            .. Key(_five, "LOG_LEVEL", "debug", "debug", "info", "warn", "warn"),
            .. Key(["dev", "staging", "prod-eu", "prod-us"], "PUSH_CERTIFICATE_KEY", SeveralLines, SeveralLines.Replace("bm90", "c3Rn", StringComparison.Ordinal), SeveralLines.Replace("bm90", "cHJk", StringComparison.Ordinal), SeveralLines.Replace("bm90", "cHJk", StringComparison.Ordinal)),
            .. Key(_five, "RATE_LIMIT", "0", "100", "100", "60", "60"),
            .. Key(_five, "SESSION_SECRET", "made-up-a", "made-up-b", "made-up-c", "made-up-d", "made-up-e"),
            .. Key(["dev", "test", "staging", "prod-eu"], "SIGN_IN_WITH_APPLE_PRIVATE_KEY", "made-up-f", "made-up-f", "made-up-g", "made-up-h"),
        ]);
        ShowAsText(vault, Shopfront, "NODE_ENV");
        ShowAsText(vault, Billing, "INVOICE_DAY");
        ShowAsText(vault, MobileApi, "LOG_LEVEL", "RATE_LIMIT");
    }

    /// <summary>The projects, with the folders and the starred item the drawings' sidebar lists.</summary>
    internal static void FillWithFolders(Vault vault)
    {
        Fill(vault);

        foreach (var (folder, items) in new[] { ("CV", 9), ("Host", 8), ("imports", 7), ("KeePassXC-Browser", 1) })
        {
            for (var at = 1; at <= items; at++)
            {
                vault.AddEntry(new VaultEntry { GroupPath = folder, Title = string.Create(CultureInfo.InvariantCulture, $"{folder} {at}") });
            }
        }

        vault.EditItem(Stripe, new ItemEdit { AddedTags = [Favorites.Tag] });
    }

    // keypaste takes a name it doesn't know for a secret, so these are settings because someone said so on their items.
    private static void ShowAsText(Vault vault, string project, params string[] keys)
    {
        using var marks = new ValueMarks();

        foreach (var cell in ProjectTable.Read(vault, project, marks, TimeProvider.System).Keys.Where(key => keys.Contains(key.Name)).SelectMany(key => key.Cells))
        {
            if (cell.Source is { } source)
            {
                vault.EditItem(source.HeldBy, new ItemEdit { Fields = [new FieldEdit(source.Field, source.Field, null, false, FieldType.Text)] });
            }
        }
    }

    /// <summary>A project of this many keys, each with a value in each of five environments.</summary>
    internal static void FillLarge(Vault vault, string project, int keys) => Apply(vault, project,
        [.. Enumerable.Range(0, keys).SelectMany(at => Key(_five, string.Create(CultureInfo.InvariantCulture, $"{(at % 2 == 0 ? "API_SECRET" : "SETTING")}_{at:000}"),
            [.. _five.Select(environment => string.Create(CultureInfo.InvariantCulture, $"made-up-{environment}-{at}"))]))]);

    /// <summary>Lets a folder use a project on this computer, as the first run there does.</summary>
    internal static void Allow(AppVaultSession session, string project, string folder)
    {
        session.Write(vault => ProjectSealKey.Ensure(vault, project).Changed, changed => changed);
        using var read = session.Read();
        Assert.True(session.FoldersOf(read.Vault!)!.TryAllow(folder, ProjectRecords.Find(read.Vault!, project)!.Id, string.Empty, DateTimeOffset.UnixEpoch, out var problem), problem);
    }

    internal static void Apply(Vault vault, string project, IReadOnlyList<ProjectTableChange> changes) => ProjectTableEdit.Apply(vault, project,
        [.. changes.Select(change => change.Login is { } login ? change with { Login = login with { Item = login.Item with { Uuid = vault.EntryUuid(login.Item) } } } : change)]);

    internal static IEnumerable<ProjectTableChange> Key(IReadOnlyList<string> environments, string key, params string[] values) =>
        environments.Zip(values, (environment, value) => new ProjectTableChange(ProjectTableChangeKind.SetValue, key, environment, value));

    internal static ProjectTableChange From(string key, string environment, EntryName login, string field) =>
        new(ProjectTableChangeKind.UseLogin, key, environment, Login: new ProjectLogin(login, field));

    private static string Database(string host) => $"postgresql://shop:made-up@{host}:5432/shop";

    private static void AddLogin(Vault vault, string title, string website, string password, params (string Name, string Value)[] fields)
    {
        vault.AddEntry(new VaultEntry { Title = title, Username = "shop@acme.dev", Password = password, Url = website });
        vault.SetFields(new EntryName(string.Empty, title), [.. fields.Select(field => new FieldWrite(field.Name, field.Value))]);
    }
}
