using System.Xml.Linq;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.Theme.Tokens;
using Keypaste.Desktop.ViewModels.Items;
using Xunit;

namespace Keypaste.Desktop.Tests.Rendering;

/// <summary>
/// A shown secret is read character by character, so it is in the monospace wherever it is, where 0 and O, and 1, l and I, differ. Its dots
/// are all one width in one item, and a shown note reads as words. Every secret is one size, however long it is and whatever has the keyboard.
/// </summary>
[Trait("Level", "UI")]
public sealed class RevealedSecretFaceTests
{
    [Fact]
    public Task Every_secret_the_window_shows_is_in_the_monospace() => HeadlessSession.On(() =>
    {
        var item = new EntryName(string.Empty, "github");
        using var shell = new RenderedShell("keypaste-secret-face-", vault =>
        {
            vault.SetFields(item, [new FieldWrite("Recovery code", "Il1-O0"), new FieldWrite("Plan", "first line\nsecond line", Type: FieldType.Note)]);
            vault.EditItem(item, new ItemEdit { Notes = "first line\nsecond line" });
            vault.SetNoteHidden(item, "Plan", true);
            vault.SetNoteHidden(item, "Notes", true);
            vault.EditItem(item, new ItemEdit { Password = "Il1-O0-new", Notes = "another line" });
            using var generated = new SecretBuffer();
            generated.Append("Il1-O0-kept");
            vault.KeepGenerated(generated, vault.EntryUuid(item));
        });

        var detail = shell.OpenPane();
        shell.Settle();
        var password = shell.Named<RevealedValue>("CurrentPassword");
        Assert.Equal("KpSans", FaceOf(password));
        Check("the item", secrets: 5, notes: 2);

        detail.History.ToggleCommand.Press();
        detail.History.Selected = detail.History.Rows[0];
        shell.Settle();
        Check("history", secrets: 2, notes: 1);

        detail.EditCommand.Execute(null);
        shell.Settle();
        Assert.All(shell.Window.GetVisualDescendants().OfType<SecretEditor>().Where(editor => editor.IsEffectivelyVisible && !editor.Classes.Contains("notes-editor")), editor => Assert.Equal((Face("KpMono"), Token.Of<double>("KpFontSizeMono")), (editor.FontFamily, editor.FontSize)));
        detail.CancelCommand.Execute(null);
        shell.Settle();

        shell.OpenProject();
        shell.Settle();
        Check("a project", secrets: 1);

        shell.Shell.OpenGeneratorCommand.Execute(null);
        shell.Settle();
        Check("the generator", secrets: 1, named: "GeneratedValue");
        shell.Shell.CloseGeneratorCommand.Execute(null);

        shell.Shell.OpenGeneratorHistoryCommand.Execute(null);
        shell.Settle();
        Check("the generator's history", secrets: 1, named: "HistoryValue");
        shell.Shell.CloseGeneratorHistoryCommand.Execute(null);

        shell.OpenPane();
        Assert.IsType<EntriesViewModel>(shell.Shell.Content).DeleteCommand.Press();
        shell.Settle();
        var trash = shell.Show<TrashViewModel>(DestinationKind.Trash);
        trash.Selected = trash.Rows[0];
        shell.Settle();
        Check("Trash", secrets: 4, notes: 2);

        void Check(string where, int secrets, int notes = 0, string? named = null)
        {
            var cells = shell.Window.GetVisualDescendants().OfType<RevealedValue>().Where(cell => cell.IsEffectivelyVisible && cell.Source is not null && (named is null || cell.Name == named)).ToList();
            var shown = new List<(bool Note, string Face)>();

            foreach (var cell in cells)
            {
                var dots = FaceOf(cell);
                cell.BeginReveal();
                shell.Settle();
                Assert.True(cell.IsRevealed, $"{where} did not show a value");
                shown.Add((cell.Classes.Contains("note"), FaceOf(cell)));
                Assert.True(cell.RenderedFontSize == (cell.Classes.Contains("note") ? Token.Of<double>("KpFontSizeBody") : cell is SelectableReveal ? Token.Of<double>("KpGeneratorValueFontSize") : Token.Of<double>("KpFontSizeMono")), $"{where} showed {(cell.Classes.Contains("note") ? "a note" : "a secret")} at {cell.RenderedFontSize}");
                RevealedValue.HideShown();
                shell.Settle();
                Assert.Equal(dots, FaceOf(cell));
            }

            Assert.True((secrets, notes) == (shown.Count(cell => !cell.Note), shown.Count(cell => cell.Note)), $"{where} showed {string.Join(", ", shown)}");
            Assert.All(shown, cell => Assert.True(cell.Face == (cell.Note ? "KpSans" : "KpMono"), $"{where} showed a {(cell.Note ? "note" : "secret")} in {cell.Face}"));
        }
    });

