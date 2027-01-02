using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using Keypaste.Core.Approval;
using Keypaste.Core.Home;
using Keypaste.Core.Settings;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Settings;
using Xunit;
using static Keypaste.Desktop.Tests.Session.DesktopApprovalTests;

namespace Keypaste.Desktop.Tests.Views.Settings;

/// <summary>Settings › General › Requests from agents: six menus that save at once, and Reset once one differs.</summary>
[Trait("Level", "UI")]
public sealed class RequestLimitRowsTests
{
    [Fact]
    public Task Each_menu_starts_at_keypastes_choice_and_lists_every_other() => Shown((_, settings) =>
    {
        Assert.Equal(
            [
                ("Show a card for", "45 seconds", "15 seconds, 30 seconds, 45 seconds, 55 seconds"),
                ("Keep a request for", "1 hour", "15 minutes, 30 minutes, 1 hour, 4 hours"),
                ("After Deny, refuse repeats for", "1 minute", "Don’t refuse, 1 minute, 5 minutes, 30 minutes, Until keypaste locks"),
                ("Stop showing the same request", "After 2 denials", "After 1 denial, After 2 denials, After 3 denials, After 5 denials, Never"),
                ("Stop showing a busy agent’s cards", "After 3 in 10 minutes", "After 3 in 10 minutes, After 5 in 10 minutes, After 10 in 10 minutes, Never"),
                ("Most requests waiting", "12", "3, 6, 12"),
            ],
            settings.RequestLimits.Rows.Select(row => (row.Label, row.Chosen.Label, string.Join(", ", row.Choices))));
        return Task.CompletedTask;
    });

    /// <summary>Every choice of every menu is the one saved, and no other limit moves with it.</summary>
    [Fact]
    public Task Each_choice_is_saved_and_moves_nothing_else() => Shown((shell, settings) =>
    {
        foreach (var row in settings.RequestLimits.Rows)
        {
            foreach (var choice in row.Choices.Where(choice => choice != row.Chosen).ToList())
            {
                row.Chosen = choice;
                Assert.Equal(choice.Set(ApprovalLimits.Default), Saved(shell));
                Assert.Equal(choice, row.Chosen);
            }

            settings.RequestLimits.ResetCommand.Execute(null);
            Assert.Equal(ApprovalLimits.Default, Saved(shell));
        }

        return Task.CompletedTask;
    });

    [Fact]
    public Task A_change_by_keyboard_shows_Reset_which_takes_it_back_and_hands_on_the_keyboard() => Shown((shell, _) =>
    {
        var menus = Menus(shell);
        var reset = shell.Named<Button>("ResetRequestLimits");
        Assert.Equal(6, menus.Count);
        Assert.Equal("Show a card for", AutomationProperties.GetName(menus[0]));
        Assert.Equal("Then it moves to Waiting for you", AutomationProperties.GetHelpText(menus[0]));
        Assert.False(reset.IsEffectivelyVisible);

        menus[1].Focus(NavigationMethod.Tab);
        Tap(shell.Window, PhysicalKey.ArrowUp);
        RenderedShell.Drain();
        Assert.Equal(TimeSpan.FromMinutes(30), Saved(shell).KeptFor);
        Assert.True(reset.IsEffectivelyVisible);

        reset.Focus(NavigationMethod.Tab);
        Tap(shell.Window, PhysicalKey.Enter);
        RenderedShell.Drain();

        Assert.Equal(ApprovalLimits.Default, Saved(shell));
        Assert.Equal("1 hour", menus[1].SelectedItem!.ToString());
        Assert.False(reset.IsEffectivelyVisible);
        Assert.Same(menus[0], shell.Window.FocusManager!.GetFocusedElement());
        return Task.CompletedTask;
    });

    /// <summary>In the smallest window, which is also what 200% leaves, no label, line or choice is cut.</summary>
    [Fact]
    public Task Nothing_is_cut_in_the_smallest_window() => Shown((shell, settings) =>
    {
        shell.Window.Width = Keypaste.Desktop.Views.Shell.WindowChrome.MinimumWidth;
        shell.Window.Height = Keypaste.Desktop.Views.Shell.WindowChrome.MinimumHeight;
        settings.RequestLimits.Rows[2].Chosen = settings.RequestLimits.Rows[2].Choices[^1];
        settings.RequestLimits.Rows[4].Chosen = settings.RequestLimits.Rows[4].Choices[2];
        RenderedShell.Drain();

        var section = shell.Named<StackPanel>("RequestLimits");
        var texts = section.GetVisualDescendants().OfType<TextBlock>().Where(text => text.IsEffectivelyVisible && !string.IsNullOrEmpty(text.Text)).ToList();
        Assert.True(texts.Count >= 19);
        Assert.All(texts, text => Assert.False(text.TextLayout.TextLines.Any(line => line.HasCollapsed || line.HasOverflowed), $"“{text.Text}” is cut"));
        Assert.All(section.GetVisualDescendants().OfType<Control>().Where(each => each is ComboBox or FieldRow && each.IsEffectivelyVisible), each =>
            Assert.True(each.TranslatePoint(new Point(each.Bounds.Width, 0), section)!.Value.X <= section.Bounds.Width + 0.5));
        return Task.CompletedTask;
    });

    private static ApprovalLimits Saved(RenderedShell shell) => AppSettings.Load(KeypasteHome.SettingsPath(shell.Home)).Requests;

    private static List<ComboBox> Menus(RenderedShell shell) => [.. shell.Named<StackPanel>("RequestLimits").GetVisualDescendants().OfType<ComboBox>()];

    private static Task Shown(Func<RenderedShell, SettingsViewModel, Task> body) => HeadlessSession.On(async () =>
    {
        using var shell = new RenderedShell("keypaste-request-limits-");
        var settings = shell.Show<SettingsViewModel>(DestinationKind.Settings);
        settings.Section = SettingsSectionChoice.General;
        RenderedShell.Drain();
        await body(shell, settings);
    });
}
