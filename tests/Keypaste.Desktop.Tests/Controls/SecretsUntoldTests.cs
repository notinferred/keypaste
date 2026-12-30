using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Core.Internal;
using Keypaste.Core.Online;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.Tests.Session;
using Keypaste.Desktop.Tests.ViewModels.Items;
using Keypaste.Desktop.Tests.ViewModels.Projects;
using Keypaste.Desktop.Tests.Views.Cards;
using Keypaste.Desktop.ViewModels.Cards;
using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Desktop.ViewModels.Security;
using Keypaste.Desktop.ViewModels.Sheets;
using Keypaste.Desktop.ViewModels.Vaults;
using Keypaste.Desktop.Views.Cards;
using Keypaste.Desktop.Views.Sheets;
using Xunit;
using Xunit.Sdk;

namespace Keypaste.Desktop.Tests.Controls;

/// <summary>
/// No secret typed into any box of the app, nor any an eye shows, reaches assistive technology in a name, a help text, a placeholder, a value
/// or a line of text: before it is typed, while it is, once it is there, hidden or shown, and after it is cleared.
/// </summary>
/// <remarks>
/// Each place names the boxes and values it draws, and every one the views declare has a place, so a new one fails here until it is swept.
/// This is what lets a box take its name from its field: <see cref="Views.Shell.InteractionRulesTests"/> holds the others to a fixed one.
/// </remarks>
[Trait("Level", "UI")]
public sealed class SecretsUntoldTests
{
    // No three of its characters stand together in any word, name or number the app draws, nor in the random name of a temporary folder, which has no "~"; Windows shortens one to end in "~1". A "~" also stays itself in an encoded address.
    private const string _typed = "zq~Kw~Xv~Jp~Tn~uY~8";
    private const string _stored = "wQ~zX~7R~2V~9h~q6~Zd";
    private const string _older = "yG~vK~3P~8W~5k~z0~Fs";
    private const string _hiddenNote = "xB~nH~9D~4L~7p~v2~Mc";

    private static readonly EntryName _item = new(string.Empty, "vault item");

