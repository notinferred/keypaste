using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Clipboard;
using Keypaste.Desktop.Tests.Session;
using Keypaste.Desktop.ViewModels;
using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Desktop.ViewModels.Shell;
using Keypaste.Desktop.Views.Shell;
using Xunit;

namespace Keypaste.Desktop.Tests.Rendering;

/// <summary>
/// Draws the field screens of S-0030 in the dark theme, for review of the parts DESIGN did not draw. It runs only when
/// KEYPASTE_FIELD_SCREENS_OUT names a folder:
/// <code>
/// KEYPASTE_FIELD_SCREENS_OUT=/tmp/fields bash scripts/verify.sh test Keypaste.Desktop.Tests.Rendering.FieldScreensExport
/// </code>
/// </summary>
[Collection(nameof(ScreenDrawing))]
[Trait("Level", "UI")]
public sealed class FieldScreensExport
{
    private const string _variable = "KEYPASTE_FIELD_SCREENS_OUT";

    /// <summary>A demo key made for screens, never used anywhere.</summary>
    internal const string DemoKey = """
        -----BEGIN OPENSSH PRIVATE KEY-----
        b3BlbnNzaC1rZXktdjEAAAAABG5vbmUAAAAEbm9uZQAAAAAAAAABAAAAMwAAAAtzc2gtZW
        QyNTUxOQAAACBAPdR/Igae9N/zANLfNXC4aOoV5//hvQIFzXkpPmALEwAAAJBoA/rSaAP6
        0gAAAAtzc2gtZWQyNTUxOQAAACBAPdR/Igae9N/zANLfNXC4aOoV5//hvQIFzXkpPmALEw
        AAAEA7yXA6HjFLgw/IeBaSSKfmrCh434khLHzyA4PwNW0p1UA91H8iBp703/MA0t81cLho
        6hXn/+G9AgXNeSk+YAsTAAAAC2RlcGxveUBhY21lAQI=
        -----END OPENSSH PRIVATE KEY-----
        """;

    internal static readonly EntryName Deploy = new("Work", "deploy-box");

    [Fact]
    public Task The_field_screens_are_drawn_to_files() => HeadlessSession.On(() =>
    {
        var root = Environment.GetEnvironmentVariable(_variable);
        Assert.SkipWhen(string.IsNullOrEmpty(root), $"{_variable} is not set");
        Directory.CreateDirectory(root!);
        PlatformTheme.Set(Avalonia.Platform.PlatformThemeVariant.Dark);
        DrawFieldRows(root!);
    });

    /// <summary>An item holding one field of each type, at rest, with Type and rules open, and while edited.</summary>
    internal static void DrawFieldRows(string output)
    {
        using var demo = new ScreenDrawing.DemoVault();
        AddEveryType(demo.Path, AppClock.Start.AddDays(20));

        var clock = new ManualClock(AppClock.Start);
#pragma warning disable CA2000 // The authority owns and disposes its session.
        using var authority = new AppAuthority(new AppVaultSession(CheapKeyDerivation.Policy, clock, home: demo.Home), null, () => new NobodyToAsk());
#pragma warning restore CA2000

        using (var master = TempVault.Secret(ScreenDrawing.Master))
        {
            Assert.Equal(UnlockOutcome.Opened, authority.Session.TryUnlock(demo.Path, master.Value));
        }

        using var shell = new ShellViewModel(authority.Session, demo.Home, authority, clipboard: new FakeClipboard(), clock: clock);
        var window = new MainWindow { Width = 1280, Height = 1500 };
        var commands = new AppCommands(new AppCommandHost { Session = authority.Session, Shell = () => shell, Unlock = () => null });
        window.FindControl<ContentControl>("Root")!.Content = new ShellView { DataContext = shell, Commands = commands };
        window.Show();

        shell.Current = Destinations.Of(DestinationKind.Entries);
        var entries = Assert.IsType<EntriesViewModel>(shell.Content);
        entries.Selected = entries.Rows.First(row => row.Title == Deploy.Title);
        ScreenDrawing.Save(window, output, "fields-every-type-rest", sheet: true);

        var detail = entries.Detail!;

        // DESIGN's hover buttons, shown on the row the pointer is over: each type's own.
        foreach (var (field, name) in new[] { ("API token", "secret"), ("Console", "url"), ("2FA", "one-time-code"), ("Certificate", "certificate"), ("GitHub token", "reference"), ("Runbook", "note") })
        {
            var row = window.GetVisualDescendants().OfType<Keypaste.Desktop.Controls.FieldRow>().First(found => found.DataContext is EntryFieldRow { Name: var named } && named == field);
            WindowInput.Hover(window, row);
            ScreenDrawing.Save(window, output, $"fields-hover-{name}", sheet: true);
        }

        WindowInput.Leave(window);
        detail.Fields.Single(row => row.Name == "Runbook").ClickCommand!.Execute(null);
        ScreenDrawing.Save(window, output, "fields-note-open", sheet: true);
        detail.OpenedNote!.Close.Execute(null);
        Keypaste.Desktop.Controls.RevealedValue.HideShown();

        // A field this computer holds as a Secret, typed Text since outside this app, waits in its row for the person's confirmation.
        Assert.Null(authority.Session.ConfirmTypes(Deploy, [("Region", FieldType.Secret)]));
        detail.ReadAgain();
        ScreenDrawing.Save(window, output, "fields-type-held-until-confirmed", sheet: true);

        detail.Fields.Single(row => row.Name == "API token").TypeAndRulesCommand.Execute(null);
        ScreenDrawing.Save(window, output, "fields-type-and-rules", sheet: true);
        detail.TypeAndRules?.CloseCommand.Execute(null);

        // A Private key made Text waits on the rules' sheet, naming what agents then get.
        detail.Fields.Single(row => row.Name == "SSH key").TypeAndRulesCommand.Execute(null);
        var asText = detail.TypeAndRules!.Menu.Options.Single(option => option.Type == FieldType.Text);
        asText.Command.Execute(asText);
        ScreenDrawing.Save(window, output, "fields-retype-looser-sheet", sheet: true);
        detail.Loosening!.Cancel.Execute(null);

        // One field edited in place, its type chip showing; the rest of the item as it shows.
        detail.EditPartCommand.Press(ItemParts.Field("API token"));
        ScreenDrawing.Save(window, output, "fields-every-type-edit", sheet: true);
        detail.RestoreCommand.Press();

        // Add field, value first: a pasted value guesses its type, and the chip opens the grouped menu on the guess.
        detail.BeginAddFieldCommand.Press();
        var added = detail.EditingRow!;
        added.Text = "re_9fK2vTq81LmPx4Ws";
        ScreenDrawing.Save(window, output, "fields-add-field-guessed", sheet: true);
        var chip = window.GetVisualDescendants().OfType<Button>().Last(button => button.Name == "EditedFieldType" && button.IsEffectivelyVisible);
        chip.Flyout!.ShowAt(chip);
        ScreenDrawing.Save(window, output, "fields-add-field-type-menu", sheet: true);
        chip.Flyout.Hide();

        // Typing @ opens the picker of other items' fields; choosing one links the field, shown as Item › Field.
        added.Name = "GH_TOKEN";
        added.Text = "@git";
        ScreenDrawing.Save(window, output, "fields-reference-picker", sheet: true);
        added.ChoosePickCommand.Execute(added.PickOptions.First(pick => pick.Field == "GITHUB_TOKEN"));
        ScreenDrawing.Save(window, output, "fields-reference-linked", sheet: true);
        added.RemoveCommand.Execute(null);
        detail.RestoreCommand.Execute(null);

        // The one-time code sheet: the key typed, and the code it gives now to check against the site before saving.
        entries.Selected = entries.Rows.First(row => row.Title == "github");
        var github = entries.Detail!;
        github.BeginSetTotpCommand.Execute(null);
        foreach (var c in "JBSWY3DPEHPK3PXP")
        {
            github.NewTotp.Type(c);
        }

        ScreenDrawing.Save(window, output, "fields-one-time-code-setup", sheet: true);
        github.CancelSetTotpCommand.Execute(null);
        window.Close();
    }

