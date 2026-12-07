namespace TouchMyPad;

internal static class Shortcuts
{
    private static readonly Dictionary<string, Keys> Aliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Ctrl"] = Keys.ControlKey, ["Alt"] = Keys.Menu, ["Shift"] = Keys.ShiftKey, ["Win"] = Keys.LWin,
        ["Enter"] = Keys.Enter, ["Esc"] = Keys.Escape, ["Backspace"] = Keys.Back,
        ["PageUp"] = Keys.PageUp, ["PageDown"] = Keys.PageDown,
        ["Plus"] = Keys.Oemplus, ["Minus"] = Keys.OemMinus
    };

    internal static bool TryParse(string text, out GestureBinding binding)
    {
        binding = new(GestureAction.None);
        if (string.IsNullOrWhiteSpace(text))
            return true;

        var keys = new List<Keys>();
        foreach (var token in text.Replace('＋', '+').Split('+', StringSplitOptions.TrimEntries))
        {
            if (!Aliases.TryGetValue(token, out var key))
            {
                if (token.Length == 1 && token[0] is >= '0' and <= '9')
                    key = Keys.D0 + (token[0] - '0');
                else if (token.Length == 0 || !char.IsAsciiLetter(token[0]) ||
                    !Enum.TryParse(token, true, out key) || !Enum.IsDefined(key))
                    return false;
            }

            if ((int)key is <= 6 or > 254 || keys.Contains(key))
                return false;
            keys.Add(key);
        }

        if (keys.Count > 5 || keys.Count(key => !IsModifier(key)) != 1)
            return false;

        binding = new(GestureAction.Shortcut, keys.OrderBy(key => IsModifier(key) ? 0 : 1).Select(key => (int)key).ToArray());
        return true;
    }

    internal static string Format(GestureBinding binding) => binding.Keys is { } keys
        ? string.Join("+", keys.Select(key => Name((Keys)key))) : "";

    private static bool IsModifier(Keys key) => key is Keys.ControlKey or Keys.Menu or Keys.ShiftKey
        or Keys.LWin or Keys.RWin or Keys.LControlKey or Keys.RControlKey
        or Keys.LMenu or Keys.RMenu or Keys.LShiftKey or Keys.RShiftKey;

    private static string Name(Keys key) => key switch
    {
        Keys.ControlKey => "Ctrl", Keys.Menu => "Alt", Keys.ShiftKey => "Shift", Keys.LWin => "Win",
        Keys.Enter => "Enter", Keys.Escape => "Esc", Keys.Back => "Backspace", Keys.PageUp => "PageUp",
        Keys.PageDown => "PageDown", Keys.Oemplus => "Plus", Keys.OemMinus => "Minus",
        >= Keys.D0 and <= Keys.D9 => ((int)key - (int)Keys.D0).ToString(),
        _ => key.ToString()
    };
}
