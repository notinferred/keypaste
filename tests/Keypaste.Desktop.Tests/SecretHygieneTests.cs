using System.Collections;
using System.Reflection;
using Keypaste.Core;
using Keypaste.Core.Home;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Clipboard;
using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Desktop.ViewModels.Projects;
using Keypaste.Desktop.ViewModels.Shell;
using Keypaste.Desktop.ViewModels.Vaults;
using Xunit;

namespace Keypaste.Desktop.Tests;

/// <summary>
/// What the desktop app puts on screen from inside the vault.
/// </summary>
/// <remarks>
/// <para>
/// A blanket claim that no destination surfaces anything from inside the vault cannot hold once
/// the app lists entries, so what belongs on screen has to be decided. This is that decision,
/// written down as assertions.
/// </para>
/// <para>
/// <b>The blanket claim was not given an allow-set, and that is the point.</b> Moving four of five
/// sentinels into an allowed column would leave a test that passes for an implementation with no
/// list, no detail pane and no copy button — the surviving sentinel never reaches a view model
/// anyway, because the copy path reads the password out of the open vault and hands it straight to
/// the clipboard. So the blanket claim is replaced by four two-sided ones, each saying both what
/// must be present and what must be absent, and by one new invariant that is genuinely total:
/// <b>after a lock, every surface built while unlocked holds no sentinel of any kind, including the
/// ones it was allowed to show a moment earlier.</b>
/// </para>
/// <para>
/// <b>What may appear where.</b> A list row carries a title, a kind, a group, its agent use, a
/// username and a URL, as KeePassXC's table does, and never a password, a note or a custom field's
/// value. The detail pane widens to the notes for the one entry a person selected —
/// <c>keypaste get</c>'s scope minus the password. A password appears nowhere, in any state,
/// including after Copy.
/// </para>
/// </remarks>
[Trait("Level", "Integration")]
public sealed class SecretHygieneTests
{
    /// <summary>The strings that must never reach a screen.</summary>
    internal const string Master = "correct horse battery staple";

    internal const string SentinelPassword = "SENTINEL-PASSWORD-a17f3c";
    internal const string SentinelUsername = "SENTINEL-USERNAME-b28e4d";

    /// <summary>
    /// Part of <see cref="SentinelUsername"/>, which is what a search is given.
    /// </summary>
    /// <remarks>
    /// A query is on the screen because somebody typed it, so searching the whole value would find
    /// it in the search box and say nothing about whether the row carries it. A fragment is also
    /// what a person actually types.
    /// </remarks>
    internal const string SentinelUsernameFragment = "USERNAME-b28";
    internal const string SentinelUrl = "https://SENTINEL-URL-c39f5e.example";
    internal const string SentinelNotes = "SENTINEL-NOTES-d40a6f";
    internal const string SentinelTitle = "SENTINEL-TITLE-e51b70";
    internal const string SentinelGroup = "SENTINEL-GROUP-a904c2";

    /// <summary>
    /// The password of a second entry, in the same group, whose title <em>is</em> on the list.
    /// </summary>
    /// <remarks>
    /// Load-bearing, and the reason the count is not five. "The list shows names and no field
    /// value" asserted against the selected entry's password alone would pass for an implementation
    /// that read every entry's password into every row and happened to render only the title — the
    /// rows would carry it, <c>ToString()</c> would surface it, and a binding typo would put it on
    /// screen. This entry is never selected, so its password's absence is a claim about the list
    /// rather than about selection.
    /// </remarks>
    internal const string SentinelUnselectedPassword = "SENTINEL-OTHER-PASSWORD-f62c81";

    internal const string SentinelUnselectedTitle = "SENTINEL-OTHER-TITLE-30bd19";

    /// <summary>A key left in the unselected entry's notes, which Security › Findings names.</summary>
    internal const string SentinelNoteKey = "SENTINEL_NOTE_KEY";

    /// <summary>That key's value, which the recommendation never holds.</summary>
    internal const string SentinelNoteKeyValue = "SENTINEL-NOTE-KEY-VALUE-5e1f0a";

    /// <summary>A GitHub token on a line of its own in the same notes.</summary>
    internal const string SentinelNoteToken = "ghp_SENTINELNOTETOKEN8a3b6c";

    /// <summary>
    /// The password the sentinel entry used to have, kept in its KeePass history.
    /// </summary>
    /// <remarks>
    /// The entry pane can show this one, while somebody holds it, and nothing else about the entry
    /// changes when it does. Having it in the fixture means every sweep in this file
    /// now runs against an entry that has a history, so a pane that read one eagerly and kept it
    /// fails here rather than in the one test that thought to look.
    /// </remarks>
    internal const string SentinelSupersededPassword = "SENTINEL-SUPERSEDED-PASSWORD-2f9a63";

    internal const string SentinelProject = "SENTINEL-PROJECT-3ac71d";
    internal const string SentinelEnvKey = "SENTINEL_ENV_KEY_9B2E";
    internal const string SentinelEnvValue = "SENTINEL-ENV-VALUE-7d5e08";

    /// <summary>
    /// A variable in a second project, whose card is on screen and never opened.
    /// </summary>
    /// <remarks>
    /// The env half of <see cref="SentinelUnselectedPassword"/>'s argument. A card that read its
    /// project's values in order to say "3 variables" would carry this one, and "the cards hold
    /// names and counts" would be a claim about the project somebody happened to open.
    /// </remarks>
    internal const string SentinelOtherEnvValue = "SENTINEL-OTHER-ENV-VALUE-11c4b9";

    internal const string SentinelOtherProject = "SENTINEL-OTHER-PROJECT-6e0a44";

    /// <summary>A protected custom field's value on the selected entry.</summary>
    internal const string SentinelFieldValue = "SENTINEL-FIELD-VALUE-8f14c2";

    /// <summary>A plain custom field's value on the selected entry, masked like a protected one.</summary>
    internal const string SentinelPlainFieldValue = "SENTINEL-PLAIN-FIELD-VALUE-d3a6e9";

