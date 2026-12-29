using Keypaste.Core.Audit;

namespace Keypaste.Core.Requests;

/// <summary>What a reply that gives a value leaves through: asked once, by whatever writes the reply, with nothing left to wait for but the write.</summary>
internal interface IRelease
{
    /// <summary>Starts sending the value.</summary>
    /// <returns>Null when it may be written now; otherwise why it may not, and then none of it leaves.</returns>
    ReleaseStop? Start();
}

/// <summary>Why a value that was granted and recorded was not sent after all.</summary>
/// <param name="Method">What stopped it.</param>
/// <param name="Reason">keypaste's own words.</param>
/// <param name="Recorded">Whether the log says it was not sent.</param>
internal sealed record ReleaseStop(AuditMethod Method, string Reason, bool Recorded);
