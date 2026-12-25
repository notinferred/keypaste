using Keypaste.Core.Projects;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.ViewModels.Generator;

namespace Keypaste.Desktop.ViewModels.Projects;

// The app's one generator, open for a value of the project's table.
internal sealed partial class EnvProjectViewModel
{
    /// <summary>The generator open for one of the project's values, or null while it is closed.</summary>
    [ObservableProperty]
    internal partial GeneratorPopoverViewModel? GeneratorPopover { get; private set; }

    /// <summary>Opens the generator, with the settings of the item that holds the value where it keeps some and this device's otherwise.</summary>
    /// <param name="place">The item's field the value is for, or null while no item holds it.</param>
    /// <param name="use">Takes the value chosen.</param>
    private void OpenGenerator(ProjectLogin? place, Action<SecretField> use)
    {
        CloseGenerator();
        var kept = place is null ? null : _session.Read(vault => vault.ReadGeneratorSettings(place.Item), null);
        GeneratorPopover = new GeneratorPopoverViewModel(
            Clipboard, new GeneratorViewModel(), new SecretField(Clipboard), value => KeepGeneratedAsync(place, value), use, CloseGenerator, _connections.GeneratorPreferences, kept);
    }

    // Kept under the field's name, so an item's Details never offers it as the password when it was made for another field.
    private Task<string?> KeepGeneratedAsync(ProjectLogin? place, SecretField value)
    {
        var uuid = place is null ? null : _session.Read(vault => vault.EntryUuid(place.Item), null);
        return GeneratorHistoryViewModel.KeepAsync(_session, value, uuid, place?.Field is "password" ? null : place?.Field);
    }

    private void CloseGenerator()
    {
        var generator = GeneratorPopover;
        GeneratorPopover = null;
        generator?.Target?.Dispose();
        generator?.Dispose();
    }
}