    private static readonly string[] _everySentinel =
    [
        SentinelPassword,
        SentinelUsername,
        SentinelUrl,
        SentinelNotes,
        SentinelTitle,
        SentinelGroup,
        SentinelUnselectedPassword,
        SentinelUnselectedTitle,
        SentinelSupersededPassword,
        SentinelProject,
        SentinelEnvKey,
        SentinelEnvValue,
        SentinelOtherEnvValue,
        SentinelOtherProject,
        SentinelFieldValue,
        SentinelPlainFieldValue,
    ];

    /// <summary>The strings with no legitimate surface anywhere, in any state.</summary>
    /// <remarks>
    /// A password, a value in a project nobody opened, and the master password. No view model
    /// carries any of them. <see cref="SentinelPassword"/> can be drawn while its cell is held, by the
    /// control and never by a view model, which
    /// <see cref="The_entry_pane_hands_its_current_password_only_to_a_hold"/> checks; the env value
    /// and the superseded password have their own hold tests for the same reason.
    /// </remarks>
    private static readonly string[] _neverAnywhere =
    [
        SentinelPassword,
        SentinelUnselectedPassword,
        SentinelOtherEnvValue,
        SentinelFieldValue,
        SentinelPlainFieldValue,
        SentinelNoteKeyValue,
        SentinelNoteToken,
        Master,
    ];

    /// <summary>
    /// No destination surfaces a password, on any screen, in any state.
    /// </summary>
    /// <remarks>
    /// The part of the no-surface rule with no exception, narrowed to the strings that never have a reason to be
    /// anywhere. Every destination is still walked, and every property is still reflected over, so a
    /// screen added in six months is covered without anybody remembering this file exists.
    /// </remarks>
    [Fact]
    public void No_destination_surfaces_a_password()
    {
        using var fixture = new SentinelVault();
        using var session = Unlocked(fixture);
        using var shell = new ShellViewModel(session, fixture.Home, authority: null);

        foreach (var destination in Destinations.All)
        {
            shell.Current = destination;

            foreach (var text in Surface(shell).Concat(Surface(shell.Content)))
            {
                foreach (var sentinel in _neverAnywhere)
                {
                    Assert.DoesNotContain(sentinel, text, StringComparison.Ordinal);
                }
            }
        }
    }

    /// <summary>
    /// Security › Findings names the keys left in notes and holds none of their values,
    /// before and after a lock.
    /// </summary>
    [Fact]
    public async Task The_recommendations_list_holds_keys_and_no_value()
    {
        using var fixture = new SentinelVault();
        using var session = Unlocked(fixture);
        using var shell = new ShellViewModel(session, fixture.Home, authority: null);
        var list = shell.Recommendations;
        await list.Checking;

        shell.Current = Destinations.Of(DestinationKind.Settings);
        var surfaced = Surface(list).Concat(Surface(shell.Content)).ToList();

        Assert.Contains(surfaced, text => text.Contains(SentinelNoteKey, StringComparison.Ordinal));
        Assert.Contains(surfaced, text => text.Contains("GITHUB_TOKEN", StringComparison.Ordinal));
        Assert.DoesNotContain(surfaced, text => text.Contains(SentinelNoteKeyValue, StringComparison.Ordinal));
        Assert.DoesNotContain(surfaced, text => text.Contains(SentinelNoteToken, StringComparison.Ordinal));

        session.Lock(VaultLockReason.Manual);
        shell.Dispose();

        Assert.Empty(list.Rows);
        Assert.DoesNotContain(Surface(list), text => text.Contains(SentinelNoteKey, StringComparison.Ordinal));
    }

    /// <summary>
    /// The list holds names, usernames and URLs, and no password, note or custom field value — including
    /// for an entry nobody selected.
    /// </summary>
    [Fact]
    public void The_entry_list_holds_names_usernames_and_urls_and_no_secret()
    {
        using var fixture = new SentinelVault();
        using var session = Unlocked(fixture);
        using var shell = new ShellViewModel(session, fixture.Home, authority: null);

        shell.Current = Destinations.All[0];
        var entries = Assert.IsType<EntriesViewModel>(shell.Content);

        // First, that the list actually listed something. Without this the sweep below passes for a
        // screen that renders nothing at all.
        //
        // Four rows, not two: the fixture keeps a project's variables on one tagged item env/<project>/.env,
        // an ordinary entry `keypaste ls` lists too.
        Assert.Equal(4, entries.Rows.Count);
        Assert.Contains(entries.Rows, row => row.Title == SentinelTitle);
        Assert.Contains(entries.Rows, row => row.GroupPath == "env/" + SentinelProject && row.Title == ProjectVariables.Home(SentinelProject).Title);
        Assert.Contains(entries.Rows, row => row.Title == SentinelUnselectedTitle);

        // The username and the URL are columns now, on purpose.
        var chosen = entries.Rows.Single(listed => listed.Title == SentinelTitle);
        Assert.Equal((SentinelUsername, SentinelUrl), (chosen.DisplayUsername, chosen.DisplayUrl));

        // And then that no secret came with them.
        AssertNoSecret(Surface(entries));
    }

    /// <summary>What no list row may hold: a password, a note, a custom field's value or a project's value.</summary>
    private static void AssertNoSecret(IEnumerable<string> surfaced)
    {
        foreach (var text in surfaced)
        {
            foreach (var sentinel in new[]
            {
                SentinelPassword,
                SentinelUnselectedPassword,
                SentinelSupersededPassword,
                SentinelNotes,
                SentinelNoteKeyValue,
                SentinelFieldValue,
                SentinelPlainFieldValue,
                SentinelEnvValue,
                SentinelOtherEnvValue,
            })
            {
                Assert.DoesNotContain(sentinel, text, StringComparison.Ordinal);
            }
        }
    }

