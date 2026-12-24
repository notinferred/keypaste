using Avalonia.Controls;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.ViewModels.Projects;
using Xunit;

namespace Keypaste.Desktop.Tests.Rendering;

/// <summary>What brings up a project's drawn states that its sample gives only the outcome of: items of the vault tagged into its stages, and what is pressed and typed there.</summary>
internal static partial class ScreenDrawing
{
    private const string _resend = "Resend";

    private const string _resendKey = "RESEND_API_KEY";

    /// <summary>Changes the vault a project's state opens, after its stages are written.</summary>
    private static void InProject(string path, DrawnSample sample, Action<Vault, string> change)
    {
        using var vault = ClaimedVault.Open(path, _master);
        change(vault, sample.List!.Title!);
        vault.Save();
    }

    private static void TagInto(Vault vault, string item, params string[] tags)
    {
        foreach (var tag in tags)
        {
            Assert.True(vault.AddTag(new EntryName(string.Empty, item), tag), $"{item} took no {tag}");
        }
    }

    /// <summary>The narrow window's stages, with the open one's name pressed for their menu.</summary>
    private static void OpenStageMenu(Drawing drawing)
    {
        drawing.Over.Add(Menus.Open(drawing.Named<Button>("StageMenu")).Drawn);
        Menus.WaitOutTheEntrance();
    }

    // The sheet counts the values no variable of its own holds, so those it doesn't name are on an item of the vault, and it erases what a vault without Trash can't keep.
    private static void LinkUnnamedValues(string path, DrawnSample sample) => InProject(path, sample, (vault, project) =>
    {
        var typed = sample.Tables!.Where(row => row.Contains(" | typed in ", StringComparison.Ordinal)).Select(row => row.Split(" | ")[0]).ToHashSet(StringComparer.Ordinal);
        var stage = sample.Item!.Title;
        List<FieldWrite> linked = [];

        foreach (var field in sample.Fields!.Where(field => !typed.Contains(field.Name)))
        {
            Assert.True(new EnvStore(vault).Remove(project, stage, field.Name) is { Refusal: "" }, field.Name);
            linked.Add(new FieldWrite(field.Name, "demo-linked-" + linked.Count.ToString(System.Globalization.CultureInfo.InvariantCulture), Type: FieldType.Secret));
        }

        vault.CreateEntry(new VaultEntry { Title = _resend }, linked, [$"env:{project}:{stage}"]);
        vault.SetRecyclesDeletedEntries(false);
    });

    /// <summary>Add an item's search as drawn: the items its rows name, each tagged into the stages beside it, and what is typed.</summary>
    private static void OfferItems(string path, DrawnSample sample) => InProject(path, sample, (vault, project) =>
    {
        TagInto(vault, _resend, $"env:{project}:staging", $"env:{project}:prod");
        vault.CreateEntry(new VaultEntry { Title = "fabrikam.com", Url = "https://fabrikam.com", Password = "demo-login" }, [], []);
        vault.CreateEntry(new VaultEntry { Title = "GitHub recovery codes", Kind = ItemKind.SecureNote, Notes = "demo-codes" }, [], []);
        vault.CreateEntry(new VaultEntry { Title = ".env.release" }, [], [$"env:{project}:prod"]);
    });

    private static void SearchItemsToAdd(Drawing drawing)
    {
        var (menu, _) = Menus.Open(drawing.Named<Button>("ProjectMore"));
        Menus.Choose(menu, menu.Items.OfType<MenuItem>().Single(item => item.Command == Project(drawing).BeginAddEntryToStageCommand));
        var search = TopLevel.GetTopLevel(drawing.Window.GetVisualDescendants().OfType<Avalonia.Controls.Primitives.Popup>().Single(popup => popup.Name == "AddItemPopover").Child!)!;
        WindowInput.Type(search, "re");
        drawing.Over.Add(search);
    }

    // The items the rename's ask names as taking the new tag are in the stage it renames.
    private static void TagRenamed(string path, DrawnSample sample) => InProject(path, sample, (vault, project) =>
    {
        const string gets = " get the new tag.";

        foreach (var item in sample.Text.Single(run => run.EndsWith(gets, StringComparison.Ordinal))[..^gets.Length].Split(" and "))
        {
            TagInto(vault, item, $"env:{project}:{sample.Item!.Title}");
        }
    });

    private static EnvProjectViewModel Project(Drawing drawing) => Assert.IsType<EnvSetsViewModel>(drawing.Shell.Content).OpenProject!;

    /// <summary>The variable drawn from Resend, held by that item tagged into the open stage in place of a link typed there.</summary>
    private static DrawnSample WithoutResend(DrawnSample sample) => sample with { Fields = [.. sample.Fields!.Where(field => field.Name != _resendKey)], Toast = null, Menus = null };

    private static void HoldInResend(string path, DrawnSample sample) => InProject(path, sample, (vault, project) =>
        vault.CreateEntry(new VaultEntry { Title = _resend, Url = "https://resend.com" }, [new FieldWrite(_resendKey, "demo-test-key", Type: FieldType.Secret)], [$"env:{project}"]));

    private static Button MoreOfResend(Drawing drawing)
    {
        var row = drawing.Window.GetVisualDescendants().OfType<FieldRow>().First(row => row.IsEffectivelyVisible && row.Label == _resendKey);
        WindowInput.Hover(drawing.Window, row);
        return row.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "VariableMore");
    }

    private static void OpenResendMenu(Drawing drawing)
    {
        drawing.Over.Add(Menus.Open(MoreOfResend(drawing)).Drawn);
        Menus.WaitOutTheEntrance();
    }

    private static void TakeResendOut(Drawing drawing)
    {
        var (menu, _) = Menus.Open(MoreOfResend(drawing));
        Menus.Choose(menu, Menus.Item(menu, "TakeOut"));
        WindowInput.Leave(drawing.Window);
    }
}
