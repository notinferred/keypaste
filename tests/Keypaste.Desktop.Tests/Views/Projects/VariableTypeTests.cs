using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Projects;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Projects;

/// <summary>A stage's table names the type Core gives a variable, and shows its value only where Core does.</summary>
[Collection(nameof(ScreenDrawing))]
[Trait("Level", "UI")]
public sealed class VariableTypeTests
{
    private const string _guessedPlain = "support-guessed@acme.dev";
    private const string _chosenPlain = "news-chosen@acme.dev";

    /// <summary>The table names the type that decides, and shows a value exactly where Core does.</summary>
    [Theory]
    [InlineData(FieldType.Text, false, FieldType.Text, "Text", true)]
    [InlineData(FieldType.Url, false, FieldType.Url, "URL", true)]
    [InlineData(FieldType.Email, false, FieldType.Email, "Email", true)]
    [InlineData(FieldType.Date, false, FieldType.Date, "Date", true)]
    [InlineData(FieldType.Checkbox, false, FieldType.Checkbox, "Checkbox", true)]
    [InlineData(FieldType.Note, false, FieldType.Note, "Note", true)]
    [InlineData(FieldType.Secret, true, FieldType.Secret, "Secret", false)]
    [InlineData(FieldType.PrivateKey, true, FieldType.PrivateKey, "Private key", false)]
    [InlineData(FieldType.Reference, false, FieldType.Reference, "Reference", false)]
    // The file protects it.
    [InlineData(FieldType.Text, true, FieldType.Secret, "Secret", false)]
    [InlineData(FieldType.Text, true, FieldType.Text, "Text", false)]
    // This computer last recorded a stricter type than the file holds.
    [InlineData(FieldType.Text, false, FieldType.Secret, "Secret", false)]
    [InlineData(FieldType.Email, false, FieldType.PrivateKey, "Private key", false)]
    public void The_table_says_what_core_answers(FieldType stored, bool isProtected, FieldType decides, string name, bool shows) =>
        Assert.Equal(new VariableType(name, shows), VariableType.Of(new EntryField("NAME", isProtected, IsReadOnly: false) { Type = stored }, decides, ItemKind.None));

    [Fact]
    public void A_file_is_named_and_never_shown() =>
        Assert.Equal(new VariableType("File", false), VariableType.Of(null, FieldType.File, ItemKind.None));

