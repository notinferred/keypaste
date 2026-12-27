using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.VisualTree;
using Keypaste.Desktop.Tests.Controls;
using Keypaste.Desktop.Tests.Rendering;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Items;

/// <summary>A secret entered in a plain box whose field hides it on the way, as Edit and New item both do.</summary>
internal static class SwappedSecret
{
    /// <summary>What <see cref="TypeInTheMiddle"/> leaves in the field.</summary>
    internal const string TypedInTheMiddle = "ghp_XYZabcdefghijklmnopqrstuvwxyz";

    /// <summary>Types <paramref name="secret"/> key by key, or pastes it from the clipboard.</summary>
    internal static async Task EnterAsync(RenderedShell shell, TextBox plain, string secret, bool pasted)
    {
        if (pasted)
        {
            await shell.Window.Clipboard!.SetTextAsync(secret);
            shell.Clipboard.Plant(secret);
            plain.Paste();
        }
        else
        {
            WindowInput.Type(shell.Window, secret);
        }

        RenderedShell.Drain();
    }

    /// <summary>
    /// Types <paramref name="text"/> faster than the window's queue runs, as an auto-type tool or a text expander does: every key is delivered
    /// before anything queued by the first.
    /// </summary>
    internal static void Burst(Window window, string text)
    {
        RenderedShell.Drain();
        // The window's own typing runs its queue before and after each key.
        var type = window.PlatformImpl!.GetType().GetInterfaces().Single(face => face.Name == "IHeadlessWindow").GetMethod("TextInput")!;

        foreach (var c in text)
        {
            type.Invoke(window.PlatformImpl, [c.ToString()]);
        }

        RenderedShell.Drain();
    }

    /// <summary>Types a token without its underscore, then the rest of its prefix where it belongs, which makes it a token at the first of those keys.</summary>
    internal static void TypeInTheMiddle(Window window, TextBox plain)
    {
        WindowInput.Type(window, "ghpabcdefghijklmnopqrstuvwxyz");
        Assert.True(plain.IsKeyboardFocusWithin, "the value moved before it was a token");
        window.KeyPressQwerty(PhysicalKey.Home, RawInputModifiers.None);

        for (var i = 0; i < 3; i++)
        {
            window.KeyPressQwerty(PhysicalKey.ArrowRight, RawInputModifiers.None);
        }

        Assert.Equal(3, plain.CaretIndex);
        WindowInput.Type(window, "_XYZ");
    }

    /// <summary>As <see cref="TypeInTheMiddle"/>, over a selected character.</summary>
    internal static void TypeOverASelection(Window window)
    {
        WindowInput.Type(window, "ghpAabcdefghijklmnopqrstuvwxyz");
        window.KeyPressQwerty(PhysicalKey.Home, RawInputModifiers.None);

        for (var i = 0; i < 3; i++)
        {
            window.KeyPressQwerty(PhysicalKey.ArrowRight, RawInputModifiers.None);
        }

        window.KeyPressQwerty(PhysicalKey.ArrowRight, RawInputModifiers.Shift);
        WindowInput.Type(window, "_XYZ");
    }

    /// <summary>Deletes the character that kept a token from being one, then types where the caret was: "Q" before it.</summary>
    internal static void DeleteThenType(Window window)
    {
        WindowInput.Type(window, "~ghp_abcdefghijklmnopqrstuvwxyz");
        window.KeyPressQwerty(PhysicalKey.Home, RawInputModifiers.None);
        window.KeyPressQwerty(PhysicalKey.Delete, RawInputModifiers.None);
        WindowInput.Type(window, "Q");
    }

    /// <summary>No text box, undo step or screen reader's text in the window holds any part of <paramref name="secret"/> long enough to tell.</summary>
    internal static void AssertGone(Window window, TextBox plain, string secret)
    {
        Assert.True(string.IsNullOrEmpty(plain.Text), "the plain box still holds part of the secret");
        Assert.False(plain.CanUndo, "the plain box can still undo back to the secret");
        Assert.False(plain.CanRedo, "the plain box can still redo the secret");

        for (var at = 0; at + 6 <= secret.Length; at++)
        {
            var part = secret.Substring(at, 6);
            Assert.DoesNotContain(window.GetVisualDescendants().OfType<TextBox>(), box => box.Text?.Contains(part, StringComparison.Ordinal) == true);
            AutomationSurface.AssertNothingExposes(window, part);
        }
    }
}
