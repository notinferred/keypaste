using Keypaste.Core;
using Keypaste.Desktop.Globalization;

namespace Keypaste.Desktop.ViewModels.Vaults;

/// <summary>One backup, as the restore panel lists it.</summary>
/// <remarks>The time comes from the backup's name, which is the only one a copy keeps.</remarks>
internal sealed class BackupRow(VaultBackup backup, bool isDamaged, TimeZoneInfo zone)
{
    internal VaultBackup Backup { get; } = backup;

    internal string Taken { get; } =
        PersonTime.Moment(TimeZoneInfo.ConvertTime(backup.TakenAt, zone));

    /// <summary>The row as the backup pop-up names it.</summary>
    internal string Label => $"Backup from {Taken}";

    /// <summary>Whether the file has no KDBX header, which needs no password to find out.</summary>
    internal bool IsDamaged { get; } = isDamaged;

    /// <summary>The row's name for a screen reader, which reads a list item by its content's text.</summary>
    public override string ToString() => IsDamaged ? $"{Label}, damaged" : Label;
}
