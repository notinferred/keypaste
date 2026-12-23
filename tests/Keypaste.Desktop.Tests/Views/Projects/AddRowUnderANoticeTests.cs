using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Keypaste.Core.Projects;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.Views.Shell;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Projects;

/// <summary>In the smallest window, the row that adds a variable and the line under it are clear of the folder's notice floating over the page.</summary>
[Collection(nameof(ScreenDrawing))]
[Trait("Level", "UI")]
public sealed class AddRowUnderANoticeTests
{
    [Fact]
    public Task The_rows_help_and_its_error_show_above_the_notice() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-add-row-notice-", vault =>
        {
            foreach (var at in Enumerable.Range(0, 6))
            {
                ProjectVariables.Set(vault, "billing", $"HELD_{at}", "kept");
            }

            ProjectSealKey.Ensure(vault, "billing");
        });
        var folder = Directory.CreateDirectory(Path.Combine(shell.Home, "code", "billing")).FullName;
        File.WriteAllText(Path.Combine(folder, FolderEnvScan.DotEnvName), "FOUND=sample\n");
        Assert.True(shell.Session.Read(vault => shell.Session.FoldersOf(vault)!.TryAllow(folder, ProjectRecords.Find(vault, "billing")!.Id, string.Empty, DateTimeOffset.UnixEpoch, out _), false));
        var project = shell.OpenProject();
        shell.Window.Width = WindowChrome.MinimumWidth;
        shell.Window.Height = WindowChrome.MinimumHeight;
        shell.Settle();
        Assert.True(shell.Named<ToastBox>("MoveBanner").IsEffectivelyVisible);

        shell.Named<Button>("AddVariable").Focus(NavigationMethod.Tab);
        Key(PhysicalKey.Enter);
        Clear(shell.Named<ContentControl>("NewVariableHelp"));

        WindowInput.Type(shell.Window, "URL");
        Key(PhysicalKey.Enter);
        Assert.True(project.Paste.HasNewProblem);
        Clear(shell.Named<ContentControl>("NewVariableProblem"));

        void Clear(Control line)
        {
            var notice = In(shell.Named<ToastBox>("MoveBanner"));
            var row = In(shell.Named<TextBox>("NewVariableName"));
            Assert.True(line.IsEffectivelyVisible);
            Assert.True(In(line).Bottom + 8 <= notice.Top + 0.5, $"{line.Name} ends at {In(line).Bottom}, under the notice at {notice.Top}");
            Assert.True(row.Top >= In(shell.Named<Border>("ContentArea")).Top && row.Bottom <= In(line).Top + 0.5, $"the row is at {row}");
        }

        void Key(PhysicalKey key)
        {
            shell.Window.KeyPressQwerty(key, RawInputModifiers.None);
            shell.Window.KeyReleaseQwerty(key, RawInputModifiers.None);
            shell.Settle();
            shell.Settle();
        }

        Rect In(Control control) => new Rect(control.Bounds.Size).TransformToAABB(control.TransformToVisual(shell.Window)!.Value);
    });
}
