namespace Keypaste.Desktop.ViewModels.Items;

/// <summary>A database's connection as Add another user… copies it: only its known plain fields, never a user or a password.</summary>
/// <param name="Engine">Its engine, as its Engine field names it.</param>
/// <param name="Host">Its host.</param>
/// <param name="Port">Its port, or empty.</param>
/// <param name="Database">Its database, or empty.</param>
/// <param name="SslMode">Its SSL mode, or empty.</param>
internal sealed record ServerConnection(string Engine, string Host, string Port, string Database, string SslMode);
