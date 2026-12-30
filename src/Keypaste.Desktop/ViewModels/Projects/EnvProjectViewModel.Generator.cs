using Keypaste.Core.Projects;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.ViewModels.Generator;

namespace Keypaste.Desktop.ViewModels.Projects;

// The app's one generator, open for a value of the project's table.
internal sealed partial class EnvProjectViewModel
{
    private GeneratorWindowViewModel? _generator;

    /// <summary>The generator's window, which Generate on a value opens.</summary>
    internal Generators Generators => _connections.Generators;

    /// <summary>Opens the generator, with the settings of the item that holds the value where it keeps some and this device's otherwise.</summary>
    /// <param name="place">The item's field the value is for, or null while no item holds it.</param>
    /// <param name="key">The key the value is for, or empty while a new one has no name.</param>
    /// <param name="changes">Each environment it is for, and what else changes with it, or empty for a new key that goes to none yet.</param>
    /// <param name="use">Takes the value chosen where its place is still there, and says whether it did.</param>
    private void OpenGenerator(ProjectLogin? place, string key, string changes, Func<SecretField, bool> use)
    {
        var kept = place is null ? null : _session.Read(vault => vault.ReadGeneratorSettings(place.Item), null);
        var named = key.Length > 0;
        _generator = new GeneratorWindowViewModel(
            Generators,
            Clipboard,
            value => KeepGeneratedAsync(place, value),
            new GeneratorUse(new GeneratorPlace("box", named ? key : Strings.NewKeyLabel, UseText.InVault(changes.Length > 0 ? $"{Name} › {changes}" : Name, Generators.VaultName(_session)), named), use) { Saved = kept });
        Generators.Open(_generator);
    }

    // Kept under the field's name, so an item's Details never offers it as the password when it was made for another field.
    private Task<string?> KeepGeneratedAsync(ProjectLogin? place, SecretField value)
    {
        var uuid = place is null ? null : _session.Read(vault => vault.EntryUuid(place.Item), null);
        return GeneratorHistoryViewModel.KeepAsync(_session, value, uuid, place?.Field is "password" ? null : place?.Field);
    }

    private void CloseGenerator() => Generators.Close(_generator);
}
