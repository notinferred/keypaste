using Keypaste.Messages.Requests;

namespace Keypaste.Core.Tests;

/// <summary>What a value a fake owner gives leaves through: nothing here ever locks, so it always starts.</summary>
internal sealed class OpenRelease : IRelease
{
    public ReleaseStop? Start() => null;
}
