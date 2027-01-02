using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;

namespace VoiceFlow.E2E.Targets;

/// <summary>
/// A WPF window with two text boxes, a password box and a read-only text box. WPF controls have no window
/// handle of their own, like the input fields of browsers and most modern applications.
/// </summary>
internal sealed class WpfTargetWindow
{
    private readonly Window _window;

    public WpfTargetWindow(double left, double top)
    {
        var editable = new TextBox { Name = "EditableBox" };
        var second = new TextBox { Name = "SecondBox" };
        var password = new PasswordBox { Name = "PasswordBox" };
        var readOnly = new TextBox { Name = "ReadOnlyBox", IsReadOnly = true };

        var panel = new StackPanel { Margin = new Thickness(12) };
        foreach (var (label, control) in new (string, Control)[]
                 {
                     ("Text box", editable),
                     ("Second text box", second),
                     ("Password box", password),
                     ("Read-only text box", readOnly)
                 })
        {
            panel.Children.Add(new TextBlock { Text = label, Margin = new Thickness(0, 6, 0, 2) });
            panel.Children.Add(control);
        }

        _window = new Window
        {
            Title = TargetHost.TitlePrefix + "WPF",
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = left,
            Top = top,
            Width = 440,
            SizeToContent = SizeToContent.Height,
            ShowActivated = false,
            Content = panel
        };
        _window.Show();
        Handle = new WindowInteropHelper(_window).Handle;

        Editable = Describe("WPF TextBox", editable);
        Second = Describe("second WPF TextBox", second);
        ReadOnly = Describe("read-only WPF TextBox", readOnly);
        Password = new TargetControl
        {
            Name = "WPF PasswordBox",
            TopLevel = Handle,
            FocusWindow = Handle,
            SetText = text => password.Password = text,
            ReadText = () => password.Password,
            Focus = () => Focus(password),
            HasFocus = () => password.IsKeyboardFocused
        };
    }

    public IntPtr Handle { get; }

    public TargetControl Editable { get; }

    public TargetControl Second { get; }

    public TargetControl Password { get; }

    public TargetControl ReadOnly { get; }

    public void Close() => _window.Close();

    private TargetControl Describe(string name, TextBox box) => new()
    {
        Name = name,
        TopLevel = Handle,
        // WPF controls share the window's handle, so that is where Windows sees the keyboard focus.
        FocusWindow = Handle,
        SetText = text => box.Text = text,
        ReadText = () => box.Text,
        Focus = () => Focus(box),
        HasFocus = () => box.IsKeyboardFocused,
        PlaceCaret = index => box.Select(index, 0),
        Selection = () => (box.SelectionStart, box.SelectionLength)
    };

    private void Focus(UIElement element)
    {
        _window.Activate();
        element.Focus();
        Keyboard.Focus(element);
    }
}