    /// <summary>Every place that draws a box or a value an eye shows, and those it is there for.</summary>
#pragma warning disable CA2000 // The place keeps what it opens and lets go of it.
    private static readonly Dictionary<string, (Func<Kept, Task<TopLevel>> Open, string[] Draws)> _places = new(StringComparer.Ordinal)
    {
        ["unlock"] = (kept => OnUnlock(kept, "Password"), ["UnlockForm.Password"]),
        ["restore a backup"] = (kept => OnUnlock(kept, "BackupPassword"), ["UnlockForm.BackupPassword"]),
        ["create a vault"] = (kept => OnUnlock(kept, "NewPassword"), ["UnlockForm.NewPassword", "UnlockForm.ConfirmPassword"]),
        ["change the master password"] = (kept => InField(kept, "CurrentPassword"), ["SettingsView.CurrentPassword", "SettingsView.AccessNewPassword", "SettingsView.AccessConfirmPassword"]),
        ["new login"] = (NewLogin, ["NewItemSheet.NewEntryPassword", "NewItemSheet.NewItemOneTimeCode", "NewItemSheet.MaskedInput[bare lines]"]),
        ["new API key"] = (kept => InField(kept, "NewItemKeyValue"), ["NewItemSheet.NewItemKeyValue"]),
        ["new database"] = (NewDatabase, ["DatabaseFormView.DatabasePassword", "DatabaseFormView.DatabaseOptions", "DatabaseFormView.DatabaseAddressFull"]),
        ["a database's address by hand"] = (AddressByHand, ["DatabaseFormView.DatabaseAddressByHand"]),
        ["a database"] = (kept => Task.FromResult(Item(kept, new EntryName(string.Empty, "orders db")).Window), ["EntriesView.ItemAddressFull"]),
        ["lines pasted in an item"] = (PastedLines, ["PastedLinesView.SecretEditor[in-place]"]),
        ["edit an item"] = (kept => Editing(kept, _item), ["EntriesView.EditedFieldValue", "EntriesView.ReplacementPassword", "EntriesView.DraftNotes"]),
        ["edit a card"] = (kept => Editing(kept, new EntryName(string.Empty, "visa")), ["EntriesView.TemplateFieldValue"]),
        ["one-time code's setup"] = (SettingTotp, ["EntriesView.NewTotp"]),
        ["an item"] = (kept => Task.FromResult(Item(kept).Window), ["EntriesView.RevealedValue[lines]", "EntriesView.RevealedValue[lines note]", "EntriesView.GeneratedPasswordValue"]),
        ["an earlier version"] = (EarlierVersion, ["EntriesView.RevisionPassword", "EntriesView.RevisionHiddenNotes"]),
        ["a deleted item"] = (Deleted, ["TrashView.RevealedValue[lines]"]),
        ["the generator"] = (kept => InShell(kept, shell => shell.Shell.OpenGeneratorCommand.Execute(null)), ["GeneratorWindow.GeneratedValue"]),
        ["the generator's history"] = (kept => InShell(kept, shell => shell.Shell.OpenGeneratorHistoryCommand.Execute(null)), ["GeneratorHistoryView.HistoryValue"]),
        ["share with a passphrase typed"] = (kept => Sharing(kept, SharePassphraseChoice.Typed), ["ShareDialogView.TypedPassphrase"]),
        ["share with a passphrase generated"] = (kept => Sharing(kept, SharePassphraseChoice.Generated), ["ShareDialogView.GeneratedPassphrase"]),
        ["a share made"] = (Shared, ["ShareDialogView.SharedLink", "ShareDialogView.SharedPassphrase"]),
        ["a share's passphrase"] = (kept => Received(kept, "correct horse battery staple now"), ["ReceiveShareView.ReceivePassphrase"]),
        ["a share received"] = (kept => Received(kept, null), ["ReceiveShareView.ReceivedSecret"]),
        ["import a vault"] = (Importing, ["KdbxImportView.ImportPassword"]),
        ["a new key"] = (kept => InShell(kept, shell => shell.OpenProject().Table.AddKey("NEW_SECRET")), ["TableNewKey.SecretEditor[table-input]"]),
        ["a project's value being typed"] = (kept => InShell(kept, shell => shell.OpenEditor("CellEditor")), ["TableEditor.CellEditor"]),
        ["a project"] = (kept => InShell(kept, shell => shell.OpenProject()), ["TableCellView.RevealedValue[]"]),
        ["a project's changes"] = (kept => InShell(kept, Changes), ["TableValueView.RevealedValue[]"]),
        ["unlock card"] = (UnlockCard, ["UnlockCardWindow.Password"]),
        ["a value an agent asks to add"] = (AgentCard, ["AgentCardWindow.ValueInput"]),
    };
#pragma warning restore CA2000

    public static TheoryData<string> Places => [.. _places.Keys];

    [Fact]
    public void Every_box_and_shown_value_of_the_app_has_a_place_that_sweeps_it()
    {
        Assert.Empty(SecretControls.MadeInCode);
        Assert.Equal(
            SecretControls.Declared.Select(declared => declared.Key).Distinct().Order(StringComparer.Ordinal),
            _places.Values.SelectMany(place => place.Draws).Distinct().Order(StringComparer.Ordinal));
    }

    /// <summary>A screen shows the path of the vault, so a folder's random letters and digits must never make up part of a secret.</summary>
    [Theory]
    [InlineData(_typed)]
    [InlineData(_stored)]
    [InlineData(_older)]
    [InlineData(_hiddenNote)]
    public void No_part_of_a_secret_can_be_in_a_temporary_folder_s_name(string secret)
    {
        Assert.DoesNotContain("~1", secret, StringComparison.Ordinal);
        Assert.All(Enumerable.Range(0, secret.Length - 2), start => Assert.Contains('~', secret.Substring(start, 3)));
    }

