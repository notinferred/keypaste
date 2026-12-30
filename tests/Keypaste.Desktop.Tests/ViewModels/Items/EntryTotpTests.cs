using System.Reflection;
using Keypaste.Core;
using Keypaste.Core.Tests;
using Keypaste.Core.Totp;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.ViewModels.Items;
using Xunit;

namespace Keypaste.Desktop.Tests.ViewModels.Items;

/// <summary>
/// The entry pane shows an item's TOTP as a masked code and the seconds until the next one, computes the
/// code only at a hold or a copy, and holds neither the code nor the seed; its one-time code is added,
/// replaced and removed through core's TOTP write.
/// </summary>
[Trait("Level", "UI")]
public sealed class EntryTotpTests : IDisposable
{
    private const string _master = "correct horse battery staple";

    // RFC 6238 Appendix B's SHA-1 seed, whose 8-digit codes are 07081804 at 1111111109 s, with 1 s left, and 14050471 at 1111111111 s.
    private const string _seed = "12345678901234567890";
    private const string _codeAt09 = "07081804";
    private const string _codeAt11 = "14050471";
    private const string _seedBase32 = "GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ";

    private static readonly EntryName _github = new("Work", "GitHub");
    private static readonly EntryName _broken = new("Work", "Broken");
    private static readonly EntryName _plain = new("Work", "Plain");
    private static readonly EntryName _keePassXc = new("Work", "KeePassXC");

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-entry-totp-").FullName;
    private readonly string _vaultPath;

    public EntryTotpTests()
    {
        _vaultPath = Path.Combine(_directory, "vault.kdbx");

        using var vault = ClaimedVault.Create(_vaultPath, _master);

        foreach (var name in new[] { _github, _broken, _plain, _keePassXc })
        {
            vault.AddEntry(new VaultEntry { GroupPath = name.GroupPath, Title = name.Title, Password = "SENTINEL-9-2B-APP-PASSWORD" });
        }

        Assert.True(vault.SetFields(_github, [new FieldWrite("TimeOtp-Secret", _seed), new FieldWrite("TimeOtp-Length", "8")]));
        vault.SetFieldsUnchecked(_broken, [new FieldWrite(CredentialFields.OtpField, "otpauth://hotp/Broken?secret=GEZDGNBVGY3TQOJQ&counter=1")]);
        Assert.True(vault.SetTotp(_keePassXc, _seedBase32));
        vault.SetFields(_keePassXc, [new FieldWrite("PIN", "4321")]);
        vault.Save();
    }

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public void An_item_with_a_TOTP_shows_its_current_code_and_countdown_and_never_holds_its_seed()
    {
        using var context = New();
        var detail = context.Open(_github);
        var totp = detail.Totp!;

        Assert.True(detail.ShowsTotp);
        Assert.False(detail.ShowsTotpProblem);
        Assert.Equal(8, totp.MaskedLength);
        Assert.Equal(1, totp.SecondsLeft);
        Assert.Equal("Next code in 1 s", totp.Countdown);
        Assert.Equal(EntryTotpRow.Grouped(_codeAt09), totp.Code);

        Assert.All(Strings(detail).Concat(Strings(totp)), text => Assert.DoesNotContain(_seed, text, StringComparison.Ordinal));

        Assert.Equal(_codeAt09, totp.Reveal());

        // One field edits at a time, in place: the code stays shown beside the title being edited.
        detail.EditCommand.Press();
        Assert.True(detail.ShowsTotp);
    }

    [Fact]
    public void The_countdown_follows_the_clock_and_the_next_hold_reads_the_next_code()
    {
        using var context = New();
        var totp = context.Open(_github).Totp!;
        List<string?> raised = [];
        totp.PropertyChanged += (_, e) => raised.Add(e.PropertyName);

        context.Clock.Advance(TimeSpan.FromSeconds(2));

        Assert.Equal(29, totp.SecondsLeft);
        Assert.Equal("Next code in 29 s", totp.Countdown);
        Assert.Equal(EntryTotpRow.Grouped(_codeAt11), totp.Code);
        Assert.Contains(nameof(EntryTotpRow.Countdown), raised);
        Assert.Equal(_codeAt11, totp.Reveal());
    }

