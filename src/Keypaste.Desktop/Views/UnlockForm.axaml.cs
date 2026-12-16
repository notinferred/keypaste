using System.ComponentModel;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Threading;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Platform;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.ViewModels;

namespace Keypaste.Desktop.Views;

/// <summary>The one unlock form: each of its fields takes the keyboard as it appears, so typing never lands on a field that is gone.</summary>
internal sealed partial class UnlockForm : UserControl
{
    /// <summary>What a wrong password does to the field: twice side to side in 300 ms, moving only sideways, straight between its stops.</summary>
    internal static readonly Shake RefusedShake = new(TimeSpan.FromMilliseconds(300), [(0, 0), (0.125, -6), (0.375, 6), (0.625, -4), (0.875, 4), (1, 0)]);

    private UnlockViewModel? _watched;
    private int _shakes;

    public UnlockForm()
    {
        AvaloniaXamlLoader.Load(this);

        var password = Field("Password");
        password.CharacterTyped += (_, c) => Model?.Type(c);
        password.BackspacePressed += (_, _) => Model?.Backspace();
        password.ClearRequested += (_, _) => Model?.ClearPassword();
        // Enter with nothing to try asks Windows Hello or Touch ID where it can unlock the vault, so the keyboard path stays launch, Enter.
        password.Submitted += (_, _) => (Model is { ReturnAsksQuickUnlock: true } model ? model.ResumeCommand : Model?.UnlockCommand)?.Press();
        password.Pasting = () => Model?.PasteAsync() ?? Task.CompletedTask;

        var created = Field("NewPassword");
        created.CharacterTyped += (_, c) => Model?.TypeNew(c);
        created.BackspacePressed += (_, _) => Model?.BackspaceNew();
        created.ClearRequested += (_, _) => Model?.ClearNew();
        created.Submitted += (_, _) => Field("ConfirmPassword").Focus();
        created.Pasting = () => Model?.PasteNewAsync() ?? Task.CompletedTask;

        var confirm = Field("ConfirmPassword");
        confirm.CharacterTyped += (_, c) => Model?.TypeConfirm(c);
        confirm.BackspacePressed += (_, _) => Model?.BackspaceConfirm();
        confirm.ClearRequested += (_, _) => Model?.ClearConfirm();
        confirm.Submitted += (_, _) => Model?.ChooseMethodsCommand.Press();
        confirm.Pasting = () => Model?.PasteConfirmAsync() ?? Task.CompletedTask;

        var backup = Field("BackupPassword");
        backup.CharacterTyped += (_, c) => Model?.Restore?.Type(c);
        backup.BackspacePressed += (_, _) => Model?.Restore?.Backspace();
        backup.ClearRequested += (_, _) => Model?.Restore?.ClearPassword();
        backup.Submitted += (_, _) => Model?.Restore?.CheckCommand.Press();
        backup.Pasting = () => Model?.Restore?.PasteAsync() ?? Task.CompletedTask;

        // Posted rather than set inline: a list bound to the selection gives its row focus after Loaded runs, which took the first keystrokes.
        Loaded += (_, _) => FocusForm();

        DataContextChanged += (_, _) =>
        {
            if (_watched is not null)
            {
                _watched.PropertyChanged -= OnModelChanged;
            }

            _watched = Model;

            if (_watched is not null)
            {
                _watched.PropertyChanged += OnModelChanged;
            }

            LabelQuickUnlock();
        };
    }

    // Set, not bound, so the button is announced by one of the screen's literal labels.
    private void LabelQuickUnlock()
    {
        var label = Model?.QuickUnlockLabel ?? Strings.UnlockWithWindowsHello;
        var button = this.FindControl<Button>("QuickUnlock")!;
        AutomationProperties.SetName(button, label);
        ToolTip.SetTip(button, label);
        AutomationProperties.SetName(this.FindControl<ToggleSwitch>("KeepsQuickUnlock")!, label);
    }

