using System.Diagnostics;
using System.Text;
using System.Text.Json;
using CommunityToolkit.Mvvm.Input;
using Keypaste.Core;
using Keypaste.Core.Home;
using Keypaste.Core.Projects;
using Keypaste.Core.Settings;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Clipboard;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Clipboard;
using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Desktop.ViewModels.Projects;
using Xunit;

namespace Keypaste.Desktop.Tests.ViewModels.Projects;

/// <summary>A project's stages on the Environments screen: the matrix, the stage edits go to, its folder, its references and its run command.</summary>
[Trait("Level", "Process")]
public sealed class EnvProfilesTests : IDisposable
{
    private const string _prodValue = "prod-value-sentinel";

    private readonly TempVault _fixture = new();
    private readonly AppVaultSession _session;
    private readonly ClipboardCountdown _countdown = new(new FakeClipboard(), new ManualClock(AppClock.Start));

    public EnvProfilesTests()
    {
        using (var vault = ClaimedVault.Open(_fixture.Path_, TempVault.Password))
        {
            ProjectVariables.Set(vault, "acme-api", "DATABASE_URL", "dev-db");
            ProjectVariables.Set(vault, "acme-api", "prod", "DATABASE_URL", _prodValue);
            ProjectVariables.Set(vault, "acme-api", "prod", "SENTRY_DSN", "prod-sentry");
            vault.Save();
        }

        _session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start), home: _fixture.Home);
        using var master = TempVault.Secret(TempVault.Password);
        Assert.Equal(UnlockOutcome.Opened, _session.TryUnlock(_fixture.Path_, master.Value));
    }

    public void Dispose()
    {
        _session.Dispose();
        _countdown.Dispose();
        _fixture.Dispose();
    }

    [Fact]
    public void Matrix_ReflectsTheVault()
    {
        using var screen = new EnvSetsViewModel(_session, _countdown);
        var project = Open(screen);

        Assert.Equal([new EnvProfileInfo("dev", false), new EnvProfileInfo("prod", true)], project.Profiles);
        var matrix = Assert.IsType<EnvMatrix>(project.Matrix);
        Assert.Equal(["DATABASE_URL", "SENTRY_DSN"], matrix.Rows.Select(row => row.Key));
        Assert.Equal([EnvCellState.Missing, EnvCellState.Set], matrix.Row("SENTRY_DSN")!.Cells.Select(cell => cell.State));
    }

    /// <summary>
    /// A variable two items hold with different values says so on its row, marks the item whose value an agent supplied, and the pick
    /// made there binds it, shows as the person's pick and writes its line (S-0001j).
    /// </summary>
    [Fact]
    public void A_variable_on_two_items_shows_which_one_answers_and_the_pick_can_be_changed_there()
    {
        var vault = _session.Unlocked!;
        var payments = new EntryName("work", "Payments");
        vault.AddEntry(new VaultEntry { GroupPath = payments.GroupPath, Title = payments.Title });
        Assert.True(vault.SetFields(payments, [new FieldWrite("DATABASE_URL", "other-db")]));
        Assert.True(vault.AddTag(payments, "env:acme-api:dev"));
        vault.MarkSuppliedBy(payments, "DATABASE_URL", new Core.Approval.TypedMark("claude-code", "Claude Code", new DateOnly(2026, 12, 5)));
        vault.Save();

        using var screen = new EnvSetsViewModel(_session, _countdown);
        var project = Open(screen);
        var row = project.Rows.Single(candidate => candidate.Key == "DATABASE_URL");

        Assert.True(row.HasPicker);
        Assert.Equal("2 items hold it with different values; pick the one dev uses", row.PickNote);
        Assert.Equal("Payments · supplied by claude-code; a model has seen it", row.Holders.Single(holder => holder.Title == "Payments").Shown);
        Assert.All(row.Holders.Where(holder => holder.Title != "Payments"), holder => Assert.Equal(holder.Title, holder.Shown));
        ((IAsyncRelayCommand)row.Holders.Single(holder => holder.Title == "Payments").Pick).Press();

        var picked = project.Rows.Single(candidate => candidate.Key == "DATABASE_URL");
        Assert.True(picked.Selected.Picked);
        Assert.Equal("You picked Payments of 2 items holding it", picked.PickNote);
        Assert.Equal(EnvCellState.Set, picked.Selected.State);

        ((IAsyncRelayCommand)picked.Holders.Single(holder => holder.Title != "Payments").Pick).Press();
        Assert.StartsWith("You picked ", project.Rows.Single(candidate => candidate.Key == "DATABASE_URL").PickNote, StringComparison.Ordinal);
        Assert.Single(ProjectRecords.Find(_session.Unlocked!, "acme-api")!.Picks);

        var picks = File.ReadAllLines(KeypasteHome.AuditPath(_fixture.Home)).Where(line => line.Contains("\"tool\":\"pick_variable_item\"", StringComparison.Ordinal)).ToList();
        Assert.Equal(2, picks.Count);
        Assert.Contains("work/Payments", picks[0], StringComparison.Ordinal);
        Assert.All(picks, line => Assert.Contains("\"actor\":\"person\"", line, StringComparison.Ordinal));
        Assert.DoesNotContain("other-db", string.Join('\n', picks), StringComparison.Ordinal);
    }

    /// <summary>What the project's record could not match back after an edit elsewhere shows on the project, with what settles it.</summary>
    [Fact]
    public void AVariableTheRecordCouldNotMatchBack_ShowsAQuietNoticeOnTheProject()
    {
        var vault = _session.Unlocked!;
        ProjectRecords.Ensure(vault, "acme-api");
        var record = ProjectRecords.Find(vault, "acme-api")!;
        vault.WriteProjectRecord(record.Entry, record.Name, new Dictionary<string, string>
        {
            ["keypaste.variables"] = "[" + string.Join(",", record.Variables
                .Select(variable => $$"""{"id":"{{variable.Id}}","item":"{{variable.Item}}","field":"{{variable.Field}}"}""")
                .Append($$"""{"id":"ghostvar","item":"{{vault.EntryUuid(ProjectVariables.Home("acme-api"))}}","field":"OLD_KEY"}""")) + "]",
        });

        using var screen = new EnvSetsViewModel(_session, _countdown);
        var project = Open(screen);

        Assert.True(project.HasRecordNotice);
        Assert.StartsWith("OLD_KEY in acme-api is no longer on its item.", project.RecordNotice, StringComparison.Ordinal);
        Assert.EndsWith(Resources.Strings.ProjectRecordUnmatchedFix, project.RecordNotice, StringComparison.Ordinal);
    }

    [Fact]
    public void AProjectWhoseRecordMatchesEverything_ShowsNoRecordNotice()
    {
        ProjectRecords.Ensure(_session.Unlocked!, "acme-api");
        using var screen = new EnvSetsViewModel(_session, _countdown);

        Assert.False(Open(screen).HasRecordNotice);
    }

    [Fact]
    public async Task SelectingAProfile_EditsThatProfile()
    {
        using var screen = new EnvSetsViewModel(_session, _countdown);
        var project = Open(screen);

        project.SelectedProfile = "staging";
        Assert.Empty(project.Variables);

        await EnvPasting.SaveAsync(project, "STAGING_ONLY=staging-only");
        Assert.Null(screen.Error);

        Assert.Equal(["STAGING_ONLY"], project.Variables.Select(row => row.Key));
        Assert.Equal(["dev", "staging", "prod"], project.Profiles.Select(profile => profile.Name));

        project.SelectedProfile = "prod";
        Assert.Equal(["DATABASE_URL", "SENTRY_DSN"], project.Variables.Select(row => row.Key));
        project.BeginRemove(project.Variables.Single(row => row.Key == "SENTRY_DSN"));
        project.ConfirmRemoveCommand.Press();

        project.SelectedProfile = "Prod";
        Assert.Equal("prod", project.SelectedProfile);

        using var vault = ClaimedVault.Open(_fixture.Path_, TempVault.Password);
        var staging = EnvStore.VariableItem("acme-api", "STAGING_ONLY");
        Assert.NotNull(vault.ReadField(staging, "STAGING_ONLY"));
        Assert.Equal(["env:acme-api:staging"], vault.Tags(staging));
        Assert.Null(vault.Find(new EntryName("env/acme-api/staging", "STAGING_ONLY")));
        Assert.Null(vault.ReadField(ProjectVariables.Home("acme-api", "prod"), "SENTRY_DSN"));
        Assert.Equal("dev-db", vault.ReadField(ProjectVariables.Home("acme-api"), "DATABASE_URL"));
    }

    [Fact]
    public void ATaggedKey_IsReadReplacedAndRemovedOnItsOwnEntry()
    {
        var stripe = TaggedStripe();
        using var screen = new EnvSetsViewModel(_session, _countdown);
        var project = Open(screen);

        var row = project.Variables.Single(row => row.Key == "STRIPE_KEY");
        Assert.Equal(new EnvSource("STRIPE_KEY", stripe, "STRIPE_KEY"), row.Source);
        Assert.Equal("stripe-sentinel", project.Read(row));

        var before = _session.Unlocked!.ReadHistory(stripe)!.Count;
        project.BeginReplace(row);
        foreach (var c in "stripe-replaced")
        {
            project.ReplacementValue.Type(c);
        }

        project.ConfirmReplaceCommand.Press();
        Assert.Null(screen.Error);
        Assert.Equal("stripe-replaced", _session.Unlocked.ReadField(stripe, "STRIPE_KEY"));
        Assert.Equal(before + 1, _session.Unlocked.ReadHistory(stripe)!.Count);

        project.BeginRemove(project.Variables.Single(row => row.Key == "STRIPE_KEY"));
        Assert.Equal("Remove STRIPE_KEY from Stripe?", project.RemovePrompt);
        Assert.True(project.Variables.Single(row => row.Key == "STRIPE_KEY").IsConfirmingRemove);
        project.ConfirmRemoveCommand.Press();

        Assert.Null(screen.Error);
        Assert.Equal("Removed STRIPE_KEY from services/Stripe. Its value stays in the item's history.", screen.Notice);
        Assert.Null(_session.Unlocked.ReadField(stripe, "STRIPE_KEY"));
        Assert.DoesNotContain(project.Variables, row => row.Key == "STRIPE_KEY");
        Assert.Empty(_session.Unlocked.ReadRecycled());
    }

    /// <summary>No item is asked for: a new key gets its own item, one the stage holds is written where it lives, and a name no field can have is refused on Save, keeping the row.</summary>
    [Fact]
    public async Task A_pasted_line_goes_on_the_home_item_or_where_its_key_lives()
    {
        var stripe = TaggedStripe("env:acme-api:staging");
        var home = EnvStore.VariableItem("acme-api", "HOME_KEY");
        using var screen = new EnvSetsViewModel(_session, _countdown);
        var project = Open(screen);
        project.SelectedProfile = "staging";

        await EnvPasting.SaveAsync(project, "HOME_KEY=home-value");
        Assert.Null(screen.Error);
        Assert.Equal(["env:acme-api:staging"], _session.Unlocked!.Tags(home));
        Assert.True(Assert.Single(_session.Unlocked.Fields(home)!).IsProtected);
        Assert.Null(_session.Unlocked.ReadField(stripe, "HOME_KEY"));

        await EnvPasting.SaveAsync(project, "STRIPE_KEY=stripe-replaced");
        Assert.Equal("stripe-replaced", _session.Unlocked.ReadField(stripe, "STRIPE_KEY"));
        Assert.Single(_session.Unlocked.Fields(home)!);

        EnvPasting.Fill(project, "url=value");
        Assert.Equal("URL", project.Paste.NewName);
        project.Paste.SaveNewCommand.Press();
        Assert.Equal("'URL' is named like one of an item's standard fields, which no project releases as a variable.", project.Paste.NewProblem);
        Assert.False(project.Paste.IsPreviewing);
        Assert.Equal("URL", project.Paste.NewName);
        Assert.Single(_session.Unlocked.Fields(home)!);
    }

    [Fact]
    public async Task Export_writes_the_projects_sealed_file_whatever_the_stage_and_allows_its_folder()
    {
        using var screen = new EnvSetsViewModel(_session, _countdown);
        var project = Open(screen);

        Assert.StartsWith("[acme-api id=", project.Copy.ReferencePreview, StringComparison.Ordinal);
        Assert.Contains("# keypaste-seal:", project.Copy.ReferencePreview, StringComparison.Ordinal);
        Assert.DoesNotContain("kp://", project.Copy.ReferencePreview, StringComparison.Ordinal);

        project.SelectedProfile = "prod";
        var path = Path.Combine(_fixture.Home, EnvReferenceFile.FileName);
        Assert.StartsWith("Wrote the sealed .env.keypaste for acme-api", await project.Copy.ExportReferencesToAsync(path), StringComparison.Ordinal);

        var written = File.ReadAllBytes(path);
        Assert.Equal(SealedEnvFileRead.Read, SealedEnvFile.TryRead(written, out var file, out _));
        Assert.Equal(EnvSealCheck.Verified, file!.TryVerify(_session.Unlocked!, out var verified, out _));
        Assert.StartsWith(project.Copy.ReferencePreview.Split('\n')[0] + "\n", Encoding.UTF8.GetString(written), StringComparison.Ordinal);
        Assert.DoesNotContain("kp://", Encoding.UTF8.GetString(written), StringComparison.Ordinal);
        Assert.True(_session.FoldersOf(_session.Unlocked!)!.Allows(_fixture.Home, verified!.ProjectId));

        Assert.Contains("already exists", await project.Copy.ExportReferencesToAsync(path), StringComparison.Ordinal);
        Assert.StartsWith("Wrote", await project.Copy.ExportReferencesToAsync(path, replace: true), StringComparison.Ordinal);
        Assert.Contains("is a vault", await project.Copy.ExportReferencesToAsync(_fixture.Path_, replace: true), StringComparison.Ordinal);
        Assert.DoesNotContain(_prodValue, File.ReadAllText(path), StringComparison.Ordinal);
    }

    /// <summary>The copied command names the vault while it is not the chosen one, and names the selected environment.</summary>
    [Fact]
    public void RunCommand_NamesTheStage()
    {
        using var screen = new EnvSetsViewModel(_session, _countdown);
        var project = Open(screen);

        Assert.Equal($"keypaste run {NamedVault} --stage dev acme-api -- npm start", project.Copy.RunCommand);

        project.SelectedProfile = "prod";
        Assert.Equal($"keypaste run {NamedVault} --stage prod acme-api -- npm start", project.Copy.RunCommand);
    }

    /// <summary>
    /// For the vault chosen for the terminal, which a <c>keypaste run</c> naming none reaches, the copied line names no
    /// vault; it names this one when another open vault has a project of the same name, so the line says which.
    /// </summary>
    [Fact]
    public void RunCommand_NamesNoVault_ForTheChosenOne_UnlessAnotherOpenVaultHasTheProject()
    {
        Assert.Equal(ChooseOutcome.Chosen, ChosenVault.Choose(_fixture.Home, _fixture.Path_, onlyIfNone: false));

        using (var screen = new EnvSetsViewModel(_session, _countdown))
        {
            Assert.Equal("keypaste run --stage dev acme-api -- npm start", Open(screen).Copy.RunCommand);
            Assert.Equal("keypaste run acme-api -- ", screen.RunCommandFor("acme-api"));
        }

        using var shared = new EnvSetsViewModel(_session, _countdown) { ProjectElsewhere = project => project == "acme-api" };

        Assert.Equal($"keypaste run {NamedVault} --stage dev acme-api -- npm start", Open(shared).Copy.RunCommand);
        Assert.Equal($"keypaste run {NamedVault} acme-api -- ", shared.RunCommandFor("acme-api"));
        Assert.Equal("keypaste run billing -- ", shared.RunCommandFor("billing"));
    }


    /// <summary>A project whose name starts with <c>-</c> is copied by <c>--project=</c>, which <c>keypaste run</c> takes whole on every platform, and any other name as the operand.</summary>
    [Fact]
    public void RunCommand_NamesAProjectStartingWithADashByTheProjectOption()
    {
        using var screen = new EnvSetsViewModel(_session, _countdown);

        screen.OpenCommand.Press("-web");
        Assert.Equal($"keypaste run {NamedVault} --stage dev --project=-web -- npm start", screen.OpenProject!.Copy.RunCommand);

        screen.OpenCommand.Press("acme-api");
        Assert.Equal($"keypaste run {NamedVault} --stage dev acme-api -- npm start", screen.OpenProject!.Copy.RunCommand);

        Assert.Equal($"keypaste run {NamedVault} --project=--help -- ", screen.RunCommandFor("--help"));
        Assert.Equal($"keypaste run {NamedVault} acme-api -- ", screen.RunCommandFor("acme-api"));
    }

    /// <summary>
    /// A name holding anything but ASCII letters, digits, <c>_</c>, <c>.</c> and <c>-</c> is quoted so that every shell
    /// commonly used on the platform reads it alike: on macOS and Linux in single quotes, each run of single quotes,
    /// typographic ones included, alone in double quotes, and on Windows in double quotes, unless the name holds a
    /// character one of Windows' shells reads inside them, when there is no line.
    /// </summary>
    [Theory]
    [InlineData("acme-api", "acme-api", "acme-api")]
    [InlineData("-web", "--project=-web", "--project=-web")]
    [InlineData("-web.app", "--project=-web.app", "--project=-web.app")]
    [InlineData("1e5", "1e5", "1e5")]
    [InlineData("my app", "'my app'", "\"my app\"")]
    [InlineData("-my app", "'--project=-my app'", "\"--project=-my app\"")]
    [InlineData("a&b (c) ^e ~#", "'a&b (c) ^e ~#'", "\"a&b (c) ^e ~#\"")]
    [InlineData("café ☕", "'café ☕'", "\"café ☕\"")]
    [InlineData("x‟y", "'x‟y'", "\"x‟y\"")]
    [InlineData("it's", "--project='it'\"'\"'s'", "\"it's\"")]
    [InlineData("-it's", "--project='-it'\"'\"'s'", "\"--project=-it's\"")]
    [InlineData("'q'", "--project=\"'\"'q'\"'\"", "\"'q'\"")]
    [InlineData("Bob’s ‘x’", "--project='Bob'\"’\"'s '\"‘\"'x'\"’\"", "\"Bob’s ‘x’\"")]
    [InlineData("it''s ‘’x", "--project='it'\"''\"'s '\"‘’\"'x'", "\"it''s ‘’x\"")]
    [InlineData("$HOME", "'$HOME'", null)]
    [InlineData("50$ off", "'50$ off'", null)]
    [InlineData("`id`", "'`id`'", null)]
    [InlineData("Hey!", "'Hey!'", null)]
    [InlineData("50% (off)", "'50% (off)'", null)]
    [InlineData("say \"hi\"", "'say \"hi\"'", null)]
    [InlineData("“smart” „low", "'“smart” „low'", null)]
    [InlineData("it's $(id)", "--project='it'\"'\"'s $(id)'", null)]
    public void ACopiedRunCommand_QuotesTheNameForEachPlatformsShells_OrHasNone(string project, string posix, string? windows)
    {
        const string posixVault = "/v/w.kdbx";
        const string windowsVault = @"C:\v\w.kdbx";

        Assert.True(CopiedRunCommand.IsCopyable(project, windows: false));
        Assert.Equal($"keypaste run --vault '{posixVault}' --stage dev {posix} -- npm start", CopiedRunCommand.For(posixVault, project, "dev", "npm start", windows: false));
        Assert.Equal($"keypaste run --vault '{posixVault}' {posix} -- ", CopiedRunCommand.For(posixVault, project, stage: null, command: string.Empty, windows: false));

        Assert.Equal($"keypaste run --stage dev {posix} -- npm start", CopiedRunCommand.For(vault: null, project, "dev", "npm start", windows: false));

        Assert.Equal(windows is not null, CopiedRunCommand.IsCopyable(project, windows: true));
        Assert.Equal(windows is null ? null : $"keypaste run --stage dev {windows} -- npm start", CopiedRunCommand.For(vault: null, project, "dev", "npm start", windows: true));
        Assert.Equal(windows is null ? null : $"keypaste run --vault \"{windowsVault}\" --stage dev {windows} -- npm start", CopiedRunCommand.For(windowsVault, project, "dev", "npm start", windows: true));
        Assert.Equal(windows is null ? null : $"keypaste run --vault \"{windowsVault}\" {windows} -- ", CopiedRunCommand.For(windowsVault, project, stage: null, command: string.Empty, windows: true));
    }

    /// <summary>
    /// The line names the vault it was copied from, so a run asks that vault's session and not the chosen vault's: on
    /// macOS and Linux in single quotes, each run of single quotes alone in double quotes behind <c>--vault=</c>, and on
    /// Windows in double quotes. A path one of the platform's shells would run or change however it is quoted, or one
    /// holding a control character a terminal may act on as it is pasted, gets no line.
    /// </summary>
    [Theory]
    [InlineData("/Users/alex/Work.kdbx", false, "--vault '/Users/alex/Work.kdbx'")]
    [InlineData("/Users/alex/My Vaults/Work $(id) `id` 100% !x \"q\".kdbx", false, "--vault '/Users/alex/My Vaults/Work $(id) `id` 100% !x \"q\".kdbx'")]
    [InlineData("/Users/alex/Alex's ‘x’/Work.kdbx", false, "--vault='/Users/alex/Alex'\"'\"'s '\"‘\"'x'\"’\"'/Work.kdbx'")]
    [InlineData("/Users/alex/a\\b.kdbx", false, null)]
    [InlineData("/Users/alex/a\\'b.kdbx", false, null)]
    [InlineData("/Users/alex/a\nb.kdbx", false, null)]
    [InlineData("/Users/alex/\u001b[201~; id\n.kdbx", false, null)]
    [InlineData(@"C:\Users\Alex Rivera\Work.kdbx", true, @"--vault ""C:\Users\Alex Rivera\Work.kdbx""")]
    [InlineData(@"C:\Users\Alex\Alex's (1) & co; ^x\Work.kdbx", true, @"--vault ""C:\Users\Alex\Alex's (1) & co; ^x\Work.kdbx""")]
    [InlineData(@"C:\Users\Alex\100%\Work.kdbx", true, null)]
    [InlineData(@"C:\Users\Alex\$HOME\Work.kdbx", true, null)]
    [InlineData(@"C:\Users\Alex\`id`\Work.kdbx", true, null)]
    [InlineData(@"C:\Users\Alex\Hey!\Work.kdbx", true, null)]
    [InlineData(@"C:\Users\Alex\“x”\Work.kdbx", true, null)]
    [InlineData(@"\\server\share\Work.kdbx", true, null)]
    [InlineData(@"C:\Users\Alex\\Work.kdbx", true, null)]
    [InlineData(@"C:\Users\Alex\", true, null)]
    [InlineData("C:\\Users\\Alex\tWork.kdbx", true, null)]
    public void ACopiedRunCommand_QuotesTheVaultForEachPlatformsShells_OrHasNone(string vault, bool windows, string? named)
    {
        Assert.Equal(named is not null, CopiedRunCommand.IsCopyableVault(vault, windows));
        Assert.Equal(named is null ? null : $"keypaste run {named} --stage dev acme-api -- npm start", CopiedRunCommand.For(vault, "acme-api", "dev", "npm start", windows));
    }

    /// <summary>
    /// The copied run command hands <c>keypaste</c> the project whole in every shell here it is for, whatever the name
    /// holds, and a project whose name one of them would run or change however it is quoted gets no command: the card
    /// shows none and says why in its place (T-1).
    /// </summary>
    [Theory]
    [InlineData("acme-api")]
    [InlineData("--")]
    [InlineData("-web.app")]
    [InlineData("-1.5")]
    [InlineData("-my app")]
    [InlineData("my app")]
    [InlineData("1e5")]
    [InlineData("0x1F")]
    [InlineData("1kb")]
    [InlineData("007")]
    [InlineData("1..5")]
    [InlineData("a&b|c<d>e;f (g) {h,i} [j]*?~ #k =l @m +n ^o 'p' -- -p")]
    [InlineData("café ☕ 日本 x‟y")]
    [InlineData("Bob’s ‘x’ ‚y‛ –dash— it''s ‘’")]
    [InlineData("-it's 'q'")]
    [InlineData("!PATH! ^ --% -- -p")]
    [InlineData("Hey! !! !-1")]
    [InlineData("50$ off")]
    [InlineData("-it's $(id) 'q'")]
    [InlineData("it's \"quoted\" “x” „y‟ ”z”")]
    [InlineData("$HOME `id` $(id) ${x} @(1) $env:PATH")]
    [InlineData("%PATH% 100% ^")]
    [InlineData("say \"100%\" & \"%PATH%\"")]
    public void ACopiedRunCommand_HandsKeypasteTheProjectWholeInEachShell_OrIsNotOffered(string project)
    {
        using var screen = new EnvSetsViewModel(_session, _countdown);
        screen.OpenCommand.Press(project);
        var card = screen.OpenProject!;

        if (!CopiedRunCommand.IsCopyable(project, OperatingSystem.IsWindows()))
        {
            Assert.False(card.Copy.HasRunCommand);
            Assert.Null(card.Copy.RunCommand);
            Assert.Equal(CopiedRunCommand.NoCommandNote, card.Copy.RunCommandNote);
            Assert.False(card.Copy.CopyRunCommandCommand.CanExecute(null));
            Assert.Null(screen.RunCommandFor(project));
            return;
        }

        var byOption = project.StartsWith('-') || (!OperatingSystem.IsWindows() && project.Any(c => c is '\'' or '‘' or '’' or '‚' or '‛'));
        var named = byOption ? "--project=" + project : project;

        Assert.True(card.Copy.HasRunCommand);
        Assert.Empty(card.Copy.RunCommandNote);
        Assert.True(card.Copy.CopyRunCommandCommand.CanExecute(null));
        Assert.Equal(["run", "--vault", _fixture.Path_, "--stage", "dev", named, "--", "npm", "start"], Pasted(card.Copy.RunCommand!));
        Assert.Equal(["run", "--vault", _fixture.Path_, named, "--", "npm", "start"], Pasted(screen.RunCommandFor(project) + "npm start"));
    }

    /// <summary>
    /// With a second vault open beside the chosen one, its project's copied line names the second vault, whatever its
    /// path holds, and each shell here hands <c>keypaste</c> that path whole; a path one of them would run or change
    /// however it is quoted gets no line, and the card says why in its place.
    /// </summary>
    [Theory]
    [InlineData("Work")]
    [InlineData("My Vaults")]
    [InlineData("Alex's ‘work’ (1) & co; ^x ~#")]
    [InlineData("it''s ‘’ ‚y‛ café ☕ 日本 –dash—")]
    [InlineData("$HOME `id` $(id) ${x} @(1)")]
    [InlineData("100% !x !!")]
    public void ACopiedRunCommand_NamesItsOwnVaultWhole_WhenAnotherIsOpen(string folder)
    {
        var vault = Path.Combine(_fixture.Home, folder, "work.kdbx");
        Directory.CreateDirectory(Path.GetDirectoryName(vault)!);
        using (var created = ClaimedVault.Create(vault, TempVault.Password))
        {
            ProjectVariables.Set(created, "acme-api", "DATABASE_URL", "work-db");
            created.Save();
        }

        using var work = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start), home: _fixture.Home);
        using (var master = TempVault.Secret(TempVault.Password))
        {
            Assert.Equal(UnlockOutcome.Opened, work.TryUnlock(vault, master.Value));
        }

        using var screen = new EnvSetsViewModel(work, _countdown);
        var card = Open(screen);

        if (!CopiedRunCommand.IsCopyableVault(vault, OperatingSystem.IsWindows()))
        {
            Assert.False(card.Copy.HasRunCommand);
            Assert.Null(card.Copy.RunCommand);
            Assert.Equal(CopiedRunCommand.NoCommandForVaultNote, card.Copy.RunCommandNote);
            Assert.False(card.Copy.CopyRunCommandCommand.CanExecute(null));
            Assert.Null(screen.RunCommandFor("acme-api"));
            return;
        }

        string[] named = !OperatingSystem.IsWindows() && vault.Any(c => c is '\'' or '‘' or '’' or '‚' or '‛') ? ["--vault=" + vault] : ["--vault", vault];

        Assert.True(card.Copy.HasRunCommand);
        Assert.Empty(card.Copy.RunCommandNote);
        Assert.Equal(["run", .. named, "--stage", "dev", "acme-api", "--", "npm", "start"], Pasted(card.Copy.RunCommand!));
        Assert.Equal(["run", .. named, "acme-api", "--", "npm", "start"], Pasted(screen.RunCommandFor("acme-api") + "npm start"));
    }

    [Fact]
    public void EntryDetail_ShowsItsEntryReference_UnderEnvToo()
    {
        using var entries = new EntriesViewModel(_session, _countdown);

        entries.Selected = entries.Rows.Single(row => row.GroupPath == "env/acme-api" && row.Title == "variables prod");
        Assert.Equal("kp:///env/acme-api/variables%20prod", entries.Detail!.Reference);

        entries.Selected = entries.Rows.Single(row => row.Title == "example");
        Assert.Equal("kp:///example", entries.Detail!.Reference);
    }

    [Fact]
    public void TheScreen_OpensTheFirstProject_AndTheSidebarsChoiceSwitchesIt()
    {
        using var screen = new EnvSetsViewModel(_session, _countdown);

        Assert.Equal("acme-api", screen.OpenProject?.Name);

        screen.OpenCommand.Press("billing");
        Assert.Equal("billing", screen.OpenProject?.Name);
    }

    [Fact]
    public void The_header_names_the_project()
    {
        using var screen = new EnvSetsViewModel(_session, _countdown);
        var project = Open(screen);

        Assert.Equal("AA", project.Initials);
        Assert.Null(project.Folder.Folder);
        Assert.Equal(["dev", "prod"], project.Folder.Stages);

        screen.OpenCommand.Press("billing");
        Assert.Equal("BI", screen.OpenProject!.Initials);
    }

    [Fact]
    public void A_value_another_stage_repeats_says_so_in_place_of_its_mask()
    {
        ProjectVariables.Set(_session.Unlocked!, "acme-api", "staging", "DATABASE_URL", "dev-db");
        _session.Unlocked!.Save();
        using var screen = new EnvSetsViewModel(_session, _countdown);
        var project = Open(screen);
        project.SelectedProfile = "staging";

        var database = project.Rows.Single(row => row.Key == "DATABASE_URL");
        Assert.True(database.IsSameAs);
        Assert.Equal("Same as dev", database.SameAsNote);
        Assert.Equal(0, database.MaskedLength);
        Assert.Empty(database.From);
        Assert.Empty(database.FromNote);
        Assert.Equal("Missing in dev and staging", project.Rows.Single(row => row.Key == "SENTRY_DSN").MissingNote);
    }

    [Fact]
    public void Rows_follow_the_selected_stage_and_flag_a_stage_missing_a_value()
    {
        using var screen = new EnvSetsViewModel(_session, _countdown);
        var project = Open(screen);

        Assert.Equal(["dev", "prod"], project.Columns.Select(column => column.Name));
        Assert.Equal([true, false], project.Columns.Select(column => column.IsSelected));
        Assert.Equal([1, 0], project.Columns.Select(column => column.MissingCount));
        Assert.Equal("dev, 1 missing value", project.Columns[0].Spoken);
        Assert.Equal("prod, protected", project.Columns[1].Spoken);

        var sentry = project.Rows.Single(row => row.Key == "SENTRY_DSN");
        Assert.Equal(["missing", Mask.Stored], sentry.Cells.Select(cell => cell.Label));
        Assert.Null(sentry.Variable);
        Assert.True(sentry.IsMissingHere);
        Assert.Equal("Missing in dev", sentry.MissingNote);
        var database = project.Rows.Single(row => row.Key == "DATABASE_URL");
        Assert.Equal("DATABASE_URL", database.Variable?.Key);
        Assert.False(database.IsFlagged);
        Assert.Empty(database.From);
        Assert.Empty(database.FromNote);

        // Set value puts the name in the add row and gives its Value the keyboard; the value is typed or pasted there.
        var asked = project.Paste.ValueFocusRequests;
        sentry.Selected.Act.Press();
        Assert.Equal("dev", project.SelectedProfile);
        Assert.Equal("SENTRY_DSN", project.Paste.NewName);
        Assert.Equal(asked + 1, project.Paste.ValueFocusRequests);
        project.Paste.Forget();

        project.Columns.Single(column => column.Name == "prod").Select.Press();
        Assert.Equal("prod", project.SelectedProfile);
        Assert.Equal("SENTRY_DSN", project.Rows.Single(row => row.Key == "SENTRY_DSN").Variable?.Key);

        project.BeginAddProfileCommand.Press();
        project.NewProfile = "staging";
        var beforeStage = project.Paste.FocusRequests;
        project.ConfirmAddProfileCommand.Press();
        Assert.Equal(["dev", "staging", "prod"], project.Columns.Select(column => column.Name));
        Assert.Equal(beforeStage + 1, project.Paste.FocusRequests);

        foreach (var text in project.Rows.SelectMany(row => row.Cells).SelectMany(cell => new[] { cell.Label, cell.Note, cell.Tip ?? string.Empty }))
        {
            Assert.DoesNotContain(_prodValue, text, StringComparison.Ordinal);
            Assert.DoesNotContain("dev-db", text, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task Export_WritesTheChosenFile_AndSaysSo()
    {
        var path = Path.Combine(_fixture.Home, "exported", EnvReferenceFile.FileName);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "old");
        var picker = new ReferencePicker(path);
        using var screen = new EnvSetsViewModel(_session, _countdown, picker);
        var project = Open(screen);

        await project.Copy.ExportReferencesCommand.PressAsync();

        Assert.Equal(1, picker.Calls);
        Assert.StartsWith(project.Copy.ReferencePreview.Split('\n')[0] + "\n", File.ReadAllText(path), StringComparison.Ordinal);
        Assert.StartsWith("Wrote the sealed .env.keypaste", screen.Notice, StringComparison.Ordinal);
        Assert.Null(screen.Error);

        picker.Path = _fixture.Path_;
        await project.Copy.ExportReferencesCommand.PressAsync();
        Assert.Contains("is a vault", screen.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void Each_stage_lists_its_entries_and_an_entry_several_read_is_marked_with_them()
    {
        var stripe = Tagged("services", "Stripe", "STRIPE_KEY", "env:acme-api", "env:acme-api:staging", "env:billing");
        var mail = Tagged("services", "Mail", "MAIL_KEY", "env:acme-api");
        using var screen = new EnvSetsViewModel(_session, _countdown);
        var project = Open(screen);

        Assert.Equal(["dev", "staging", "prod"], project.Environments.Select(environment => environment.Name));
        var dev = project.Environments[0];
        Assert.Equal([ProjectVariables.Home("acme-api"), mail, stripe], dev.Members.Select(member => member.Entry));
        Assert.Equal(["DATABASE_URL", "MAIL_KEY", "STRIPE_KEY"], dev.Members.Select(member => member.KeysText));
        Assert.Equal(["", "", "also staging, billing/dev"], dev.Members.Select(member => member.AlsoText));
        Assert.Equal("also dev, billing/dev", Assert.Single(project.Environments[1].Members).AlsoText);
        var prod = Assert.Single(project.Environments[2].Members);
        Assert.Equal(("variables prod", "env/acme-api/variables prod"), (prod.Display, prod.DisplayPath));

        var cells = project.Rows.Single(row => row.Key == "STRIPE_KEY").Cells;
        Assert.Equal(["services/Stripe · also staging, billing/dev", "services/Stripe · also dev, billing/dev", ""], cells.Select(cell => cell.FullSourceNote));
        var stripeRow = project.Rows.Single(row => row.Key == "STRIPE_KEY");
        Assert.Equal("Stripe", stripeRow.From);
        Assert.Equal("From Stripe", stripeRow.FromNote);
        Assert.Equal("services/Stripe · also staging, billing/dev", stripeRow.FromTip);
        Assert.Equal("Missing in prod", stripeRow.MissingNote);

        var named = project.Rows.Single(row => row.Key == "DATABASE_URL");
        Assert.Empty(named.From);
        Assert.Empty(named.FromNote);
        Assert.Equal("env/acme-api/variables", named.FromTip);
        Assert.Equal(Mask.Stored + ", from env/acme-api/variables", named.Spoken);
        Assert.Contains("env/acme-api/variables", named.Selected.Tip, StringComparison.Ordinal);
        Assert.Equal("Missing in staging", named.MissingNote);

        project.BeginReplace(project.Variables.Single(row => row.Key == "STRIPE_KEY"));
        Assert.Equal(
            "New value for STRIPE_KEY on services/Stripe, which acme-api/dev, acme-api/staging and billing/dev read. The old one stays in the item's history.",
            project.ReplacePrompt);
        project.BeginRemove(project.Variables.Single(row => row.Key == "STRIPE_KEY"));
        Assert.Equal(
            "Remove STRIPE_KEY from Stripe, which acme-api/dev, acme-api/staging and billing/dev read?",
            project.RemovePrompt);
        project.BeginReplace(project.Variables.Single(row => row.Key == "MAIL_KEY"));
        Assert.Equal("New value for MAIL_KEY on services/Mail. The old one stays in the item's history.", project.ReplacePrompt);
    }

    [Fact]
    public void A_form_opens_on_its_own_tab_and_a_tab_change_closes_the_other_tab_forms()
    {
        TaggedStripe();
        using var screen = new EnvSetsViewModel(_session, _countdown);
        var project = Open(screen);

        project.ShowItemsCommand.Press();
        project.BeginReplace(project.Variables[0]);
        Assert.True(project.IsReplacing);
        Assert.True(project.ShowingKeys);

        project.Environments[0].AddEntry.Press();
        Assert.True(project.IsAddingEntry);
        Assert.False(project.IsReplacing);
        Assert.True(project.ShowingItems);

        project.ShowKeysCommand.Press();
        Assert.False(project.IsAddingEntry);
        Assert.True(project.ShowingKeys);
    }

    [Fact]
    public void Add_entry_says_what_it_reaches_and_writes_the_tag_only_when_confirmed()
    {
        var stripe = TaggedStripe();
        var queue = Tagged("services", "Queue", "QUEUE_KEY");
        Tagged(".keypaste/tokens", "planted", "PLANTED_KEY");
        Tagged("services", "Deleted", "DELETED_KEY");
        Assert.Equal(DeletionOutcome.Recycled, _session.Unlocked!.RemoveEntry(new EntryName("services", "Deleted")));
        _session.Unlocked.Save();
        using var screen = new EnvSetsViewModel(_session, _countdown);
        var project = Open(screen);

        project.Environments[0].AddEntry.Press();
        Assert.True(project.IsAddingEntry);
        Assert.Equal("Add an item to dev", project.AddEntryTitle);
        var offered = project.EntryCandidates.Select(candidate => candidate.Entry).ToList();
        Assert.Contains(queue, offered);
        Assert.Contains(ProjectVariables.Home("acme-api", "prod"), offered);
        Assert.DoesNotContain(stripe, offered);
        Assert.DoesNotContain(ProjectVariables.Home("acme-api"), offered);
        Assert.DoesNotContain(offered, entry => entry.Title is "planted" or "Deleted");

        project.EntryFilter = "QUEUE";
        project.ChosenEntry = Assert.Single(project.EntryCandidates);
        Assert.Equal("Queue", project.ChosenEntry!.Display);
        Assert.Equal(["Queue adds QUEUE_KEY to dev."], project.TagChangeLines);
        Assert.Equal("Add to dev", project.TagChangeAction);

        var before = File.ReadAllBytes(_fixture.Path_);
        project.CancelTagChangeCommand.Press();
        Assert.False(project.IsConfirmingTagChange);
        Assert.Empty(_session.Unlocked.Tags(queue)!);
        Assert.Equal(before, File.ReadAllBytes(_fixture.Path_));

        project.ChosenEntry = Assert.Single(project.EntryCandidates);
        project.ConfirmTagChangeCommand.Press();

        Assert.Null(screen.Error);
        Assert.Equal("Added services/Queue to acme-api/dev.", screen.Notice);
        Assert.False(project.IsAddingEntry);
        Assert.Contains(queue, project.Environments[0].Members.Select(member => member.Entry));
        Assert.Contains("QUEUE_KEY", project.Variables.Select(row => row.Key));
        using var saved = ClaimedVault.Open(_fixture.Path_, TempVault.Password);
        Assert.Equal(["env:acme-api"], saved.Tags(queue));
    }

    [Fact]
    public void Remove_entry_takes_off_every_tag_that_puts_it_there_and_keeps_the_entry_and_its_fields()
    {
        var mail = Tagged("services", "Mail", "MAIL_KEY", "env:acme-api", "env:acme-api:dev", "finance");
        using var screen = new EnvSetsViewModel(_session, _countdown);
        var project = Open(screen);

        project.Environments[0].Members.Single(member => member.Entry == mail).Remove.Press();
        Assert.Equal(
            ["Removing env:acme-api, env:acme-api:dev takes services/Mail out of acme-api/dev.", "Leaving acme-api/dev: MAIL_KEY."],
            project.TagChangeLines);
        Assert.Equal("Remove from dev", project.TagChangeAction);

        var before = File.ReadAllBytes(_fixture.Path_);
        project.CancelTagChangeCommand.Press();
        Assert.Equal(before, File.ReadAllBytes(_fixture.Path_));

        project.Environments[0].Members.Single(member => member.Entry == mail).Remove.Press();
        project.ConfirmTagChangeCommand.Press();

        Assert.Null(screen.Error);
        Assert.Equal("Removed services/Mail from acme-api/dev. The item and its fields are kept.", screen.Notice);
        Assert.DoesNotContain(mail, project.Environments[0].Members.Select(member => member.Entry));
        Assert.DoesNotContain("MAIL_KEY", project.Variables.Select(row => row.Key));
        using var saved = ClaimedVault.Open(_fixture.Path_, TempVault.Password);
        Assert.Equal(["finance"], saved.Tags(mail));
        Assert.Equal("mail_key-sentinel", saved.ReadField(mail, "MAIL_KEY"));
        Assert.Empty(saved.ReadRecycled());
    }

    [Fact]
    public void The_screen_names_every_tag_that_puts_its_entry_in_no_project()
    {
        Tagged("services", "Odd", "ODD_KEY", "env:acme-api:Prod", "env:acme-api:Bad_Stage");
        using var screen = new EnvSetsViewModel(_session, _countdown);

        Assert.Equal(2, screen.MalformedTags.Count);
        var cased = screen.MalformedTags.Single(problem => problem.HasFix);
        Assert.Equal("Odd's tag Prod isn't a stage name.", cased.Sentence);
        Assert.Equal("Change to prod", cased.FixLabel);
        var broken = screen.MalformedTags.Single(problem => !problem.HasFix);
        Assert.StartsWith("Odd has the tag env:acme-api:Bad_Stage, which puts it in no project: ", broken.Sentence, StringComparison.Ordinal);
        Assert.DoesNotContain("Odd", Open(screen).Environments.SelectMany(environment => environment.Members).Select(member => member.Display));
    }

    [Fact]
    public void A_tag_cased_wrong_changes_to_its_stage_only_once_what_it_reaches_is_confirmed()
    {
        var odd = Tagged("services", "Odd", "ODD_KEY", "env:acme-api:Prod");
        using var screen = new EnvSetsViewModel(_session, _countdown);
        var before = File.ReadAllBytes(_fixture.Path_);

        screen.MalformedTags[0].Change.Press();
        Assert.True(screen.IsConfirmingFix);
        Assert.Contains(screen.FixLines, line => line.Contains("acme-api/prod", StringComparison.Ordinal));
        screen.CancelFixCommand.Press();
        Assert.Equal(before, File.ReadAllBytes(_fixture.Path_));

        screen.MalformedTags[0].Change.Press();
        screen.ConfirmFixCommand.Press();

        Assert.Null(screen.Error);
        Assert.Empty(screen.MalformedTags);
        using var saved = ClaimedVault.Open(_fixture.Path_, TempVault.Password);
        Assert.Equal(["env:acme-api:prod"], saved.Tags(odd));
    }


    [Fact]
    public async Task An_open_form_or_preview_takes_the_accent_from_the_banner()
    {
        TaggedStripe();
        using var screen = new EnvSetsViewModel(_session, _countdown);
        var project = Open(screen);

        Assert.False(project.IsFormOpen);
        await EnvPasting.PreviewAsync(project, "STRIPE_KEY=another-value");
        Assert.True(project.IsFormOpen);
        project.Paste.CancelCommand.Execute(null);
        Assert.False(project.IsFormOpen);
    }

    /// <summary>An ordinary entry holding <paramref name="key"/> as a field, with these tags, saved.</summary>
    private EntryName Tagged(string group, string title, string key, params string[] tags)
    {
        var vault = _session.Unlocked!;
        var entry = new EntryName(group, title);
        vault.AddEntry(new VaultEntry { GroupPath = group, Title = title, Password = title + "-login" });
        Assert.True(vault.SetFields(entry, [new FieldWrite(key, key.ToLowerInvariant() + "-sentinel")]));

        foreach (var tag in tags)
        {
            Assert.True(vault.AddTag(entry, tag));
        }

        vault.Save();
        return entry;
    }

    /// <summary>An ordinary entry tagged into one of acme-api's environments, dev unless named, holding STRIPE_KEY as a field, saved.</summary>
    private EntryName TaggedStripe(string tag = "env:acme-api")
    {
        var vault = _session.Unlocked!;
        var stripe = new EntryName("services", "Stripe");
        vault.AddEntry(new VaultEntry { GroupPath = "services", Title = "Stripe", Password = "stripe-login" });
        Assert.True(vault.SetFields(stripe, [new FieldWrite("STRIPE_KEY", "stripe-sentinel")]));
        Assert.True(vault.AddTag(stripe, tag));
        vault.Save();
        return stripe;
    }

    /// <summary>How the copied line names the fixture's vault, whose temporary path holds no quote.</summary>
    private string NamedVault => OperatingSystem.IsWindows() ? $"--vault \"{_fixture.Path_}\"" : $"--vault '{_fixture.Path_}'";

    private static EnvProjectViewModel Open(EnvSetsViewModel screen)
    {
        screen.OpenCommand.Press("acme-api");
        return screen.OpenProject!;
    }

    /// <summary>
    /// The arguments <c>keypaste</c> gets from a copied line in each shell here it is for, run as it is with
    /// <c>Keypaste.EnvReporter</c> on PATH as <c>keypaste</c>: Command Prompt, Windows PowerShell, Git Bash and, where
    /// installed, PowerShell 7 on Windows, and elsewhere <c>sh</c>, <c>bash</c>, <c>zsh</c>, <c>fish</c> and PowerShell 7
    /// where installed. Each must hand it the same arguments.
    /// </summary>
    private static List<string> Pasted(string copied)
    {
        var reporter = Helper("Keypaste.EnvReporter");
        Assert.True(File.Exists(reporter), $"build Keypaste.EnvReporter first: {reporter}");
        var bin = Directory.CreateTempSubdirectory("keypaste-pasted-").FullName;

        try
        {
            foreach (var file in Directory.GetFiles(Path.GetDirectoryName(reporter)!))
            {
                File.Copy(file, Path.Combine(bin, Path.GetFileName(file)));
            }

            var keypaste = Path.Combine(bin, OperatingSystem.IsWindows() ? "keypaste.exe" : "keypaste");
            File.Copy(reporter, keypaste);
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(keypaste, File.GetUnixFileMode(reporter));
            }

            var windowsPowerShell = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
            Assert.True(!OperatingSystem.IsWindows() || File.Exists(windowsPowerShell), $"Windows PowerShell is missing: {windowsPowerShell}");

            List<(ProcessStartInfo Start, string? Input)> shells = [];

            if (OperatingSystem.IsWindows())
            {
                shells.Add((new ProcessStartInfo(Environment.GetEnvironmentVariable("ComSpec")!, $"/d /s /c \"{copied}\""), null));

                // Git Bash reads the line on its input, as a paste reaches it, so the MSYS runtime's own reading of a
                // Windows command line plays no part.
                shells.Add((new ProcessStartInfo(GitBash()) { ArgumentList = { "-s" } }, copied + "\n"));
            }
            else
            {
                foreach (var path in new[] { "/bin/sh", "/bin/bash", "/bin/zsh" }.Where(File.Exists))
                {
                    shells.Add((new ProcessStartInfo(path) { ArgumentList = { "-c", copied } }, null));
                }

                if (OnPath("fish") is { } fish)
                {
                    shells.Add((new ProcessStartInfo(fish) { ArgumentList = { "--no-config", "-c", copied } }, null));
                }
            }

            foreach (var path in new[] { OperatingSystem.IsWindows() ? windowsPowerShell : null, OnPath(OperatingSystem.IsWindows() ? "pwsh.exe" : "pwsh") }.OfType<string>())
            {
                var encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(copied));
                var powerShell = new ProcessStartInfo(path) { ArgumentList = { "-NoProfile", "-NonInteractive", "-EncodedCommand", encoded } };
                LeavePowerShellItsOwnRuntime(powerShell);
                shells.Add((powerShell, null));
            }

            List<string>? pasted = null;

            foreach (var (start, input) in shells)
            {
                start.WorkingDirectory = bin;
                start.Environment["PATH"] = bin + Path.PathSeparator + Environment.GetEnvironmentVariable("PATH");
                start.RedirectStandardInput = input is not null;
                start.StandardInputEncoding = input is null ? null : new UTF8Encoding(false);
                start.RedirectStandardOutput = true;
                start.RedirectStandardError = true;
                using var shell = Process.Start(start) ?? throw new InvalidOperationException($"{start.FileName} did not start");
                if (input is not null)
                {
                    shell.StandardInput.Write(input);
                    shell.StandardInput.Close();
                }

                var output = shell.StandardOutput.ReadToEnd();
                var error = shell.StandardError.ReadToEnd();
                Assert.True(shell.WaitForExit(TimeSpan.FromSeconds(60)), $"{start.FileName} did not exit");

                Assert.True(shell.ExitCode == 0, $"{start.FileName} exited {shell.ExitCode} on {copied}: {error}");
                var arguments = output.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(json => JsonSerializer.Deserialize<string>(json.TrimEnd('\r'))!).ToList();
                Assert.True(pasted is null || pasted.SequenceEqual(arguments), $"{start.FileName} made [{string.Join(", ", arguments)}] of {copied}, where another shell made [{string.Join(", ", pasted ?? [])}]");
                pasted = arguments;
            }

            return pasted ?? throw new InvalidOperationException("no shell to paste into was found");
        }
        finally
        {
            Directory.Delete(bin, recursive: true);
        }
    }

    /// <summary>
    /// Lets a framework-dependent pwsh, such as Homebrew's, start on the runtime its launcher names in <c>DOTNET_ROOT</c>,
    /// which the test host's <c>DOTNET_ROOT_&lt;arch&gt;</c> would outrank, and lets the reporter it starts roll forward
    /// onto that runtime. A self-contained pwsh ignores both, and the reporter under it finds the root it found before.
    /// </summary>
    private static void LeavePowerShellItsOwnRuntime(ProcessStartInfo start)
    {
        foreach (var name in start.Environment.Keys.Where(name => name.StartsWith("DOTNET_ROOT_", StringComparison.OrdinalIgnoreCase)).ToList())
        {
            start.Environment.TryAdd("DOTNET_ROOT", start.Environment[name]);
            start.Environment.Remove(name);
        }

        start.Environment["DOTNET_ROLL_FORWARD"] = "Major";
    }

    /// <summary>Git for Windows' Git Bash, found above <c>git.exe</c> as <c>verify.ps1</c> finds it, since Windows' own <c>bash.exe</c> starts WSL.</summary>
    private static string GitBash()
    {
        var git = OnPath("git.exe");

        for (var directory = Path.GetDirectoryName(git); directory is not null; directory = Path.GetDirectoryName(directory))
        {
            var bash = Path.Combine(directory, "bin", "bash.exe");
            if (File.Exists(bash))
            {
                return bash;
            }
        }

        throw new InvalidOperationException($"Git Bash was not found above {git ?? "git.exe, which is not on PATH"}");
    }

    private static string? OnPath(string name) =>
        (Environment.GetEnvironmentVariable("PATH") ?? string.Empty)
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Select(directory => Path.Combine(directory, name))
            .FirstOrDefault(File.Exists);

    private static string Helper(string name)
    {
        var directory = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(directory, "keypaste.app.slnx")))
        {
            directory = Path.GetDirectoryName(directory.TrimEnd(Path.DirectorySeparatorChar))
                ?? throw new InvalidOperationException("Could not locate keypaste.app.slnx above " + AppContext.BaseDirectory);
        }

        var configuration = AppContext.BaseDirectory.Contains("debug", StringComparison.OrdinalIgnoreCase) ? "debug" : "release";
        return Path.Combine(directory, "artifacts", "bin", name, configuration, OperatingSystem.IsWindows() ? name + ".exe" : name);
    }

    private sealed class ReferencePicker(string path) : IVaultFilePicker
    {
        internal string? Path { get; set; } = path;

        internal int Calls { get; private set; }

        public Task<string?> PickExistingAsync() => Task.FromResult<string?>(null);

        public Task<string?> PickNewAsync() => Task.FromResult<string?>(null);

        public Task<string?> PickExportDestinationAsync(string suggestedName) => Task.FromResult<string?>(null);

        public Task<string?> PickKeyfileAsync() => Task.FromResult<string?>(null);

        public Task<string?> PickDotEnvAsync() => Task.FromResult<string?>(null);

        public Task<string?> PickFolderAsync() => Task.FromResult<string?>(null);

        public Task<string?> PickReferenceFileAsync(string suggestedName, string? directory)
        {
            Calls++;
            return Task.FromResult(Path);
        }
    }
}