    /// <summary>A tick already waiting for the window's thread when the row closes brings no code back.</summary>
    [Fact]
    public void A_closed_row_holds_no_code_even_when_its_last_tick_comes_late()
    {
        using var context = New();
        Queue<Action> waiting = [];
        var row = new EntryTotpRow(context.Open(_github), context.Clock, waiting.Enqueue, 6, TimeSpan.FromSeconds(30), () => "123456");
        Assert.Equal("123 456", row.Code);

        context.Clock.Advance(TimeSpan.FromSeconds(2));
        row.Dispose();
        Assert.NotEmpty(waiting);

        while (waiting.TryDequeue(out var tick))
        {
            tick();
        }

        Assert.Equal(string.Empty, row.Code);
    }

    [Fact]
    public void The_row_says_its_code_moved_on_when_the_period_ends_and_not_before()
    {
        using var context = New();
        var totp = context.Open(_github).Totp!;
        var changes = 0;
        totp.Changed += (_, _) => changes++;

        context.Clock.Advance(TimeSpan.FromSeconds(1));

        Assert.Equal(1, changes);
        Assert.Equal(30, totp.SecondsLeft);

        context.Clock.Advance(TimeSpan.FromSeconds(1));

        Assert.Equal(1, changes);
        Assert.Equal(_codeAt11, totp.Reveal());
    }

    [Fact]
    public Task A_shown_code_is_redrawn_as_the_next_code_when_its_period_ends() => HeadlessSession.On(() =>
    {
        using var context = New();
        var totp = context.Open(_github).Totp!;
        var cell = new RevealedValue { Source = totp, MaskedLength = totp.MaskedLength };

        cell.BeginReveal();
        Assert.Equal(_codeAt09, cell.Rendered);

        context.Clock.Advance(TimeSpan.FromSeconds(2));
        Assert.Equal(_codeAt11, cell.Rendered);

        cell.EndReveal();
        Assert.False(cell.IsRevealed);
    });

    [Fact]
    public async Task Copy_puts_the_current_code_through_the_clipboard_countdown()
    {
        using var context = New();
        var totp = context.Open(_github).Totp!;

        await totp.CopyCommand.PressAsync();

        Assert.Equal(_codeAt09, context.Clipboard.Content);
        Assert.True(context.Clipboard.ContentWasSetAsASecret);
        Assert.True(context.Countdown.IsCounting);
        Assert.Equal("One-time code", context.Countdown.Label);
    }

    [Fact]
    public void A_TOTP_keypaste_refuses_says_why_and_offers_no_code()
    {
        using var context = New();
        var detail = context.Open(_broken);

        Assert.Null(detail.Totp);
        Assert.False(detail.ShowsTotp);
        Assert.True(detail.ShowsTotpProblem);
        Assert.Equal(
            "keypaste can't show this item's one-time code. The otp field holds a counter-based HOTP, which keypaste does not compute. Correct that field to see the code here.",
            detail.TotpProblem);
    }

    [Fact]
    public void An_item_with_a_readable_otp_lists_no_otp_custom_field_and_keeps_its_other_fields()
    {
        using var context = New();
        var detail = context.Open(_keePassXc);

        Assert.True(detail.ShowsTotp);
        Assert.Equal(["PIN"], detail.ListedFields.Select(row => row.Name));
        Assert.True(detail.HasListedFields);
        Assert.Contains(detail.Fields, row => row.Name == CredentialFields.OtpField);
        Assert.Contains(context.Session.Unlocked!.Fields(_keePassXc)!, field => field.Name == CredentialFields.OtpField);
        Assert.True(detail.CanRemoveTotp);

        var keePass2 = context.Open(_github);

        Assert.True(keePass2.ShowsTotp);
        Assert.Empty(keePass2.ListedFields);
        Assert.False(keePass2.HasListedFields);
    }

    [Fact]
    public void An_item_whose_otp_cannot_be_read_keeps_the_explanation_and_lists_its_otp_field()
    {
        using var context = New();
        var detail = context.Open(_broken);

        Assert.True(detail.ShowsTotpProblem);
        Assert.Equal([CredentialFields.OtpField], detail.ListedFields.Select(row => row.Name));
    }

    [Fact]
    public void An_item_without_a_TOTP_has_no_TOTP_row()
    {
        using var context = New();
        var detail = context.Open(_plain);

        Assert.Null(detail.Totp);
        Assert.False(detail.ShowsTotp);
        Assert.False(detail.ShowsTotpProblem);
    }

    [Fact]
    public void Letting_go_of_the_pane_stops_the_countdown()
    {
        using var context = New();
        var detail = context.Open(_github);
        var totp = detail.Totp!;

        detail.Dispose();
        context.Clock.Advance(TimeSpan.FromSeconds(2));

        Assert.Null(detail.Totp);
        Assert.Equal(1, totp.SecondsLeft);
    }

