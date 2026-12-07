using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace NUCFix.Ui
{
    // A read-only box that records a key press instead of typing it. Escape leaves the previous
    // binding alone, Backspace reports a clear (the page stages "off"), and a modifier-only press
    // is ignored so the user can hold Ctrl+Shift+Alt before the main key.
    internal sealed class HotkeyBox : TextBox
    {
        public HotkeyBox()
        {
            IsReadOnly = true;
            IsReadOnlyCaretVisible = false;
            Width = 200;
            TextAlignment = TextAlignment.Center;
            Theme.Chrome(this);
            PreviewKeyDown += OnPreviewKeyDown;
        }

        public event Action<string> Captured;

        public string Binding
        {
            get { return Text; }
            set { Text = value ?? ""; }
        }

        private void OnPreviewKeyDown(object sender, KeyEventArgs e)
        {
            e.Handled = true;
            Key key = e.Key == Key.System ? e.SystemKey : e.Key;
            if (key == Key.Escape)
            {
                // Escape ends capture without moving into the neighbouring box: drop focus
                // entirely, the same as clicking the page background.
                Keyboard.ClearFocus();
                return;
            }
            if (key == Key.Back)
            {
                Text = "";
                Raise("");
                return;
            }
            if (key == Key.LeftCtrl || key == Key.RightCtrl || key == Key.LeftShift || key == Key.RightShift
                || key == Key.LeftAlt || key == Key.RightAlt || key == Key.LWin || key == Key.RWin
                || key == Key.System)
                return;

            uint modifiers = 0;
            ModifierKeys held = Keyboard.Modifiers;
            if ((held & ModifierKeys.Control) != 0) modifiers |= HotkeySpec.ModControl;
            if ((held & ModifierKeys.Shift) != 0) modifiers |= HotkeySpec.ModShift;
            if ((held & ModifierKeys.Alt) != 0) modifiers |= HotkeySpec.ModAlt;
            if ((held & ModifierKeys.Windows) != 0) modifiers |= HotkeySpec.ModWin;

            uint vk = (uint)KeyInterop.VirtualKeyFromKey(key);
            string text = HotkeySpec.Format(modifiers, vk);
            if (HotkeySpec.Normalize(text) == null) return;
            Text = text;
            Raise(text);
        }

        private void Raise(string text)
        {
            Action<string> handler = Captured;
            if (handler != null) handler(text);
        }
    }
}