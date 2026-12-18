using Keypaste.Core;

namespace Keypaste.Desktop.ViewModels.Items;

/// <summary>One field of another item the <c>@</c> picker offers: the item, the field, its type, and how a link to it reads.</summary>
/// <param name="Item">The item, with its UUID, which the reference names.</param>
/// <param name="Field">The field as a reference names it: <c>username</c>, <c>password</c>, <c>url</c> or a custom field's name.</param>
/// <param name="Shown">"Item › Field", as the row shows the link.</param>
/// <param name="Type">The field's type.</param>
internal sealed record FieldPick(EntryName Item, string Field, string Shown, FieldType Type)
{
    internal string Icon => FieldTypeWords.Icon(Type);

    internal string TypeName => FieldTypeWords.Name(Type);
}