    [Fact]
    public void Add_one_time_code_sets_up_an_item_without_one_and_its_code_shows_at_once()
    {
        using var context = New();
        var detail = context.Open(_plain);

        Assert.True(detail.CanAddTotp);
        detail.BeginSetTotpCommand.Press();
        Assert.True(detail.IsSettingTotp);
        Assert.Equal("this one-time code", Typed(detail, _seedBase32));
        Assert.All(Strings(detail), text => Assert.DoesNotContain(_seedBase32, text, StringComparison.Ordinal));

        detail.ConfirmSetTotpCommand.Press();

        Assert.False(detail.IsSettingTotp);
        Assert.True(detail.NewTotp.IsZeroed);
        Assert.False(detail.CanAddTotp);
        Assert.True(detail.ShowsTotp);
        Assert.Equal(6, detail.Totp!.MaskedLength);
        Assert.Equal(_codeAt09[2..], detail.Totp.Reveal());

        using var vault = ClaimedVault.Open(_vaultPath, _master);
        Assert.Equal($"otpauth://totp/Plain?secret={_seedBase32}&period=30&digits=6&issuer=Plain", vault.ReadField(_plain, CredentialFields.OtpField));
        Assert.Single(vault.ReadHistory(_plain)!);
    }

    [Fact]
    public void Replace_writes_a_new_one_time_code_over_one_keypaste_refused()
    {
        using var context = New();
        var detail = context.Open(_broken);

        Assert.False(detail.CanAddTotp);
        detail.BeginSetTotpCommand.Press();
        Typed(detail, $"otpauth://totp/Broken?secret={_seedBase32}&digits=8");
        detail.ConfirmSetTotpCommand.Press();

        Assert.Null(detail.TotpProblem);
        Assert.Equal(_codeAt09, detail.Totp!.Reveal());
    }

    [Fact]
    public void A_setup_core_refuses_says_why_keeps_the_form_open_and_writes_nothing()
    {
        using var context = New();
        var detail = context.Open(_plain);
        // Read once the unlock has typed the fixture's fields, which it saves, so only what the form does is compared.
        var before = File.ReadAllBytes(_vaultPath);

        detail.BeginSetTotpCommand.Press();
        Typed(detail, "otpauth://hotp/Plain?secret=GEZDGNBVGY3TQOJQ&counter=1");
        detail.ConfirmSetTotpCommand.Press();

        Assert.True(detail.IsSettingTotp);
        Assert.True(detail.HasTotpSetupProblem);
        Assert.Equal("The link holds a counter-based HOTP, which keypaste does not compute.", detail.TotpSetupProblem);
        Assert.Null(detail.Totp);
        Assert.Equal(before, File.ReadAllBytes(_vaultPath));

        detail.CancelSetTotpCommand.Press();

        Assert.False(detail.IsSettingTotp);
        Assert.False(detail.HasTotpSetupProblem);
        Assert.True(detail.NewTotp.IsZeroed);
    }

    [Fact]
    public void Remove_asks_first_and_then_removes_the_one_time_code_keeping_it_in_the_history()
    {
        using var context = New();
        var detail = context.Open(_broken);

        detail.BeginRemoveTotpCommand.Press();
        Assert.True(detail.IsRemovingTotp);
        detail.CancelRemoveTotpCommand.Press();
        Assert.False(detail.IsRemovingTotp);
        Assert.NotNull(detail.TotpProblem);

        detail.BeginRemoveTotpCommand.Press();
        detail.ConfirmRemoveTotpCommand.Press();

        Assert.False(detail.IsRemovingTotp);
        Assert.Null(detail.TotpProblem);
        Assert.True(detail.CanAddTotp);
        Assert.DoesNotContain(detail.Fields, row => row.Name == CredentialFields.OtpField);

        using var vault = ClaimedVault.Open(_vaultPath, _master);
        Assert.Null(vault.ReadField(_broken, CredentialFields.OtpField));
        Assert.Contains(vault.ReadHistory(_broken)!, revision => revision.CustomFields.Any(field => field.Name == CredentialFields.OtpField));
    }

