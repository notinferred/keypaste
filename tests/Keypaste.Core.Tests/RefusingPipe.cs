using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>A pipe that listens and that the system refuses this process a connection to: its access list on Windows, its socket's mode elsewhere.</summary>
internal sealed class RefusingPipe : IDisposable
{
    private readonly NamedPipeServerStream _pipe;

    internal RefusingPipe(string name)
    {
        if (OperatingSystem.IsWindows())
        {
            var systemOnly = new PipeSecurity();
            systemOnly.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), PipeAccessRights.FullControl, AccessControlType.Allow));
            _pipe = NamedPipeServerStreamAcl.Create(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 0, 0, systemOnly);
            return;
        }

        Assert.SkipWhen(Environment.IsPrivilegedProcess, "a socket's mode refuses root nothing");
        _pipe = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        File.SetUnixFileMode(Path.Combine(Path.GetTempPath(), "CoreFxPipe_" + name), UnixFileMode.None);
    }

    public void Dispose() => _pipe.Dispose();
}
