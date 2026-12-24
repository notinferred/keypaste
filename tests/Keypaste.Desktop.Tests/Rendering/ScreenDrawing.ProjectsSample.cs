using System.Text.RegularExpressions;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Clipboard;
using Keypaste.Desktop.ViewModels.Projects;
using Keypaste.Desktop.ViewModels.Shell;
using Keypaste.Desktop.Views.Shell;
using Xunit;

namespace Keypaste.Desktop.Tests.Rendering;

/// <summary>
/// The drawn states of a project chosen in the sidebar: the seeder writes each stage the list names as an item tagged into it, holding the
/// variables the sample draws for the chosen stage and those a "set in" note puts in another, opens the project, and shows the stage the list
/// marks.
/// </summary>
internal static partial class ScreenDrawing
{
    // What a project's drawing shows beyond its sample, which the seeder can't give yet: an ask, a form, a menu's search or a note that only
    // an action brings up.
    private static readonly Dictionary<string, string> _beyondProjectsSample = new(StringComparer.Ordinal)
    {
        ["1113-reference"] = "a stage's value takes no @ search of other items' fields; only an item's own field does",
        ["1116b-type-rules-variable"] = "a stage's variable offers no Type and rules; only an item's own field does",
        ["315-confirm-loosen"] = "a project's Rules for agents page and its loosening ask aren't a stage, which is all the seeder shows of a project",
        ["A73-stage-rename--taken"] = "it renames dev, the stage every project starts with, whose name the app keeps",
    };

    // A variable the chosen stage lacks, as the sample draws its value: "Not set", and "set in prod" where another stage holds it.
    private const string _notSet = "Not set";

    // The states whose last variable is the one being added, which the sample lists as a stored one.
    private static readonly HashSet<string> _addingAVariable = new(StringComparer.Ordinal) { "A71-add-paste-variables--add-row", "A71-add-paste-variables--add-value" };

    // The states drawn while a name is typed over the project's or a stage's, which the sample gives in the old one's place.
    private static readonly Dictionary<string, string> _typedNames = new(StringComparer.Ordinal)
    {
        ["422c-rename-project"] = "newsletter-services",
        ["A73-stage-rename--renaming"] = "staging-eu",
        ["A73-stage-rename--drops-protection"] = "release",
    };

    // The lines the paste's review draws, whose names, changes and types the sample doesn't record.
    private const string _pastedLines = "STRIPE_WEBHOOK_SECRET=demo-whsec\nSENTRY_DSN=demo-dsn\nNEWSLETTER_LIST_ID=demo-list\nNEWSLETTER_FROM=team@acme.dev\nNODE_ENV=development\nKPXC_NOTE=demo\n";

    // The file the import's review draws, which the sample doesn't record.
    private const string _reviewedFile = "STRIPE_WEBHOOK_SECRET=demo-whsec\nFEATURE_FLAGS=beta\nSENTRY_DSN=demo-dsn\n";

    // The pages whose states the seeder shows a project's stage for: the app additions' Projects pages. The final pass's other project pages
    // (421, 422, 1110 to 1117, 315) stay with Projects' own screens.
    private static readonly HashSet<string> _projectPages = new(StringComparer.Ordinal)
    {
        "app-additions-2026-12-17/screens/A21-drop-targets.html",
        "app-additions-2026-12-17/screens/A70-project-variables.html",
        "app-additions-2026-12-17/screens/A71-add-paste-variables.html",
        "app-additions-2026-12-17/screens/A72-import-env.html",
        "app-additions-2026-12-17/screens/A73-stage-rename.html",
        "app-additions-2026-12-17/screens/A74-items-in-stage.html",
        "final-2026-12-13/screens/1113-reference.html",
        "final-2026-12-13/screens/1116b-type-rules-variable.html",
        "final-2026-12-13/screens/315-confirm-loosen.html",
        "final-2026-12-13/screens/404-empty-project.html",
        "final-2026-12-13/screens/421-stage-unset-missing.html",
        "final-2026-12-13/screens/422a-delete-project.html",
        "final-2026-12-13/screens/422b-remove-stage.html",
        "final-2026-12-13/screens/422c-rename-project.html",
    };

    // New project's page, whose states the seeder shows on the New project screen.
    private const string _newProjectPage = "app-additions-2026-12-19/screens/A83-new-project.html";

