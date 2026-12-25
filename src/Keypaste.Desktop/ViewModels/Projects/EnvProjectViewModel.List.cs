using System.ComponentModel;
using Keypaste.Core;
using Keypaste.Desktop.Resources;

namespace Keypaste.Desktop.ViewModels.Projects;

/// <summary>The project as its place lists it: its stages in the list pane, and the chosen stage's header over its variables.</summary>
internal sealed partial class EnvProjectViewModel
{
    /// <summary>The list pane's rows: the Stages heading, then each stage.</summary>
    internal IReadOnlyList<object> StageRows => [ProjectListHeading.Stages, .. Columns];

    /// <summary>The chosen stage's row in the current list.</summary>
    internal EnvProfileColumn? SelectedStageRow => Columns.FirstOrDefault(column => column.IsSelected);

    /// <summary>The chosen stage's name, as its header draws it.</summary>
    internal string StageTitle => EntryNameSanitizer.Sanitize(SelectedProfile).Text;

    /// <summary>"prod, protected, Stages menu", for the screen reader on the name that opens the stages.</summary>
    internal string StageMenuName => string.Join(", ", new[] { StageTitle, SelectedIsProtected ? Strings.ProtectedWord : string.Empty, Strings.StagesMenu }.Where(word => word.Length > 0));

    /// <summary>The line under the stage's name: the project, and that the stage is protected.</summary>
    internal string StageSubtitle => SelectedIsProtected ? UseText.ProtectedStageOf(DisplayName) : DisplayName;

    /// <summary>The stage's tile: a lock for a protected stage, braces for any other.</summary>
    internal string StageIcon => SelectedIsProtected ? "lock" : "braces";

    internal bool ShowsSetup => Setup.IsVisible && (Setup.NeedsFolderChoice || (ShowingKeys && string.Equals(SelectedProfile, EnvProfileNames.Default, StringComparison.Ordinal)));

    /// <summary>Whether the stage's page says it holds no variable and how to add one, until the row that adds one opens.</summary>
    internal bool ShowsEmptyStage => !HasRows && !ShowsSetup && !Paste.ShowsAddRow;

    internal bool IsEmptySetup => !HasRows && ShowsSetup;

    private void SetupChanged()
    {
        OnPropertyChanged(nameof(ShowsSetup));
        OnPropertyChanged(nameof(ShowsEmptyStage));
        OnPropertyChanged(nameof(IsEmptySetup));
    }

    /// <summary>Whether the chosen stage holds none of the project's variables yet, as a stage just added doesn't.</summary>
    internal bool NothingSet => Rows.Count > 0 && Rows.All(row => row.IsMissingHere);

    /// <summary>The variables' label: Variables, or "Nothing set in qa yet." while the stage holds none of them.</summary>
    internal string VariablesLabel => NothingSet ? UseText.NothingSetIn(StageTitle) : Strings.ProjectVariables;

    /// <summary>How many of the stage's values stop a run before it starts; one whose item is only to be picked isn't counted, since a run asks.</summary>
    private int RefusedCount => Rows.Count(row => row.IsRefused);

    internal bool HasRefused => RefusedCount > 0;

    /// <summary>"1 value is missing.", in place of the variables' label; "can't be used" once any of them is refused for anything but a link whose item or field is gone.</summary>
    internal string RefusedLabel => UseText.ValuesRefused(RefusedCount, Rows.All(row => !row.IsRefused || row.Broken is { IsMissing: true }));

    /// <summary>Add an item to the chosen stage…, from the stage's menu, as Items in each stage's Add item does.</summary>
    internal RelayCommand BeginAddEntryToStageCommand => _beginAddEntryToStage ??= new RelayCommand(() => BeginAddEntry(SelectedProfile));

    /// <summary>"Add an item to dev…", the stage's menu's words for it.</summary>
    internal string AddEntryToStageLabel => UseText.AddAnItemTo(StageTitle);

    private RelayCommand? _beginAddEntryToStage;

    /// <inheritdoc/>
    protected override void OnPropertyChanged(PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);

        if (e.PropertyName is nameof(Rows) or nameof(SelectedProfile) or nameof(ShowingItems))
        {
            SetupChanged();
        }

        if (e.PropertyName == nameof(Rows))
        {
            base.OnPropertyChanged(new PropertyChangedEventArgs(nameof(NothingSet)));
            base.OnPropertyChanged(new PropertyChangedEventArgs(nameof(VariablesLabel)));
            base.OnPropertyChanged(new PropertyChangedEventArgs(nameof(HasRefused)));
            base.OnPropertyChanged(new PropertyChangedEventArgs(nameof(RefusedLabel)));
        }
        else if (e.PropertyName == nameof(Columns))
        {
            base.OnPropertyChanged(new PropertyChangedEventArgs(nameof(StageRows)));
            base.OnPropertyChanged(new PropertyChangedEventArgs(nameof(SelectedStageRow)));
        }
        else if (e.PropertyName == nameof(SelectedProfile))
        {
            base.OnPropertyChanged(new PropertyChangedEventArgs(nameof(StageTitle)));
            base.OnPropertyChanged(new PropertyChangedEventArgs(nameof(StageMenuName)));
            base.OnPropertyChanged(new PropertyChangedEventArgs(nameof(IsRenamingShownStage)));
            base.OnPropertyChanged(new PropertyChangedEventArgs(nameof(StageSubtitle)));
            base.OnPropertyChanged(new PropertyChangedEventArgs(nameof(StageIcon)));
            base.OnPropertyChanged(new PropertyChangedEventArgs(nameof(AddEntryToStageLabel)));
        }
    }
}