    [Theory]
    [MemberData(nameof(Places))]
    public Task Nothing_typed_or_shown_in_a_place_reaches_assistive_technology(string place) => HeadlessSession.On(async () =>
    {
        using var kept = new Kept();
        var window = await _places[place].Open(kept);
        WindowInput.Drain();
        var boxes = SecretControls.DrawnIn(window, SecretControls.IsBox);
        var shown = SecretControls.DrawnIn(window, SecretControls.IsRevealed);
        Assert.Empty(_places[place].Draws.Except(boxes.Concat(shown).Select(drawn => drawn.Declared.Key)));

        // A kept address's rows only show what it says.
        foreach (var (box, declared) in boxes.Where(box => box.Control.IsEffectivelyEnabled))
        {
            Typed(window, box, declared, kept.TakesKeys);
        }

        // Typing can draw a value anew, as a project's cell does.
        shown = SecretControls.DrawnIn(window, SecretControls.IsRevealed);
        Assert.Empty(_places[place].Draws.Except(boxes.Concat(shown).Select(drawn => drawn.Declared.Key)));
        Revealed(window, shown);
    });

    /// <summary>New item's box is called by its field's name, read again as the field is renamed or its type changes with the secret in it, and says only that name.</summary>
    [Fact]
    public Task A_new_field_s_box_says_its_name_and_no_part_of_the_secret_in_it() => HeadlessSession.On(async () =>
    {
        using var kept = new Kept();
        var window = await _places["new login"].Open(kept);
        var box = SecretControls.DrawnIn(window, SecretControls.IsBox).Single(drawn => drawn.Declared.Name.Length == 0).Control;
        var field = (NewItemCustomField)box.DataContext!;
        WindowInput.Reveal(window, box);
        WindowInput.Click(window, box);
        WindowInput.Type(window, _typed);
        Assert.Equal(_typed.Length, Length(box));

        foreach (var name in new[] { "API key", "Recovery", string.Empty })
        {
            field.Name = name;
            WindowInput.Drain();
            Assert.Equal(name.Length > 0 ? name : field.Kind, ControlAutomationPeer.CreatePeerForElement(box).GetName());
            SecretControls.AssertNoneTold(window, _typed, 3);
        }

        field.TypeChoice = FieldTypeChoice.Of(FieldType.PrivateKey);
        WindowInput.Drain();
        Assert.Equal(_typed.Length, field.Secret.MaskedLength);
        SecretControls.AssertNoneTold(window, _typed, 3);
    });

    /// <summary>An address pasted in New item fills the boxes under it, and its password reaches neither one that is read nor the address shown.</summary>
    [Theory]
    [InlineData($"postgres://app:{_typed}@db.acme.dev:5432/shop")]
    [InlineData($"postgres://app@db.acme.dev:5432/shop?password={_typed}")]
    public Task A_connection_string_s_password_reaches_no_box_that_is_read(string connection) => HeadlessSession.On(async () =>
    {
        using var kept = new Kept();
        var window = await _places["new database"].Open(kept);
        await kept.PressPasteAsync(window, connection);

        Assert.Contains(AutomationSurface.Of((Control)window), told => told.Text == "db.acme.dev");
        SecretControls.AssertNoneTold(window, _typed, 3);
    });

