using Keypaste.Desktop.Session;
using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Desktop.ViewModels.Projects;

namespace Keypaste.Desktop.ViewModels.Shell;

/// <summary>What is typed in New item or an item's Edit, across a quit, another vault's lock and a save that fails once the form was left.</summary>
internal sealed partial class ShellViewModel
{
    // Forms left while they were being saved, each until its save lands, or until it can show again after one that failed.
    private readonly List<IItemForm> _offScreen = [];

    /// <summary>What <see cref="HandOver"/> passes to the shell built after this one: the open form, whether every vault's items were listed beside it and in which place, and the forms left while they were being saved.</summary>
    internal sealed record HandedOver(IItemForm? Form, ItemPlace Place, bool AllVaults, IReadOnlyList<IItemForm> OffScreen)
    {
        /// <summary>The open project's table while something in it isn't saved, or null.</summary>
        internal ProjectTableViewModel? Table { get; init; }

        /// <summary>Whether the next shell opens on something typed.</summary>
        internal bool IsShown => Form is not null || Table is not null;
    }

    /// <summary>What the open form loses to the lock of its own vault, or null.</summary>
    internal DroppedEdit? EditDroppedByLock => EntriesInView?.OpenForm is { IsLockedOut: true } form ? form.DraftIfClosed : null;

    /// <summary>The saves under way of forms, on the screen or left while they saved, and of the open project's table, which can still fail and leave what was typed unsaved; null while there is none.</summary>
    internal Task? SavesUnderWay
    {
        get
        {
            List<Task> writes = [.. _offScreen.Prepend(EntriesInView?.OpenForm).Where(form => form is { IsWriting: true, IsLockedOut: false }).Select(form => form!.WriteEnded)];

            if ((Content as EnvSetsViewModel)?.OpenProject?.Table is { IsSaving: true } table)
            {
                writes.Add(table.SaveAllAsync());
            }

            return writes.Count > 0 ? Task.WhenAll(writes) : null;
        }
    }

    /// <summary>Asks before a quit loses what is typed in New item or an Edit, which nothing says afterwards as the notice after a lock does.</summary>
    /// <param name="then">The quit.</param>
    /// <param name="stayed">Told when the person stays.</param>
    /// <param name="saving">Whether a form still being saved is asked about too, as once a quit has waited for it long enough.</param>
    /// <returns>Whether it asks, so <paramref name="then"/> waits for the answer.</returns>
    internal bool AsksBeforeDroppingForm(Action then, Action? stayed = null, bool saving = false)
    {
        if (AsksBeforeDroppingTable(
            () =>
            {
                if (!AsksAboutForms())
                {
                    then();
                }
            },
            stayed,
            saving ? TableLeave.QuitAfterWait : TableLeave.Quit))
        {
            return true;
        }

        return AsksAboutForms();

        bool AsksAboutForms()
        {
            List<string> drafts = [.. _offScreen.Prepend(EntriesInView?.OpenForm).Select(form => form?.UnsavedChanges ?? (saving && form is { IsLockedOut: false } ? form.ChangesBeingSaved : null)).OfType<string>()];

            if (drafts.Count == 0)
            {
                return false;
            }

            AskDiscard(drafts is [var only] ? only : Resources.UseText.WhatYouTypedIn(drafts.Count), then, stayed);
            return true;
        }
    }

    /// <summary>Lets go of the forms typed for vaults still unlocked, for the shell built after this one.</summary>
    internal HandedOver HandOver()
    {
        IReadOnlyList<IItemForm> offScreen = [.. _offScreen.Where(form => !form.IsLockedOut)];
        _offScreen.RemoveAll(offScreen.Contains);
        return new HandedOver(EntriesInView?.HandOver(), _allAccounts ? _place : ItemPlace.All, _allAccounts, offScreen) { Table = HandOverTable() };
    }

    /// <summary>Takes the forms the shell before this one handed over, showing the open one beside its own vault's items or the place that listed every vault's.</summary>
    internal void TakeOver(HandedOver handed)
    {
        ArgumentNullException.ThrowIfNull(handed);

        foreach (var left in handed.OffScreen)
        {
            KeepUntilSaved(left);
        }

        if (handed.Table is { } table)
        {
            ShowProject(table.Project, SectionOf(table.Session), table);
        }

        if (handed.Form is not { } form)
        {
            return;
        }

        ShowPlace(SectionOf(form.SavesIn), handed.Place, allAccounts: handed.AllVaults);
        TakeOver(form);
    }

    private void TakeOver(IItemForm form)
    {
        if (EntriesInView is { } entries)
        {
            entries.TakeOver(form);
        }
        else
        {
            // Its own vault locked as well, so its unlock form shows here instead.
            Drop(form);
        }
    }

    /// <summary>Keeps a form left while it is being saved: a save that lands closes it, and one that fails brings it back as it was typed.</summary>
    private void KeepUntilSaved(IItemForm form)
    {
        if (_disposed)
        {
            form.Dispose();
            return;
        }

        _offScreen.Add(form);
        form.WaitOffScreen(ShowToast, saved =>
        {
            if (saved)
            {
                _offScreen.Remove(form);
                form.Dispose();
            }
            else
            {
                ShowFormNotSaved();
            }
        });
    }

    /// <summary>Shows again a form whose save failed after it was left, once nothing else is typed or covers the window.</summary>
    private void ShowFormNotSaved()
    {
        if (_disposed || IsCovered || Content is IHoldsDraft { UnsavedDraft: not null }
            || _offScreen.Find(form => form is { IsWriting: false, IsLockedOut: false }) is not { } form)
        {
            return;
        }

        _offScreen.Remove(form);

        if (EntriesInView?.CanShow(form) != true)
        {
            ShowPlace(SectionOf(form.SavesIn), ItemPlace.All);
        }

        TakeOver(form);
    }

    /// <summary>Closes each form off the screen whose vault locked, for the notice after its unlock to name.</summary>
    private void DropFormsLockedOut()
    {
        foreach (var form in _offScreen.FindAll(form => form.IsLockedOut))
        {
            _offScreen.Remove(form);
            KeepDraft();
            Drop(form);
        }
    }

    private void Drop(IItemForm form)
    {
        if (form.DraftIfClosed is { } dropped)
        {
            Keep(dropped);
        }

        form.Dispose();
    }

    private void CloseFormsOffScreen()
    {
        foreach (var form in _offScreen)
        {
            form.Dispose();
        }

        _offScreen.Clear();
    }
}
