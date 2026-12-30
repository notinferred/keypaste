using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.ViewModels.Projects;
using Xunit;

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
            table.NewKey!.For(environment).TypeOver(value);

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

    /// <summary>Gives an environment a new name, as its menu's Rename… does.</summary>
    /// <returns>Why not, or null.</returns>
    internal static async Task<string?> RenameEnvironmentAsync(this EnvProjectViewModel project, string from, string to)
    {
        project.BeginRenameEnvironment(from);
        var naming = project.Naming!;
        naming.Name = to;
        await naming.ConfirmCommand.ExecuteAsync(null);
        return naming.Problem;
    }

    /// <summary>Copies one environment's value of a key to another, as its menu does.</summary>
    internal static void CopyFrom(this ProjectTableViewModel table, TableCell to, TableCell from) => Assert.True(table.CopyOneAsync(TableCopy.Of(to, from)).IsCompletedSuccessfully);

    /// <summary>The new key's value, with only this environment ticked to get it.</summary>
    internal static SecretField For(this NewKeyRow adding, string environment)
    {
        foreach (var each in adding.Environments)
        {
            adding.Tick(each, each == environment);
        }

        return adding.Value;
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