    /// <summary>The sweep finds a secret put on purpose where assistive technology looks, in each sort of box, so its silence elsewhere means something.</summary>
    [Theory]
    [InlineData("new login", "NewItemSheet.MaskedInput[bare lines]", "name")]
    [InlineData("new login", "NewItemSheet.MaskedInput[bare lines]", "part of a name")]
    [InlineData("new login", "NewItemSheet.NewEntryPassword", "placeholder")]
    [InlineData("edit an item", "EntriesView.EditedFieldValue", "name")]
    [InlineData("edit an item", "EntriesView.DraftNotes", "help")]
    [InlineData("edit a card", "EntriesView.TemplateFieldValue", "tooltip")]
    [InlineData("unlock", "UnlockForm.Password", "status")]
    [InlineData("a value an agent asks to add", "AgentCardWindow.ValueInput", "text")]
    [InlineData("import a vault", "KdbxImportView.ImportPassword", "value")]
    [InlineData("a project's value being typed", "TableEditor.CellEditor", "name")]
    public Task A_typed_secret_put_where_assistive_technology_looks_is_found(string place, string key, string where) => HeadlessSession.On(async () =>
    {
        using var kept = new Kept();
        var window = await _places[place].Open(kept);
        WindowInput.Drain();
        var (box, declared) = SecretControls.DrawnIn(window, SecretControls.IsBox).First(drawn => drawn.Declared.Key == key);

        var found = Assert.ThrowsAny<XunitException>(() => Typed(window, box, declared, kept.TakesKeys, () => Plant(box, where)));

        Assert.EndsWith("gives assistive technology part of a secret", found.Message, StringComparison.Ordinal);
        TestContext.Current.TestOutputHelper?.WriteLine($"{key}, {where}: {found.Message}");
    });

    /// <summary>A value shown as ordinary text rather than drawn, which assistive technology reads, is found in each sort of place.</summary>
    [Theory]
    [InlineData("an item")]
    [InlineData("a deleted item")]
    public Task A_shown_secret_drawn_as_ordinary_text_is_found(string place) => HeadlessSession.On(async () =>
    {
        using var kept = new Kept();
        var window = await _places[place].Open(kept);
        WindowInput.Drain();
        var shown = SecretControls.DrawnIn(window, SecretControls.IsRevealed);

        var found = Assert.ThrowsAny<XunitException>(() => Revealed(window, shown, cell => Beside(cell, new TextBlock { Text = cell.Rendered })));

        Assert.EndsWith("gives assistive technology part of a secret", found.Message, StringComparison.Ordinal);
        TestContext.Current.TestOutputHelper?.WriteLine($"{place}: {found.Message}");
    });

    private static void Typed(TopLevel window, Control box, DeclaredSecret declared, Action takesKeys, Action? planted = null)
    {
        var editor = box as SecretEditor ?? ((MaskedInput)box).Editor!;
        SecretControls.AssertNoneTold(window, _typed, 3);

        // A line pasted in several is read and not typed in, so it holds the secret already.
        if (!editor.Focusable)
        {
            SecretControls.AssertNoneTold(window, _stored, 3);
            HiddenAndBack(window, _stored, takesKeys);
            return;
        }

        (box as MaskedInput)?.Sink?.Clear();
        editor.Sink?.Clear();
        WindowInput.Reveal(window, box);
        WindowInput.Click(window, box);
        Assert.True(editor.IsFocused, $"{declared.Key} did not take the keyboard");

        WindowInput.Type(window, _typed[..4]);
        SecretControls.AssertNoneTold(window, _typed, 3);
        WindowInput.Type(window, _typed[4..]);
        Assert.Equal(_typed.Length, Length(box));
        planted?.Invoke();
        SecretControls.AssertNoneTold(window, _typed, 3);
        HiddenAndBack(window, _typed, takesKeys);

        if (box.GetVisualDescendants().OfType<RevealedValue>().FirstOrDefault(cell => cell.Source is not null) is { } cell)
        {
            cell.BeginReveal();
            WindowInput.Drain();
            Assert.Equal(_typed, cell.Rendered);
            SecretControls.AssertNoneTold(window, _typed, 3);
            cell.EndReveal();
        }

        WindowInput.Backspace(window, 3);
        SecretControls.AssertNoneTold(window, _typed, 3);
        WindowInput.Backspace(window, _typed.Length);
        SecretControls.AssertNoneTold(window, _typed, 3);
    }

