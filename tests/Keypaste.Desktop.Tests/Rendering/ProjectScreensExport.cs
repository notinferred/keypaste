using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Core.Projects;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Platform;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.Session;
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

        DrawTable();
        DrawChanges();
        DrawNewKey();
        DrawImports();
        DrawLogins();
        DrawFiles();

        Assert.True(_failures.Count == 0, string.Join("\n\n", _failures));
    });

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
        Draw("PR2-table-one-environment", on => on.Table.ShowOnly("prod"));
        Draw("PR2-table-environments", on =>
        {
            on.Table.ToggleColumn("staging");
            on.OpenFlyout("ChooseEnvironments");
        });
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
        Draw("PR4-new-key-same-in-all", on =>
        {
            on.Press("NewKey");
            var adding = on.Table.NewKey!;
            adding.Name = "SEARCH_ENABLED";
            adding.IsSame = true;
            adding.ValueFor("dev").Load("true");
        });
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
            adding.ValueFor("dev").Load("true");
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
            on.Files.Facts = _ => new EnvFileFacts(WouldBeSaved: true, IsInHistory: false);
            on.Import(_pasted);
        }, _new);
        Draw("PR1-new-project-import-in-git", on =>
        {
            on.Files.Facts = _ => new EnvFileFacts(WouldBeSaved: false, IsInHistory: true);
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
            on.Files.Edits = _ => Edits(on.App);
            on.Project.Files.Rows[0].Act!.Execute(null);
        }, folders: [Folder("shopfront", stop: EnvFileStop.ChangedByHand)]);
        Here("PR7-on-this-computer-off", _ => { }, folders: [Folder("shopfront", keeps: false), Folder("shopfront-emails")]);
        Here("PR7-on-this-computer-none", _ => { });
        Here("PR7-on-this-computer-narrow", _ => { }, 540, Folder("shopfront"), Folder("shopfront-emails", stop: EnvFileStop.ChangedByHand));
        Here("PR7-on-this-computer-keep-a-file", on => on.Project.Files.Rows[0].Act!.Execute(null), folders: [Folder("shopfront", keeps: false)]);
        Here("PR7-on-this-computer-stop-updating", on => on.Project.Files.Rows[0].Stop.Execute(null), folders: [Folder("shopfront")]);
        Here("PR8-switch-prod", on => Drawn.Wait(on.Project.Files.HoldAsync(on.Project.Files.Folders[0], "prod")), folders: [Folder("shopfront")]);
        Here("PR8-switch-changed-by-hand-first", on =>
        {
            on.Files.Edits = _ => Edits(on.App);
            Drawn.Wait(on.Project.Files.HoldAsync(on.Project.Files.Folders[0], "staging"));
        }, folders: [Folder("shopfront", stop: EnvFileStop.ChangedByHand)]);
        Draw("PR7-on-this-computer-agents", on =>
        {
            ((ProjectAgentsStandIn)on.App.Shell.ProjectAgents).Blocked["Cursor"] = ["prod"];
            on.Project.ShowPage(ProjectPage.Agents);
        });
    }

    private static ProjectFolder Folder(string name, string environment = "dev", EnvFileStop stop = EnvFileStop.None, bool keeps = true) =>
        new(Path.Combine(_code, name), environment) { KeepsFile = keeps, Stop = stop };

    private static IReadOnlyList<HandEdit> Edits(RenderedShell app)
    {
        (string Key, string Text)[] typed = [("NEXT_PUBLIC_SITE_URL", "http://localhost:4000"), ("RESEND_API_KEY", "made-up-by-hand"), ("SEARCH_LIMIT", "20")];
        return [.. typed.Select(each => Edit(app, each.Key, each.Text))];
    }

    private static HandEdit Edit(RenderedShell app, string key, string text) => new(key) { Value = Value(app, text) };

    private static SecretField Value(RenderedShell app, string text)
    {
        var value = new SecretField(app.Shell.Clipboard) { TakesLines = true };
        value.Load(text);
        return value;
    }

    private static void Type(ProjectTableViewModel table, string key, string environment, string value)
    {
        table.BeginEdit(table.Find(key)![environment]);
        table.EditText!.Load(value);
        table.EndEdit();
    }

    private void Draw(string name, Action<Drawn> arrange, string project = ProjectTableSample.Shopfront, int width = 1280)
    {
        try
        {
            using var app = new RenderedShell(seed: ProjectTableSample.FillWithFolders);
            app.Window.Width = width;
            app.Window.Height = 800;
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

        internal ProjectFilesStandIn Files => (ProjectFilesStandIn)App.Shell.ProjectFiles;

        internal List<TopLevel> Popups { get; } = [];

        internal TableCellView Cell(string key, string environment) => App.Window.GetVisualDescendants().OfType<TableCellView>()
            .Single(view => view.Cell is { } cell && cell.Row.Name == key && cell.Environment == environment);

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
