using System.Windows.Input;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.Input;
using Keypaste.Core.Tests;
using Xunit;

namespace Keypaste.Desktop.Tests;

/// <summary>
/// Presses a command as its button would, and fails the test when the button is off: a press that does nothing proves
/// nothing, so a test that means to reach a disabled command asserts that <see cref="ICommand.CanExecute"/> is false.
/// </summary>
/// <remarks>Declared in the tests' namespace, so it is the <c>Press</c> every test finds before the app's own.</remarks>
internal static class Pressing
{
    private const string _disabled = "the command was pressed while it cannot run; assert that CanExecute is false instead";

    private static readonly TimeSpan _patience = TimeSpan.FromSeconds(30);

    internal static void Press(this ICommand command, object? parameter = null)
    {
        Assert.True(command.CanExecute(parameter), _disabled);
        command.Execute(parameter);
    }

    /// <summary>Presses <paramref name="command"/>, and returns once what it started has finished, a save off the window's thread included.</summary>
    /// <remarks>Only for a command the test holds as asynchronous; one reached as an <see cref="ICommand"/> is pressed and left running, as a button leaves it.</remarks>
    internal static void Press(this IAsyncRelayCommand command, object? parameter = null)
    {
        Assert.True(command.CanExecute(parameter), _disabled);
        command.ExecuteAsync(parameter).Finish();
    }

    /// <summary>Runs <paramref name="command"/> to its end.</summary>
    internal static async Task PressAsync(this IAsyncRelayCommand command, object? parameter = null)
    {
        Assert.True(command.CanExecute(parameter), _disabled);
        await command.ExecuteAsync(parameter);
    }

    /// <summary>Waits for <paramref name="task"/>, running the window's queued work meanwhile, which its continuations need on the window's thread.</summary>
    internal static void Finish(this Task task)
    {
        RunUntilDone(task);
        task.GetAwaiter().GetResult();
    }

    /// <summary>As <see cref="Finish(Task)"/>, returning the task's result.</summary>
    internal static T Finish<T>(this Task<T> task)
    {
        RunUntilDone(task);
        return task.GetAwaiter().GetResult();
    }

    private static void RunUntilDone(Task task)
    {
        var onTheWindowsThread = SynchronizationContext.Current is AvaloniaSynchronizationContext;

        Eventually.Holds(
            () =>
            {
                if (onTheWindowsThread)
                {
                    Dispatcher.UIThread.RunJobs();
                }

                return task.IsCompleted;
            },
            _patience,
            $"what the command started had not finished after {_patience.TotalSeconds} seconds");

        if (onTheWindowsThread)
        {
            Dispatcher.UIThread.RunJobs();
        }
    }
}