    /// <summary>A shown value of several lines keeps to its row's one line.</summary>
    [Fact]
    public Task A_shown_value_of_several_lines_stays_on_one_line() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-variable-type-lines-", vault =>
            Assert.Null(new EnvStore(vault).Set("billing", "dev", "MOTD", "first\nsecond", type: FieldType.Note).Refusal));
        var project = shell.OpenProject();
        shell.Settle();

        Assert.Equal(("Note", "first second"), (Variable(project, "MOTD").Type.Name, Variable(project, "MOTD").ShownValue));
    });

    [Fact]
    public Task An_imported_value_shows_only_where_its_guess_is_plain() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-variable-type-", Seed);
        var project = shell.OpenProject();
        shell.Settle();

        Assert.Equal(("Email", false), Said(project, "SUPPORT_EMAIL"));
        Assert.Equal(("Secret", true), Said(project, "STRIPE_KEY"));
        Assert.Equal(("Email", false), Said(project, "NEWSLETTER_FROM"));
        Assert.Equal(("Secret", true), Said(project, "RESEND_API_KEY"));
        Assert.Equal(("Reference", true), Said(project, "REPLY_TO"));

        Assert.Null(Variable(project, "STRIPE_KEY").ShownValue);
        Assert.Null(Variable(project, "REPLY_TO").ShownValue);
        Assert.Equal([_chosenPlain, _guessedPlain], Texts(shell).Where(text => text.Contains("@acme.dev", StringComparison.Ordinal)).Order(StringComparer.Ordinal));
        Assert.Equal(["Email", "Email", "Reference", "Secret", "Secret"], Rests(shell).Select(rest => rest.Text!).Order(StringComparer.Ordinal));
        Assert.DoesNotContain(Spoken(shell.Window), said => said.Contains("re_demo", StringComparison.Ordinal));

        // A plain value has nothing to reveal.
        Assert.False(Cell(shell, "NEWSLETTER_FROM").RevealToggle.IsVisible);
        Assert.False(Cell(shell, "SUPPORT_EMAIL").RevealToggle.IsVisible);
        Assert.True(Cell(shell, "STRIPE_KEY").RevealToggle.IsVisible);
    });

    [Fact]
    public Task A_shown_value_follows_a_replace_and_a_hidden_one_stays_hidden() => HeadlessSession.On(async () =>
    {
        using var shell = new RenderedShell("keypaste-variable-type-replace-", Seed);
        var project = shell.OpenProject();

        await Replace("NEWSLETTER_FROM", "team@acme.dev");
        await Replace("SUPPORT_EMAIL", "other@acme.dev");
        await Replace("RESEND_API_KEY", "re_other");
        shell.Settle();

        Assert.Equal("team@acme.dev", Variable(project, "NEWSLETTER_FROM").ShownValue);
        Assert.Equal("other@acme.dev", Variable(project, "SUPPORT_EMAIL").ShownValue);
        Assert.Null(Variable(project, "RESEND_API_KEY").ShownValue);
        Assert.Equal(["other@acme.dev", "team@acme.dev"], Texts(shell).Where(text => text.Contains("@acme.dev", StringComparison.Ordinal)).Order(StringComparer.Ordinal));
        Assert.DoesNotContain("re_other", Texts(shell));

        async Task Replace(string key, string value)
        {
            project.BeginReplace(Variable(project, key));

            foreach (var character in value)
            {
                project.ReplacementValue.Type(character);
            }

            await project.ConfirmReplaceCommand.ExecuteAsync(null);
        }
    });

    /// <summary>The types stand in one column at the rows' end, give their place to the actions of the row pointed at, and move nothing.</summary>
    [Theory]
    [InlineData(1280)]
    [InlineData(720)]
    public Task The_types_stand_in_one_column_and_give_way_to_the_actions(double width) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-variable-type-column-", Seed);
        shell.OpenProject();
        shell.Window.Width = width;
        shell.Settle();
        var rests = Rests(shell);
        Assert.Equal(5, rests.Count);
        Assert.Single(rests.Select(rest => rest.TranslatePoint(default, shell.Window)!.Value.X).Distinct());

        var cell = Cell(shell, "RESEND_API_KEY");
        var type = rests.Single(rest => rest.FindAncestorOfType<CopyableValue>() == cell);
        var masked = cell.GetVisualDescendants().OfType<RevealedValue>().Single();
        var before = (masked.Bounds, type.Bounds);
        Assert.Equal((1d, false), (type.Opacity, HoverActions.GetActive(cell)));

        shell.Hover(cell);
        shell.Frame();

        Assert.Equal((0d, true), (type.Opacity, HoverActions.GetActive(cell)));
        Assert.Equal(before, (masked.Bounds, type.Bounds));
        Assert.All(rests.Where(rest => rest != type), rest => Assert.Equal(1, rest.Opacity));
    });

    /// <summary>A shown value longer than its cell ends in an ellipsis rather than being cut, with the row pointed at too.</summary>
    [Theory]
    [InlineData(1280)]
    [InlineData(720)]
    public Task A_long_shown_value_ends_in_an_ellipsis(double width) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-variable-type-long-", vault =>
            Assert.Null(new EnvStore(vault).Set("billing", "dev", "CALLBACK_URL", "https://app.acme.dev/" + string.Concat(Enumerable.Repeat("orders/", 30)), type: FieldType.Url).Refusal));
        shell.OpenProject();
        shell.Window.Width = width;
        shell.Settle();
        var cell = Cell(shell, "CALLBACK_URL");
        var value = cell.GetVisualDescendants().OfType<SelectableValueText>().Single();
        AssertEnds();

        shell.Hover(cell);
        shell.Frame();
        AssertEnds();

        void AssertEnds()
        {
            Assert.True(value.TextLayout.TextLines[^1].HasCollapsed);
            Assert.InRange(value.TextLayout.Width, 1, cell.Bounds.Width);
        }
    });

    private static EnvVariableRow Variable(EnvProjectViewModel project, string key) => project.Variables.Single(row => row.Key == key);

    private static (string Type, bool Hidden) Said(EnvProjectViewModel project, string key) => (Variable(project, key).Type.Name, Variable(project, key).IsHidden);

    private static CopyableValue Cell(RenderedShell shell, string key) =>
        shell.Window.GetVisualDescendants().OfType<CopyableValue>().Single(cell => cell is { Name: "CopyVariable", IsEffectivelyVisible: true } && cell.Subject == key);

    private static List<TextBlock> Rests(RenderedShell shell) =>
        [.. shell.Window.GetVisualDescendants().OfType<TextBlock>().Where(text => text is { Name: "RestWords", IsEffectivelyVisible: true })];

    private static List<string> Texts(RenderedShell shell) => [.. shell.Window.GetVisualDescendants().OfType<TextBlock>().Select(text => text.Text ?? string.Empty)];

    private static IEnumerable<string> Spoken(Control root) =>
        root.GetVisualDescendants().OfType<Control>().SelectMany(control => new[]
        {
            ControlAutomationPeer.CreatePeerForElement(control).GetName(), AutomationProperties.GetName(control), AutomationProperties.GetHelpText(control), ToolTip.GetTip(control) as string,
        }).OfType<string>();

    private static void Seed(Vault vault)
    {
        var store = new EnvStore(vault);
        Assert.Null(store.Set("billing", "dev", "SUPPORT_EMAIL", _guessedPlain).Refusal);
        Assert.Null(store.Set("billing", "dev", "NEWSLETTER_FROM", _chosenPlain, type: FieldType.Email).Refusal);
        Assert.Null(store.Set("billing", "dev", "RESEND_API_KEY", "re_demo", type: FieldType.Secret).Refusal);
        vault.AddEntry(new VaultEntry { Title = "Mail", Url = "https://mail.acme.dev", Username = "reply@acme.dev" });
        var mail = vault.ReadEntries().Single(entry => entry.Title == "Mail");
        Assert.Null(store.Set("billing", "dev", "REPLY_TO", FieldReferences.To(EntryName.Of(mail) with { Uuid = mail.Uuid }, "username")).Refusal);
    }
}