    /// <summary>An item's hidden values are the same dots, as wide beside a machine name as beside words: the monospace's width only where machine names name them all.</summary>
    [Theory]
    [InlineData("login", "KpSans")]
    [InlineData("words", "KpSans")]
    [InlineData("noted", "KpSans")]
    [InlineData("variables-only", "KpMono")]
    public Task The_dots_of_one_item_are_all_one_width(string title, string face) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-mask-width-", vault =>
        {
            vault.AddEntry(new VaultEntry { Title = title, Password = title == "login" ? "Il1-O0" : string.Empty, Notes = title == "noted" ? "a line" : string.Empty });
            var item = new EntryName(string.Empty, title);
            vault.SetFields(item, [new FieldWrite("API_TOKEN", "Il1-O0"), new FieldWrite(title == "words" ? "Recovery code" : "DB_PASSWORD", "Il1-O0")]);

            if (title == "noted")
            {
                vault.SetNoteHidden(item, "Notes", true);
            }
        });

        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        entries.Selected = entries.Rows.OfType<EntryRow>().Single(row => row.Name.Title == title);
        shell.Settle();
        OneWidth("the item");

        entries.DeleteCommand.Press();
        shell.Settle();
        var trash = shell.Show<TrashViewModel>(DestinationKind.Trash);
        trash.Selected = trash.Rows.Single(row => row.DisplayTitle == title);
        shell.Settle();
        OneWidth("Trash");

        void OneWidth(string where)
        {
            var hidden = shell.Window.GetVisualDescendants().OfType<RevealedValue>().Where(cell => cell.IsEffectivelyVisible && cell.MaskedLength > 0).ToList();
            Assert.True(hidden.Count == (title is "login" or "noted" ? 3 : 2), $"{where} hides {hidden.Count} values");
            Assert.All(hidden, cell => Assert.True(FaceOf(cell) == face, $"{where} draws {title}'s dots in {FaceOf(cell)}"));
        }
    });

    /// <summary>What no window above opens, such as a card or a received share, takes its face from the same style: nothing else sets one, and only a note leaves it.</summary>
    [Fact]
    public Task One_style_gives_every_shown_secret_its_face() => HeadlessSession.On(() =>
    {
        var desktop = Path.Combine(RepoRoot(), "src", "Keypaste.Desktop");
        var files = Directory.GetFiles(desktop, "*.axaml", SearchOption.AllDirectories).Where(file => !file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)).ToDictionary(file => Path.GetFileName(file), XDocument.Load);

        Assert.Equal(["Groups.axaml", "Groups.axaml"], files.SelectMany(file => file.Value.Descendants().Where(element => element.Attributes().Any(attribute => attribute.Value == "ShownFontFamily" || attribute.Name.LocalName == "ShownFontFamily")).Select(_ => file.Key)));

        var cells = files.SelectMany(file => file.Value.Descendants().Where(element => element.Name.LocalName is "RevealedValue" or "SelectableReveal").Select(element => (File: file.Key, Classes: (string?)element.Attribute("Classes") ?? string.Empty))).ToList();
        Assert.NotEmpty(cells);
        var window = new Window { Width = 400, Height = 200 };
        window.Show();

        try
        {
            foreach (var (file, classes) in cells.Where(cell => !cell.Classes.Split(' ').Contains("note")))
            {
                var cell = new RevealedValue { Source = new Fixed() };
                cell.Classes.AddRange(classes.Split(' ', StringSplitOptions.RemoveEmptyEntries));
                window.Content = cell;
                RenderedShell.Drain();
                cell.BeginReveal();
                Assert.True((FaceOf(cell), cell.RenderedFontSize) == ("KpMono", Token.Of<double>("KpFontSizeMono")), $"{file} shows a secret with classes \"{classes}\" in {FaceOf(cell)} at {cell.RenderedFontSize}");
            }
        }
        finally
        {
            window.Close();
        }
    });

    private static string FaceOf(RevealedValue cell) => cell.RenderedFontFamily == Face("KpMono") ? "KpMono" : cell.RenderedFontFamily == Face("KpSans") ? "KpSans" : cell.RenderedFontFamily.ToString();

    private static FontFamily Face(string key) => (FontFamily)Avalonia.Application.Current!.FindResource(key)!;

    private static string RepoRoot()
    {
        var directory = AppContext.BaseDirectory;

        while (!File.Exists(Path.Combine(directory, "keypaste.app.slnx")))
        {
            directory = Path.GetDirectoryName(directory.TrimEnd(Path.DirectorySeparatorChar)) ?? throw new InvalidOperationException("Could not locate keypaste.app.slnx above " + AppContext.BaseDirectory);
        }

        return directory;
    }

    private sealed class Fixed : IRevealSource
    {
        public int MaskedLength => 6;

        public string? Reveal() => "Il1-O0";

        public void Conceal()
        {
        }
    }
}