    private static void Revealed(TopLevel window, IReadOnlyList<(Control Control, DeclaredSecret Declared)> shown, Action<RevealedValue>? planted = null)
    {
        var eyes = window.GetVisualDescendants().OfType<RevealButton>().Where(eye => eye.IsEffectivelyVisible && eye.FindAncestorOfType<MaskedInput>() is null).ToHashSet();
        Told();

        foreach (var (cell, declared) in shown.Select(drawn => ((RevealedValue)drawn.Control, drawn.Declared)))
        {
            cell.BeginReveal();
            WindowInput.Drain();
            Assert.True(cell.IsRevealed, $"{declared.Key} did not show");
            Assert.NotEmpty(cell.Rendered);
            eyes.RemoveWhere(eye => eye.IsShowing);
            planted?.Invoke(cell);
            Told();

            // Half of it at a time, since a link starts as every link does; a database's address shows all but its secrets, which Told looks for.
            if (declared.Key != "DatabaseFormView.DatabaseAddressFull")
            {
                SecretControls.AssertNoneTold(window, cell.Rendered, (cell.Rendered.Length + 1) / 2);
            }

            cell.EndReveal();
            WindowInput.Drain();
            Told();
        }

        Assert.True(eyes.Count == 0, $"{eyes.Count} eye(s) show something no value here draws: {string.Join(", ", eyes.Select(eye => eye.Subject))}");

        void Told()
        {
            foreach (var secret in new[] { _stored, _older, _hiddenNote })
            {
                SecretControls.AssertNoneTold(window, secret, 3);
            }
        }
    }

    private static void HiddenAndBack(TopLevel window, string secret, Action takesKeys)
    {
        WindowInput.Deactivate((Window)window);
        SecretControls.AssertNoneTold(window, secret, 3);
        ((Window)window).Activate();
        WindowInput.Drain();
        takesKeys();
        WindowInput.Drain();
        SecretControls.AssertNoneTold(window, secret, 3);
    }

    private static int Length(Control box) => box is SecretEditor editor ? editor.Sink!.Length : ((MaskedInput)box).MaskedLength;

    private static void Plant(Control box, string where)
    {
        Control told = box is MaskedInput input && where is "name" or "part of a name" ? input : box;

        switch (where)
        {
            case "name":
                AutomationProperties.SetName(told, $"API key {_typed}");
                break;

            case "part of a name":
                AutomationProperties.SetName(told, $"API key, ends in {_typed[^3..]}");
                break;

            case "help":
                AutomationProperties.SetHelpText(box, _typed);
                break;

            case "tooltip":
                ToolTip.SetTip(box, _typed);
                break;

            case "status":
                AutomationProperties.SetItemStatus(box, _typed);
                break;

            case "placeholder":
                ((MaskedInput)box).PlaceholderText = _typed;
                break;

            case "value":
                Beside(box, new TextBox { Text = _typed });
                break;

            default:
                Beside(box, new TextBlock { Text = _typed });
                break;
        }

        WindowInput.Drain();
    }

    private static void Beside(Control control, Control added)
    {
        control.GetVisualAncestors().OfType<Panel>().First().Children.Add(added);
        WindowInput.Drain();
    }

#pragma warning disable CA2000 // The place keeps what it opens and lets go of it.
    private static async Task<TopLevel> OnUnlock(Kept kept, string name)
    {
        var screen = kept.Keep(new RenderedUnlock());
        await screen.OpenField(name);
        return screen.Window;
    }

    private static RenderedShell Shell(HttpMessageHandler? service = null) => new("keypaste-untold-", Seed, shareTransport: service);

    private static Task<TopLevel> InShell(Kept kept, Action<RenderedShell> open)
    {
        var shell = kept.Keep(Shell());
        shell.Window.Width = 1400;
        open(shell);
        shell.Settle();
        return Task.FromResult<TopLevel>(shell.Front);
    }

