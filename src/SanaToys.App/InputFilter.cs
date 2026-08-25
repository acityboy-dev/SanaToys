using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

// WinForms is referenced for the tray icon, which makes these names ambiguous.
using TextBox = System.Windows.Controls.TextBox;
using DataObject = System.Windows.DataObject;
using DataFormats = System.Windows.DataFormats;

namespace US88Control.App;

/// <summary>
/// Restricts a text box to the characters its value can actually contain.
///
/// Every field in this window holds a number, a coordinate, or a colour; none of them
/// has any use for a letter. Without a filter they accepted anything and only complained
/// at commit time, which meant a stray keystroke or a paste from a spec sheet ("480 px")
/// silently produced an unparseable value that the commit path then had to defend
/// against.
///
/// Paste is filtered, not blocked: pasting "1920 x 480" into a width box inserts 1920.
/// Refusing the paste outright would be the easy implementation and the annoying one.
/// </summary>
public static class InputFilter
{
    public enum Mode
    {
        /// <summary>No filtering.</summary>
        None,
        /// <summary>Digits only.</summary>
        Digits,
        /// <summary>Digits with a leading minus, for desktop coordinates.</summary>
        SignedDigits,
        /// <summary>Digits, commas and spaces, for "R,G,B".</summary>
        Rgb,
        /// <summary>Hex digits and a leading hash.</summary>
        Hex,
    }

    public static readonly DependencyProperty ModeProperty =
        DependencyProperty.RegisterAttached("Mode", typeof(Mode), typeof(InputFilter),
                                            new PropertyMetadata(Mode.None, OnModeChanged));

    public static void SetMode(DependencyObject o, Mode v) => o.SetValue(ModeProperty, v);
    public static Mode GetMode(DependencyObject o) => (Mode)o.GetValue(ModeProperty);

    private static void OnModeChanged(DependencyObject o, DependencyPropertyChangedEventArgs e)
    {
        if (o is not TextBox box) return;

        box.PreviewTextInput -= OnTextInput;
        DataObject.RemovePastingHandler(box, OnPaste);
        if ((Mode)e.NewValue == Mode.None) return;

        box.PreviewTextInput += OnTextInput;
        DataObject.AddPastingHandler(box, OnPaste);
    }

    private static void OnTextInput(object sender, TextCompositionEventArgs e)
    {
        if (sender is not TextBox box) return;
        var mode = GetMode(box);
        foreach (char c in e.Text)
        {
            if (!Allowed(c, mode)) { e.Handled = true; return; }
        }
    }

    private static void OnPaste(object sender, DataObjectPastingEventArgs e)
    {
        if (sender is not TextBox box) return;
        if (!e.SourceDataObject.GetDataPresent(DataFormats.UnicodeText)) return;

        var raw = e.SourceDataObject.GetData(DataFormats.UnicodeText) as string ?? "";
        var mode = GetMode(box);
        var kept = FirstRun(raw, mode);

        // Nothing usable in it, or it was already clean: let WPF handle the clean case so
        // undo history and caret placement stay standard. Only a paste that actually has
        // to change is intercepted.
        if (kept.Length == 0) { e.CancelCommand(); return; }
        if (kept == raw) return;

        e.CancelCommand();
        int at = box.SelectionStart;
        box.Text = box.Text.Remove(at, box.SelectionLength).Insert(at, kept);
        box.SelectionStart = at + kept.Length;
        box.SelectionLength = 0;
    }

    /// <summary>
    /// The first usable run in pasted text: skip leading rubbish, then take characters
    /// until the next disallowed one.
    ///
    /// Keeping every allowed character instead would turn "1920 x 480" into 1920480,
    /// which is a worse answer than either number. One run gives 1920, and "px 480"
    /// gives 480.
    /// </summary>
    private static string FirstRun(string text, Mode mode)
    {
        int start = 0;
        while (start < text.Length && !Allowed(text[start], mode)) start++;
        int end = start;
        while (end < text.Length && Allowed(text[end], mode)) end++;
        return text[start..end];
    }

    private static bool Allowed(char c, Mode mode) => mode switch
    {
        Mode.Digits => char.IsAsciiDigit(c),
        Mode.SignedDigits => char.IsAsciiDigit(c) || c == '-',
        Mode.Rgb => char.IsAsciiDigit(c) || c == ',' || c == ' ',
        Mode.Hex => char.IsAsciiHexDigit(c) || c == '#',
        _ => true,
    };
}
