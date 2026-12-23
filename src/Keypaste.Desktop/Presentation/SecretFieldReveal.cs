namespace Keypaste.Desktop.Presentation;

/// <summary>
/// A secret field read only while revealed, as the made link's passphrase is drawn.
/// </summary>
/// <remarks>Says it changed at every key typed, so a value shown while it is typed shows what was typed.</remarks>
internal sealed class SecretFieldReveal : IRevealSource
{
    private readonly SecretField _secret;

    internal SecretFieldReveal(SecretField secret)
    {
        ArgumentNullException.ThrowIfNull(secret);

        _secret = secret;
        _secret.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(SecretField.MaskedLength))
            {
                Changed?.Invoke(this, EventArgs.Empty);
            }
        };
    }

    public int MaskedLength => _secret.MaskedLength;

    public string? Reveal() => _secret.HasValue ? _secret.Compose() : null;

    public void Conceal()
    {
    }

    public bool ChangesByHand => true;

    public event EventHandler? Changed;
}