    private UnlockViewModel? Model => DataContext as UnlockViewModel;

    /// <summary>Whether a wrong password leaves the field still; unset, the system's Reduce motion decides at each refusal. The field's edge and the message still say it.</summary>
    internal bool? ReducesMotion { get; set; }

    /// <summary>Asks for the next frame of a window: the window's own, which a test replaces with frames it hands out itself.</summary>
    internal static Action<TopLevel, Action<TimeSpan>> RequestFrame { get; set; } = (window, frame) => window.RequestAnimationFrame(frame);

    /// <summary>Puts the keyboard in the field the form shows now, unless the field sleeps until the person presses Unlock (THREATS.md T-7).</summary>
    internal void FocusForm()
    {
        if (Model is { IsAsleep: true })
        {
            return;
        }

        Control target = Model switch
        {
            { IsChoosingMethods: true } => this.FindControl<Button>("Create")!,
            { IsCreating: true } => Field("NewPassword"),
            { IsRestoring: true } => Field("BackupPassword"),
            _ => Field("Password"),
        };
        Dispatcher.UIThread.Post(() => target.Focus(), DispatcherPriority.Background);
    }

    private MaskedInput Field(string name) => this.FindControl<MaskedInput>(name)!;

    // A form that changes what it is for drops what the last one said, so a refusal from opening is not heard over creating.
    private void OnModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(UnlockViewModel.IsCreating) or nameof(UnlockViewModel.IsRestoring) or nameof(UnlockViewModel.IsChoosingMethods))
        {
            Announcer.Clear(this);
            FocusForm();
        }

        // Asleep, the field gives the keyboard up, so nothing typed lands in it; woken by the press, it takes the keyboard back.
        if (e.PropertyName is nameof(UnlockViewModel.IsAsleep))
        {
            if (Model is { IsAsleep: true } && Field("Password").IsFocused)
            {
                TopLevel.GetTopLevel(this)?.FocusManager?.Focus(null);
            }

            FocusForm();
        }

        if (e.PropertyName is nameof(UnlockViewModel.IsPasswordRefused) && Model is { IsPasswordRefused: true } && !(ReducesMotion ?? ReducedMotion.IsAsked))
        {
            Shake(Field("Password"));
        }
    }

    // Each frame the window draws moves the field to where the shake is by then; a later refusal's shake takes over, and leaving the window ends it at rest.
    private void Shake(Control field)
    {
        var moved = field.RenderTransform as TranslateTransform ?? new TranslateTransform();
        field.RenderTransform = moved;
        var shake = ++_shakes;
        TimeSpan? start = null;

        void Frame(TimeSpan now)
        {
            if (shake != _shakes)
            {
                return;
            }

            if (TopLevel.GetTopLevel(field) is not { } window)
            {
                moved.X = 0;
                return;
            }

            start ??= now;
            var progress = Math.Clamp((now - start.Value) / RefusedShake.Duration, 0, 1);
            moved.X = RefusedShake.OffsetAt(progress);

            if (progress < 1)
            {
                RequestFrame(window, Frame);
            }
        }

        if (TopLevel.GetTopLevel(field) is { } window)
        {
            RequestFrame(window, Frame);
        }
    }
}

/// <summary>A sideways shake as declared: how long it runs, and the offsets it passes through at cues from 0 to 1, moving straight between them.</summary>
internal sealed record Shake(TimeSpan Duration, IReadOnlyList<(double Cue, double Offset)> Stops)
{
    /// <summary>Where the shake has the field at <paramref name="progress"/>, from 0 to 1 of its duration.</summary>
    internal double OffsetAt(double progress)
    {
        for (var i = 1; i < Stops.Count; i++)
        {
            var (fromCue, from) = Stops[i - 1];
            var (toCue, to) = Stops[i];

            if (progress <= toCue)
            {
                return from + ((to - from) * ((progress - fromCue) / (toCue - fromCue)));
            }
        }

        return Stops[^1].Offset;
    }
}