    /// <summary>
    /// A search that matched a username shows it on the row, and its result holds no secret.
    /// </summary>
    /// <remarks>
    /// The test above is about an unfiltered list. This one is about a filtered list, where a
    /// row is in the list <em>because of</em> a field: the comparison happens in <c>Vault.Search</c>,
    /// which never reads a password, a note or a custom field, so a filtered list holds no more than
    /// an unfiltered one does.
    /// </remarks>
    [Fact]
    public void A_search_that_matched_a_username_shows_it_and_holds_no_secret()
    {
        using var fixture = new SentinelVault();
        using var session = Unlocked(fixture);
        using var shell = new ShellViewModel(session, fixture.Home, authority: null);

        shell.Current = Destinations.All[0];
        var entries = Assert.IsType<EntriesViewModel>(shell.Content);

        entries.Search = SentinelUsernameFragment;

        // The positive control. Without it the sweep passes for a search that found nothing, which
        // is the shape every negative claim in this file is written against.
        var row = Assert.Single(entries.Rows);
        Assert.Equal(SentinelTitle, row.Title);
        Assert.Equal(string.Empty, row.Why);
        Assert.Equal(UseText.MatchedUsername(row.DisplayUsername), row.SecondLine);

        AssertNoSecret(Surface(entries));
    }

    /// <summary>
    /// A query is what somebody was looking for in this vault, so a lock takes it too.
    /// </summary>
    [Fact]
    public void A_lock_takes_the_query_and_the_result_with_everything_else()
    {
        using var fixture = new SentinelVault();
        using var session = Unlocked(fixture);
        using var shell = new ShellViewModel(session, fixture.Home, authority: null);

        shell.Current = Destinations.All[0];
        var entries = Assert.IsType<EntriesViewModel>(shell.Content);

        entries.Search = SentinelUsernameFragment;
        Assert.NotEmpty(entries.Rows);

        session.Lock(VaultLockReason.Manual);
        shell.Dispose();

        Assert.Empty(entries.Search);
        Assert.Empty(entries.Rows);

        foreach (var text in Surface(entries))
        {
            foreach (var sentinel in _everySentinel)
            {
                Assert.DoesNotContain(sentinel, text, StringComparison.Ordinal);
            }
        }
    }

    /// <summary>
    /// A trash row holds the name and where it came from, and no field value.
    /// </summary>
    /// <remarks>
    /// <see cref="RecycledEntry"/> says in prose that it carries no secret. This is what holds it:
    /// the same walk every other surface here gets, so adding a <c>Password</c> to that record
    /// fails a test rather than passing a review. A trash view keeps its whole list for as long as
    /// it is open, so every row it holds is swept.
    /// </remarks>
    [Fact]
    public void A_trash_row_holds_the_name_and_where_it_came_from_and_no_field_value()
    {
        using var fixture = new SentinelVault();
        using var session = Unlocked(fixture);

        var vault = session.Unlocked!;

        Assert.Equal(
            DeletionOutcome.Recycled,
            vault.RemoveEntry(new EntryName(SentinelGroup, SentinelTitle)));

        Assert.Equal(
            DeletionOutcome.Recycled,
            vault.RemoveEntry(ProjectVariables.Home(SentinelProject)));

        var rows = vault.ReadRecycled();

        // First, that there is something to sweep. Without this the sweep below passes for a
        // recovery list that lists nothing at all.
        Assert.Equal(2, rows.Count);
        Assert.Contains(rows, row => row.Title == SentinelTitle);
        Assert.Contains(rows, row => row.OriginalGroupPath == SentinelGroup);

        foreach (var row in rows)
        {
            foreach (var text in Surface(row).Concat(Surface(row.Id)))
            {
                foreach (var sentinel in new[]
                {
                    SentinelPassword,
                    SentinelUsername,
                    SentinelUrl,
                    SentinelNotes,
                    SentinelEnvValue,
                })
                {
                    Assert.DoesNotContain(sentinel, text, StringComparison.Ordinal);
                }
            }
        }
    }

    /// <summary>Trash rows of one name hold the username, else the website's host, that tells each from the others, and no other value.</summary>
    [Fact]
    public void Trash_rows_of_one_name_hold_only_what_tells_them_apart()
    {
        using var fixture = new SentinelVault();
        using var session = Unlocked(fixture);
        var vault = session.Unlocked!;
        var name = new EntryName(SentinelGroup, SentinelTitle);
        Assert.Equal(DeletionOutcome.Recycled, vault.RemoveEntry(name));

        foreach (var url in new[] { "https://twin.example", "https://robot:" + SentinelPassword + "@robot.example" })
        {
            vault.AddEntry(new VaultEntry { GroupPath = SentinelGroup, Title = SentinelTitle, Username = "twin", Password = SentinelPassword, Url = url, Notes = SentinelNotes });
            Assert.Equal(DeletionOutcome.Recycled, vault.RemoveEntry(name));
        }

        var rows = vault.ReadRecycled();
        Assert.Equal(["", SentinelUsername, "twin.example"], rows.Select(row => row.Tell).OrderBy(tell => tell!.Length == 0 ? 0 : tell == SentinelUsername ? 1 : 2));

        foreach (var text in rows.SelectMany(Surface))
        {
            Assert.All([SentinelPassword, SentinelUrl, SentinelNotes], sentinel => Assert.DoesNotContain(sentinel, text, StringComparison.Ordinal));
        }
    }

    /// <summary>A deleted item open in Trash holds what the item pane shows in the clear, and never a value it hides.</summary>
    [Fact]
    public void An_open_trash_item_never_holds_a_hidden_value()
    {
        using var fixture = new SentinelVault();
        using var session = Unlocked(fixture);
        using var countdown = new Keypaste.Desktop.Clipboard.ClipboardCountdown(new FakeClipboard(), TimeProvider.System);
        Assert.True(session.Unlocked!.SetNoteHidden(new EntryName(SentinelGroup, SentinelTitle), "Notes", true));
        Assert.Equal(DeletionOutcome.Recycled, session.Unlocked!.RemoveEntry(new EntryName(SentinelGroup, SentinelTitle)));

        using var trash = new TrashViewModel(session, countdown);
        trash.Selected = Assert.Single(trash.Rows);
        var item = trash.Item!;
        Assert.Contains(item.Fields.SelectMany(Surface), text => text.Contains(SentinelUsername, StringComparison.Ordinal));

        foreach (var text in Surface(trash).Concat(Surface(item)).Concat(item.Fields.SelectMany(Surface)))
        {
            Assert.DoesNotContain(SentinelPassword, text, StringComparison.Ordinal);
            Assert.DoesNotContain(SentinelNotes, text, StringComparison.Ordinal);
        }
    }