    /// <summary>New project while naming it or on the first selected stage after Blank.</summary>
    private static bool IsNewProject(string file, DrawnSample? sample) =>
        file == _newProjectPage && sample is { List: { } list, Item: { } item }
        && (list.Title == Keypaste.Desktop.Resources.Strings.NewProject
            || (ChoosesProject(sample) && list.Title == item.Sub && list.Rows?.Any(row => row.Selected && row.Name == item.Title) == true));

    /// <summary>Why the seeder can't show a state of New project's page, or null when it can.</summary>
    private static string? NewProjectUnseeded(string file, DrawnSample? sample) =>
        file != _newProjectPage || IsNewProject(file, sample) ? null
        : "New project needs its name field or the selected project and stage opened by Blank";

    /// <summary>Whether a state draws a project chosen in the sidebar, its stages in the list, on a page the seeder shows.</summary>
    private static bool IsProjects(string file, DrawnSample? sample) => _projectPages.Contains(file) && ChoosesProject(sample);

    /// <summary>Whether a sample's sidebar has a project chosen, whose list is its stages rather than items.</summary>
    private static bool ChoosesProject(DrawnSample? sample) => sample?.Sidebar?.FirstOrDefault(place => place.Selected) is { Section: "Projects" };

    /// <summary>The sample as it was before the name being typed: the project under the list's title, or the open stage under its own.</summary>
    private static DrawnSample BeforeTyping(string id, DrawnSample sample) => !_typedNames.TryGetValue(id, out var typed)
        ? sample
        : sample with
        {
            Sidebar = [.. sample.Sidebar!.Select(place => place.Place == typed ? place with { Place = sample.List!.Title! } : place)],
            List = sample.List! with { Rows = [.. sample.List.Rows!.Select(row => row.Name == typed ? row with { Name = sample.Item!.Title, Selected = true } : row)] },
        };

    /// <summary>Why the seeder can't show a project's state from its sample, or null when it can.</summary>
    private static string? ProjectsUnseeded(string id, DrawnSample sample)
    {
        if (_beyondProjectsSample.TryGetValue(id, out var beyond))
        {
            return beyond;
        }

        sample = BeforeTyping(id, sample);

        if (sample.Toast is not null && FolderOfferCount(sample) is null)
        {
            return "the notice does not name an importable count of variables missing from the default stage";
        }

        if (sample.Strip?.StartsWith("Found a .env", StringComparison.Ordinal) == true)
        {
            return "the file discovery needs an Import… action on its floating notice";
        }

        // Copy as .env's ask, which the stage's own button opens, Delete project's, which its ⋯ menu does, a paste's review and a file's are the sheets the seeder opens.
        if (sample.Sheet is { Title: { } title } && !title.StartsWith("Copy ", StringComparison.Ordinal) && !IsDeleteProject(sample) && !IsRemoveStage(sample) && !IsPaste(sample) && !IsFile(sample) && !_typedNames.ContainsKey(id))
        {
            return $"its sheet \"{title}\" isn't one the seeder opens";
        }

        if (sample.Item is null || sample.List?.Rows is not { Count: > 0 })
        {
            return "its sample has no stage to show";
        }

        return StagesOf(sample).Contains(sample.Item.Title) ? null : $"its open item, {sample.Item.Title}, isn't one of the project's stages";
    }

    /// <summary>Whether the sheet a project's sample draws is Delete project's ask, by its title naming the chosen project.</summary>
    private static bool IsDeleteProject(DrawnSample sample) =>
        sample.Sheet?.Title is { } title && sample.Sidebar?.FirstOrDefault(place => place.Selected) is { } project
        && title == Keypaste.Desktop.Resources.UseText.DeleteEnvironment(project.Place);

    /// <summary>Whether the sheet a project's sample draws is Remove stage's ask, by its title naming the chosen stage.</summary>
    private static bool IsRemoveStage(DrawnSample sample) =>
        sample is { Sheet.Title: { } title, Item: { } stage } && title == Keypaste.Desktop.Resources.UseText.RemoveStage(stage.Title);

    /// <summary>Whether the sheet a project's sample draws is a paste's review, by its title naming the chosen stage.</summary>
    private static bool IsPaste(DrawnSample sample) =>
        sample is { Sheet.Title: { } title, Item: { } stage } && title == Keypaste.Desktop.Resources.UseText.PasteInto(stage.Title);

