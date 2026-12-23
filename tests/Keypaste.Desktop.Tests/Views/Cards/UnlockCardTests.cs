using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Controls;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.Tests.Session;
using Keypaste.Desktop.ViewModels.Vaults;
using Keypaste.Desktop.Views.Cards;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Cards;

[Trait("Level", "UI")]
public sealed class UnlockCardTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task The_password_keeps_its_label_and_mask_before_and_after_typing(bool quick) => HeadlessSession.On(() =>
    {
        using var fixture = new TempVault();
        fixture.RememberSelf();
        var clock = new ManualClock(AppClock.Start);
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, clock, home: fixture.Home, quickUnlock: new FakeQuickUnlockKeys());
        using var master = TempVault.Secret(TempVault.Password);
        Assert.Equal(UnlockOutcome.Opened, session.TryUnlock(fixture.Path_, master.Value));
        if (quick)
        {
            Assert.Equal(QuickUnlockOutcome.Done, session.KeepForQuickUnlock());
        }

        session.Lock(VaultLockReason.Manual);
        using var model = new UnlockViewModel(session, fixture.Home, new FakeVaultFilePicker(), () => { }, lockedBy: VaultLockReason.Manual);
        var card = new UnlockCardWindow(model, clock);
        card.Show();
        card.Activate();
        DrawnFrame.AssertDrawn(card);

        var password = card.FindControl<MaskedInput>("Password")!;
        var label = card.FindControl<TextBlock>("CardPasswordPrompt")!;
        var prompt = quick ? Strings.OrTypeTheVaultPassword : Strings.TypeTheVaultPassword;
        Assert.Equal(quick, card.FindControl<Button>("CardQuickUnlock")!.IsEffectivelyVisible);
        // 114: Touch ID or Windows Hello across the card, the password across it 8 under.
        var body = card.FindControl<StackPanel>("Live")!;
        Assert.Equal(body.Bounds.Width, password.Bounds.Width);
        if (quick)
        {
            var touch = card.FindControl<Button>("CardQuickUnlock")!;
            Assert.Equal(body.Bounds.Width, touch.Bounds.Width);
            Assert.Equal(8, label.TranslatePoint(default, body)!.Value.Y - touch.Bounds.Bottom);
            Assert.False(card.FindControl<Button>("CardUnlock")!.IsEffectivelyVisible);
        }

        Assert.Same(password.Editor, card.FocusManager!.GetFocusedElement());
        Assert.Equal(prompt, label.Text);
        Assert.Equal(11.5, label.FontSize);
        Assert.Equal(16, label.LineHeight);
        Assert.Equal(Application.Current!.FindResource(card.ActualThemeVariant, "KpDim"), label.Foreground);
        Assert.Null(password.PlaceholderText);
        Assert.Equal(4, password.Bounds.Top - label.Bounds.Bottom);
        Assert.Empty(LabelledFields.Problems(card));
        AssertPasswordNames(password, label);

        Assert.False(card.IsArmed);
        card.KeyPressQwerty(PhysicalKey.Tab, RawInputModifiers.None);
        card.KeyReleaseQwerty(PhysicalKey.Tab, RawInputModifiers.None);
        WindowInput.Drain();
        Assert.Same(password.Editor, card.FocusManager!.GetFocusedElement());
        WindowInput.Type(card, "pending");
        Assert.Equal(0, password.MaskedLength);
        clock.Advance(UnlockCardWindow.ArmingDelay);
        WindowInput.Drain();
        Assert.True(card.IsArmed);
        const string sample = "demo-card-value";
        WindowInput.Type(card, sample);
        Assert.Equal(sample.Length, password.MaskedLength);
        Assert.True(password.Editor!.AlwaysMasked);
        Assert.False(password.Eye!.IsEffectivelyVisible);
        Assert.True(label.IsEffectivelyVisible);
        Assert.Equal(prompt, label.Text);
        AssertPasswordNames(password, label);
        Assert.Empty(password.GetVisualDescendants().OfType<TextBox>());
        AutomationSurface.AssertNothingExposes(password, sample);
        card.Close();
    });

    private static void AssertPasswordNames(MaskedInput password, TextBlock label)
    {
        Assert.Same(label, AutomationProperties.GetLabeledBy(password));
        Assert.Same(label, AutomationProperties.GetLabeledBy(password.Editor!));
        Assert.Equal(Strings.TypeTheVaultPassword, ControlAutomationPeer.CreatePeerForElement(password).GetName());
        Assert.Equal(Strings.TypeTheVaultPassword, ControlAutomationPeer.CreatePeerForElement(password.Editor!).GetName());
    }
}