    /// <summary>
    /// Selecting an entry widens the surface to the fields that were asked for, and no further.
    /// </summary>
    [Fact]
    public void The_detail_pane_shows_the_chosen_entry_and_never_its_password()
    {
        using var fixture = new SentinelVault();
        using var session = Unlocked(fixture);
        using var shell = new ShellViewModel(session, fixture.Home, authority: null);

        shell.Current = Destinations.All[0];
        var entries = Assert.IsType<EntriesViewModel>(shell.Content);
        entries.Selected = entries.Rows.Single(row => row.Title == SentinelTitle);

        var detail = entries.Detail;
        Assert.NotNull(detail);

        // The widening, asserted rather than assumed: these are on screen on purpose.
        Assert.Equal(SentinelUsername, detail.Username);
        Assert.Equal(SentinelUrl, detail.Url);
        Assert.Equal(SentinelNotes, detail.Notes);

        // And the line it stops at.
        foreach (var text in Surface(detail))
        {
            Assert.DoesNotContain(SentinelPassword, text, StringComparison.Ordinal);
            Assert.DoesNotContain(SentinelUnselectedPassword, text, StringComparison.Ordinal);
        }

        // The mask is told how long it is and nothing about what it is.
        Assert.Equal(SentinelPassword.Length, detail.PasswordLength);
        Assert.Equal(SentinelPassword.Length, detail.MaskedLength);
    }

    /// <summary>
    /// The history list holds times and masks, and hands a superseded password only to a hold.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The entry half of <c>Revealing_is_one_value_at_a_time_and_ends_with_the_hold</c>. The value
    /// legitimately reaches a screen here, so what has to hold instead is narrower: a row carries
    /// how long the password was and when it was current, the view model records which revision is
    /// revealed rather than what it holds, and the characters go from the open vault straight to
    /// the control that draws them.
    /// </para>
    /// <para>
    /// The list is opened deliberately, because the pane reads no history until it is asked.
    /// </para>
    /// </remarks>
    [Fact]
    public void The_history_list_holds_times_and_masks_and_no_old_value()
    {
        using var fixture = new SentinelVault();
        using var session = Unlocked(fixture);
        using var shell = new ShellViewModel(session, fixture.Home, authority: null);

        shell.Current = Destinations.All[0];
        var entries = Assert.IsType<EntriesViewModel>(shell.Content);
        entries.Selected = entries.Rows.Single(row => row.Title == SentinelTitle);

        var detail = entries.Detail!;
        detail.History.ToggleCommand.Press();

        var revision = detail.History.Rows[0];
        Assert.Equal(SentinelSupersededPassword.Length, revision.MaskedLength);
        Assert.NotEmpty(revision.When);
        Assert.Empty(detail.History.RevealedWhen);

        foreach (var text in Surface(detail).Concat(Surface(detail.History)).Concat(Surface(revision)))
        {
            Assert.DoesNotContain(SentinelSupersededPassword, text, StringComparison.Ordinal);
        }

        // The value comes back to whoever held it — that is the feature — and the view model
        // records only which revision it was.
        Assert.Equal(SentinelSupersededPassword, ((IRevealSource)revision).Reveal());
        Assert.Equal(revision.When, detail.History.RevealedWhen);

        foreach (var text in Surface(detail).Concat(Surface(detail.History)).Concat(Surface(revision)))
        {
            Assert.DoesNotContain(SentinelSupersededPassword, text, StringComparison.Ordinal);
        }

        ((IRevealSource)revision).Conceal();
        Assert.Empty(detail.History.RevealedWhen);
    }

    /// <summary>
    /// The entry pane hands its current password only to a hold, and keeps none of it.
    /// </summary>
    /// <remarks>
    /// The third surface that draws a value on purpose, after env values and revisions. The pane
    /// knows the password's length for the mask; the characters go from the open vault straight to
    /// the control that draws them, and no property of the pane has them before, during or after.
    /// </remarks>
    [Fact]
    public void The_entry_pane_hands_its_current_password_only_to_a_hold()
    {
        using var fixture = new SentinelVault();
        using var session = Unlocked(fixture);
        using var shell = new ShellViewModel(session, fixture.Home, authority: null);

        shell.Current = Destinations.All[0];
        var entries = Assert.IsType<EntriesViewModel>(shell.Content);
        entries.Selected = entries.Rows.Single(row => row.Title == SentinelTitle);

        var detail = entries.Detail!;
        Assert.Equal(SentinelPassword.Length, ((IRevealSource)detail).MaskedLength);

        foreach (var text in Surface(entries).Concat(Surface(detail)))
        {
            Assert.DoesNotContain(SentinelPassword, text, StringComparison.Ordinal);
        }

        Assert.Equal(SentinelPassword, ((IRevealSource)detail).Reveal());

        foreach (var text in Surface(entries).Concat(Surface(detail)))
        {
            Assert.DoesNotContain(SentinelPassword, text, StringComparison.Ordinal);
        }

        ((IRevealSource)detail).Conceal();
        session.Lock(VaultLockReason.Manual);
        Assert.Null(((IRevealSource)detail).Reveal());
    }

    /// <summary>
    /// The project cards hold names and counts, and no value — not even from a project nobody opened.
    /// </summary>
    [Fact]
    public void The_project_cards_hold_names_and_counts_and_no_value()
    {
        using var fixture = new SentinelVault();
        using var session = Unlocked(fixture);
        using var shell = new ShellViewModel(session, fixture.Home, authority: null);

        shell.Current = Destinations.Of(DestinationKind.EnvSets);
        var env = Assert.IsType<EnvSetsViewModel>(shell.Content);

        // First, that there are cards at all.
        Assert.Contains(SentinelProject, env.Projects);
        Assert.Contains(SentinelOtherProject, env.Projects);
        Assert.Equal(1, env.CountIn(SentinelProject));

        foreach (var text in Surface(env))
        {
            Assert.DoesNotContain(SentinelEnvValue, text, StringComparison.Ordinal);
            Assert.DoesNotContain(SentinelOtherEnvValue, text, StringComparison.Ordinal);
        }
    }

