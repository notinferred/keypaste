using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Keypaste.Core.Launch;

/// <summary>Told when a run's child starts and when it ends, so the app holding the vault can list it with Stop.</summary>
public interface IRunWatch
{
    /// <summary>The child is running; called once, on the thread that started it, which must not wait on the app.</summary>
    /// <param name="process">The child.</param>
    void Started(Process process);

    /// <summary>The child has ended, or the run gave up on it; called once, after <see cref="Started"/>.</summary>
    void Ended();
}

/// <summary>
/// Lists a run's child in the app that released its values, with the release's one-time listing, and takes it off as it ends.
/// </summary>
/// <remarks>
/// <para>
/// The app is told off the thread that started the child, so neither a slow app nor one that is gone delays the program; what it
/// answers changes nothing about the run. An app older than the listing never issues one, and is never told.
/// </para>
/// <para>
/// On Windows a terminal's child is put in a job the app can end by name (<see cref="RunningPrograms.JobName"/>), with no breakaway, so
/// Stop reaches what it starts afterwards. The job does not end them when keypaste exits: a terminal's run keeps today's lifetime.
/// </para>
/// </remarks>
/// <param name="tell">Tells the app the child's ID and start time.</param>
/// <param name="untell">Tells the app the child with that ID and start time ended.</param>
/// <param name="joinsJob">Whether to put a Windows child in a named job; false where the launcher contains it already.</param>
public sealed class RunListing(Func<int, long, Task> tell, Func<int, long, Task> untell, bool joinsJob) : IRunWatch, IDisposable
{
    private static readonly TimeSpan _bound = TimeSpan.FromSeconds(2);

    private Task _told = Task.CompletedTask;
    private (int Pid, long Started)? _child;
    private IntPtr _job;

    /// <summary>Completes once the app has been told of the end, or the bound for telling it ran out.</summary>
    public Task Settled { get; private set; } = Task.CompletedTask;

    /// <inheritdoc/>
    public void Started(Process process)
    {
        ArgumentNullException.ThrowIfNull(process);

        if (RunningPrograms.StartOf(process.Id) is not { } started)
        {
            return;
        }

        _child = (process.Id, started);

        if (joinsJob && OperatingSystem.IsWindows())
        {
            _job = NamedJob(process, RunningPrograms.JobName(process.Id, started));
        }

        _told = Task.Run(() => Bounded(tell(process.Id, started)));
    }

    /// <inheritdoc/>
    public void Ended()
    {
        if (_child is not { } child)
        {
            return;
        }

        var told = _told;
        Settled = Task.Run(async () =>
        {
            await told.ConfigureAwait(false);
            await Bounded(untell(child.Pid, child.Started)).ConfigureAwait(false);
        });
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        var job = Interlocked.Exchange(ref _job, IntPtr.Zero);

        if (job != IntPtr.Zero)
        {
            _ = CloseHandle(job);
        }
    }

    private static async Task Bounded(Task telling)
    {
        try
        {
            await telling.WaitAsync(_bound).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is TimeoutException or IOException or OperationCanceledException or ObjectDisposedException)
        {
            // Not listed: the run goes on as if no app listed programs.
        }
    }

    private static IntPtr NamedJob(Process process, string name)
    {
        var job = CreateJobObjectW(IntPtr.Zero, name);

        if (job == IntPtr.Zero)
        {
            return IntPtr.Zero;
        }

        try
        {
            if (AssignProcessToJobObject(job, process.Handle))
            {
                return job;
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            // It exited before it could join.
        }

        _ = CloseHandle(job);
        return IntPtr.Zero;
    }

    [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateJobObjectW(IntPtr attributes, string name);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr handle);
}
