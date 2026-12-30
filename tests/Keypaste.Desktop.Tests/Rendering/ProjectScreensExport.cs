using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Core.Agents;
using Keypaste.Core.Projects;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Platform;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Session;
using Keypaste.Desktop.Tests.ViewModels.Projects;
using Keypaste.Desktop.ViewModels.Projects;
using Keypaste.Desktop.Views.Projects;
using Xunit;

namespace Keypaste.Desktop.Tests.Rendering;

/// <summary>
/// Draws a project's screens to files, a picture for each state of the drawings, when <c>KEYPASTE_PROJECT_SCREENS_OUT</c> names a folder.
/// Each state starts from its own vault, and one that can't be drawn doesn't stop the rest.
/// </summary>
[Collection(nameof(ScreenDrawing))]
[Trait("Level", "UI")]
public sealed class ProjectScreensExport
{
    private const string _variable = "KEYPASTE_PROJECT_SCREENS_OUT";
    private const string _new = "new-shop";

    private static readonly string _code = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "code");

    private const string _pasted = "DATABASE_URL=postgresql://shop:made-up@localhost:5432/shop\nEMAIL_FROM=shop@acme.dev\nNEXT_PUBLIC_SITE_URL=http://localhost:3000\nNODE_ENV=development\nSESSION_SECRET=made-up-session-dev\nSTRIPE_SECRET_KEY=made-up-stripe-secret\n";

    private readonly List<string> _failures = [];
    private string _output = string.Empty;

    [Fact]
    public Task A_projects_screens_are_drawn_to_files() => HeadlessSession.On(() =>
    {
        var output = Environment.GetEnvironmentVariable(_variable);
        Assert.SkipWhen(string.IsNullOrEmpty(output), $"{_variable} is not set");
        _output = Directory.CreateDirectory(output!).FullName;
        InterfaceZoom.Set(100);
        PlatformTheme.Set(Avalonia.Platform.PlatformThemeVariant.Dark);

        DrawEnvironments();
        DrawTable();
        DrawChanges();
        DrawNewKey();
        DrawImports();
        DrawLogins();
        DrawFiles();

        Assert.True(_failures.Count == 0, string.Join("\n\n", _failures));
    });

    private void DrawEnvironments()
    {
        const string stripe = "STRIPE_SECRET_KEY";
        Draw("EN9-all", _ => { });
        Draw("EN9-all-opened", on => on.Table.OpenInAll(stripe));
        Draw("EN9-all-opened-same", on => on.Table.OpenInAll("SESSION_SECRET"));
        Draw("EN9-all-editing", on => on.Table.BeginEdit(on.Table.Find("SENTRY_AUTH_TOKEN")!["staging"]));
        Draw("EN9-all-adding", on => on.Table.BeginEdit(on.Table.Find(stripe)!["prod"]));
        Draw("EN9-all-missing", on => on.Press("ShowMissing"));
        Draw("EN9-all-same-secret", on => on.Press("ShowSame"));
        Draw("EN9-all-empty-and-broken", on => on.Table.OpenInAll("SENTRY_AUTH_TOKEN"), also: vault =>
        {
            ProjectTableSample.Apply(vault, ProjectTableSample.Shopfront, [.. ProjectTableSample.Key(["dev"], "SENTRY_AUTH_TOKEN", string.Empty)]);
            vault.RemoveEntry(ProjectTableSample.Resend);
        });
        Draw("EN9-narrow-all", _ => { }, width: 720);
        Draw("EN9-narrow-opened", on => on.Table.OpenInAll(stripe), width: 720);
        Draw("EN9-narrow-list", on => on.OpenFlyout("ChooseEnvironment"), width: 720);
        Draw("EN10-one", on => on.Table.Open("staging"));
        Draw("EN10-one-unsaved", on =>
        {
            on.Table.Open("staging");
            Type(on.Table, "SENTRY_AUTH_TOKEN", "staging", "made-up-7");
            Type(on.Table, "SESSION_SECRET", "prod", "made-up-8");
        });
        Draw("EN10-one-pointer", on =>
        {
            on.Table.Open("staging");
            RenderedShell.Drain();
            on.App.Window.GetVisualDescendants().OfType<TableRowView>().Last(row => row.IsVisible && row.Key.Focusable).Key.Focus(NavigationMethod.Directional);
        });
        Draw("EN10-narrow-one", on => on.Table.Open("staging"), width: 720);
        Draw("EN11-menu", on =>
        {
            on.Table.Open("staging");
            RenderedShell.Drain();
            on.OpenFlyout("EnvironmentMore");
        });
        Draw("EN11-new", on =>
        {
            on.Press("NewEnvironment");
            on.Project.Naming!.Name = "qa";
        });
        Draw("EN11-menu-dev", on =>
        {
            on.Table.Open("dev");
            RenderedShell.Drain();
            on.OpenFlyout("EnvironmentMore");
        });
        Draw("EN11-created", on => Drawn.Wait(on.Table.CreateAsync("qa")));
        Draw("EN11-copy-values", on =>
        {
            Drawn.Wait(on.Table.CreateAsync("qa"));
            on.Project.BeginCopyValuesCommand.Execute(null);
        });
        Draw("EN11-copy-values-from-prod", on =>
        {
            on.Files.Set(ProjectTableSample.Shopfront, Folder("shopfront"), Folder("shopfront-staging", "staging"));
            on.Table.Open("staging");
            on.Project.BeginCopyValuesCommand.Execute(null);
            on.Project.CopyingValues!.Choices.Single(choice => choice.Name == "prod").Choose.Execute(null);
        });
        Draw("EN11-copy-values-changed", on =>
        {
            on.Table.Open("staging");
            on.Project.BeginCopyValuesCommand.Execute(null);
            on.Table.Type("STRIPE_WEBHOOK_SECRET", "staging", "made-up-meanwhile");
            on.Project.CopyingValues!.ConfirmCommand.Execute(null);
        });
        Draw("EN9-all-copy-from", on =>
        {
            on.Table.OpenInAll("STRIPE_WEBHOOK_SECRET");
            RenderedShell.Drain();
            var cell = on.Cell("STRIPE_WEBHOOK_SECRET", "staging");
            cell.OpenSources();
            on.Over(cell.Menu);
        });
        Draw("EN11-rename", on =>
        {
            on.Table.Open("staging");
            RenderedShell.Drain();
            on.Project.BeginRenameEnvironment("staging");
            on.Project.Naming!.Name = "preview";
        });
        Draw("EN11-delete", on =>
        {
            on.Files.Set(ProjectTableSample.Shopfront, Folder("shopfront"), Folder("shopfront-staging", "staging"));
            on.Table.Open("staging");
            Type(on.Table, "SENTRY_AUTH_TOKEN", "staging", "made-up-7");
            on.Project.BeginRemoveEnvironment("staging");
        }, also: vault => TestRules.Keep(vault, rules => rules.SayingIn(vault, AccessActions.Read, AccessRule.Allow, TestRules.Environment(vault, ProjectTableSample.Shopfront, "staging"), "Claude Code")));
        Draw("EN11-delete-wider-rule", on =>
        {
            on.Table.Open("staging");
            on.Project.BeginRemoveEnvironment("staging");
        }, also: vault => TestRules.Keep(vault, rules => rules.SayingIn(vault, AccessActions.Read, AccessRule.Allow, TestRules.Environment(vault, ProjectTableSample.Shopfront, "staging") with { Stage = null }, "Claude Code")));
        Draw("EN11-save-waits", on =>
        {
            on.Table.Open("staging");
            Type(on.Table, "STRIPE_WEBHOOK_SECRET", "staging", "made-up-typed");
            Assert.Equal(WriteOutcome.Saved, on.App.Session.Write(vault => { ProjectTableSample.Apply(vault, ProjectTableSample.Shopfront, [.. ProjectTableSample.Key(["staging"], "STRIPE_WEBHOOK_SECRET", "made-up-elsewhere")]); return true; }, _ => true).Outcome);
            on.Table.Reload();
            Drawn.Wait(on.Table.SaveAllAsync());
        });
        Draw("EN13-seven", _ => { }, "seven", also: Seven);
        Draw("EN13-seven-opened", on => on.Table.OpenInAll("SIGN_IN_WITH_APPLE_SERVICE_ACCOUNT_PRIVATE_KEY"), "seven", also: Seven);
        Draw("EN13-seven-one", on => on.Table.Open("customer-preview-europe-west-one"), "seven", also: Seven);
        Draw("EN13-narrow-seven-opened", on => on.Table.OpenInAll("API_URL"), "seven", 720, Seven);
        InterfaceZoom.Set(200);
        Draw("EN14-text-200", on => on.Table.OpenInAll(stripe), width: 1440, height: 900);
        Draw("EN14-text-200-one", on => on.Table.Open("staging"), width: 1440, height: 900);
        InterfaceZoom.Set(100);
        Draw("EN13-one-environment", _ => { }, "alone", also: vault => ProjectTableSample.Apply(vault, "alone", [.. ProjectTableSample.Key(["dev"], "API_URL", "http://localhost:8080"), .. ProjectTableSample.Key(["dev"], "SESSION_SECRET", "made-up-a")]));
    }

    private static void Seven(Vault vault)
    {
        string[] seven = ["dev", "customer-preview-europe-west-one", "customer-preview-europe-west-two", "load-test", "staging", "prod-europe-west", "prod-us-east"];
        ProjectTableSample.Apply(vault, "seven",
        [
            .. ProjectTableSample.Key(seven, "API_URL", [.. seven]),
            .. ProjectTableSample.Key(seven[..5], "SIGN_IN_WITH_APPLE_SERVICE_ACCOUNT_PRIVATE_KEY", [.. seven[..5]]),
            .. ProjectTableSample.Key(seven[2..], "SESSION_SECRET", [.. seven[2..]]),
        ]);
    }

    private void DrawTable()
    {
        Draw("PR2-table-rest", _ => { });
        Draw("PR2-table-hover", on => on.Cell("SESSION_SECRET", "dev").Focus());
        Draw("PR2-table-menu", on => on.OpenCellMenu("SESSION_SECRET", "staging"));
        Draw("PR2-table-mark-not-secret", on =>
        {
            Assert.Equal(WriteOutcome.Saved, on.App.Session.Write(vault => HideAll(vault), _ => true).Outcome);
            on.Table.Reload();
            RenderedShell.Drain();
            on.OpenCellMenu("NEXT_PUBLIC_SITE_URL", "dev");
        });
        Draw("PR2-table-one-key-not-secret", on =>
        {
            Assert.Equal(WriteOutcome.Saved, on.App.Session.Write(vault => HideAll(vault), _ => true).Outcome);
            on.Table.Reload();
            RenderedShell.Drain();
            _ = on.Table.SetNotSecretAsync(on.Table.Find("NEXT_PUBLIC_SITE_URL")!, notSecret: true);
            RenderedShell.Drain();
        });
        Draw("PR2-table-make-secret-again", on => on.OpenCellMenu("NEXT_PUBLIC_SITE_URL", "dev"));
        Draw("PR2-project-more", on => on.OpenFlyout("ProjectMore"));
        Draw("PR2-table-missing", on => on.Table.BeginEdit(on.Table.Find("STRIPE_SECRET_KEY")!["prod"]));
        Draw("PR2-table-missing-offers", on =>
        {
            on.Table.BeginEdit(on.Table.Find("STRIPE_SECRET_KEY")!["prod"]);
            RenderedShell.Drain();
            on.App.Window.KeyPressQwerty(PhysicalKey.ArrowDown, RawInputModifiers.None);
        });
        Draw("PR2-table-generate", on =>
        {
            on.Choose(on.OpenCellMenu("SESSION_SECRET", "staging"), "CellGenerate");
            Menus.WaitOutTheEntrance();
        });
        Draw("PR2-table-history", on =>
        {
            on.Choose(on.OpenCellMenu("SESSION_SECRET", "dev"), "CellHistory");
            on.Over(on.Cell("SESSION_SECRET", "dev").Opened);
        });
        Draw("PR2-table-two-items", on =>
        {
            Assert.Equal(WriteOutcome.Saved, on.App.Session.Write(vault => ProjectVariables.AddTwin(vault, ProjectTableSample.Shopfront, "dev", "SENTRY_AUTH_TOKEN", "made-up-other"), _ => true).Outcome);
            on.Table.Reload();
            RenderedShell.Drain();
            on.Choose(on.OpenCellMenu("SENTRY_AUTH_TOKEN", "dev"), "CellChoose");
            on.Over(on.Cell("SENTRY_AUTH_TOKEN", "dev").Opened);
        });
        Draw("PR2-table-login-leaves-prod", on =>
        {
            Assert.Equal(WriteOutcome.Saved, on.App.Session.Write(
                vault =>
                {
                    vault.SetFields(ProjectTableSample.Stripe, [new FieldWrite("STRIPE_TOKEN", "made-up-stripe-token")]);
                    return vault.AddTag(ProjectTableSample.Stripe, "env:shopfront:prod");
                },
                _ => true).Outcome);
            on.Table.Reload();
            on.Table.Clear(on.Table.Find("STRIPE_TOKEN")!["prod"]);
        });
        Draw("PR2-table-one-environment", on => on.Table.Open("prod"));
        Draw("PR2-table-five-environments", _ => { }, ProjectTableSample.MobileApi);
        Draw("PR2-table-nothing-found", on => on.Table.Query = "algolia_app_id");
        Draw("PR2-table-narrow", _ => { }, width: 540);
        Draw("PR5-missing-filter", on => on.Press("ShowMissing"));
        Draw("PR5-missing-fill", on =>
        {
            on.Press("ShowMissing");
            on.Table.BeginEdit(on.Table.Find("STRIPE_WEBHOOK_SECRET")!["staging"]);
        });
        Draw("PR5-missing-same-secret", on => on.Press("ShowSame"));
    }

    private static bool HideAll(Vault vault)
    {
        ProjectTableEdit.Apply(vault, ProjectTableSample.Shopfront, [.. new[] { "EMAIL_FROM", "NEXT_PUBLIC_SITE_URL", "NODE_ENV", "REVIEWS_ENABLED" }.Select(key => new ProjectTableChange(ProjectTableChangeKind.MakeSecret, key))]);
        return true;
    }

    private void DrawChanges()
    {
        Draw("PR3-change-typing", on =>
        {
            on.Table.BeginEdit(on.Table.Find("NEXT_PUBLIC_SITE_URL")!["dev"]);
            on.Table.EditText!.Load("http://localhost:4000");
        });
        Draw("PR3-change-several-lines", on => on.Table.BeginEdit(on.Table.Find("JWT_SIGNING_KEY")!["staging"]));
        Draw("PR3-change-old-and-new", on =>
        {
            Change(on.Table);
            on.Table.ShowsChanges = true;
            RenderedShell.Drain();
            on.Over(on.App.Named<Popup>("ChangesList"));
        });
        Draw("PR3-change-saved", on =>
        {
            on.Files.Set(ProjectTableSample.Shopfront, Folder("shopfront"));
            Change(on.Table);
            Drawn.Wait(on.Table.SaveAllAsync());
        });
        Draw("PR3-change-saved-file-waits", on =>
        {
            on.Files.Set(ProjectTableSample.Shopfront, Folder("shopfront", stop: EnvFileStop.ChangedByHand));
            Change(on.Table);
            Drawn.Wait(on.Table.SaveAllAsync());
        });
        Draw("PR3-change-leaving", on =>
        {
            Change(on.Table);
            on.App.Shell.AsksBeforeDroppingTable(() => { });
        });

        static void Change(ProjectTableViewModel table)
        {
            Type(table, "NEXT_PUBLIC_SITE_URL", "dev", "http://localhost:4000");
            Type(table, "REVIEWS_ENABLED", "prod", "true");
            Type(table, "SESSION_SECRET", "prod", "made-up-session-new");
        }
    }

    private void DrawNewKey()
    {
        Draw("PR4-new-key-empty", on => on.Press("NewKey"));
        Draw("EN12-new-key-in-all", on =>
        {
            on.Press("NewKey");
            on.Table.NewKey!.Name = "SEARCH_API_KEY";
            on.Table.NewKey.Value.Load("made-up-search");
            on.Table.NewKey.Tick("staging", true);
            RenderedShell.Drain();
            on.App.Named<Keypaste.Desktop.Controls.SecretEditor>("NewKeyValue").Focus();
        });
        Draw("EN12-new-key-one", on =>
        {
            on.Table.Open("staging");
            on.Table.AddKey("SEARCH_API_KEY");
            on.Table.NewKey!.Value.Load("made-up-search");
        });
        Draw("EN12-new-key-nowhere", on =>
        {
            on.Table.AddKey("SEARCH_API_KEY");
            on.Table.NewKey!.Value.Load("made-up-search");
            on.Table.NewKey.Tick("dev", false);
            on.Table.FinishNewKey();
        });
        Draw("EN12-new-key-narrow", on => on.Table.AddKey("SEARCH_API_KEY"), width: 720);
        Draw("EN12-new-key-seven-narrow", on => on.Table.AddKey("SEARCH_API_KEY"), "seven", 720, Seven);
        Draw("PR4-new-key-already-here", on =>
        {
            on.Press("NewKey");
            on.Table.NewKey!.Name = "NODE_ENV";
            on.Table.FinishNewKey();
        });
        Draw("PR4-new-key-added", on =>
        {
            on.Press("NewKey");
            var adding = on.Table.NewKey!;
            adding.Name = "SEARCH_ENABLED";
            adding.For("dev").Load("true");
            on.Table.FinishNewKey();
        });
    }

    private void DrawImports()
    {
        Draw("PR1-new-project-empty", _ => { }, _new);
        Draw("PR1-new-project-import", on => on.Import(_pasted), _new);
        Draw("PR1-new-project-import-remove", on =>
        {
            on.Import(_pasted);
            on.Project.Import!.RemovesFile = true;
        }, _new);
        Draw("PR1-new-project-import-not-ignored", on =>
        {
            on.Files.Facts = _ => new EnvFileFacts(KeptEnvGit.NotIgnored, IsInHistory: false);
            on.Import(_pasted);
        }, _new);
        Draw("PR1-new-project-import-in-git", on =>
        {
            on.Files.Facts = _ => new EnvFileFacts(KeptEnvGit.Tracked, IsInHistory: true);
            on.Import(_pasted);
        }, _new);
        Draw("PR1-new-project-import-replaces", on => on.Import("NEXT_PUBLIC_SITE_URL=http://localhost:4000\nNODE_ENV=development\nSEARCH_ENABLED=true\nALGOLIA_API_KEY=made-up-algolia\nSESSION_SECRET=made-up-session-new\n"));
        Draw("PR1-new-project-import-left-out", on => on.Import("SEARCH_ENABLED=true\nSMTP_PASSWORD=correct horse #battery\nBROKEN=\"made-up\nLOST=made-up\n"), _new);
        Draw("PR1-new-project-after-import", on =>
        {
            on.Import(_pasted);
            Drawn.Wait(on.Project.Import!.ImportCommand.ExecuteAsync(null));
        }, _new);
    }

    private void DrawLogins()
    {
        Draw("PR6-from-a-login-choose", on =>
        {
            on.Cell("STRIPE_SECRET_KEY", "prod").OpenMenu();
            on.Over(on.Cell("STRIPE_SECRET_KEY", "prod").Opened);
        });
        Draw("PR6-from-a-login-added", on => on.Table.UseLogin(on.Table.Find("STRIPE_SECRET_KEY")!["prod"], on.Table.Find("STRIPE_SECRET_KEY")!["dev"].Login!));
        Draw("PR6-from-a-login-changing", on => on.Table.BeginEdit(on.Table.Find("STRIPE_SECRET_KEY")!["dev"]));
    }

    private void DrawFiles()
    {
        void Here(string name, Action<Drawn> arrange, int width = 1280, params ProjectFolder[] folders) => Draw(name, on =>
        {
            on.Files.Set(ProjectTableSample.Shopfront, folders);

            on.Project.ShowPage(ProjectPage.Here);
            RenderedShell.Drain();
            arrange(on);
        }, width: width);

        Here("PR7-on-this-computer-list", _ => { }, folders: [Folder("shopfront"), Folder("shopfront-emails", "staging")]);
        Here("PR7-on-this-computer-needs-you", _ => { }, folders: [Folder("shopfront", stop: EnvFileStop.ChangedByHand), Folder("shopfront-emails", stop: EnvFileStop.NotIgnored), Folder("old-shopfront", stop: EnvFileStop.FolderGone)]);
        Here("PR7-on-this-computer-file-trouble", _ => { }, folders: [Folder("shopfront", stop: EnvFileStop.FileDeleted), Folder("shopfront-emails", stop: EnvFileStop.CannotWrite)]);
        Here("PR7-on-this-computer-changed-by-hand", on =>
        {
            on.Files.Edits = _ => Edits();
            on.Project.Files.Rows[0].Act!.Execute(null);
        }, folders: [Folder("shopfront", stop: EnvFileStop.ChangedByHand)]);
        Here("PR7-on-this-computer-off", _ => { }, folders: [Folder("shopfront", keeps: false), Folder("shopfront-emails")]);
        Here("PR7-on-this-computer-none", _ => { });
        Here("PR7-on-this-computer-narrow", _ => { }, 540, Folder("shopfront"), Folder("shopfront-emails", stop: EnvFileStop.ChangedByHand));
        Here("PR7-on-this-computer-keep-a-file", on => on.Project.Files.Rows[0].Act!.Execute(null), folders: [Folder("shopfront", keeps: false)]);
        Here("PR7-on-this-computer-stop-updating", on => on.Project.Files.Rows[0].Stop.Execute(null), folders: [Folder("shopfront")]);
        Here("PR7-on-this-computer-more-trouble", _ => { }, folders:
        [
            Folder("shopfront", stop: EnvFileStop.LeavesOut) with { File = FileIn("shopfront") with { IsBehind = true } },
            Folder("shopfront-emails", "staging", EnvFileStop.NotConfirmed),
            Folder("shopfront-jobs", stop: EnvFileStop.GitSavesIt),
            Folder("shopfront-docs", stop: EnvFileStop.NotKept) with { File = FileIn("shopfront-docs") },
            Folder("shopfront-old", string.Empty, EnvFileStop.EnvironmentGone) with { File = FileIn("shopfront-old") },
            Folder("shopfront-admin", stop: EnvFileStop.CannotWrite) with { File = FileIn("shopfront-admin") with { Problem = KeptEnvDiskProblem.ReadOnly } },
        ]);
        Here("PR7-on-this-computer-what-to-know", _ => { }, folders:
        [
            Folder("shopfront") with
            {
                File = FileIn("shopfront") with
                {
                    LeftOut = [new KeptEnvLeftOut("LOGIN_CODE", "is a one-time code, which changes every 30 seconds")],
                    Overrides = [new KeptEnvOverride(".env.local", ["SEARCH_LIMIT"])],
                    UsingOthers = ["DATABASE_URL"],
                    NewPrivateKeys = ["SIGNING_KEY"],
                },
            },
            Folder("shopfront-emails", "staging") with { File = FileIn("shopfront-emails") with { EditedCopies = [Path.Combine(_code, "shopfront-emails", ".env.keypaste-made-up")] } },
        ]);
        Here("PR7-on-this-computer-left-out", on => on.Project.Files.Rows[0].Act!.Execute(null), folders:
        [
            Folder("shopfront", stop: EnvFileStop.LeavesOut) with
            {
                File = FileIn("shopfront") with
                {
                    LeftOut = [new KeptEnvLeftOut("RESEND_API_KEY", KeptEnvFiles.Words(KeptEnvFormProblem.Dollar)) { Form = KeptEnvFormProblem.Dollar }],
                    Unanswered = ["RESEND_API_KEY"],
                    IsBehind = true,
                    Suggestion = new KeptEnvSuggestion(KeptEnvReader.Expanding, ["Vite"]),
                },
            },
        ]);
        Here("PR7-on-this-computer-not-confirmed", on => on.Project.Files.Rows[0].Act!.Execute(null), folders: [Folder("shopfront", stop: EnvFileStop.NotConfirmed) with { File = FileIn("shopfront") with { Doubt = KeptEnvDoubt.NoRecord } }]);
        Here("PR7-on-this-computer-restored-vault", on => on.Project.Files.Rows[0].Act!.Execute(null), folders: [Folder("shopfront", stop: EnvFileStop.NotConfirmed) with { File = FileIn("shopfront") with { Doubt = KeptEnvDoubt.OtherStage, FileStage = "prod" } }]);
        Here("PR7-on-this-computer-git-saves-it", on => on.Project.Files.Rows[0].Act!.Execute(null), folders: [Folder("shopfront", stop: EnvFileStop.GitSavesIt) with { File = FileIn("shopfront") }]);
        Here("PR7-on-this-computer-keep-a-file-in-git", on =>
        {
            on.Files.Facts = _ => new EnvFileFacts(KeptEnvGit.Tracked, IsInHistory: true);
            on.Project.Files.Rows[0].Act!.Execute(null);
        }, folders: [Folder("shopfront", keeps: false)]);
        Here("PR7-on-this-computer-changed-by-hand-refused", on =>
        {
            on.Files.Edits = _ => Edits(new HandEdit("SESSION_SECRET") { Value = "{PASSWORD}", Refusal = "SESSION_SECRET holds a link to another item" });
            on.Project.Files.Rows[0].Act!.Execute(null);
        }, folders: [Folder("shopfront", stop: EnvFileStop.ChangedByHand)]);
        Here("PR7-on-this-computer-unreadable", on =>
        {
            on.Files.Edits = _ => new HandChanges([]) { Environment = "dev", Unreadable = "line 4 opens a quote that never closes" };
            on.Project.Files.Rows[0].Act!.Execute(null);
        }, folders: [Folder("shopfront", stop: EnvFileStop.Unreadable)]);
        Here("PR8-switch-prod", on => Drawn.Wait(on.Project.Files.HoldAsync(on.Project.Files.Folders[0], "prod")), folders: [Folder("shopfront")]);
        Here("PR8-switch-changed-by-hand-first", on =>
        {
            on.Files.Edits = _ => Edits();
            Drawn.Wait(on.Project.Files.HoldAsync(on.Project.Files.Folders[0], "staging"));
        }, folders: [Folder("shopfront", stop: EnvFileStop.ChangedByHand)]);
        Draw("PR7-on-this-computer-agents", on => on.Project.ShowPage(ProjectPage.Agents), also: vault => TestRules.Keep(vault, rules => rules.SayingIn(vault, AccessActions.Read, AccessRule.Block, TestRules.Environment(vault, ProjectTableSample.Shopfront, "prod"), "Cursor")));
    }

    private static ProjectFolder Folder(string name, string environment = "dev", EnvFileStop stop = EnvFileStop.None, bool keeps = true) =>
        new(Path.Combine(_code, name), environment) { KeepsFile = keeps, Stop = stop };

    private static KeptEnvState FileIn(string name) => new(Path.Combine(_code, name), KeptEnvFiles.FileName, ProjectTableSample.Shopfront, "dev", KeptEnvStatus.UpToDate);

    private static HandChanges Edits(params IReadOnlyList<HandEdit> more) => new(
    [
        new("NEXT_PUBLIC_SITE_URL") { Value = "http://localhost:4000" },
        new("RESEND_API_KEY") { Value = "made-up-by-hand" },
        new("SEARCH_LIMIT") { Value = "20" },
        .. more,
    ])
    {
        Environment = "dev",
        Refusal = more.Select(edit => edit.Refusal).FirstOrDefault(refusal => refusal is not null),
    };

    private static void Type(ProjectTableViewModel table, string key, string environment, string value)
    {
        table.BeginEdit(table.Find(key)![environment]);
        table.EditText!.Load(value);
        table.EndEdit();
    }

    private void Draw(string name, Action<Drawn> arrange, string project = ProjectTableSample.Shopfront, int width = 1280, Action<Vault>? also = null, int height = 800)
    {
        try
        {
            using var app = new RenderedShell(seed: vault =>
            {
                ProjectTableSample.FillWithFolders(vault);
                also?.Invoke(vault);
            });
            app.Window.Width = width;
            app.Window.Height = height;
            app.Window.SetRenderScaling(2);
            var projects = app.Show<EnvSetsViewModel>(DestinationKind.EnvSets);

            if (project == _new)
            {
                projects.BeginAddCommand.Press();
                projects.NewProject = project;
                projects.StartBlankCommand.Press();
            }
            else
            {
                projects.OpenCommand.Press(project);
            }

            RenderedShell.Drain();
            var on = new Drawn(app, projects.OpenProject!);

            // Linked, as the drawings' folder is; a state that shows other folders sets its own.
            if (project == ProjectTableSample.Shopfront)
            {
                on.Files.Set(project, Folder(project));
            }

            arrange(on);
            RenderedShell.Drain();
            Menus.WaitOutTheEntrance();
            ScreenDrawing.Save(app.Window, _output, name, sheet: true, over: on.Popups);
            File.WriteAllLines(Path.Combine(_output, name + ".txt"), ShownText.Lines(app.Window, on.Popups));
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            _failures.Add($"{name}: {exception.GetType().Name}: {exception.Message}\n{exception.StackTrace?.Split('\n').FirstOrDefault(line => line.Contains("Keypaste", StringComparison.Ordinal))}");
        }
    }

    /// <summary>One state being drawn: the app, its project, and what is open over the window.</summary>
    private sealed class Drawn(RenderedShell app, EnvProjectViewModel project)
    {
        internal RenderedShell App { get; } = app;

        internal EnvProjectViewModel Project { get; } = project;

        internal ProjectTableViewModel Table => Project.Table;

        internal MadeUpProjectFiles Files => App.Files;

        internal List<TopLevel> Popups { get; } = [];

        internal TableCellView Cell(string key, string environment) => App.Window.TableCell(key, environment);

        internal void Press(string name)
        {
            WindowInput.Tap(App.Window, App.Named<Button>(name));
            RenderedShell.Drain();
        }

        internal ButtonMenu OpenCellMenu(string key, string environment)
        {
            var cell = Cell(key, environment);
            cell.Focus(NavigationMethod.Directional);
            cell.OpenMenu();
            RenderedShell.Drain();
            Over(cell.Menu!);
            return cell.Menu!;
        }

        internal void Choose(ButtonMenu menu, string item)
        {
            Popups.Clear();
            Menus.Choose(menu, Menus.Item(menu, item));
        }

        internal void OpenFlyout(string name)
        {
            var button = App.Named<Button>(name);
            button.Flyout!.ShowAt(button);
            RenderedShell.Drain();
            Over((PopupFlyoutBase)button.Flyout);
        }

        internal void Over(PopupFlyoutBase? opened)
        {
            RenderedShell.Drain();
            Over(TopLevel.GetTopLevel(Menus.Presenter(opened!))!);
        }

        internal void Over(Popup opened)
        {
            Over(TopLevel.GetTopLevel(opened.Child)!);
        }

        // A popover drawn inside the window is in its picture already.
        private void Over(TopLevel opened)
        {
            Popups.Clear();

            if (opened != App.Window)
            {
                Popups.Add(opened);
            }
        }

        internal void Import(string text) => Wait(Project.CheckAsync(text, Path.Combine(_code, "shopfront", ".env")));

        internal static void Wait(Task done)
        {
            Eventually.Holds(() =>
            {
                RenderedShell.Drain();
                return done.IsCompleted;
            }, TimeSpan.FromSeconds(10), "it never finished");
            done.GetAwaiter().GetResult();
        }
    }
}