    /// <summary>Adds <see cref="Deploy"/>: one field of each type, a certificate expiring at <paramref name="expires"/>, and a Text field this computer holds as a Secret.</summary>
    internal static void AddEveryType(string path, DateTimeOffset expires)
    {
        using var vault = ClaimedVault.Open(path, ScreenDrawing.Master);
        vault.AddEntry(new VaultEntry { Title = Deploy.Title, Username = "deploy@acme.dev", Password = "demo-deploy-pass", Url = "https://deploy.acme.dev", GroupPath = Deploy.GroupPath });
        var source = vault.Find(new EntryName("Work", "github"))!;
        vault.SetFields(Deploy,
        [
            new FieldWrite("Region", "eu-west-1", Type: FieldType.Text),
            new FieldWrite("Console", "https://console.acme.dev", Type: FieldType.Url),
            new FieldWrite("Billing email", "billing@acme.dev", Type: FieldType.Email),
            new FieldWrite("Renews", "2027-03-02", Type: FieldType.Date),
            new FieldWrite("Production", "true", Type: FieldType.Checkbox),
            new FieldWrite("API token", "demo-api-token-4f2a9c", Type: FieldType.Secret),
            new FieldWrite("Runbook", "Rotate each quarter.\nOwner: Maya\nPager: #ops", Type: FieldType.Note),
            new FieldWrite("Certificate", DemoCertificate("api.acme.dev", expires, "api.acme.dev", "acme.dev"), Type: FieldType.Certificate),
            new FieldWrite("2FA", "JBSWY3DPEHPK3PXP", Type: FieldType.OneTimeCode),
            new FieldWrite("SSH key", DemoKey, Type: FieldType.PrivateKey),
            new FieldWrite("Public key", "ssh-ed25519 AAAAC3NzaC1lZDI1NTE5AAAAIEA91H8iBp703/MA0t81cLho6hXn/+G9AgXNeSk+YAsT deploy@acme", Type: FieldType.Text),
            new FieldWrite("GitHub token", FieldReferences.To(new EntryName("Work", "github") { Uuid = vault.EntryUuid(new EntryName("Work", "github")) }, "GITHUB_TOKEN"), Type: FieldType.Reference),
        ]);
        _ = source;

        // A passkey as KeePassXC keeps one: its own attributes, which keypaste never writes.
        vault.SetFieldsUnchecked(Deploy,
        [
            new FieldWrite("KPEX_PASSKEY_USERNAME", "maya@acme.dev", Protect: false),
            new FieldWrite("KPEX_PASSKEY_RELYING_PARTY", "github.com", Protect: false),
            new FieldWrite("KPEX_PASSKEY_PRIVATE_KEY_PEM", "demo-passkey", Protect: true),
        ]);
        vault.Save();
    }

    /// <summary>A self-signed certificate's PEM.</summary>
    internal static string DemoCertificate(string subject, DateTimeOffset expires, params string[] names)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest($"CN={subject}", key, HashAlgorithmName.SHA256);
        var alternative = new SubjectAlternativeNameBuilder();

        foreach (var name in names)
        {
            alternative.AddDnsName(name);
        }

        request.CertificateExtensions.Add(alternative.Build());
        using var certificate = request.CreateSelfSigned(expires.AddYears(-1), expires);
        return certificate.ExportCertificatePem();
    }
}