    [Fact]
    public void Remove_is_offered_only_for_the_otp_fields_it_removes_and_not_for_KeePass_2s_alone()
    {
        using var context = New();
        var keePass2 = context.Open(_github);

        Assert.True(keePass2.ShowsTotp);
        Assert.False(keePass2.CanRemoveTotp);
        Assert.False(keePass2.BeginRemoveTotpCommand.CanExecute(null));
        Assert.True(keePass2.BeginSetTotpCommand.CanExecute(null));

        var keePassXc = context.Open(_broken);

        Assert.True(keePassXc.CanRemoveTotp);
        Assert.True(keePassXc.BeginRemoveTotpCommand.CanExecute(null));

        var plain = context.Open(_plain);

        Assert.False(plain.CanRemoveTotp);
        plain.BeginSetTotpCommand.Press();
        Typed(plain, _seedBase32);
        plain.ConfirmSetTotpCommand.Press();

        Assert.True(plain.CanRemoveTotp);
    }

    [Fact]
    public void Opening_another_field_form_closes_the_one_time_code_form_and_clears_what_was_typed()
    {
        using var context = New();
        var detail = context.Open(_plain);

        detail.BeginSetTotpCommand.Press();
        Typed(detail, _seedBase32);
        Assert.True(detail.HasOwnPrimary);

        detail.BeginAddFieldCommand.Press();

        Assert.True(detail.IsEditing);
        Assert.False(detail.IsSettingTotp);
        Assert.True(detail.NewTotp.IsZeroed);

        detail.CancelCommand.Press();
        detail.BeginSetTotpCommand.Press();

        Assert.False(detail.IsEditing);
        Assert.True(detail.IsSettingTotp);
    }

    [Fact]
    public void Editing_offers_no_one_time_code_change()
    {
        using var context = New();
        var detail = context.Open(_plain);

        detail.EditCommand.Press();

        Assert.False(detail.CanAddTotp);
        Assert.False(detail.BeginSetTotpCommand.CanExecute(null));
        Assert.False(detail.BeginRemoveTotpCommand.CanExecute(null));
    }

    [Fact]
    public void A_one_time_code_pasted_as_the_setup_is_refused_as_one_and_writes_nothing()
    {
        using var context = New();
        var detail = context.Open(_plain);
        // Read once the unlock has typed the fixture's fields, which it saves, so only what the form does is compared.
        var before = File.ReadAllBytes(_vaultPath);

        detail.BeginSetTotpCommand.Press();
        Typed(detail, "234567");
        detail.ConfirmSetTotpCommand.Press();

        Assert.True(detail.IsSettingTotp);
        Assert.Equal(TotpSetup.CodeRefusal, detail.TotpSetupProblem);
        Assert.Null(detail.Totp);
        Assert.Equal(before, File.ReadAllBytes(_vaultPath));
    }

    [Fact]
    public void A_one_time_code_typed_into_a_one_time_code_field_is_refused_and_the_edit_is_not_saved()
    {
        using var context = New();
        var detail = context.Open(_plain);
        // Read once the unlock has typed the fixture's fields, which it saves, so only what the form does is compared.
        var before = File.ReadAllBytes(_vaultPath);

        detail.BeginAddFieldCommand.Press();
        var row = detail.EditedFields[^1];
        row.Name = "Backup code";
        row.TypeChoice = FieldTypeChoice.Of(FieldType.OneTimeCode);

        foreach (var c in "222 333")
        {
            row.Value.Type(c);
        }

        detail.SaveCommand.Press();

        Assert.Equal(TotpSetup.CodeRefusal, context.Entries.Error);
        Assert.True(detail.IsEditing);
        Assert.Equal(before, File.ReadAllBytes(_vaultPath));
    }

    /// <summary>Types a setup into the open one-time code form, and answers what leaving the form would lose.</summary>
    private static string? Typed(EntryDetailViewModel detail, string setup)
    {
        foreach (var c in setup)
        {
            detail.NewTotp.Type(c);
        }

        return detail.UnsavedDraft;
    }

    /// <summary>Every string property a model answers, skipping one that refuses in its state.</summary>
    private static IEnumerable<string> Strings(object model)
    {
        foreach (var property in model.GetType().GetProperties(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
        {
            if (property.PropertyType != typeof(string) || property.GetIndexParameters().Length > 0)
            {
                continue;
            }

            string? text;

            try
            {
                text = (string?)property.GetValue(model);
            }
            catch (TargetInvocationException)
            {
                continue;
            }

            yield return text ?? string.Empty;
        }
    }

    /// <summary>The screens on a session whose clock is at RFC 6238's 1111111109 s.</summary>
    private UnlockedScreens New() => new(_vaultPath, _master, new ManualClock(DateTimeOffset.FromUnixTimeSeconds(1111111109)));
}
