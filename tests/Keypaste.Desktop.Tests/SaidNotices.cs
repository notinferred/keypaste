using Keypaste.Desktop.ViewModels.Shell;

namespace Keypaste.Desktop.Tests;

/// <summary>What a screen said in the window's floating notice, oldest first, as the shell would show it.</summary>
internal sealed class SaidNotices
{
    internal List<(string Text, ToastTone Tone)> All { get; } = [];

    /// <summary>The newest notice's words, or empty when nothing was said.</summary>
    internal string Last => All.Count == 0 ? string.Empty : All[^1].Text;

    internal void Tell(string text, ToastTone tone) => All.Add((text, tone));
}
