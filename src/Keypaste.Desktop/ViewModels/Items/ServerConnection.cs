using Keypaste.Core;

namespace Keypaste.Desktop.ViewModels.Items;

/// <summary>A database's connection as Add another user… starts from it: everything it needs but who signs in.</summary>
/// <param name="Connection">The connection, without a user, a password or a setting that signs one in.</param>
/// <param name="EngineName">Its engine, as the item names it.</param>
/// <param name="Note">Where it comes from and what was left out, in words.</param>
internal sealed record ServerConnection(DatabaseConnection Connection, string EngineName, string Note);