    /// <summary>
    /// An open project shows its variable names and masks, and holds no value at rest.
    /// </summary>
    [Fact]
    public void An_open_project_holds_names_and_masks_and_no_value()
    {
        using var fixture = new SentinelVault();
        using var session = Unlocked(fixture);
        using var shell = new ShellViewModel(session, fixture.Home, authority: null);

        shell.Current = Destinations.Of(DestinationKind.EnvSets);
        var env = Assert.IsType<EnvSetsViewModel>(shell.Content);
        env.OpenCommand.Press(SentinelProject);

        var project = env.OpenProject;
        Assert.NotNull(project);

        var row = Assert.Single(project.Variables);
        Assert.Equal(SentinelEnvKey, row.Key);
        Assert.Equal(SentinelEnvValue.Length, row.MaskedLength);

        foreach (var text in Surface(env).Concat(Surface(project)).Concat(Surface(row)))
        {
            foreach (var sentinel in new[] { SentinelEnvValue, SentinelOtherEnvValue })
            {
                Assert.DoesNotContain(sentinel, text, StringComparison.Ordinal);
            }
        }
    }

    /// <summary>
    /// Revealing is one value at a time, and it stops the moment the hold does.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The value legitimately reaches a screen here, which is what makes this the one sentinel that
    /// is not blanket-forbidden. What has to hold instead is narrower: a reveal names which key it
    /// is showing rather than what it holds, only one row can be revealing, and concealing gives the
    /// slot back. The characters themselves never enter a view model at all — they go from
    /// <see cref="EnvProjectViewModel.Reveal"/> straight to the control that draws them.
    /// </para>
    /// <para>
    /// That the control does not publish them to the accessibility bus is
    /// <c>RevealedValueTests</c>'s job, against a real visual tree.
    /// </para>
    /// </remarks>
    [Fact]
    public void Revealing_is_one_value_at_a_time_and_ends_when_hidden()
    {
        using var fixture = new SentinelVault();
        using var session = Unlocked(fixture);
        using var shell = new ShellViewModel(session, fixture.Home, authority: null);

        shell.Current = Destinations.Of(DestinationKind.EnvSets);
        var env = Assert.IsType<EnvSetsViewModel>(shell.Content);
        env.OpenCommand.Press(SentinelProject);

        var project = env.OpenProject!;
        var row = project.Variables.Single();

        Assert.Null(project.RevealedKey);

        // The value comes back to whoever asked — that is the feature — and the view model records
        // only which key it was.
        Assert.Equal(SentinelEnvValue, ((IRevealSource)row).Reveal());
        Assert.Equal(SentinelEnvKey, project.RevealedKey);

        foreach (var text in Surface(env).Concat(Surface(project)).Concat(Surface(row)))
        {
            Assert.DoesNotContain(SentinelEnvValue, text, StringComparison.Ordinal);
        }

        ((IRevealSource)row).Conceal();
        Assert.Null(project.RevealedKey);
    }

    /// <summary>
    /// A copied password reaches the clipboard and no view model on the way.
    /// </summary>
    /// <remarks>
    /// The failure this rules out is the friendly one: a toast reading
    /// <c>Copied — SENTINEL-PASSWORD-a17f3c</c>, or a "last copied" field kept so the button can be
    /// undone. Both are one line, both look harmless, and both put a password in the visual tree.
    /// </remarks>
    [Fact]
    public async Task A_copied_password_reaches_the_clipboard_and_no_view_model()
    {
        using var fixture = new SentinelVault();
        using var session = Unlocked(fixture);

        var clipboard = new FakeClipboard();
        using var shell = new ShellViewModel(
            session, fixture.Home, authority: null,
            clipboard: clipboard, clock: new ManualClock(AppClock.Start));

        shell.Current = Destinations.All[0];
        var entries = Assert.IsType<EntriesViewModel>(shell.Content);
        entries.Selected = entries.Rows.Single(row => row.Title == SentinelTitle);

        await entries.Detail!.CopyPasswordCommand.PressAsync();

        // The positive half: the copy happened. A sweep for a password that was never copied is a
        // sweep for a string nothing produced.
        Assert.Equal(SentinelPassword, clipboard.Content);

        foreach (var text in Surface(shell).Concat(Surface(shell.Content)).Concat(Surface(entries.Detail)))
        {
            Assert.DoesNotContain(SentinelPassword, text, StringComparison.Ordinal);
        }
    }

    /// <summary>
    /// After a lock, nothing built while unlocked holds anything — not even what it was allowed to.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The one invariant that is total. <c>ShellViewModel</c>'s own rule is that everything it built
    /// is disposed on lock, which only a screen holding vault contents can break.
    /// </para>
    /// <para>
    /// <b>Two details decide whether this is worth anything.</b> The sweep holds a direct reference
    /// to the entries view model captured <em>before</em> the lock, because <c>Dispose</c> nulls
    /// <c>Content</c> and a sweep starting at the shell would find an empty graph and pass for an
    /// object that is still alive. And it counts properties that refuse to answer, because a view
    /// model reading lazily through a disposed vault throws from every getter and sweeps perfectly
    /// clean — "found no sentinel" and "asked no question" have to be told apart.
    /// </para>
    /// <para>
    /// The <c>shell.Dispose()</c> below is what <c>App.ShowUnlock</c> does when the session raises
    /// <c>Locked</c>; there is no application here to do it.
    /// </para>
    /// </remarks>
    [Fact]
    public void Nothing_built_while_unlocked_survives_the_lock()
    {
        using var fixture = new SentinelVault();
        using var session = Unlocked(fixture);
        using var shell = new ShellViewModel(session, fixture.Home, authority: null);

        shell.Current = Destinations.All[0];
        var entries = Assert.IsType<EntriesViewModel>(shell.Content);
        entries.Selected = entries.Rows.Single(row => row.Title == SentinelTitle);
        var detail = entries.Detail!;

        var (answeredBefore, _) = Probe(entries);

        // Deleted through the screen, so the trash below holds a row somebody's action produced
        // rather than an empty list that would sweep clean whatever the screen did.
        entries.DeleteCommand.Press();

        shell.Current = Destinations.Of(DestinationKind.Trash);
        var trash = Assert.IsType<TrashViewModel>(shell.Content);
        trash.Selected = trash.Rows.Single(row => row.Title == SentinelTitle);
        var deleted = trash.Item!;
        var password = deleted.Fields.Single(row => row.DisplayName == Keypaste.Desktop.Resources.Strings.Password);
        Assert.Equal(SentinelPassword, password.Reveal());

        session.Lock(VaultLockReason.Manual);
        shell.Dispose();

        Assert.Null(trash.Item);
        Assert.Null(password.Reveal());
        Assert.Empty(deleted.Fields);

        foreach (var (model, name) in new (object, string)[]
        {
            (entries, "entries"),
            (detail, "detail"),
            (trash, "trash"),
        })
        {
            var (answered, refused) = Probe(model);

            // "Nothing found" must not be able to mean "nothing asked". A view model that reads
            // lazily through a disposed vault throws from every getter and sweeps perfectly clean.
            Assert.True(
                refused == 0,
                $"{name} refused {refused} properties after the lock; a silent throw is not an empty screen");

            Assert.True(answered > 0, $"{name} answered nothing at all after the lock");

            foreach (var text in Surface(model))
            {
                foreach (var sentinel in _everySentinel)
                {
                    Assert.DoesNotContain(sentinel, text, StringComparison.Ordinal);
                }
            }
        }

        // Every property that answered before still answers. The strings they return are shorter —
        // a cleared list is empty — but no property has gone quiet.
        Assert.Equal(answeredBefore, Probe(entries).Answered);
    }

