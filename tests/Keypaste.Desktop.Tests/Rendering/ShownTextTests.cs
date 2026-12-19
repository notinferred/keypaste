using Avalonia.VisualTree;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.ViewModels.Generator;
using Keypaste.Desktop.ViewModels.Items;
using Xunit;

namespace Keypaste.Desktop.Tests.Rendering;

/// <summary>
/// The text written beside each drawn frame: what the window shows, a hidden value as its dots and never its characters, since the
/// file sits beside the frame wherever the frame goes.
/// </summary>
[Trait("Level", "UI")]
public sealed class ShownTextTests
{
    [Fact]
    public Task A_frames_text_holds_its_names_and_dots_but_no_hidden_value() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-shown-text-");
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        entries.Selected = entries.Rows.Single(row => row.Title == "github");
        RenderedShell.Drain();
        shell.Frame();

        var runs = ShownText.Runs(shell.Window);

        Assert.Contains("API_TOKEN", runs);

        // The file gives each run its font size and where it starts, in pixels, after tabs, for the gate to compare with the drawing's.
        Assert.Matches(@"^API_TOKEN\t\d+(\.\d+)?\t\d+\t\d+$", ShownText.Lines(shell.Window).First(line => line.StartsWith("API_TOKEN\t", StringComparison.Ordinal)));
        Assert.Contains(runs, run => run.Length > 0 && run.All(character => character == '•'));
        Assert.DoesNotContain(runs, run => RenderedShell.Secrets.Where(secret => secret != RenderedShell.PlainFieldValue).Any(secret => run.Contains(secret, StringComparison.Ordinal)));
    });

    /// <summary>A value revealed on screen is drawn in the clear, yet the frame's text keeps no character of it.</summary>
    [Fact]
    public Task A_revealed_values_frame_keeps_none_of_it() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-shown-text-revealed-");
        var (cell, value) = shell.Open("field");
        cell.BeginReveal();
        RenderedShell.Drain();
        Assert.True(cell.IsRevealed);

        var runs = ShownText.Runs(shell.Window);

        Assert.DoesNotContain(runs, run => run.Contains(value, StringComparison.Ordinal));
        Assert.DoesNotContain(runs, run => RenderedShell.Secrets.Where(secret => secret != RenderedShell.PlainFieldValue).Any(secret => run.Contains(secret, StringComparison.Ordinal)));
        cell.EndReveal();
    });

    /// <summary>A secret being edited shows what is typed while it holds the caret; the frame's text writes it as its dots, never the stored value or the typed one.</summary>
    [Fact]
    public Task An_edited_secrets_frame_keeps_neither_the_stored_nor_the_typed_value() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-shown-text-editing-");
        var editor = shell.OpenEditor("ReplacementPassword");
        editor.Sink!.Clear();
        WindowInput.Type(shell.Window, "typed-9f3c");
        RenderedShell.Drain();
        Assert.True(editor.ShowsValue, "the editor hides what is typed, so the case reads nothing");

        var runs = ShownText.Runs(shell.Window);

        // The editor is read, as its dots: one per character it holds, the typed value nowhere.
        Assert.Contains(new string('•', "typed-9f3c".Length), runs);
        Assert.DoesNotContain(runs, run => run.Contains("typed-9f3c", StringComparison.Ordinal));
        Assert.DoesNotContain(runs, run => run.Contains(RenderedShell.Current, StringComparison.Ordinal));
    });

    /// <summary>A new item's empty password writes its placeholder; once a value is typed, its dots, never the value.</summary>
    [Fact]
    public Task An_empty_secret_fields_frame_holds_its_placeholder_and_a_typed_one_only_its_dots() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-shown-text-new-item-");
        var password = shell.OpenField("NewEntryPassword");

        Assert.Contains(Keypaste.Desktop.Resources.Strings.TypeOrGenerateOne, ShownText.Runs(shell.Window));

        password.Focus();
        WindowInput.Type(shell.Window, "typed-4e1b");
        RenderedShell.Drain();
        var runs = ShownText.Runs(shell.Window);

        Assert.DoesNotContain(Keypaste.Desktop.Resources.Strings.TypeOrGenerateOne, runs);
        Assert.Contains(new string('•', "typed-4e1b".Length), runs);
        Assert.DoesNotContain(runs, run => run.Contains("typed-4e1b", StringComparison.Ordinal));
    });

    /// <summary>Details' generated passwords, one of them revealed: the frame's text names the table and keeps none of them.</summary>
    [Fact]
    public Task A_frame_of_generated_passwords_keeps_none_of_them() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-shown-text-generated-");
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        entries.Selected = entries.Rows.Single(row => row.Title == "github");
        RenderedShell.Drain();
        var detail = entries.Detail!;
        detail.GeneratePasswordCommand.Execute(null);
        var generated = detail.NewPasswordGenerator!.Reveal()!;
        detail.NewPasswordGenerator!.UseCommand.Press();
        detail.KeepCommand.Press();
        RenderedShell.Drain();
        Assert.Single(detail.GeneratedPasswords);
        var cell = shell.Window.GetVisualDescendants().OfType<RevealedValue>().Single(value => value.DataContext is GeneratedPasswordRow);
        cell.BeginReveal();
        RenderedShell.Drain();
        Assert.True(cell.IsRevealed);

        var runs = ShownText.Runs(shell.Window);

        Assert.Contains(runs, run => run.StartsWith("Generated ", StringComparison.Ordinal));
        Assert.DoesNotContain(runs, run => run.Contains(generated, StringComparison.Ordinal));
        cell.EndReveal();
    });
}