    private static Task<TopLevel> InField(Kept kept, string name) => InShell(kept, shell => shell.OpenField(name));

    private static Task<TopLevel> NewItem(Kept kept, ItemTemplate template) => InShell(kept, shell => NewItemForm.Open(shell.Show<EntriesViewModel>(DestinationKind.Entries), template: template));

    private static Task<TopLevel> NewDatabase(Kept kept) => InShell(kept, shell =>
    {
        var form = NewItemForm.Open(shell.Show<EntriesViewModel>(DestinationKind.Entries), template: ItemTemplate.Database).Database!;
        form.EngineChoice = "PostgreSQL";
        form.Host = "db.acme.dev";
        form.ShowsAdvanced = true;
    });

    private static Task<TopLevel> AddressByHand(Kept kept) => InShell(kept, shell =>
    {
        var form = NewItemForm.Open(shell.Show<EntriesViewModel>(DestinationKind.Entries), template: ItemTemplate.Database).Database!;
        form.EngineChoice = "PostgreSQL";
        form.WriteByHandCommand.Execute(null);
    });

    private static Task<TopLevel> NewLogin(Kept kept) => InShell(kept, shell =>
    {
        shell.OpenField("NewEntryPassword");
        var form = shell.Shell.EntriesInView!.NewItem!;
        form.AddSetupKeyCommand.Press();
        form.AddFieldCommand.Press();
        form.AddedCustomFields.Single().TypeChoice = FieldTypeChoice.Of(FieldType.Secret);
    });

    private static async Task<TopLevel> PastedLines(Kept kept)
    {
        var (shell, _) = Item(kept);
        var items = shell.Shell.EntriesInView!;
        items.Detail!.BeginAddFieldCommand.Press();
        shell.Settle();
        WindowInput.Click(shell.Window, shell.Window.GetVisualDescendants().OfType<SecretEditor>().Single(editor => editor.IsEffectivelyVisible && ReferenceEquals(editor.DataContext, items.Detail.AddedFields[^1])));
        await kept.PasteAsync(shell.Window, $"API_TOKEN_TWO={_stored}\nOTHER_SECRET={_older}\n");
        shell.Settle();
        return shell.Window;
    }

    private static Task<TopLevel> Editing(Kept kept, EntryName item)
    {
        var (shell, _) = Item(kept, item);
        shell.Shell.EntriesInView!.Detail!.EditCommand.Press();
        shell.Settle();
        return Task.FromResult<TopLevel>(shell.Window);
    }

    private static Task<TopLevel> SettingTotp(Kept kept)
    {
        var (shell, _) = Item(kept);
        shell.Shell.EntriesInView!.Detail!.BeginSetTotpCommand.Press();
        shell.Settle();
        return Task.FromResult<TopLevel>(shell.Window);
    }

    private static (RenderedShell Shell, TopLevel Window) Item(Kept kept, EntryName? item = null, HttpMessageHandler? service = null)
    {
        var shell = kept.Keep(Shell(service));
        shell.Window.Width = 1400;
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        entries.Selected = entries.Rows.Single(row => row.Title == (item ?? _item).Title);
        shell.Settle();
        return (shell, shell.Window);
    }

    private static Task<TopLevel> EarlierVersion(Kept kept)
    {
        var (shell, _) = Item(kept);
        var history = shell.Shell.EntriesInView!.Detail!.History;
        history.ToggleCommand.Press();
        history.Selected = history.Rows[^1];
        shell.Settle();
        return Task.FromResult<TopLevel>(shell.Window);
    }

    private static Task<TopLevel> Deleted(Kept kept) => InShell(kept, shell =>
    {
        var trash = shell.Show<TrashViewModel>(DestinationKind.Trash);
        trash.Selected = trash.Rows.Single();
    });

