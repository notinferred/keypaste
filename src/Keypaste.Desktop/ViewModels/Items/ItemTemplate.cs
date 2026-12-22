namespace Keypaste.Desktop.ViewModels.Items;

/// <summary>What a new item starts from: a preset of fields, never a limit on them.</summary>
internal enum ItemTemplate
{
    Login,
    ApiKey,
    Project,
    Card,
    Note,
    Identity,
    SshKey,
    Server,
    Database,
    Wifi,
    Blank,
    Password,
}