    /// <summary>Whether the sheet a project's sample draws is a file's review, by its title naming the file.</summary>
    private static bool IsFile(DrawnSample sample) => sample.Sheet?.Title == Keypaste.Desktop.Resources.UseText.ImportFile(Core.Projects.FolderEnvScan.DotEnvName);

    /// <summary>The stages the list names: the rows before Add a stage.</summary>
    private static IReadOnlyList<string> StagesOf(DrawnSample sample) =>
        [.. sample.List!.Rows!.TakeWhile(row => row.Name != Keypaste.Desktop.Resources.Strings.AddAStage).Select(row => row.Name)];

    /// <summary>
    /// Writes each stage's variables, each an item of its own as keypaste makes one: the chosen stage's are those the sample draws set, a secret
    /// behind the dots, or a link to the item and field named after them, and a text or an email in the clear; the stage a "set in" note names has that variable; a variable set nowhere is
    /// the first other stage's, so the chosen stage lists it as not set.
    /// </summary>
    private static void FillProjectFromSample(Vault vault, DrawnSample sample, string project)
    {
        var stages = StagesOf(sample);
        var chosen = sample.Item!.Title;
        List<string> deleted = [];
        Dictionary<string, List<FieldWrite>> held = stages.ToDictionary(stage => stage, _ => new List<FieldWrite>(), StringComparer.Ordinal);

        foreach (var (field, index) in (sample.Fields ?? []).Select((field, index) => (field, index)))
        {
            var value = field.Value ?? string.Empty;
            var demo = "demo-value-" + index.ToString(System.Globalization.CultureInfo.InvariantCulture);

            if (value.StartsWith(_notSet, StringComparison.Ordinal))
            {
                var where = value[_notSet.Length..];
                var stage = where.StartsWith("set in ", StringComparison.Ordinal) ? where["set in ".Length..] : stages.First(other => other != chosen);
                held[stage].Add(new FieldWrite(field.Name, demo, Protect: true, Type: FieldType.Secret));
            }
            else if (_linkedValue.Match(value) is { Success: true } linked)
            {
                held[chosen].Add(new FieldWrite(field.Name, LinkTo(vault, linked.Groups["item"].Value, linked.Groups["field"].Value, demo), Protect: false, Type: FieldType.Reference));

                if (linked.Groups["deleted"].Success)
                {
                    deleted.Add(linked.Groups["item"].Value);
                }
            }
            else if (field.Plain && field.Hover)
            {
                // A value drawn shown while its row is pointed at is a stored secret, revealed.
                held[chosen].Add(new FieldWrite(field.Name, value, Protect: true, Type: FieldType.Secret));
            }
            else if (field.Plain)
            {
                held[chosen].Add(new FieldWrite(field.Name, value, Protect: false, Type: value.Contains('@', StringComparison.Ordinal) ? FieldType.Email : FieldType.Text));
            }
            else
            {
                held[chosen].Add(new FieldWrite(field.Name, demo, Protect: true, Type: FieldType.Secret));
            }
        }

        foreach (var (stage, fields) in held)
        {
            // A stage is a stage once an item is tagged into it; one the chosen row adds holds nothing yet.
            if (fields.Count == 0 && stage != chosen && held[chosen].FirstOrDefault(field => field.Type != FieldType.Reference) is { } shared)
            {
                fields.Add(shared with { Value = $"demo-{stage}-value" });
            }
            else if (fields.Count == 0 && stage != chosen)
            {
                Assert.True(ProjectTag.TryFor(project, stage, out var tag, out var invalid), invalid);
                vault.CreateEntry(new VaultEntry { Title = $".env.{stage}" }, [], [tag]);
            }

            foreach (var field in fields)
            {
                var plan = new EnvStore(vault).Set(project, stage, field.Name, field.Value!, type: field.Type == FieldType.Reference ? null : field.Type);
                Assert.True(plan.Refusal is null, plan.Refusal);
            }
        }

        foreach (var item in deleted)
        {
            Assert.Equal(DeletionOutcome.Recycled, vault.RemoveEntry(new EntryName(string.Empty, item)));
        }
    }

