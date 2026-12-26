using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;

namespace EveConsole.Controls;

/// <summary>A box that takes the keys pressed in it as a shortcut instead of typing them.</summary>
public sealed class ShortcutBox : TextBox
{
    public static readonly DirectProperty<ShortcutBox, KeyGesture?> KeysProperty =
        AvaloniaProperty.RegisterDirect<ShortcutBox, KeyGesture?>(nameof(Keys), b => b.Keys, (b, v) => b.Keys = v, defaultBindingMode: Avalonia.Data.BindingMode.OneWayToSource);

    private KeyGesture? _keys;
    /// <summary>Those pressed last.</summary>
    public KeyGesture? Keys { get => _keys; set => SetAndRaise(KeysProperty, ref _keys, value); }

    protected override Type StyleKeyOverride => typeof(TextBox);

    public ShortcutBox() => IsReadOnly = true;

    protected override void OnKeyDown(KeyEventArgs e)
    {
        // Tab goes on to the next field, and a modifier alone is only the start of a shortcut.
        if (e.Key is Key.Tab or Key.Escape or Key.None or Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift
                  or Key.LeftAlt or Key.RightAlt or Key.LWin or Key.RWin or Key.CapsLock or Key.NumLock) return;
        e.Handled = true;
        Keys = null;   // the same keys again count again
        Keys = new KeyGesture(e.Key, e.KeyModifiers);
    }
}
