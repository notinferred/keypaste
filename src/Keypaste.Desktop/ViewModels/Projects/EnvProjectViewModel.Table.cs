using Keypaste.Core;
using Keypaste.Core.Activity;
using Keypaste.Desktop.Session;

namespace Keypaste.Desktop.ViewModels.Projects;

// What the chosen stage's table says of each variable beside its value: its type, and that an agent received it lately.
internal sealed partial class EnvProjectViewModel
{
    private readonly EntryActivitySource? _activity;

    /// <summary>What agents did lately, for a project in the vault they reach; null for any other.</summary>
    internal EntryActivitySource? Activity
    {
        get => _activity;
        init
        {
            _activity = value;
            _activity?.Changed += OnActivity;
            MarkAgentUse();
        }
    }

    private void OnActivity(object? sender, EventArgs e) => MarkAgentUse();

    /// <summary>Gives each listed variable the type its field has now, and its value where that type shows it.</summary>
    private void DescribeVariables(Vault vault, EnvListing listing)
    {
        // One item may hold every variable of a stage, so its fields are read once.
        Dictionary<EntryName, (IReadOnlyList<EntryField> Fields, ItemKind Kind)> items = [];
        var rows = Variables.ToDictionary(row => row.Key, StringComparer.Ordinal);

        foreach (var ((variable, source), type) in listing.Variables.Zip(listing.Sources).Zip(listing.Types))
        {
            if (!rows.TryGetValue(source.Key, out var row))
            {
                continue;
            }

            if (!items.TryGetValue(source.HeldBy, out var item))
            {
                items[source.HeldBy] = item = (vault.Fields(source.HeldBy) ?? [], vault.Find(source.HeldBy)?.Kind ?? ItemKind.None);
            }

            row.Describe(VariableType.Of(item.Fields.FirstOrDefault(field => string.Equals(field.Name, source.Field, StringComparison.Ordinal)), type, item.Kind), variable.Value);
        }
    }

    // An item keypaste made for one variable is that variable; any other item is marked only for a field an agent asked for by name.
    private void MarkAgentUse()
    {
        if (_activity?.Current is not { } picture)
        {
            return;
        }

        foreach (var row in Rows)
        {
            row.Variable?.MarkAgentUse(row.Selected.IsOwn
                ? picture.Access(row.Variable.Source.HeldBy).Use.State != EntryUseState.Idle
                : picture.RecentFields(row.Variable.Source.HeldBy).Contains(row.Variable.Source.Field, StringComparer.Ordinal));
        }
    }
}