    private static void Changes(RenderedShell shell)
    {
        var table = shell.OpenProject().Table;
        table.Type("STRIPE_KEY", "dev", _stored);
        table.ShowsChanges = true;
        RenderedShell.Drain();
        table.RevealChanges();
    }

    private static async Task<TopLevel> Sharing(Kept kept, SharePassphraseChoice passphrase)
    {
        var (shell, _) = Item(kept, service: kept.Keep(new FakeShareServer { Now = AppClock.Start }));
        TestAccount.SignIn(shell.Home);
        shell.Shell.OpenShare(_item);
        await JourneyDriver.Until(() => shell.Shell.Share is { SelectedWhat: not null });
        shell.Shell.Share!.PassphraseChoice = passphrase;
        shell.Settle();
        return shell.Window;
    }

    private static async Task<TopLevel> Shared(Kept kept)
    {
        var window = await Sharing(kept, SharePassphraseChoice.Generated);
        var share = window.GetVisualDescendants().OfType<ShareDialogView>().Single();
        await ((SharingViewModel)share.DataContext!).CreateCommand.ExecuteAsync(null);
        await JourneyDriver.Until(() => window.GetVisualDescendants().OfType<RevealedValue>().Any(value => value is { Name: "SharedLink", IsEffectivelyVisible: true }));
        return window;
    }

    private static async Task<TopLevel> Received(Kept kept, string? passphrase)
    {
        var service = kept.Keep(new FakeShareServer { Now = AppClock.Start });
        var made = ShareCrypto.Seal(
            new SharePayload("Sam's bank", [new ShareField("username", "sam@acme.dev", FieldType.Text), new ShareField("password", _stored, FieldType.Secret)], AppClock.Start),
            passphrase);
        var id = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(16));
        service.Shares[id] = new FakeShareServer.Share(made.Envelope, 1, service.Now.AddDays(1), new string('0', 64), null);
        var shell = kept.Keep(Shell(service));
        Assert.True(HandedLink.TryParse("keypaste://share?link=" + Uri.EscapeDataString(ShareLink.Format(ShareEndpoint.Default, id, made.Key)), out var link));
        shell.Shell.TakeLink(link);
        await shell.Shell.ReceivedOpening;
        shell.Settle();

        if (passphrase is null)
        {
            WindowInput.Tap(shell.Window, shell.Named<Button>("OpenReceived"));
            await JourneyDriver.Until(() => shell.Window.GetVisualDescendants().OfType<RevealedValue>().Any(value => value is { Name: "ReceivedSecret", IsEffectivelyVisible: true }));
        }

        return shell.Window;
    }

    private static Task<TopLevel> Importing(Kept kept)
    {
        var shell = kept.Keep(Shell());
        var source = Path.Combine(shell.Home, "foreign.kdbx");
        KeePassInterop.WriteForeignUnchecked(source, Encoding.UTF8.GetBytes("foreign"), null, "AES-KDF", "AES-256");
        var import = kept.Keep(new KdbxImportViewModel(shell.Session, source, (_, _, _) => { }, _ => { }));
        import.ChooseCopyCommand.Execute(null);
        return Card(kept, new Window { Content = new KdbxImportView { DataContext = import } });
    }

    private static Task<TopLevel> UnlockCard(Kept kept)
    {
        var fixture = kept.Keep(new TempVault());
        fixture.RememberSelf();
        var clock = new ManualClock(AppClock.Start);
        var session = kept.Keep(new Desktop.Session.AppVaultSession(CheapKeyDerivation.Policy, clock, home: fixture.Home));
        var model = kept.Keep(new UnlockViewModel(session, fixture.Home, new FakeVaultFilePicker(), () => { }));
        kept.TakesKeys = () => clock.Advance(UnlockCardWindow.ArmingDelay);
        return Card(kept, new UnlockCardWindow(model, clock));
    }

    private static Task<TopLevel> AgentCard(Kept kept)
    {
        var on = kept.Keep(new AgentCardSample());
        return Card(kept, new AgentCardWindow(on.Card(on.AddWebhook())));
    }

    private static Task<TopLevel> Card(Kept kept, Window window)
    {
        kept.Keep(new Closing(window));
        window.Show();
        window.Activate();
        WindowInput.Drain();
        (window.DataContext as PromptViewModel)?.Arm();
        kept.TakesKeys();
        WindowInput.Drain();
        return Task.FromResult<TopLevel>(window);
    }

