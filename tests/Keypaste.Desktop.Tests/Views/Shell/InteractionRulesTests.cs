using System.Text.RegularExpressions;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Desktop.ViewModels.Projects;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Shell;

/// <summary>The design system's interaction rules as the screens keep them: a field's label and error, a wait, the amber, and the menus.</summary>
[Trait("Level", "UI")]
public sealed partial class InteractionRulesTests
{
    private const string _github = "github";

    private static IEnumerable<T> Shown<T>(RenderedShell shell)
        where T : Control =>
        shell.Window.GetVisualDescendants().OfType<T>().Where(control => control.IsEffectivelyVisible);

    private static EntriesViewModel OpenGithub(RenderedShell shell)
    {
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        entries.Selected = entries.Rows.Single(row => row.Title == _github);
        RenderedShell.Drain();
        return entries;
    }

    private static string RepoRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "keypaste.app.slnx")))
            {
                return directory.FullName;
            }
        }

        throw new InvalidOperationException("the repository is not above the tests");
    }

    /// <summary>A secret field's accessible name can never follow what is typed, because every view names it with a fixed label.</summary>
    [Fact]
    public void Every_secret_field_is_named_by_a_fixed_label()
    {
        var views = Directory.GetFiles(Path.Combine(RepoRoot(), "src", "Keypaste.Desktop", "Views"), "*.axaml", SearchOption.AllDirectories);
        var fields = views.SelectMany(view => MaskedField().Matches(File.ReadAllText(view)).Select(field => (View: Path.GetFileName(view), field.Value))).ToList();

        Assert.NotEmpty(fields);
        Assert.All(fields.Except([Assert.Single(fields, IsNewItemsFieldValue)]), field => Assert.Matches(FixedName(), field.Value));
    }

    /// <summary>The one box called by its field's name as typed: <see cref="Controls.SecretsUntoldTests"/> types a secret into it and finds none of it told.</summary>
    private static bool IsNewItemsFieldValue((string View, string Value) field) =>
        field.View == "NewItemSheet.axaml"
        && field.Value.Contains("Sink=\"{Binding Secret}\"", StringComparison.Ordinal)
        && field.Value.Contains("AutomationProperties.Name=\"{Binding Spoken}\"", StringComparison.Ordinal);

    [Fact]
    public Task A_refused_pasted_line_says_why_in_its_preview_and_not_at_the_top_of_the_page() => HeadlessSession.On(async () =>
    {
        using var shell = new RenderedShell("keypaste-refused-line-");
        var project = shell.OpenProject();
        var page = Assert.IsType<EnvSetsViewModel>(shell.Shell.Content);

        shell.Clipboard.Plant("kpxc_note=value\n");
        await project.Paste.PasteCommand.ExecuteAsync(null);
        RenderedShell.Drain();

        var row = Assert.Single(project.Paste.Rows);
        Assert.True(row.IsRefused);
        Assert.NotEmpty(row.Change);
        Assert.False(project.Paste.ConfirmCommand.CanExecute(null));
        Assert.Null(page.Error);

        project.Paste.CancelCommand.Execute(null);
        Assert.False(project.Paste.IsPreviewing);
    });

    [Fact]
    public Task A_replacement_the_generator_cannot_make_says_so_under_its_field_and_not_at_the_top_of_the_page() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-replace-problem-");
        var project = shell.OpenProject();
        var page = Assert.IsType<EnvSetsViewModel>(shell.Shell.Content);
        project.BeginReplace(project.Variables[0]);
        RenderedShell.Drain();

        project.Generator.UseWords = true;
        project.Generator.Separator = "too long";
        project.GenerateIntoCommand.Press(project.ReplacementValue);
        RenderedShell.Drain();

        Assert.Equal(project.Generator.Error, shell.Named<TextBlock>("ReplaceProblem").Text);
        Assert.Null(page.Error);

        project.CancelReplaceCommand.Press();
        Assert.False(project.HasReplaceProblem);
    });

    [Fact]
    public Task Item_commands_are_off_while_the_pane_or_the_section_they_act_on_is_hidden() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-hidden-pane-");
        var entries = OpenGithub(shell);
        AppCommand Command(string header) => Flat(shell.Commands.Menus.SelectMany(menu => menu.Entries)).First(command => command.Header == header);
        string[] pane = ["Rotate", "Edit fields…", "Add field…", "Show history", "Copy password", "Copy website", "Copy reference", "Duplicate", "Share…"];

        Assert.All(pane, header => Assert.True(Command(header).CanRun(), $"{header} is off on an open item"));

        entries.BeginAddCommand.Press();
        RenderedShell.Drain();
        Assert.All(pane, header => Assert.False(Command(header).CanRun(), $"{header} is on behind New item's form"));
        entries.CancelAddCommand.Press();
        RenderedShell.Drain();

        entries.Detail!.EditCommand.Press();
        RenderedShell.Drain();
        Assert.All(new[] { "Add field…", "Add attachment…", "Show history" }, header => Assert.False(Command(header).CanRun(), $"{header} is on behind an edit"));
        entries.Detail.CancelCommand.Press();
    });

    private static IEnumerable<AppCommand> Flat(IEnumerable<AppMenuEntry> entries) =>
        entries.SelectMany(entry => entry switch
        {
            AppCommand command => [command],
            AppSubmenu submenu => Flat(submenu.Entries()),
            _ => Enumerable.Empty<AppCommand>(),
        });

    [Fact]
    public Task A_new_items_refusals_sit_under_their_fields() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-new-item-");
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        entries.BeginAddOfKindCommand.Press(ItemTemplate.ApiKey);
        RenderedShell.Drain();
        var form = entries.NewItem!;

        form.Title = "stripe";
        RenderedShell.Drain();

        Assert.Null(form.CreateAsync().Finish());
        Assert.True(form.HasKeyNameProblem);
        Assert.Empty(shell.Shell.Toasts.Shown);

        form.KeyName = "STRIPE_KEY";
        Assert.False(form.HasKeyNameProblem);

        Assert.Null(form.CreateAsync().Finish());
        RenderedShell.Drain();
        Assert.Equal("Type or paste the key's value.", shell.Named<TextBlock>("NewItemKeyValueProblem").Text);
        Assert.Empty(shell.Shell.Toasts.Shown);
    });

    /// <summary>A notice is a card at the window's foot, as a toast is, never amber; a problem says so with the danger mark (F.130).</summary>
    [Fact]
    public Task A_notice_draws_as_a_card_at_the_foot_never_amber() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-notes-");
        var entries = OpenGithub(shell);

        entries.Detail!.Attachments.AddDroppedAsync(Path.Combine(Path.GetDirectoryName(shell.Session.VaultPath!)!, "missing.txt")).Finish();
        shell.Frame();
        Assert.Contains("missing.txt", entries.Error, StringComparison.Ordinal);
        var failure = shell.Named<ToastBox>("EntriesError");
        Assert.True(failure.IsEffectivelyVisible);
        Assert.Contains(failure.GetVisualDescendants().OfType<KpIcon>(), icon => icon.IsEffectivelyVisible && icon.Icon == "alert-triangle");
        failure.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "Dismiss").Command!.Execute(null);
        Assert.Null(entries.Error);

        entries.DeleteCommand.Press();
        RenderedShell.Drain();

        var notices = shell.Named<StackPanel>("Notices").GetVisualDescendants().OfType<ToastBox>().ToList();
        Assert.All(notices, note => Assert.False(note.Background is Avalonia.Media.ISolidColorBrush { Color: { R: 0xF2, G: 0xB5, B: 0x44 } }, "a notice is tinted amber"));
        Assert.Contains(notices, note => note.IsEffectivelyVisible);
        Assert.Contains(notices, note => note == failure);
    });

    [Fact]
    public Task The_lock_screens_password_has_a_label_above_it_and_is_named_for_its_purpose() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-lock-label-");
        shell.PressLock();
        RenderedShell.Drain();

        var password = shell.Named<MaskedInput>("Password");

        Assert.Equal("Master password", shell.Named<TextBlock>("PasswordLabel").Text);
        Assert.Equal("Master password", AutomationProperties.GetName(password));
        Assert.Empty(LabelledFields.Problems(shell.Window));
    });

    [GeneratedRegex(@"<ctl:MaskedInput\b[^>]*>", RegexOptions.Singleline)]
    private static partial Regex MaskedField();

    [GeneratedRegex(@"AutomationProperties\.Name=""\{x:Static res:Strings\.\w+\}""")]
    private static partial Regex FixedName();
}