    // A linked value as the page draws it: the item and the field it comes from, after its dots or, once that item is deleted, "Missing".
    private static readonly Regex _linkedValue = new(@"^(?:\u2022+|(?<deleted>Missing: ))(?<item>.+) \u203A (?<field>.+?)(?: was deleted)?$");

    // The reference to a field of the item it names, made once and given the field if it lacks it.
    private static string LinkTo(Vault vault, string item, string field, string value)
    {
        var name = new EntryName(string.Empty, item);

        if (vault.EntryUuid(name) is null)
        {
            vault.CreateEntry(new VaultEntry { Title = item, Kind = item.StartsWith("Postgres", StringComparison.Ordinal) ? ItemKind.Database : ItemKind.None, Url = field == "URL" ? "postgres://db.example.com/newsletter" : string.Empty }, [], []);
        }

        if (field != "URL")
        {
            Assert.True(vault.SetFields(name, [new FieldWrite(field, value, Protect: true, Type: FieldType.Secret)]));
        }

        return FieldReferences.To(name with { Uuid = vault.EntryUuid(name) }, field == "URL" ? "url" : field);
    }

    private static int? FolderOfferCount(DrawnSample sample)
    {
        if (sample.Toast is not { Icon: "file", Action: var action, Words: var words } || action != Resources.Strings.MoveIntoKeypasteLabel
            || words.Split(" with ", 2) is not [_, var tail] || Count(tail.Split(' ')[0]) is not { } count || count < 1)
        {
            return null;
        }

        return words.Replace('’', '\'') == Resources.UseText.FoundDotEnv(count, EnvProfileNames.Default) ? count : null;
    }

    // Use an allowed folder inside this disposable home. No path or value comes from the drawing.
    private static FakeVaultFilePicker FolderOffer(string directory, AppVaultSession session, string project, int count)
    {
        var folder = Directory.CreateDirectory(Path.Combine(directory, "linked")).FullName;
        var source = Path.Combine(folder, ".env");
        var contents = new System.Text.StringBuilder();
        for (var i = 0; i < count; i++)
        {
            contents.Append("EXAMPLE_").Append(i.ToString(System.Globalization.CultureInfo.InvariantCulture)).AppendLine("=demo");
            if (contents.Length > DotEnv.MaximumBytes)
            {
                throw new UnseededException("the variables would exceed the .env file size limit");
            }
        }

        File.WriteAllText(source, contents.ToString());
        var allowed = session.Read(vault => Core.Projects.ProjectRecords.Find(vault, project) is { } record
            && session.FoldersOf(vault)!.TryAllow(folder, record.Id, string.Empty, DateTimeOffset.UnixEpoch, out _), false);
        if (!allowed)
        {
            throw new UnseededException("the project could not open the disposable linked folder");
        }

        return new FakeVaultFilePicker { DotEnvPath = source };
    }

    /// <summary>Import .env…'s review of the drawn folder's file, under the disposable home, with git's warning and the new stage's typed name as drawn.</summary>
    private static void ReviewFile(MainWindow window, EnvProjectViewModel opened, DrawnSample sample, string home)
    {
        // The sheet writes the home folder as ~, read from HOME, so the drawing's ~/code is this folder's.
        var userProfile = Environment.GetEnvironmentVariable("HOME");
        Environment.SetEnvironmentVariable("HOME", home);

        try
        {
            ReviewFileAt(window, opened, sample, Directory.CreateDirectory(Path.Combine(home, "code", opened.Name)).FullName);
        }
        finally
        {
            Environment.SetEnvironmentVariable("HOME", userProfile);
        }
    }

    private static void ReviewFileAt(MainWindow window, EnvProjectViewModel opened, DrawnSample sample, string folder)
    {
        var source = Path.Combine(folder, Core.Projects.FolderEnvScan.DotEnvName);
        File.WriteAllText(source, _reviewedFile);
        opened.Folder.ReviewFile(source);
        WindowInput.Drain();

        if (sample.Sheet?.Note is not null)
        {
            SetDrawnState(opened.Folder, nameof(ProjectFolderViewModel.GitWarning), Resources.UseText.GitTracksFile(Core.Projects.FolderEnvScan.DotEnvName));
            SetDrawnState(opened.Folder, nameof(ProjectFolderViewModel.MoveNotes),
                (IReadOnlyList<string>)[Resources.UseText.MoveIgnoresFile(Core.Projects.FolderEnvScan.DotEnvName), Resources.Strings.MoveWritesReferences]);
        }

        if (sample.Sheet is { Name: { } stage })
        {
            opened.Folder.ReviewStage = Resources.Strings.NewStageLabel;
            WindowInput.Drain();
            WindowInput.Click(window, window.GetVisualDescendants().OfType<TextBox>().Single(box => box.Name == "NewReviewStage"));
            WindowInput.Type(window, stage);
        }

        WindowInput.Drain();
    }