#pragma warning restore CA2000

    /// <summary>An item with a value in every place an eye shows one: now, in an earlier version, generated for it, and a card, and a deleted item.</summary>
    private static void Seed(Vault vault)
    {
        vault.AddEntry(new VaultEntry { Title = _item.Title, Username = "me", Password = _older, Notes = _hiddenNote });
        Assert.True(vault.SetNoteHidden(_item, "Notes", hidden: true));
        vault.UpdateEntry(new VaultEntry { Title = _item.Title, Username = "me", Password = _stored, Notes = _hiddenNote + " 2" });
        Assert.True(vault.SetFields(_item, [new FieldWrite("Token", _older, Type: FieldType.Secret)]));

        using var generated = new SecretBuffer();
        generated.Append(_stored);
        vault.KeepGenerated(generated, vault.EntryUuid(_item));

        vault.AddEntry(new VaultEntry { Title = "visa" });
        vault.AddTag(new EntryName(string.Empty, "visa"), ItemKinds.CardTag);

        vault.CreateEntry(
            new VaultEntry { Title = "orders db", Username = "app", Password = _stored, Kind = ItemKind.Database },
            [
                new FieldWrite(DatabaseEngines.EngineField, "PostgreSQL", Protect: false), new FieldWrite(IndexedEntry.HostField, "db.acme.dev", Protect: false),
                new FieldWrite(DatabaseEngines.UrlField, "postgresql://{USERNAME}:{PASSWORD}@{S:Host}", Protect: true),
            ],
            [], totp: null, addressFollows: true);

        var deleted = new EntryName(string.Empty, "deleted item");
        vault.AddEntry(new VaultEntry { Title = deleted.Title, Password = _stored, Notes = _hiddenNote });
        Assert.True(vault.SetNoteHidden(deleted, "Notes", hidden: true));
        Assert.Equal(DeletionOutcome.Recycled, vault.RemoveEntry(deleted));
    }

    private sealed class Closing(Window window) : IDisposable
    {
        public void Dispose() => window.Close();
    }

    /// <summary>What a place opened, let go of in the order opposite to its opening.</summary>
    private sealed class Kept : IDisposable
    {
        private readonly Stack<IDisposable> _all = new();

        /// <summary>Passes the time in which a window just brought to the front takes no key, where it has one.</summary>
        internal Action TakesKeys { get; set; } = () => { };

        internal async Task PasteAsync(TopLevel window, string text)
        {
            await window.Clipboard!.SetTextAsync(text);
            _all.OfType<RenderedShell>().Single().Clipboard.Plant(text);
            window.KeyPressQwerty(PhysicalKey.V, OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control);
            WindowInput.Drain();
        }

        /// <summary>Presses Paste address with this on the clipboard.</summary>
        internal async Task PressPasteAsync(TopLevel window, string text)
        {
            var shell = _all.OfType<RenderedShell>().Single();
            await window.Clipboard!.SetTextAsync(text);
            shell.Clipboard.Plant(text);
            await shell.Shell.EntriesInView!.NewItem!.Database!.PasteCommand.PressAsync();
            WindowInput.Drain();
        }

        internal T Keep<T>(T opened)
            where T : IDisposable
        {
            _all.Push(opened);
            return opened;
        }

        public void Dispose()
        {
            while (_all.TryPop(out var opened))
            {
                opened.Dispose();
            }
        }
    }
}