    /// <summary>A New item form closed by Cancel or by the lock holds nothing typed into it, in any field it has.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_closed_new_item_form_holds_nothing_typed(bool locks)
    {
        using var fixture = new SentinelVault();
        using var session = Unlocked(fixture);
        using var shell = new ShellViewModel(session, fixture.Home, authority: null);

        foreach (var template in Enum.GetValues<ItemTemplate>())
        {
            shell.Current = Destinations.Of(DestinationKind.Entries);
            var entries = Assert.IsType<EntriesViewModel>(shell.Content);
            entries.BeginAddOfKindCommand.Execute(template);
            var form = entries.NewItem!;
            Fill(form);
            List<NewItemCustomField> rows = [.. form.CustomFields];

            Assert.Contains(Surface(form), text => text.Contains(SentinelTitle, StringComparison.Ordinal));
            Assert.Contains(Surface(form), text => text.Contains(SentinelPlainFieldValue, StringComparison.Ordinal));
            var (answered, _) = Probe(form);

            if (locks)
            {
                session.Lock(VaultLockReason.Manual);
                shell.Dispose();
            }
            else
            {
                entries.CancelAddCommand.Press();
            }

            Assert.Null(entries.NewItem);
            Assert.Null(form.UnsavedDraft);
            Assert.Equal((answered, 0), Probe(form));

            foreach (var text in Surface(form).Concat(rows.SelectMany(Surface)))
            {
                Assert.All(_everySentinel, sentinel => Assert.DoesNotContain(sentinel, text, StringComparison.Ordinal));
            }

            Assert.All([form.Password, form.KeyValue, form.OneTimeCode, form.ConnectionString, .. rows.Select(row => row.Secret)], field => Assert.False(field.HasValue));

            if (locks)
            {
                return;
            }
        }
    }

    /// <summary>A closed edit's rows hold no text, no pasted line and no name typed, and the item's code goes with its pane.</summary>
    [Fact]
    public async Task A_closed_edits_rows_and_the_items_code_hold_nothing()
    {
        using var fixture = new SentinelVault();
        using var session = Unlocked(fixture);
        var clipboard = new FakeClipboard();
        using var shell = new ShellViewModel(session, fixture.Home, authority: null, clipboard: clipboard);

        shell.Current = Destinations.Of(DestinationKind.Entries);
        var entries = Assert.IsType<EntriesViewModel>(shell.Content);
        entries.Selected = entries.Rows.Single(row => row.Title == SentinelTitle);
        var detail = entries.Detail!;
        detail.BeginSetTotpCommand.Execute(null);

        foreach (var c in "JBSWY3DPEHPK3PXP")
        {
            detail.NewTotp.Type(c);
        }

        detail.ConfirmSetTotpCommand.Press();
        var code = detail.Totp!;
        Assert.NotEmpty(code.Code);

        detail.EditCommand.Press();
        var region = detail.AllEditedFields.Single(row => row.OpenedName == "Region");
        region.TypeChoice = FieldTypeChoice.Of(FieldType.Text);
        region.Text = SentinelPlainFieldValue;
        detail.AddEditedFieldCommand.Press();
        var pasted = detail.EditedFields[^1];
        clipboard.Plant($"{SentinelEnvKey}={SentinelEnvValue}\nSECOND={SentinelOtherEnvValue}");
        await pasted.Value.PasteAt(0);
        Assert.True(pasted.Paste.IsOffered);
        IReadOnlyList<PastedLine> lines = [.. pasted.Paste.Lines];

        session.Lock(VaultLockReason.Manual);
        shell.Dispose();

        Assert.Equal(string.Empty, code.Code);
        Assert.Empty(pasted.Paste.Lines);
        Assert.All(lines, line => Assert.Equal((0, string.Empty), (line.Value.Length, line.Name)));

        foreach (var text in Surface(pasted).Concat([region.Text, region.Name]))
        {
            Assert.All(_everySentinel, sentinel => Assert.DoesNotContain(sentinel, text, StringComparison.Ordinal));
        }
    }

    /// <summary>A closed edit's row holds nothing of the field it was linked to: its value, its name or the source it showed.</summary>
    [Fact]
    public void A_closed_edits_linked_row_holds_no_source()
    {
        using var fixture = new SentinelVault();
        using var session = Unlocked(fixture);
        using var shell = new ShellViewModel(session, fixture.Home, authority: null);

        shell.Current = Destinations.Of(DestinationKind.Entries);
        var entries = Assert.IsType<EntriesViewModel>(shell.Content);
        entries.Selected = entries.Rows.Single(row => row.Title == SentinelUnselectedTitle);
        entries.Detail!.EditCommand.Press();
        entries.Detail.AddEditedFieldCommand.Press();
        var linked = entries.Detail.EditedFields[^1];
        linked.Text = "@API_TOKEN";
        linked.ChoosePickCommand.Execute(linked.PickOptions.First(pick => pick.Shown.Contains(SentinelTitle, StringComparison.Ordinal)));
        Assert.Contains(SentinelTitle, linked.Linked, StringComparison.Ordinal);

        session.Lock(VaultLockReason.Manual);
        shell.Dispose();

        Assert.Null(linked.Linked);
        Assert.All(Surface(linked), text => Assert.All(_everySentinel, sentinel => Assert.DoesNotContain(sentinel, text, StringComparison.Ordinal)));
    }

