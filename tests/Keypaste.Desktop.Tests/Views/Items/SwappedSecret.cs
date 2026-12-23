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
    internal const string TypedInTheMiddle = "ghp_XYZ0123456789abcdefghijABCD";

    /// <summary>Types <paramref name="secret"/> key by key, or pastes it from the clipboard.</summary>
    internal static async Task EnterAsync(Window window, TextBox plain, string secret, bool pasted)
    {
        if (pasted)
        {
            await window.Clipboard!.SetTextAsync(secret);
            plain.Paste();
        }
        else
        {
            WindowInput.Type(window, secret);
        }

        RenderedShell.Drain();
    }

    /// <summary>Types a token without its underscore, then the rest of its prefix where it belongs, which makes it a token at the first of those keys.</summary>
    internal static void TypeInTheMiddle(Window window, TextBox plain)
    {
        WindowInput.Type(window, "ghp0123456789abcdefghijABCD");
        Assert.True(plain.IsKeyboardFocusWithin, "the value moved before it was a token");
        window.KeyPressQwerty(PhysicalKey.Home, RawInputModifiers.None);

        for (var i = 0; i < 3; i++)
        {
            window.KeyPressQwerty(PhysicalKey.ArrowRight, RawInputModifiers.None);
        }

        Assert.Equal(3, plain.CaretIndex);
        WindowInput.Type(window, "_XYZ");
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
