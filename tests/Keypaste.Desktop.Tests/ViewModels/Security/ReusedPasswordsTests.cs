using Keypaste.Core;
using Keypaste.Core.Recommendations;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.ViewModels.Security;
using Keypaste.Desktop.ViewModels.Shell;
using Xunit;

namespace Keypaste.Desktop.Tests.ViewModels.Security;

/// <summary>Security lists each password several items share as one finding, by the items that hold it.</summary>
[Trait("Level", "Integration")]
public sealed class ReusedPasswordsTests : IDisposable
{
    private readonly TempVault _fixture = new();
    private readonly ManualClock _clock = new(AppClock.Start);
    private readonly AppVaultSession _session;

    public ReusedPasswordsTests() => _session = new AppVaultSession(CheapKeyDerivation.Policy, _clock);

    public void Dispose()
    {
        _session.Dispose();
        _fixture.Dispose();
    }

    [Fact]
    public async Task A_mixed_vault_lists_the_same_findings_in_the_same_order_and_words()
    {
        Seed(vault =>
        {
            // Two passwords on items of the same names stay two findings.
            Add(vault, "home", "Router", "k8Fq!2vZ#pL9xR4m@Tw7");
            Add(vault, "home", "Camera", "k8Fq!2vZ#pL9xR4m@Tw7");
            Add(vault, "office", "Router", "Vq7#tR2p!Lx9@mZ4wK8$");
            Add(vault, "office", "Camera", "Vq7#tR2p!Lx9@mZ4wK8$");

            // Five share one, which is weak too; one of them has expired and one is left out of the checks.
            foreach (var title in (string[])["Zoo", "Echo", "Bravo", "Delta", "alpha"])
            {
                Add(vault, "five", title, "hunter2");
            }

            vault.SetExpiryUnchecked(new EntryName("five", "Delta"), AppClock.Start.AddDays(-1));
            vault.SetLeftOutOfChecks(new EntryName("five", "Bravo"), leftOut: true);

            foreach (var title in (string[])["Mail", "Forum", "Shop", "Bank"])
            {
                Add(vault, "four", title, "Jd4%nW8s^Hc2*Ty6&Qb9");
            }

            // Held once, by an item in Trash too, empty, or a placeholder: not shared.
            Add(vault, "alone", "Single", "Rt5&kM9w!Zp2#Lc7^Hy4");
            Add(vault, "alone", "Gone", "Rt5&kM9w!Zp2#Lc7^Hy4");
            vault.RemoveEntry(new EntryName("alone", "Gone"), out _);
            Add(vault, "alone", "Blank", string.Empty);
            Add(vault, "alone", "Blank too", string.Empty);
            Add(vault, "alone", "Points", "{REF:P@T:Single}");
            Add(vault, "alone", "Points too", "{REF:P@T:Single}");
        });
        using var shell = Shell();
        var security = shell.Recommendations;
        await security.Checking;

        // One login of a finding dismissed goes last within it; a finding all of whose logins are dismissed goes last among its kind.
        Dismiss(security, "home/Camera");
        Dismiss(security, "office/Router");
        Dismiss(security, "office/Camera");

        Assert.Equal(string.Join('\n', _listed), string.Join('\n', Listed(security)));
        Assert.Equal(8, security.NeedsReview);
        Assert.All(
            security.FindingRows.Where(finding => finding.Page is ReusedPassword),
            finding => Assert.Equal("reused:" + string.Join(',', ((ReusedPassword)finding.Page).Logins.Select(login => login.Finding.EntryUuid).Order(StringComparer.Ordinal)), finding.Key));
    }

