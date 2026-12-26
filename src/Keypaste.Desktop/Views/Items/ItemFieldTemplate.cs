using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Keypaste.Core;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.ViewModels.Items;

namespace Keypaste.Desktop.Views.Items;

/// <summary>Builds the item's row and only the cell its field type permits. A hidden value never enters a text control.</summary>
internal sealed class ItemFieldTemplate : IRecyclingDataTemplate
{
    public required IDataTemplate Row { get; set; }
    public required IDataTemplate Custom { get; set; }
    public required IDataTemplate CertificateFacts { get; set; }
    public required IDataTemplate More { get; set; }
    public required IDataTemplate Copy { get; set; }
    public required IDataTemplate Plain { get; set; }
    public required IDataTemplate Masked { get; set; }
    public required IDataTemplate Note { get; set; }
    public required IDataTemplate Code { get; set; }
    public required IDataTemplate Checkbox { get; set; }
    public required IDataTemplate PrivateKey { get; set; }
    public required IDataTemplate Certificate { get; set; }
    public required IDataTemplate Passkey { get; set; }
    public required IDataTemplate Reference { get; set; }
    public required IDataTemplate Held { get; set; }
    public required IDataTemplate Placeholder { get; set; }
    public required IDataTemplate UsernameEditor { get; set; }
    public required IDataTemplate PasswordEditor { get; set; }
    public required IDataTemplate UrlEditor { get; set; }
    public required IDataTemplate NotesEditor { get; set; }

    public bool Match(object? data) => data is BuiltInField or EntryFieldRow;

    public Control? Build(object? param) => Build(param, null);

    public Control? Build(object? data, Control? existing)
    {
        if (data is not ItemField field || !Match(field))
        {
            return null;
        }

        var part = (field as BuiltInField)?.Part;
        var name = part == NewItemField.OneTimeCode ? "TotpRow" : part is null ? null : $"{part}Row";

        // Only fixed rows keep their structure across items. A named field can change type, commands or protection.
        if (name is not null && existing is FieldRow previous && previous.Name == name)
        {
            return previous;
        }

        var cell = field.Type switch
        {
            FieldType.Text or FieldType.Url or FieldType.Email or FieldType.Date => Copyable(field, Plain, part),
            FieldType.Note => Copyable(field, Note, part),
            FieldType.Secret => Copyable(field, Masked, part),
            FieldType.OneTimeCode => Code.Build(field),
            FieldType.Checkbox => Checkbox.Build(field),
            FieldType.PrivateKey => PrivateKey.Build(field),
            FieldType.Certificate => Certificate.Build(field),
            FieldType.Passkey => Passkey.Build(field),
            FieldType.Reference => Reference.Build(field),
            _ => null,
        };

        if (cell is null)
        {
            return null;
        }

        if (field.Type == FieldType.OneTimeCode)
        {
            var refusal = ((Panel)cell).Children.OfType<FieldCell>().Single();
            ((TextBlock)refusal.Content!).Name = part is null ? "FieldCodeRefusal" : "TotpRefusal";
            refusal.Classes.Add("words");
            refusal.More = (Control)More.Build(field)!;
        }
        else
        {
            ((FieldCell)cell).More = (Control)More.Build(field)!;
        }

        var row = (FieldRow)Row.Build(field)!;
        row.Name = name;
        var lines = (StackPanel)row.Content!;
        lines.Children.Insert(0, cell);

        if (field is EntryFieldRow custom)
        {
            ToolTip.SetTip(row, custom.Kind);

            if (custom.IsHeld)
            {
                lines.Children.Add(Held.Build(field)!);
            }

            var panel = (Grid)Custom.Build(field)!;
            panel.Children.Insert(0, row);
            if (custom.HasCertificateFacts)
            {
                panel.Children.Add(CertificateFacts.Build(field)!);
            }

            return panel;
        }

        if (field is BuiltInField builtIn && builtIn.Part != NewItemField.OneTimeCode)
        {
            var empty = (FieldCell)Placeholder.Build(field)!;
            ((TextBlock)empty.Content!).Name = $"No{builtIn.Part}";
            lines.Children.Add(empty);
            var editor = builtIn.Part switch
            {
                NewItemField.Username => UsernameEditor,
                NewItemField.Password => PasswordEditor,
                NewItemField.Url => UrlEditor,
                NewItemField.Notes => NotesEditor,
                _ => throw new InvalidOperationException(),
            };
            lines.Children.Add(editor.Build(field)!);
        }

        return row;
    }

    private CopyableValue Copyable(ItemField field, IDataTemplate content, NewItemField? part)
    {
        var copy = (CopyableValue)Copy.Build(field)!;
        var value = content.Build(field)!;
        var drawn = value is FoldedLines { Content: Control folded } ? folded : value;
        (copy.Name, drawn.Name) = part switch
        {
            NewItemField.Username => ("CopyUsername", "UsernameText"),
            NewItemField.Password => ("CopyPasswordValue", "CurrentPassword"),
            NewItemField.Url => ("CopyUrl", "UrlText"),
            NewItemField.Notes => ("CopyNotes", "NotesText"),
            _ => ("CopyFieldValue", field.IsMasked ? "FieldValue" : "PlainFieldValue"),
        };

        if (field is EntryFieldRow custom)
        {
            AutomationProperties.SetAutomationId(copy, $"CopyField:{custom.Name}");
        }

        // A note's cell holds its text beside the drawn value that takes its place once it is hidden.
        if (drawn is Panel cells)
        {
            cells.Children[0].Name = part is null ? "PlainFieldValue" : "PlainNotesText";
            cells.Children[1].Name = part is null ? "FieldValue" : "NotesText";
        }

        copy.Content = value;
        return copy;
    }
}
