using Keypaste.Core;
using Keypaste.Desktop.Resources;

namespace Keypaste.Desktop.ViewModels.Items;

/// <summary>One user of a database server as the server card lists it: who, what for, where, and when it expires.</summary>
internal sealed class ServerUserRow
{
    internal ServerUserRow(DatabaseUser user, bool isThis, DateTimeOffset now, Action<EntryName> open)
    {
        Name = user.Name;
        IsThis = isThis;
        Label = EntryNameSanitizer.Sanitize(user.Username.Length > 0 ? user.Username : user.Name.Title).Text;

        List<string> parts = [];

        if (user.Access.Length > 0)
        {
            parts.Add(DisplayTextSanitizer.Sanitize(user.Access).Text);
        }

        if (user.Stages.Count > 0)
        {
            parts.Add(EntryNameSanitizer.Sanitize(string.Join(", ", user.Stages)).Text);
        }

        if (user.Expires is { } expires)
        {
            var days = (int)Math.Ceiling((expires - now).TotalDays);
            parts.Add(UseText.ExpiresIn(days));
        }

        Detail = string.Join(" · ", parts);
        Spoken = Detail.Length > 0 ? $"{Label}, {Detail}" : Label;
        OpenCommand = new RelayCommand(() => open(Name), () => !IsThis);
    }

    internal EntryName Name { get; }

    /// <summary>Whether it is the item the pane shows, which the card names without opening.</summary>
    internal bool IsThis { get; }

    internal bool IsOther => !IsThis;

    /// <summary>Its user, or its title where it names none.</summary>
    internal string Label { get; }

    /// <summary>What the user is for, the stages it is in and when it expires, as far as the item says.</summary>
    internal string Detail { get; }

    internal string Spoken { get; }

    /// <summary>Opens the item in the pane.</summary>
    internal RelayCommand OpenCommand { get; }
}