    private static void DrawProjectsSeeded(string id, DrawnSample sample, string output, int width, double scaling, Action<Window, string>? check)
    {
        var directory = Directory.CreateTempSubdirectory("keypaste-drawn-state-").FullName;

        var added = _addingAVariable.Contains(id) ? sample.Fields![^1] : null;

        if (added is not null)
        {
            sample = sample with { Fields = [.. sample.Fields!.Take(sample.Fields!.Count - 1)] };
        }

        sample = BeforeTyping(id, sample);

        try
        {
            var project = sample.Sidebar!.First(place => place.Selected).Place;
            var path = Path.Combine(directory, (sample.Vault ?? "Personal") + ".kdbx");
            // The sidebar's folders and other projects as any place's are; the chosen project is its stages' items, written below.
            var missing = FolderOfferCount(sample);
            FillFromSample(path, sample);

            using (var vault = ClaimedVault.Open(path, _master))
            {
                FillProjectFromSample(vault, sample, project);
                StarOne(vault, sample);

                if (missing is not null)
                {
                    Core.Projects.ProjectSealKey.Ensure(vault, project);
                }

                vault.Save();
            }

            var steps = _steps.GetValueOrDefault(id);
            steps?.Vault?.Invoke(path, sample);

            var clock = new ManualClock(_sampleNow);
#pragma warning disable CA2000 // The authority owns the session it serves and disposes it.
            using var authority = new AppAuthority(new AppVaultSession(CheapKeyDerivation.Policy, clock, home: directory), null, () => new HoldsEveryAsk());
#pragma warning restore CA2000
            var session = authority.Session;

            using (var master = TempVault.Secret(_master))
            {
                Assert.Equal(UnlockOutcome.Opened, session.TryUnlock(path, master.Value));
            }

            AgentsActed(directory, session, sample, clock);

            foreach (var marked in (sample.Fields ?? []).Where(field => field.Agent))
            {
                Released(directory, session, $"env/{project}/{marked.Name}", marked.Name, clock.GetUtcNow() - TimeSpan.FromMinutes(5));
            }

            var picker = missing is { } count ? FolderOffer(directory, session, project, count) : new FakeVaultFilePicker();
            var clipboard = new FakeClipboard();
            using var shell = new ShellViewModel(session, directory, authority, clipboard: clipboard, clock: clock, picker: picker);
            string first;

            using (var read = session.Read())
            {
                first = EntryName.Shown(EntryName.Of(read.Vault!.ReadEntries()[0]));
            }

            using var waiting = RequestsWaiting(authority, path, Count(sample.Sidebar?.FirstOrDefault(place => place.Place == "Agents")?.Count) ?? 0, [], first);

            clock.Advance(TimeSpan.FromSeconds(1));
            var window = new MainWindow { Width = width == _width ? sample.Window?.Width ?? width : width, Height = sample.Window?.Height ?? _height };
            window.FindControl<ContentControl>("Root")!.Content = new ShellView { DataContext = shell };
            window.Show();

            if (scaling != 1)
            {
                window.SetRenderScaling(scaling);
            }

            shell.SelectedSidebarRow = shell.SidebarRows.OfType<ProjectRow>().First(row => row.Name == project);
            var opened = Assert.IsType<EnvSetsViewModel>(shell.Content).OpenProject!;
            opened.SelectedProfile = sample.Item!.Title;

            if (missing is not null && (!opened.Folder.OffersMove || opened.Folder.Scan?.NotInStage.Count != missing))
            {
                window.Close();
                throw new UnseededException("the linked folder did not produce the requested discovery notice");
            }

            if (sample.Strip is { } sentence)
            {
                SetDrawnState(shell.AccessStrip, nameof(AccessStripViewModel.Sentence), sentence);
                SetDrawnState(shell.AccessStrip, nameof(AccessStripViewModel.OffersEnd), true);
                SetDrawnState(shell.AccessStrip, nameof(AccessStripViewModel.IsShown), true);
            }

            WindowInput.Drain();

            // Copy as .env on a protected stage, whose ask the drawing shows over the window.
            if (sample.Sheet is { Title: { } asked } && asked.StartsWith("Copy ", StringComparison.Ordinal))
            {
                opened.Copy.CopyDotEnvCommand.Execute(null);
                WindowInput.Drain();
            }

            // Delete project…, whose ask the drawing shows over the window.
            if (IsDeleteProject(sample))
            {
                opened.BeginDeleteCommand.Execute(null);
                WindowInput.Drain();
            }

            if (IsRemoveStage(sample))
            {
                opened.BeginRemoveSelectedStageCommand.Execute(null);
                WindowInput.Drain();
            }

            // The name typed over the old one, and Return where the drawing shows what it asks.
            if (_typedNames.TryGetValue(id, out var name))
            {
                if (id == "422c-rename-project")
                {
                    opened.BeginRenameCommand.Execute(null);
                }
                else
                {
                    opened.BeginRenameSelectedStageCommand.Execute(null);
                }

                WindowInput.Drain();
                WindowInput.Type(window, name);

                if (sample.Sheet is not null)
                {
                    WindowInput.Enter(window);
                }

                WindowInput.Drain();
            }

            // The variable being added: its name typed in the row, then its value where the drawing shows dots.
            if (added is not null)
            {
                opened.Paste.FocusCommand.Execute(null);
                WindowInput.Drain();
                WindowInput.Type(window, added.Name);

                if (added.Hidden)
                {
                    WindowInput.Type(window, "=" + new string('x', added.Value!.Length));
                }

                WindowInput.Drain();
            }

            if (IsPaste(sample))
            {
                clipboard.Plant(_pastedLines);
                var pasting = opened.Paste.PasteCommand.ExecuteAsync(null);
                Eventually.Holds(() => { WindowInput.Drain(); return pasting.IsCompleted; }, TimeSpan.FromSeconds(30), "the paste never finished");
                WindowInput.Drain();
            }

            if (IsFile(sample))
            {
                ReviewFile(window, opened, sample, directory);
            }

            // A value being replaced: its row's editor, with as many characters typed as the drawing's dots.
            if (sample.Fields?.FirstOrDefault(field => field.Editing) is { Value: { } typed } edited)
            {
                opened.BeginReplace(opened.Variables.Single(row => row.Key == edited.Name));

                foreach (var character in typed)
                {
                    opened.ReplacementValue.Type(character == '•' ? 'x' : character);
                }

                WindowInput.Drain();
            }

            // A value shown while its row is pointed at: its row hovered and its value revealed, as holding its eye does.
            RevealedValue? revealed = null;

            if (sample.Fields?.FirstOrDefault(field => field.Hover) is { } hovered)
            {
                WindowInput.Hover(window, window.GetVisualDescendants().OfType<FieldRow>().First(row => row.IsEffectivelyVisible && row.Label == hovered.Name));

                if (hovered.Plain)
                {
                    revealed = window.GetVisualDescendants().OfType<RevealedValue>().Single(value => value.DataContext is EnvVariableRow row && row.Key == hovered.Name);
                    revealed.BeginReveal();
                    WindowInput.Drain();
                }
            }

            CueDrop(window, sample, directory);
            ShowSampleCounts(window, shell, sample);

            // The menu the drawing shows open, opened from the window's button whose menu it is.
            List<TopLevel> over = [];

            if (DrawnMenu(sample) is { } lines)
            {
                if (OpenMenuOf(window, lines) is not { } menu)
                {
                    window.Close();
                    throw new UnseededException($"its menu \"{lines[0]}\" is none the window's buttons open");
                }

                over.Add(menu);
            }

            if (steps?.Show is { } show)
            {
                var drawing = new Drawing(sample, window, shell, session, clipboard, clock, directory);
                show(drawing);
                over.AddRange(drawing.Over);
                // A save counts the sidebar's places again.
                ShowSampleCounts(window, shell, sample);
            }

            Save(window, output, id, over: over);
            revealed?.EndReveal();
            check?.Invoke(window, id);
            window.Close();
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    /// <summary>
    /// A state of New project: the vault as any place's, New project opened as Projects' + opens it, the name the header draws typed in it
    /// (none where it draws the placeholder), and the folder the folder start draws being read.
    /// </summary>
    private static void DrawNewProjectSeeded(string id, DrawnSample sample, string output, int width, double scaling, Action<Window, string>? check)
    {
        var directory = Directory.CreateTempSubdirectory("keypaste-drawn-state-").FullName;
        // The page writes the home folder as ~, read from HOME, so the drawing's ~/code is this folder's.
        var userProfile = Environment.GetEnvironmentVariable("HOME");
        Environment.SetEnvironmentVariable("HOME", directory);

        try
        {
            var path = Path.Combine(directory, (sample.Vault ?? "Personal") + ".kdbx");
            // Blank creates the selected project. Neither it nor its first stage is in the vault yet.
            var created = ChoosesProject(sample);
            var sidebar = created ? sample.Sidebar!.Where(place => !place.Selected).ToList() : sample.Sidebar;
            FillFromSample(path, sample with { Sidebar = sidebar, List = sample.List! with { Rows = [] } });

            var clock = new ManualClock(_sampleNow);
#pragma warning disable CA2000 // The authority owns the session it serves and disposes it.
            using var authority = new AppAuthority(new AppVaultSession(CheapKeyDerivation.Policy, clock, home: directory), null, () => new HoldsEveryAsk());
#pragma warning restore CA2000
            var session = authority.Session;

            using (var master = TempVault.Secret(_master))
            {
                Assert.Equal(UnlockOutcome.Opened, session.TryUnlock(path, master.Value));
            }

            using var shell = new ShellViewModel(session, directory, authority, clipboard: new FakeClipboard(), clock: clock, picker: new FakeVaultFilePicker());
            string first;

            using (var read = session.Read())
            {
                first = EntryName.Shown(EntryName.Of(read.Vault!.ReadEntries()[0]));
            }

            using var waiting = RequestsWaiting(authority, path, Count(sample.Sidebar?.FirstOrDefault(place => place.Place == "Agents")?.Count) ?? 0, [], first);

            clock.Advance(TimeSpan.FromSeconds(1));
            var window = new MainWindow { Width = width, Height = _height };
            window.FindControl<ContentControl>("Root")!.Content = new ShellView { DataContext = shell };
            window.Show();

            if (scaling != 1)
            {
                window.SetRenderScaling(scaling);
            }

            shell.NewProjectCommand.Execute(null);
            var projects = Assert.IsType<EnvSetsViewModel>(shell.Content);
            WindowInput.Drain();

            // Typed into the name, which New project gives the keyboard, as a person types it.
            var name = created ? sample.List!.Title! : sample.Item!.Title;
            if (name != Keypaste.Desktop.Resources.Strings.ProjectName)
            {
                WindowInput.Type(window, name);
                Assert.Equal(name, projects.NewProject);
            }

            if (created)
            {
                Assert.True(projects.StartBlankCommand.CanExecute(null));
                projects.StartBlankCommand.Execute(null);
                var opened = Assert.IsType<EnvProjectViewModel>(projects.OpenProject);
                Assert.Equal(sample.Item!.Title, opened.SelectedProfile);
                Assert.True(opened.Setup.IsVisible);
                Assert.Empty(opened.Rows);
            }

            // The folder start's line drawn as the reading words names the folder being read.
            var reading = Keypaste.Desktop.Resources.Strings.ReadingFolderValue.Split("{0}");
            if (sample.Tables?.Select(row => row.IndexOf(reading[0], StringComparison.Ordinal) is var at and >= 0 ? row[(at + reading[0].Length)..] : null)
                .FirstOrDefault(words => words?.EndsWith(reading[1], StringComparison.Ordinal) == true) is { } shown)
            {
                var folder = shown[..^reading[1].Length];
                SetDrawnState(projects, nameof(EnvSetsViewModel.ReadingFolder), folder.StartsWith("~/", StringComparison.Ordinal) ? Path.Combine(directory, folder[2..]) : folder);
            }

            WindowInput.Drain();
            ShowSampleCounts(window, shell, sample);
            Save(window, output, id);
            check?.Invoke(window, id);
            window.Close();
        }
        finally
        {
            Environment.SetEnvironmentVariable("HOME", userProfile);
            Directory.Delete(directory, recursive: true);
        }
    }
}
