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

    /// <summary>The window knows a sheet is open from the sheets themselves: until the last closes, or leaves with the view that declares it.</summary>
    [Fact]
    public Task The_window_counts_every_open_sheet() => HeadlessSession.On(() =>
    {
        var first = new WindowSheet { Sheet = new Button() };
        var second = new WindowSheet { Sheet = new Button(), IsOpen = true };
        var place = new Panel { Children = { first, second } };
        var host = new Panel { Children = { place } };
        WindowSheet.SetHostsSheets(host, true);
        var window = new Window { Width = 400, Height = 300, Content = host };
        window.Show();

        try
        {
            Assert.True(WindowSheet.GetHasOpenSheet(host), "a sheet open from the start is not counted");
            first.IsOpen = true;
            second.IsOpen = false;
            Assert.True(WindowSheet.GetHasOpenSheet(host), "closing one sheet hid the other");
            first.IsOpen = false;
            Assert.False(WindowSheet.GetHasOpenSheet(host));

            second.IsOpen = true;
            host.Children.Remove(place);
            Assert.False(WindowSheet.GetHasOpenSheet(host), "a sheet whose view is gone still counts");
            second.IsOpen = false;
            second.IsOpen = true;
            WindowInput.Drain();
            Assert.False(WindowSheet.GetHasOpenSheet(host));

            host.Children.Add(place);
            Assert.True(WindowSheet.GetHasOpenSheet(host), "a sheet whose view came back is not counted");
        }
        finally
        {
            window.Close();
        }
    });
}
