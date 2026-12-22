using Keypaste.Core;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Clipboard;
using Keypaste.Desktop.Tests.Clipboard;
using Keypaste.Desktop.ViewModels;
using Xunit;

namespace Keypaste.Desktop.Tests.ViewModels.Security;

/// <summary>A pending read belongs to the exact field contents and edit that asked for it.</summary>
[Trait("Level", "Unit")]
public sealed class SecretFieldPasteTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_form_paste_replaces_only_the_selection_that_requested_it(bool edited)
    {
        using var current = new SecretBuffer();
        using var pasted = new SecretBuffer();
        current.Append("first");
        pasted.Append("second");
        var read = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var field = new FormSecret(() => current, change => change(), async apply =>
        {
            await read.Task;
            apply(pasted);
        });
        var pending = field.PasteAt(1, 3);
        Assert.False(pending.IsCompleted);
        Assert.True(current.Value.SequenceEqual("first"));
        if (edited)
        {
            field.Insert(1, '!', 3);
        }

        read.SetResult();
        Assert.Equal(edited ? 0 : pasted.Length, await pending);
        Assert.True(current.Value.SequenceEqual(edited ? "f!t" : "fsecondt"));
    }

    [Fact]
    public async Task A_fresh_paste_can_follow_a_cancelled_read_at_the_end_of_a_value()
    {
        var clipboard = new HeldClipboard { HoldReads = true };
        clipboard.ReplaceExternally("late");
        using var countdown = new ClipboardCountdown(clipboard, new ManualClock(AppClock.Start));
        using var field = new SecretField(countdown);
        var pending = field.Paste();
        Assert.False(pending.IsCompleted);
        field.Load("current");
        clipboard.ReleaseReads();
        await pending;
        Assert.True(field.Holds("current"));
        clipboard.HoldReads = false;
        clipboard.ReplaceExternally(" today");
        await field.Paste();
        Assert.True(field.Holds("current today"));
    }

    [Theory]
    [InlineData("clear")]
    [InlineData("replace")]
    [InlineData("load")]
    [InlineData("reopen")]
    [InlineData("dispose")]
    public async Task A_delayed_paste_never_changes_a_reset_or_replaced_value(string action)
    {
        var clipboard = new HeldClipboard { HoldReads = true };
        clipboard.ReplaceExternally("delayed");
        using var countdown = new ClipboardCountdown(clipboard, new ManualClock(AppClock.Start));
        using var field = new SecretField(countdown);
        field.Load("first");
        var pasted = false;
        field.Pasted += (_, _) => pasted = true;
        var pending = field.PasteAt(1, 3);
        Assert.Equal(1, clipboard.ReadsInFlight);
        Assert.False(pending.IsCompleted);

        switch (action)
        {
            case "clear":
                field.Clear();
                break;
            case "replace":
                field.Replace("other");
                break;
            case "load":
                field.Load("other");
                break;
            case "reopen":
                field.EndEdit();
                field.Load("other");
                break;
            default:
                field.Dispose();
                break;
        }

        clipboard.ReleaseReads();
        Assert.Equal(0, await pending);
        Assert.False(pasted);
        if (action == "dispose")
        {
            Assert.True(field.IsZeroed);
        }
        else
        {
            Assert.True(field.Holds(action == "clear" ? string.Empty : "other"));
        }
    }
}
