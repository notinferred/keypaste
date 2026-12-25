using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Core.Agents;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Session;
using Keypaste.Desktop.ViewModels.Agents;
using Keypaste.Desktop.ViewModels.Security;
using Keypaste.Desktop.Views.Security;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Security;

/// <summary>Confirming a guessed type that gives agents more than the type held here asks on the rules' sheet, for this vault's finding and for another vault's listed with it.</summary>
[Trait("Level", "UI")]
public sealed class GuessedTypeSheetTests
{
    private static readonly EntryName _database = new("services", "Database");

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Confirm_asks_on_the_sheet_and_only_its_button_records_the_type(bool isListedUnderAnother) => HeadlessSession.On(async () =>
    {
        using var file = new TempVault();
        using (var vault = ClaimedVault.Open(file.Path_, TempVault.Password))
        {
            vault.AddEntry(new VaultEntry { GroupPath = _database.GroupPath, Title = _database.Title, Password = "db-login-Q7v2Lm9X-k4" });
            Assert.True(vault.SetFields(_database, [new FieldWrite("DB_HOST", "db.internal", Protect: false, Type: FieldType.Text, TypeGuessed: true)]));
            vault.Save();
        }

        using var authority = Unlock(file);
        Assert.True(authority.ChangeRules("claude-code", rules => rules.Setting(new TypeRule(new RuledType(FieldType.Secret), "claude-code", false, null, AccessRule.Allow), AccessRule.Allow, confirmed: true)).Changed);
        Assert.Null(authority.Session.ConfirmTypes(_database, [("DB_HOST", FieldType.Secret)]));
        using var found = new RecommendationsViewModel(authority.Session, file.Home);
        await found.Checking.ConfigureAwait(true);

        using var otherFile = new TempVault();
        using var otherAuthority = Unlock(otherFile);
        using var other = new RecommendationsViewModel(otherAuthority.Session, otherFile.Home);
        await other.Checking.ConfigureAwait(true);

        var shown = isListedUnderAnother ? other : found;

        if (isListedUnderAnother)
        {
            other.AlsoShown = [found];
        }

        var window = new Window { Width = 1100, Height = 640, Content = new RecommendationsView { DataContext = shown } };
        window.Show();

        try
        {
            shown.ChosenSection = shown.Sections.Single(section => section.Finding?.Page is GuessedFieldRow);
            Press("ConfirmGuessedType");

            Assert.Equal("DB_HOST", Facts().Name);
            Assert.Equal("Secret → Text", Facts().Value);
            Assert.Contains("every agent", Named<TextBlock>("LooseningStatement").Text, StringComparison.OrdinalIgnoreCase);

            Press("CancelLoosening");
            Assert.DoesNotContain(window.GetVisualDescendants().OfType<Button>(), button => button.Name == "ConfirmLoosening" && button.IsEffectivelyVisible);
            Assert.Equal((FieldType.Secret, true), Held());

            Press("ConfirmGuessedType");
            Press("ConfirmLoosening");
            await Eventually.HoldsAsync(() => Held() == (FieldType.Text, false), TimeSpan.FromSeconds(10), "the confirmed type was not recorded").ConfigureAwait(true);
            await Eventually.HoldsAsync(() => found.GuessedFields.Count == 0, TimeSpan.FromSeconds(10), "the finding did not end").ConfigureAwait(true);
        }
        finally
        {
            window.Close();
        }

        (FieldType Type, bool IsGuessed) Held() =>
            (authority.Session.Unlocked!.TypeOfCustom(_database, "DB_HOST"), authority.Session.Unlocked!.Fields(_database)!.Single(field => field.Name == "DB_HOST").IsTypeGuessed);

        LooseningFact Facts() => Assert.Single(Named<ItemsControl>("LooseningFacts").Items.OfType<LooseningFact>());

        T Named<T>(string name)
            where T : Control
        {
            Dispatcher.UIThread.RunJobs();
            return window.GetVisualDescendants().OfType<T>().Single(control => control.Name == name && control.IsEffectivelyVisible);
        }

        void Press(string name)
        {
            Named<Button>(name).Command!.Execute(null);
            Dispatcher.UIThread.RunJobs();
        }
    });

    private static AppAuthority Unlock(TempVault file)
    {
#pragma warning disable CA2000 // The authority owns the session and disposes it.
        var authority = new AppAuthority(new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start), home: file.Home), null, () => new NobodyToAsk());
#pragma warning restore CA2000

        using var master = TempVault.Secret(TempVault.Password);
        Assert.Equal(UnlockOutcome.Opened, authority.Session.TryUnlock(file.Path_, master.Value));
        return authority;
    }
}
