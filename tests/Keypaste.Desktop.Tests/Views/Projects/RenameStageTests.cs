using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.Tests.ViewModels.Shell;
using Keypaste.Desktop.ViewModels.Projects;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Projects;

/// <summary>A stage is renamed in its row, or in the header where the list has no room, and a name that drops its protection asks first.</summary>
[Collection(nameof(ScreenDrawing))]
[Trait("Level", "UI")]
public sealed class RenameStageTests
{
    private static readonly EntryName _resend = new("services", "Resend");

    [Theory]
    [InlineData(1280)]
    [InlineData(720)]
    public Task The_name_is_typed_where_it_reads_and_the_keyboard_stays_with_the_stage(int width) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-stage-rename-", Seed);
        shell.OpenProject().SelectedProfile = "staging";
        shell.Window.Width = width;
        shell.Settle();
        var rows = shell.Window.GetVisualDescendants().OfType<ListBox>().Single(list => list.Name == "StageRows");
        Control Held() => width == 1280 ? rows.ContainerFromItem(OpenIn(shell).Columns.Single(column => column.Name == "staging"))! : shell.Named<Border>("StageHeader");
        var name = DrawnName.Of(shell, width == 1280 ? Held() : shell.Named<Button>("StageMenu"), "staging");
        var (height, says) = (Held().Bounds.Height, Says(Held()));
        var box = Begin(shell, "staging", width);

        Assert.True(box.IsFocused);
        Assert.Equal(height, Held().Bounds.Height);
        Assert.Equal(says.Except(["staging"]), Says(Held()));
        Assert.Equal("Stage name", AutomationProperties.GetName(box));
        name.AssertIs(DrawnName.Of(shell, box));
        Assert.Equal("staging", box.Text);
        Assert.Equal(width == 1280, box.FindAncestorOfType<ListBoxItem>() is not null);
        Retype(shell, box, "qa");
        WindowInput.Enter(shell.Window);
        shell.Settle();

