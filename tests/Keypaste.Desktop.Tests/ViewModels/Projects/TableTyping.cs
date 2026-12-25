using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.ViewModels.Projects;

namespace Keypaste.Desktop.Tests.ViewModels.Projects;

/// <summary>Types in a project's table as a person does: into a cell, or into New key when the project has no such key.</summary>
internal static class TableTyping
{
    /// <summary>Types a value and leaves it unsaved.</summary>
    internal static void Type(this ProjectTableViewModel table, string key, string environment, string value)
    {
        if (table.Find(key) is not { } row)
        {
            table.AddKey(key);
            table.NewKey!.ValueFor(environment).TypeOver(value);

            if (!table.FinishNewKey())
            {
                throw new InvalidOperationException(table.NewKey?.Problem ?? "the key was not added");
            }

            return;
        }

        table.BeginEdit(row[environment]);
        table.EditText!.TypeOver(value);
        table.EndEdit();
    }

    /// <summary>Types a value and saves the table.</summary>
    /// <returns>Whether it was saved.</returns>
    internal static Task<bool> SaveAsync(this EnvProjectViewModel project, string environment, string key, string value)
    {
        project.Table.Type(key, environment, value);
        return project.Table.SaveAllAsync();
    }

    internal static void TypeOver(this SecretField field, string value)
    {
        field.Clear();

        foreach (var c in value)
        {
            field.Type(c);
        }
    }
}
