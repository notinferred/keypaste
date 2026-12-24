using System.ComponentModel;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Platform;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.ViewModels.Vaults;
using Keypaste.Desktop.Views.Shell;

namespace Keypaste.Desktop.Views.Vaults;

/// <summary>The one unlock form: each of its fields takes the keyboard as it appears, so typing never lands on a field that is gone.</summary>
internal sealed partial class UnlockForm : UserControl
{
    /// <summary>What a wrong password does to the field: twice side to side in 300 ms, moving only sideways, straight between its stops.</summary>
    internal static readonly Shake RefusedShake = new(TimeSpan.FromMilliseconds(300), [(0, 0), (0.125, -6), (0.375, 6), (0.625, -4), (0.875, 4), (1, 0)]);

    private UnlockViewModel? _watched;
    private int _shakes;

    // Whether the form has yet to take the keyboard it asked for, and what ends its wait for what is over it.
    private bool _asked;
    private Action? _stopWaiting;

    public UnlockForm()
    {
        AvaloniaXamlLoader.Load(this);

        var password = Field("Password");
        // Enter with nothing to try asks Windows Hello or Touch ID where it can unlock the vault, so the keyboard path stays launch, Enter.
        password.Submitted += (_, _) => (Model is { ReturnAsksQuickUnlock: true } model ? model.ResumeCommand : Model?.UnlockCommand)?.Press();

        var created = Field("NewPassword");
        created.Submitted += (_, _) => Field("ConfirmPassword").Focus();

        var confirm = Field("ConfirmPassword");
        confirm.Submitted += (_, _) => Model?.CreateCommand.Press();

        var backup = Field("BackupPassword");
        backup.Submitted += (_, _) => Model?.Restore?.CheckCommand.Press();

        // Posted rather than set inline: a list bound to the selection gives its row focus after Loaded runs, which took the first keystrokes.
        Loaded += (_, _) => FocusForm();
        Unloaded += (_, _) => StopWaiting();

        PropertyChanged += (_, change) =>
        {
            if (change.Property == KeyboardHold.IsElsewhereProperty && change.NewValue is false && Model is { WindowAwaitsClick: true } form)
            {
                form.WindowAwaitsClick = false;
                Announcer.ClearReport(this.FindControl<Control>("PasswordLabel")!);
                FocusForm();
            }
        };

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

    /// <summary>Asks for the next frame of a window: the window's own, which a test replaces with frames it hands out itself.</summary>
    internal static Action<TopLevel, Action<TimeSpan>> RequestFrame { get; set; } = (window, frame) => window.RequestAnimationFrame(frame);

    /// <summary>
    /// Puts the keyboard in the field the form shows now, unless the field sleeps until the person presses Unlock (THREATS.md T-7). While another
    /// of keypaste's windows, or a sheet, is over the form it waits until that closes or the person comes to the form's own window: one element has the focus in all of keypaste's windows, so
    /// what is typed there would land in the password.
    /// </summary>
    internal void FocusForm()
    {
        StopWaiting();
        _asked = true;
        Dispatcher.UIThread.Post(TakeKeyboard, DispatcherPriority.Background);
    }

    private void TakeKeyboard()
    {
        if (!_asked || TopLevel.GetTopLevel(this) is not { } window)
        {
            return;
        }

        StopWaiting();

        if (Model is { IsAsleep: true })
        {
            _asked = false;
            return;
        }

        if (window is Window own && WindowOver(own) is { } over)
        {
            own.Activated += OnUncovered;
            over.Deactivated += OnUncovered;
            over.Closed += OnUncovered;
            _stopWaiting = () =>
            {
                own.Activated -= OnUncovered;
                over.Deactivated -= OnUncovered;
                over.Closed -= OnUncovered;
            };
        }
        else if (window.GetVisualDescendants().Any(IsSheetOver))
        {
            // A sheet that closes is a new layout.
            window.LayoutUpdated += OnUncovered;
            _stopWaiting = () => window.LayoutUpdated -= OnUncovered;
        }
        else
        {
            _asked = false;
            Field(Model switch
            {
                { IsCreating: true } => "NewPassword",
                { IsRestoring: true } => "BackupPassword",
                _ => "Password",
            }).Focus();
        }
    }

    private void OnUncovered(object? sender, EventArgs e)
    {
        StopWaiting();
        Dispatcher.UIThread.Post(TakeKeyboard, DispatcherPriority.Background);
    }

    private void StopWaiting()
    {
        _stopWaiting?.Invoke();
        _stopWaiting = null;
    }

    // A dialog this window owns, or any other open window of keypaste's until this one is the active one, so a prompt left for another app keeps the keyboard it comes back to.
    private static Window? WindowOver(Window own) =>
        own.OwnedWindows.FirstOrDefault(owned => owned.IsVisible)
        ?? (own as MainWindow)?.AppWindows().FirstOrDefault(other => other != own && other.IsVisible && (other.IsActive || !own.IsActive));

    // Every sheet, wherever it is declared, sits on a backdrop.
    private bool IsSheetOver(Visual visual) =>
        visual is Control { IsEffectivelyVisible: true } control && control.Classes.Contains("backdrop") && !control.IsVisualAncestorOf(this);

    private MaskedInput Field(string name) => this.FindControl<MaskedInput>(name)!;

    // A form that changes what it is for drops what the last one said, so a refusal from opening is not heard over creating.
    private void OnModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(UnlockViewModel.IsCreating) or nameof(UnlockViewModel.IsRestoring))
        {
            Announcer.Clear(this);
            FocusForm();
        }

        // Asleep, the field gives the keyboard up, so nothing typed lands in it; woken by the press, it takes the keyboard back.
        if (e.PropertyName is nameof(UnlockViewModel.IsAsleep))
        {
            if (Model is { IsAsleep: true } && Field("Password").IsKeyboardFocusWithin)
            {
                TopLevel.GetTopLevel(this)?.FocusManager?.Focus(null);
            }

            FocusForm();
        }

        // An unlock that ends without opening, refused or cancelled, gives the field the keyboard back, which it gave up while the unlock ran.
        if (e.PropertyName is nameof(UnlockViewModel.Busy) && Model is { Busy: false })
        {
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