        var project = OpenIn(shell);
        Assert.False(project.IsConfirmingLoosening);
        Assert.Equal(["dev", "prod", "qa"], project.Columns.Select(column => column.Name).Order(StringComparer.Ordinal));
        AssertKeyboard(shell, "qa", width);
        using var saved = ClaimedVault.Open(shell.Session.VaultPath!, RenderedShell.Master);
        Assert.Equal(["qa-value"], [EnvResolution.Resolve(saved, "billing", "qa", TimeProvider.System).Variables.Single(variable => variable.Key == "PORT").Value]);
    });

    [Fact]
    public Task A_name_another_stage_has_says_so_under_it_and_escape_keeps_the_old_one() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-stage-rename-taken-", Seed);
        var box = Begin(shell, "staging");
        var name = DrawnName.Of(shell, box);
        Retype(shell, box, "prod");
        WindowInput.Enter(shell.Window);
        shell.Settle();
        name.AssertIs(DrawnName.Of(shell, box));

        var problem = shell.Window.GetVisualDescendants().OfType<TextBlock>().Single(text => text is { Name: "StageRenameProblem", IsEffectivelyVisible: true });
        Assert.Equal("prod is already a stage of billing.", problem.Text);
        Assert.Same(box.FindAncestorOfType<ListBoxItem>(), problem.FindAncestorOfType<ListBoxItem>());
        WindowInput.Escape(shell.Window);
        shell.Settle();

        Assert.False(OpenIn(shell).IsRenamingStage);
        Assert.Contains("staging", OpenIn(shell).Columns.Select(column => column.Name));
        AssertKeyboard(shell, "staging", 1280);
    });

    [Fact]
    public Task Dropping_the_protection_asks_first_and_cancel_goes_back_to_the_name() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-stage-rename-loose-", Seed);
        Retype(shell, Begin(shell, "prod"), "release");
        var before = File.ReadAllBytes(shell.Session.VaultPath!);
        WindowInput.Enter(shell.Window);
        shell.Settle();

        var said = shell.Window.GetVisualDescendants().OfType<TextBlock>().Where(text => text.IsEffectivelyVisible).Select(text => text.Text).ToList();
        Assert.Contains("Rename prod to release?", said);
        Assert.Contains("release isn't protected: agents stop being asked.", said);
        Assert.Contains("Resend gets the new tag.", said);
        WindowInput.Escape(shell.Window);
        shell.Settle();
        Assert.Equal(before, File.ReadAllBytes(shell.Session.VaultPath!));
        Assert.Equal("release", OpenIn(shell).StageRenameTo);
        Assert.True(Box(shell).IsFocused);

        WindowInput.Enter(shell.Window);
        shell.Settle();
        shell.Tap(shell.Named<Button>("ConfirmLoosening"));
        shell.Settle();
        Assert.Contains("release", OpenIn(shell).Columns.Select(column => column.Name));
        Assert.Equal(["env:billing:release"], Tags(shell.Session));
        AssertKeyboard(shell, "release", 1280);
    });

    [Fact]
    public Task A_failed_save_keeps_the_stage_and_the_name_being_typed() => HeadlessSession.On(async () =>
    {
        using var shell = new RenderedShell("keypaste-stage-rename-fails-", Seed);
        Retype(shell, Begin(shell, "staging"), "qa");
        File.WriteAllText(shell.Session.VaultPath!, "not a vault");

        await OpenIn(shell).ConfirmRenameStageCommand.ExecuteAsync(null);
        shell.Settle();

        Assert.True(OpenIn(shell).IsRenamingStage);
        Assert.Equal("qa", OpenIn(shell).StageRenameTo);
        Assert.NotNull(Assert.IsType<EnvSetsViewModel>(shell.Shell.Content).Error);
        Assert.Contains("staging", shell.Session.Read(vault => ProjectCatalog.Read(vault).Projects.Single(project => project.Name == "billing").Environments.Select(stage => stage.Name).ToList(), []));
    });

    [Fact]
    public Task Two_vaults_keep_apart_and_a_lock_midway_writes_nothing() => ImportWithTwoVaultsTests.WithAcmeInView(async (shell, acme, _) =>
    {
        foreach (var session in (AppVaultSession[])[shell.Session, acme.Session])
        {
            Assert.Equal(WriteOutcome.Saved, session.Write(vault => { Seed(vault); return true; }, changed => changed).Outcome);
        }

        Retype(shell, Begin(shell, "prod"), "release");
        await OpenIn(shell).ConfirmRenameStageCommand.ExecuteAsync(null);
        await OpenIn(shell).ConfirmRenameStageCommand.ExecuteAsync(null);
        shell.Settle();
        Assert.Equal(["env:billing:release"], Tags(acme.Session));
        Assert.Equal(["env:billing:prod"], Tags(shell.Session));

        var project = OpenIn(shell);
        project.BeginRenameStage("staging");
        project.StageRenameTo = "qa";
        var path = acme.Session.VaultPath!;
        shell.Shell.Vaults!.LockAlone(acme);
        shell.Shell.CountWhenAVaultChanged();
        shell.Settle();
        await project.ConfirmRenameStageCommand.ExecuteAsync(null);

        using var reopened = ClaimedVault.Open(path, RenderedShell.Master);
        Assert.Contains("staging", ProjectCatalog.Read(reopened).Projects.Single(found => found.Name == "billing").Environments.Select(stage => stage.Name));
    });

    private static List<string?> Says(Visual holder) => [.. holder.GetVisualDescendants().OfType<TextBlock>().Where(text => text.IsEffectivelyVisible).Select(text => text.Text)];

    private static EnvProjectViewModel OpenIn(RenderedShell shell) => Assert.IsType<EnvSetsViewModel>(shell.Shell.Content).OpenProject!;

    private static TextBox Box(RenderedShell shell) => shell.Window.GetVisualDescendants().OfType<TextBox>().Single(input => input is { Name: "StageRenameBox", IsEffectivelyVisible: true });

    private static TextBox Begin(RenderedShell shell, string stage, int width = 1280)
    {
        var project = shell.OpenProject();
        shell.Window.Width = width;
        project.SelectedProfile = stage;
        shell.Frame();
        project.BeginRenameStage(stage);
        shell.Settle();
        return Box(shell);
    }

    private static void Retype(RenderedShell shell, TextBox box, string name)
    {
        box.SelectAll();
        WindowInput.Type(shell.Window, name);
    }

    private static void AssertKeyboard(RenderedShell shell, string stage, int width)
    {
        var focused = shell.Window.FocusManager!.GetFocusedElement();

        if (width == 1280)
        {
            Assert.Equal(stage, Assert.IsType<EnvProfileColumn>(Assert.IsType<ListBoxItem>(focused).DataContext).Name);
        }
        else
        {
            Assert.IsType<Button>(focused);
        }
    }

    private static List<string> Tags(AppVaultSession session) => session.Read(vault => vault.Tags(_resend)?.ToList() ?? [], []);

    private static void Seed(Vault vault)
    {
        vault.AddEntry(new VaultEntry { GroupPath = _resend.GroupPath, Title = _resend.Title });
        Assert.True(vault.SetFields(_resend, [new FieldWrite("RESEND_API_KEY", "re_1")]));
        Assert.True(vault.AddTag(_resend, "env:billing:prod"));
        ProjectVariables.Set(vault, "billing", "dev", "PORT", "80");
        ProjectVariables.Set(vault, "billing", "staging", "PORT", "qa-value");
        ProjectVariables.Set(vault, "billing", "prod", "PORT", "443");
    }
}
