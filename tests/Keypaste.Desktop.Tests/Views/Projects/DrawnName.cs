using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Media;
using Avalonia.VisualTree;
using Keypaste.Desktop.Tests.Rendering;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Projects;

/// <summary>Where and how a name is drawn, which editing it in place must not change.</summary>
internal sealed record DrawnName(double Left, double Middle, double Size, FontWeight Weight, string Family)
{
    /// <summary>The one visible name reading <paramref name="text"/> under <paramref name="holder"/>.</summary>
    internal static DrawnName Of(RenderedShell shell, Visual holder, string text)
    {
        var name = holder.GetVisualDescendants().OfType<TextBlock>().Single(block => block.IsEffectivelyVisible && block.Text == text);
        return At(shell, name, name.FontSize, name.FontWeight, name.FontFamily);
    }

    /// <summary>The name as <paramref name="box"/> edits it.</summary>
    internal static DrawnName Of(RenderedShell shell, TextBox box) =>
        At(shell, box.GetVisualDescendants().OfType<TextPresenter>().Single(), box.FontSize, box.FontWeight, box.FontFamily);

    internal void AssertIs(DrawnName edited)
    {
        Assert.Equal((Size, Weight, Family), (edited.Size, edited.Weight, edited.Family));
        Assert.InRange(edited.Left - Left, -0.6, 0.6);
        Assert.InRange(edited.Middle - Middle, -1, 1);
    }

    private static DrawnName At(RenderedShell shell, Visual text, double size, FontWeight weight, FontFamily family)
    {
        var place = new Rect(text.Bounds.Size).TransformToAABB(text.TransformToVisual(shell.Window)!.Value);
        return new DrawnName(place.Left, place.Center.Y, size, weight, family.ToString());
    }
}
