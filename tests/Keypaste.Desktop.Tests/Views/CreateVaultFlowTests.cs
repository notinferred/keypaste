using Avalonia.Controls;
using Avalonia.VisualTree;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels;
using Keypaste.Desktop.Views;
using Xunit;

namespace Keypaste.Desktop.Tests.Views;

/// <summary>
/// First run's Create a vault (104 to 106) driven as a person does, by clicks and keystrokes on the drawn window: the master password typed
/// twice, Continue, then Create vault, ending with the vault's file written; and the strength meter drawing nothing until there is a strength.
/// </summary>
[Trait("Level", "UI")]
public sealed class CreateVaultFlowTests
{
    [Fact]
    public Task Typing_the_password_twice_then_Continue_and_Create_vault_writes_the_vault() => HeadlessSession.On(() =>
    {
        using var home = new TempHome();
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start));
        using var model = new UnlockViewModel(session, home.Path, new FakeVaultFilePicker(), () => { });
        var window = Show(model);
        var path = Path.Combine(home.Path, "Personal.kdbx");
        model.BeginCreate(path);
        WindowInput.Drain();

        WindowInput.Click(window, Named<MaskedInput>(window, "NewPassword"));
        WindowInput.Type(window, "correct-horse-battery");
        WindowInput.Click(window, Named<MaskedInput>(window, "ConfirmPassword"));
        WindowInput.Type(window, "correct-horse-battery");
        Assert.Equal(string.Empty, model.Message);

        WindowInput.Tap(window, Named<Button>(window, "ChooseMethods"));
        Assert.True(model.IsChoosingMethods, model.Message);

        var create = Named<Button>(window, "Create");
        Assert.True(create.IsEffectivelyEnabled);
        WindowInput.Tap(window, create);
        Eventually.Holds(() => { WindowInput.Drain(); return !model.Busy && !model.IsCreating; }, TimeSpan.FromSeconds(30), "creating never finished: " + model.Message);

        Assert.True(File.Exists(path), "no vault was written: " + model.Message);
        Assert.True(session.IsUnlocked, "the new vault was written but not opened");
    });

    [Fact]
    public Task The_strength_meter_draws_nothing_under_an_empty_password_and_shows_once_typed() => HeadlessSession.On(() =>
    {
        using var home = new TempHome();
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start));
        using var model = new UnlockViewModel(session, home.Path, new FakeVaultFilePicker(), () => { });
        var window = Show(model);
        model.BeginCreate(Path.Combine(home.Path, "Personal.kdbx"));
        WindowInput.Drain();

        var meter = Named<ProgressBar>(window, "NewStrengthMeter");
        var height = meter.Bounds.Height;
        Assert.Equal(0, meter.Opacity);

        model.TypeNew('x');
        WindowInput.Drain();
        Assert.Equal(1, meter.Opacity);
        Assert.Equal(height, meter.Bounds.Height);
    });

    private static T Named<T>(Window window, string name)
        where T : Control =>
        window.GetVisualDescendants().OfType<T>().Single(control => control.Name == name && control.IsEffectivelyVisible);

    private static MainWindow Show(UnlockViewModel model)
    {
        var window = new MainWindow { Width = 900, Height = 760 };
        window.FindControl<ContentControl>("Root")!.Content = new UnlockView { DataContext = model };
        window.Show();
        WindowInput.Drain();
        return window;
    }
}
