using Keypaste.Core;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.ViewModels.Items;

namespace Keypaste.Desktop.ViewModels.Projects;

/// <summary>The picker a broken link's row opens: other items' fields, by search, and the one chosen becomes what the variable is linked to.</summary>
internal sealed partial class VariableLinkViewModel(AppVaultSession session, Action<string?> report, Func<EnvVariableRow, string> readBy, Action<EnvVariableRow> done) : ObservableObject, IPicksFields
{
    private EnvVariableRow? _variable;

    /// <summary>Whether the picker is open; closing it by any way links nothing.</summary>
    internal bool IsOpen
    {
        get => _variable is not null;
        set
        {
            if (!value)
            {
                Close();
            }
        }
    }

    /// <summary>"Links API_KEY on services/Stripe, which billing/dev and billing/prod read.": every stage a pick changes; empty where only one reads it.</summary>
    internal string Reaches => _variable is { } variable && readBy(variable) is { Length: > 0 } stages
        ? Resources.UseText.LinksFieldReadBy(variable.DisplayKey, EntryName.Shown(variable.Source.Entry), stages)
        : string.Empty;

    internal bool HasReaches => Reaches.Length > 0;

    /// <summary>What the search holds.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PickOptions))]
    internal partial string Query { get; set; } = string.Empty;

    /// <inheritdoc/>
    public IReadOnlyList<FieldPick> PickOptions
    {
        get
        {
            if (_variable is not { } variable)
            {
                return [];
            }

            try
            {
                using var read = session.Read();
                return read.Vault is { } vault ? FieldPick.Find(vault, Query.Trim(), variable.Source.HeldBy.Uuid) : [];
            }
            catch (VaultException e)
            {
                report(e.Message);
                return [];
            }
        }
    }

    System.Windows.Input.ICommand IPicksFields.ChoosePickCommand => ChooseCommand;

    internal void Open(EnvVariableRow variable)
    {
        _variable = variable;
        Query = string.Empty;
        report(null);
        Changed();
    }

    [RelayCommand]
    internal void Close()
    {
        if (_variable is null)
        {
            return;
        }

        _variable = null;
        Query = string.Empty;
        Changed();
    }

    [RelayCommand]
    private Task ChooseFirstAsync() => PickOptions is [var first, ..] ? ChooseAsync(first) : Task.CompletedTask;

    /// <summary>Links the variable to the picked field, but never over a value its field was given since the row was drawn.</summary>
    [RelayCommand]
    private async Task ChooseAsync(FieldPick? pick)
    {
        if (pick is null || _variable is not { } variable)
        {
            return;
        }

        Close();
        var write = await session.WriteAsync(
            vault => LeadsAsDrawn(vault, variable)
                && vault.SetFields(variable.Source.HeldBy, [new FieldWrite(variable.Source.Field, FieldReferences.To(pick.Item, pick.Field), Type: FieldType.Reference)]),
            linked => linked,
            DroppedEdit.Of(session.Identity, variable.DisplayKey)).ConfigureAwait(true);
        report(write.Outcome == WriteOutcome.NothingToSave
            ? Resources.UseText.ChangedSinceSoNotLinked(variable.DisplayKey)
            : write.Problem("link it again"));
        done(variable);
    }

    private static bool LeadsAsDrawn(Vault vault, EnvVariableRow variable) =>
        variable.Followed is { } drawn && vault.FollowReference(variable.Source.HeldBy, variable.Source.Field) is { } now
        && now.Refusal == drawn.Refusal && now.Missing == drawn.Missing && now.Reached == drawn.Reached;

    private void Changed()
    {
        OnPropertyChanged(nameof(Reaches));
        OnPropertyChanged(nameof(HasReaches));
        OnPropertyChanged(nameof(IsOpen));
        OnPropertyChanged(nameof(PickOptions));
    }
}