    /// <summary>What Save asked about names the project a typed tag puts the item in, and goes with the edit even where no field row was open.</summary>
    [Fact]
    public void A_closed_edit_holds_no_line_Save_asked_about()
    {
        using var fixture = new SentinelVault();
        using var session = Unlocked(fixture);
        using var shell = new ShellViewModel(session, fixture.Home, authority: null);

        shell.Current = Destinations.Of(DestinationKind.Entries);
        var entries = Assert.IsType<EntriesViewModel>(shell.Content);
        entries.Selected = entries.Rows.Single(row => row.Title == SentinelUnselectedTitle);
        var detail = entries.Detail!;
        detail.EditCommand.Press();
        detail.DraftTag = $"env:{SentinelOtherProject}";
        detail.SaveCommand.Press();
        Assert.Empty(detail.AllEditedFields);
        Assert.Contains(detail.SaveLines, line => line.Contains(SentinelOtherProject, StringComparison.Ordinal));

        session.Lock(VaultLockReason.Manual);
        shell.Dispose();

        Assert.Empty(detail.SaveLines);
    }

    /// <summary>A hidden note, Type and rules and the one-time code sheet's code hold nothing once the vault locks.</summary>
    [Fact]
    public void A_lock_takes_a_hidden_note_type_and_rules_and_a_setup_code()
    {
        using var fixture = new SentinelVault();
        using var session = Unlocked(fixture);
        using var shell = new ShellViewModel(session, fixture.Home, authority: null);

        shell.Current = Destinations.All[0];
        var entries = Assert.IsType<EntriesViewModel>(shell.Content);
        entries.Selected = entries.Rows.Single(row => row.Title == SentinelTitle);
        var detail = entries.Detail!;
        var token = detail.Fields.Single(field => field.Name == "API_TOKEN");

        Assert.Equal(SentinelFieldValue, token.Reveal());
        detail.OpenTypeAndRules(token);
        detail.BeginSetTotpCommand.Execute(null);

        foreach (var c in "JBSWY3DPEHPK3PXP")
        {
            detail.NewTotp.Type(c);
        }

        Assert.True(detail.HasSetupCode);

        session.Lock(VaultLockReason.Manual);
        shell.Dispose();

        Assert.Null(token.Reveal());
        Assert.Null(detail.TypeAndRules);
        Assert.Equal(string.Empty, detail.SetupCode);
        Assert.All(Surface(detail), text => Assert.DoesNotContain(SentinelFieldValue, text, StringComparison.Ordinal));
    }

