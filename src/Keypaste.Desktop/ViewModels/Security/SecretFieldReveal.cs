using Keypaste.Desktop.Presentation;

namespace Keypaste.Desktop.ViewModels.Security;

/// <summary>
/// A secret field read only while revealed, as the made link's passphrase is drawn; while the field is empty, the value it would keep,
/// read from the kept source only while revealed.
/// </summary>
/// <remarks>Says it changed at every key typed, so a value shown while it is typed shows what was typed.</remarks>
internal sealed class SecretFieldReveal : IRevealSource
{
    private readonly SecretField _secret;
    private readonly IRevealSource? _kept;

    internal SecretFieldReveal(SecretField secret, IRevealSource? kept = null)
    {
        ArgumentNullException.ThrowIfNull(secret);

        _secret = secret;
        _kept = kept;
        _secret.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(SecretField.MaskedLength))
            {
                Changed?.Invoke(this, EventArgs.Empty);
            }
        };
    }

    /// <summary>Whether an empty field stands for a value it keeps, which its mask then shows.</summary>
    internal bool Keeps => _kept is not null;

    public int MaskedLength => _secret.HasValue || _kept is null ? _secret.MaskedLength : _kept.MaskedLength;

    public string? Reveal() => _secret.HasValue ? _secret.Compose() : _kept?.Reveal();

    public void Conceal() => _kept?.Conceal();

    public event EventHandler? Changed;
}