    /// <summary>However many items share a password, each name is read once for all of them, and only when a line is shown.</summary>
    [Fact]
    public void The_names_of_a_passwords_items_are_read_once_for_every_line_that_names_them()
    {
        const int items = 300;
        Seed(vault =>
        {
            for (var i = 0; i < items; i++)
            {
                Add(vault, "made", $"Item {i:D3}", "k8Fq!2vZ#pL9xR4m@Tw7");
            }
        });
        var findings = PasswordHealthCheck.Scan(_session.Unlocked!, AppClock.Start);
        var read = 0;
        var names = new SharerNames(findings[0].Shared!, entry =>
        {
            read++;
            return entry.Title;
        });
        Assert.Equal(0, read);

        var lines = findings.Select(names.Beside).ToList();

        Assert.Equal(items, read);
        Assert.Equal(["Item 001, Item 002 and 297 other items", "Item 000, Item 002 and 297 other items", "Item 000, Item 001 and 297 other items"], lines.Take(3));
    }

    private static readonly string[] _listed =
    [
        "Reused: Password used by 4 logins",
        "  four/Bank: Also on Forum, Mail and Shop; Reused password on Bank, also on Forum, Mail and Shop, needs review",
        "  four/Forum: Also on Bank, Mail and Shop; Reused password on Forum, also on Bank, Mail and Shop, needs review",
        "  four/Mail: Also on Bank, Forum and Shop; Reused password on Mail, also on Bank, Forum and Shop, needs review",
        "  four/Shop: Also on Bank, Forum and Mail; Reused password on Shop, also on Bank, Forum and Mail, needs review",
        "Reused: Password used by 4 logins",
        "  five/Delta: Also on Bravo, Echo and 2 other items; Reused password on Delta, also on Bravo, Echo and 2 other items, needs review",
        "  five/Echo: Also on Bravo, Delta and 2 other items; Reused password on Echo, also on Bravo, Delta and 2 other items, needs review",
        "  five/Zoo: Also on Bravo, Delta and 2 other items; Reused password on Zoo, also on Bravo, Delta and 2 other items, needs review",
        "  five/alpha: Also on Bravo, Delta and 2 other items; Reused password on alpha, also on Bravo, Delta and 2 other items, needs review",
        "Reused: Password used by 2 logins",
        "  home/Router: Also on Camera; Reused password on Router, also on Camera, needs review",
        "  home/Camera: Also on Router; Reused password on Camera, also on Router, dismissed",
        "Weak: Delta",
        "Weak: Echo",
        "Weak: Zoo",
        "Weak: alpha",
        "Expired: Delta",
        "Left out of checks: 1 item",
        "Reused: Password used by 2 logins, dismissed",
        "  office/Camera: Also on Router; Reused password on Camera, also on Router, dismissed",
        "  office/Router: Also on Camera; Reused password on Router, also on Camera, dismissed",
    ];

    private static IEnumerable<string> Listed(RecommendationsViewModel security)
    {
        foreach (var finding in security.FindingRows)
        {
            yield return $"{finding.Kind}: {finding.Title}{(finding.IsDismissed ? ", dismissed" : string.Empty)}";

            foreach (var login in (finding.Page as ReusedPassword)?.Logins ?? [])
            {
                yield return $"  {login.EntryPath}: {login.Detail}; {login.Description}";
            }
        }
    }

    private static void Dismiss(RecommendationsViewModel security, string path) =>
        security.Passwords.Single(row => row.EntryPath == path && row.Finding.Problem == PasswordProblem.Reused).DismissCommand.Press();

    private static void Add(Vault vault, string group, string title, string password) =>
        vault.AddEntry(new VaultEntry { GroupPath = group, Title = title, Password = password });

    private void Seed(Action<Vault> fill)
    {
        using (var vault = ClaimedVault.Open(_fixture.Path_, TempVault.Password))
        {
            fill(vault);
            vault.Save();
        }

        using var master = TempVault.Secret(TempVault.Password);
        Assert.Equal(UnlockOutcome.Opened, _session.TryUnlock(_fixture.Path_, master.Value));
    }

    private ShellViewModel Shell() => new(_session, _fixture.Home, authority: null, clock: _clock, post: null);
}