    /// <summary>
    /// The recent list records the vault's path — which is the point — and nothing from inside it.
    /// </summary>
    [Fact]
    public async Task The_recent_list_holds_the_path_and_no_field_value()
    {
        using var fixture = new SentinelVault();
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start));
        using var unlock = new UnlockViewModel(session, fixture.Home, new FakeVaultFilePicker(), () => { });

        Assert.True(unlock.Offer(fixture.VaultFile));

        foreach (var c in Master)
        {
            unlock.Type(c);
        }

        await unlock.UnlockAsync();

        Assert.True(session.IsUnlocked);

        var written = File.ReadAllText(KeypasteHome.RecentPath(fixture.Home));

        Assert.Contains("sentinel.kdbx", written, StringComparison.Ordinal);

        foreach (var sentinel in _everySentinel)
        {
            Assert.DoesNotContain(sentinel, written, StringComparison.Ordinal);
        }

        Assert.DoesNotContain(Master, written, StringComparison.Ordinal);
    }

    /// <summary>
    /// A checked backup shows counts and a time on the locked screen, and nothing from inside it.
    /// </summary>
    /// <remarks>
    /// The restore panel is the one place a vault is decrypted while the app is locked, so it is held
    /// to the locked screen's standard and not an open vault's: no name, no value and no master
    /// password on any property, while the check is pending and after it is abandoned. The backup is
    /// made by a save, so it holds every sentinel the vault does, the history revision included.
    /// </remarks>
    [Fact]
    public async Task A_checked_backup_puts_nothing_from_the_vault_on_the_locked_screen()
    {
        using var fixture = new SentinelVault();

        using (var vault = ClaimedVault.Open(fixture.VaultFile, Master))
        {
            vault.AddEntry(new VaultEntry { Title = "saved-again", Password = "p" });
            vault.Save();
        }

        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start));
        using var unlock = new UnlockViewModel(session, fixture.Home, new FakeVaultFilePicker(), () => { });

        Assert.True(unlock.Offer(fixture.VaultFile));
        unlock.StartRestoreCommand.Press();
        var restore = Assert.IsType<RestoreBackupViewModel>(unlock.Restore);

        foreach (var c in Master)
        {
            restore.Type(c);
        }

        await restore.CheckAsync();

        Assert.True(restore.IsConfirming);
        Assert.NotEmpty(restore.Holds);

        void Sweep()
        {
            foreach (var model in new object[] { unlock, restore })
            {
                var (answered, refused) = Probe(model);
                Assert.True(refused == 0 && answered > 0, $"{model.GetType().Name} answered {answered} and refused {refused}");

                foreach (var text in Surface(model))
                {
                    Assert.DoesNotContain(Master, text, StringComparison.Ordinal);
                    Assert.DoesNotContain(SentinelTitle, text, StringComparison.Ordinal);

                    foreach (var sentinel in _everySentinel)
                    {
                        Assert.DoesNotContain(sentinel, text, StringComparison.Ordinal);
                    }
                }
            }
        }

        Sweep();

        restore.CancelCommand.Press();
        Assert.Equal(0, restore.MaskedLength);

        Sweep();
    }

    private static AppVaultSession Unlocked(SentinelVault fixture)
    {
        var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start));

        using (var master = TempVault.Secret(Master))
        {
            Assert.Equal(UnlockOutcome.Opened, session.TryUnlock(fixture.VaultFile, master.Value));
        }

        return session;
    }

    /// <summary>Types a sentinel into every input the New item form has.</summary>
    private static void Fill(NewItemViewModel form)
    {
        form.Title = SentinelTitle;
        form.Username = SentinelUsername;
        form.Url = SentinelUrl;
        form.Host = SentinelProject;
        form.KeyName = SentinelEnvKey;
        form.Notes = SentinelNotes;
        form.AddFieldCommand.Press();
        form.CustomFields[^1].TypeChoice = FieldTypeChoice.Of(FieldType.Text);
        form.CustomFields[^1].Name = SentinelOtherProject;
        form.AddFieldCommand.Press();
        form.CustomFields[^1].TypeChoice = FieldTypeChoice.Of(FieldType.Secret);

        foreach (var row in form.CustomFields)
        {
            row.Fill(row.IsProtected ? SentinelFieldValue : SentinelPlainFieldValue);
        }

        foreach (var field in new[] { form.Password, form.KeyValue, form.OneTimeCode, form.ConnectionString })
        {
            field.Replace(SentinelPassword);
        }
    }

    /// <summary>Every string a view model exposes, however it is shaped.</summary>
    private static IEnumerable<string> Surface(object? model) =>
        Walk(model, strict: false, out _);

    /// <summary>
    /// How many of a model's properties answered, and how many refused.
    /// </summary>
    /// <remarks>
    /// <see cref="Surface"/> skips a property that throws, which is right while the vault is open —
    /// a view model may legitimately refuse a question in some state. It is wrong after a lock,
    /// where "no sentinel found" and "no property answered" are indistinguishable, and the second is
    /// how this whole file would go quietly vacuous.
    /// </remarks>
    private static (int Answered, int Refused) Probe(object model)
    {
        const BindingFlags Flags =
            BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;

        var answered = 0;
        var refused = 0;

        foreach (var property in model.GetType().GetProperties(Flags))
        {
            if (property.GetIndexParameters().Length > 0)
            {
                continue;
            }

            try
            {
                property.GetValue(model);
                answered++;
            }
            catch (TargetInvocationException)
            {
                refused++;
            }
        }

        return (answered, refused);
    }

    private static IEnumerable<string> Walk(object? model, bool strict, out Func<int> refused)
    {
        var count = 0;
        refused = () => count;

        return model is null ? [] : Enumerate();

        IEnumerable<string> Enumerate()
        {
            const BindingFlags Flags =
                BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;

            foreach (var property in model.GetType().GetProperties(Flags))
            {
                if (property.GetIndexParameters().Length > 0)
                {
                    continue;
                }

                object? value;

                try
                {
                    value = property.GetValue(model);
                }
                catch (TargetInvocationException)
                {
                    if (strict)
                    {
                        count++;
                    }

                    continue;
                }

                switch (value)
                {
                    case string text:
                        yield return text;
                        break;

                    case IEnumerable items and not string:
                        foreach (var item in items)
                        {
                            if (item is string line)
                            {
                                yield return line;
                            }
                            else if (item is not null)
                            {
                                yield return item.ToString() ?? string.Empty;

                                // One level deeper for the things a list holds, because a row is
                                // exactly where a field value would hide behind a tidy ToString().
                                foreach (var inner in Walk(item, strict: false, out _))
                                {
                                    yield return inner;
                                }
                            }
                        }

                        break;

                    case not null:
                        yield return value.ToString() ?? string.Empty;
                        break;
                }
            }
        }
    }

    /// <summary>A vault whose every field holds a string that must never reach a screen.</summary>
    private sealed class SentinelVault : IDisposable
    {
        private readonly string _directory =
            Path.Combine(Path.GetTempPath(), "keypaste-app-hygiene", Guid.NewGuid().ToString("n"));

        internal SentinelVault()
        {
            Directory.CreateDirectory(_directory);
            VaultFile = System.IO.Path.Combine(_directory, "sentinel.kdbx");

            using var vault = ClaimedVault.Create(VaultFile, Master);

            vault.AddEntry(new VaultEntry
            {
                Title = SentinelTitle,
                Username = SentinelUsername,
                Password = SentinelSupersededPassword,
                Url = SentinelUrl,
                Notes = SentinelNotes,
                GroupPath = SentinelGroup,
            });

            // Custom fields before the replacement, so the newest revision still holds the superseded password.
            vault.SetFields(
                new EntryName(SentinelGroup, SentinelTitle),
                [new FieldWrite("API_TOKEN", SentinelFieldValue), new FieldWrite("Region", SentinelPlainFieldValue, Protect: false)]);

            // Replaced rather than created with its final password, so the entry has a history for
            // the pane to read and for every sweep here to run against.
            vault.UpdateEntry(new VaultEntry
            {
                Title = SentinelTitle,
                Username = SentinelUsername,
                Password = SentinelPassword,
                Url = SentinelUrl,
                Notes = SentinelNotes,
                GroupPath = SentinelGroup,
            });

            // A second entry, in the same group, that no test selects. Its title being on the list
            // is what makes its password's absence a claim about the list.
            vault.AddEntry(new VaultEntry
            {
                Title = SentinelUnselectedTitle,
                Password = SentinelUnselectedPassword,
                Notes = SentinelNoteKey + "=" + SentinelNoteKeyValue + "\n" + SentinelNoteToken,
                GroupPath = SentinelGroup,
            });

            ProjectVariables.Set(vault, SentinelProject, SentinelEnvKey, SentinelEnvValue);

            // A second project, whose card is drawn and whose table is never opened.
            ProjectVariables.Set(vault, SentinelOtherProject, "OTHER_KEY", SentinelOtherEnvValue);

            vault.Save();
        }

        internal string VaultFile { get; }

        internal string Home => _directory;

        public void Dispose()
        {
            try
            {
                Directory.Delete(_directory, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }
}
