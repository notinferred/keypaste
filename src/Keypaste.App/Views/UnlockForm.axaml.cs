using System.ComponentModel;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Keypaste.App.Controls;
using Keypaste.App.Resources;
using Keypaste.App.ViewModels;

namespace Keypaste.App.Views;

/// <summary>The one unlock form: each of its fields takes the keyboard as it appears, so typing never lands on a field that is gone.</summary>
internal sealed partial class UnlockForm : UserControl
{
    /// <summary>What a wrong password does to the field: twice side to side in 300 ms, moving only sideways.</summary>
    internal static readonly Animation RefusedShake = new()
    {
        Duration = TimeSpan.FromMilliseconds(300),
        Easing = new LinearEasing(),
        Children =
        {
            Sideways(0, 0),
            Sideways(0.125, -6),
            Sideways(0.375, 6),
            Sideways(0.625, -4),
            Sideways(0.875, 4),
            Sideways(1, 0),
        },
    };

    private UnlockViewModel? _watched;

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
        confirm.Submitted += (_, _) => Model?.CreateCommand.Press();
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
    }

    private UnlockViewModel? Model => DataContext as UnlockViewModel;

    /// <summary>Whether a wrong password leaves the field still; unset, the system's Reduce motion decides at each refusal. The field's edge and the message still say it.</summary>
    internal bool? ReducesMotion { get; set; }

    /// <summary>Puts the keyboard in the field the form shows now.</summary>
    internal void FocusForm()
    {
        Control target = Model switch
        {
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
        if (e.PropertyName is nameof(UnlockViewModel.IsCreating) or nameof(UnlockViewModel.IsRestoring))
        {
            Announcer.Clear(this);
            FocusForm();
        }

        if (e.PropertyName is nameof(UnlockViewModel.IsPasswordRefused) && Model is { IsPasswordRefused: true } && !(ReducesMotion ?? ReducedMotion.IsAsked))
        {
            Shake(Field("Password"));
        }
    }

    // The keyframes move the field's own translate transform, which the animation finds on the field.
    private static void Shake(Control field)
    {
        if (field.RenderTransform is not TranslateTransform)
        {
            field.RenderTransform = new TranslateTransform();
        }

        _ = RefusedShake.RunAsync(field);
    }

    private static KeyFrame Sideways(double cue, double offset) => new()
    {
        Cue = new Cue(cue),
        Setters = { new Setter(TranslateTransform.XProperty, offset) },
    };
}
