using System;
using System.Drawing;
using DXVision;
using ZX;
using ZX.GUI;

namespace TABMultiplayer.UI
{
    /// <summary>
    /// A one-line text input built on DXTextObject (the game has none). Click to focus; keys arrive as DXKeys
    /// (= WinForms key codes) through the object's KeyPressed event and are mapped to characters here (US layout:
    /// letters, digits, space and common punctuation; Shift for capitals and symbols). Backspace deletes, Enter calls
    /// <see cref="Submitted"/>, Escape drops the focus.
    /// </summary>
    internal sealed class TextField
    {
        public static TextField Focused { get; private set; }

        public readonly DXTextObject Object;
        public string Value { get; private set; } = "";
        public int MaxLength = 40;
        public Func<char, bool> Allowed = c => true;
        /// <summary>Show * instead of the characters (passwords).</summary>
        public bool Masked;
        /// <summary>When above 0 and the text is longer, show only its last this many characters (long one-line texts).</summary>
        public int ShowLastChars;
        public event Action<TextField> Submitted;
        public event Action<TextField> ChangedText;
        private readonly string _placeholder;

        public TextField(float width, float height, string value, string placeholder = "")
        {
            _placeholder = placeholder ?? "";
            Object = new DXTextObject
            {
                TextRenderer = TextTemplates.Interface.get_NormalBig().GetNewStyle(null, ContentAlignment.MiddleLeft),
                Clip = true,
                KeyboardInteractionEnabled = true,
                MouseClickInteractionEnabled = true,
                Border = ZXPalette.ShaderBorderControlFine,
                Image = DXImage.FromColor(Color.FromArgb(110, 0, 0, 0)),
            };
            Object.Size = new SizeF(width, height);
            Object.MouseLeftDown += _ => Focus();
            Object.KeyPressed += OnKey;
            Value = value ?? "";
            Render();
        }

        public void Focus()
        {
            TextField old = Focused;
            Focused = this;
            old?.Render();
            Render();
        }

        /// <summary>
        /// A field that has the keyboard and is on screen. A field keeps Focused when its window closes without clearing it
        /// (e.g. the Options page): such a stale focus is dropped here, so it no longer blocks Enter for the chat
        /// (2026-12-03, a likely cause of "the host cannot chat").
        /// </summary>
        public static bool HasLiveFocus
        {
            get
            {
                TextField f = Focused;
                if (f == null) return false;
                bool shown = f.Object.Scene != null && f.Object.Visible;
                if (shown) foreach (DXObject a in f.Object.Ascendants) if (a != null && !a.Visible) { shown = false; break; }
                if (!shown) ClearFocus();
                return shown;
            }
        }

        public static void ClearFocus()
        {
            TextField old = Focused;
            Focused = null;
            old?.Render();
        }

        public void SetValue(string value)
        {
            Value = value ?? "";
            Render();
        }

        private void Render()
        {
            bool focused = Focused == this;
            if (Value.Length == 0 && !focused)
            {
                Object.Text = " " + _placeholder;
                Object.ColorHue = Color.Gray;
            }
            else
            {
                string shown = Masked ? new string('*', Value.Length) : Value;
                if (ShowLastChars > 0 && shown.Length > ShowLastChars) shown = "..." + shown.Substring(shown.Length - ShowLastChars);
                Object.Text = " " + shown + (focused ? "_" : "");
                Object.ColorHue = focused ? Color.White : Color.LightGray;
            }
        }

        /// <summary>Test hook: one key as if typed.</summary>
        internal bool Type(DXKeys key) => OnKey(Object, key);

        private bool OnKey(DXObject o, DXKeys key)
        {
            if (Focused != this || !HasLiveFocus) return false; // a field off screen keeps no keys (it would swallow Enter)
            switch (key)
            {
                case DXKeys.Back:
                    if (Value.Length > 0) { Value = Value.Substring(0, Value.Length - 1); Render(); ChangedText?.Invoke(this); }
                    return true;
                case DXKeys.Enter:
                    Submitted?.Invoke(this);
                    return true;
                case DXKeys.Escape:
                    ClearFocus();
                    return true;
                case DXKeys.Tab:
                    return true;
            }
            char? c = ToChar(key, DXHelper_Keyboard.IsKeyPressed(DXKeys.Shift));
            if (c == null) return false;
            if (Value.Length < MaxLength && Allowed(c.Value))
            {
                Value += c.Value;
                Render();
                ChangedText?.Invoke(this);
            }
            return true; // typing never reaches game hotkeys
        }

        private static char? ToChar(DXKeys key, bool shift)
        {
            int k = (int)key;
            if (k >= 65 && k <= 90) return (char)(shift ? k : k + 32);                       // A-Z
            if (k >= 48 && k <= 57) return shift ? ")!@#$%^&*("[k - 48] : (char)k;            // 0-9
            if (k >= 96 && k <= 105) return (char)('0' + k - 96);                               // numpad 0-9
            switch (k)
            {
                case 32: return ' ';
                case 110: return '.';                                                            // numpad .
                case 190: return shift ? '>' : '.';
                case 186: return shift ? ':' : ';';
                case 189: return shift ? '_' : '-';
                case 109: return '-';
                case 187: return shift ? '+' : '=';
                case 188: return shift ? '<' : ',';
                case 191: return shift ? '?' : '/';
                case 222: return shift ? '"' : '\'';
                case 219: return shift ? '{' : '[';
                case 221: return shift ? '}' : ']';
                case 220: return shift ? '|' : '\\';                                         // backslash (folder paths)
            }
            return null;
        }
    }
}
