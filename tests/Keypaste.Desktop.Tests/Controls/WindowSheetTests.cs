using Avalonia.Controls;
using Avalonia.Input;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Tests.Rendering;
using Xunit;

namespace Keypaste.Desktop.Tests.Controls;

/// <summary>Where the keyboard goes as a sheet's parts come and go while it is open.</summary>
[Trait("Level", "UI")]
public sealed class WindowSheetTests
{
    /// <summary>Disconnect opens on its foot and shows a form with buttons of its own once its plan is read, however long that takes.</summary>
    [Fact]
    public Task The_keyboard_follows_a_foot_that_gives_way_to_a_form() => HeadlessSession.On(() =>
    {
        var opener = new Button { Content = "Open" };
        var cancel = new Button { Content = "Cancel" };
        var form = new StackPanel { IsVisible = false, Children = { cancel, new Button { Content = "Remove" } } };
        var buttons = new StackPanel { Children = { new Button { Content = "Done" } } };
        var foot = new Panel { Children = { buttons } };
        var sheet = new WindowSheet { TakesKeyboard = true, Foot = buttons, Sheet = new StackPanel { Children = { form, foot } } };
        var window = new Window { Width = 400, Height = 300, Content = new Panel { Children = { opener, sheet } } };
        window.Show();

        try
        {
            opener.Focus(NavigationMethod.Tab);
            sheet.IsOpen = true;
            WindowInput.Drain();
            Assert.True(buttons.Children[0].IsFocused);

            form.IsVisible = true;
            foot.IsVisible = false;
            WindowInput.Drain();
            Assert.True(cancel.IsFocused);

            sheet.IsOpen = false;
            WindowInput.Drain();
            Assert.True(opener.IsFocused);
        }
        finally
        {
            window.Close();
        }
    });
}
