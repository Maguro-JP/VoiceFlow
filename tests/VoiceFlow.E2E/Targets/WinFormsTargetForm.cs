using Drawing = System.Drawing;
using Forms = System.Windows.Forms;

namespace VoiceFlow.E2E.Targets;

/// <summary>
/// A Windows Forms window with a text box and a password box. Windows Forms builds its text box on the
/// system EDIT class under a name of its own, which is how many business applications look to other programs.
/// </summary>
internal sealed class WinFormsTargetForm : IDisposable
{
    private readonly Forms.Form _form;

    public WinFormsTargetForm(int left, int top)
    {
        var textBox = new Forms.TextBox { Name = "EditableBox", Left = 12, Top = 14, Width = 396 };
        var passwordBox = new Forms.TextBox
        {
            Name = "PasswordBox", Left = 12, Top = 50, Width = 396, UseSystemPasswordChar = true
        };

        _form = new Forms.Form
        {
            Text = TargetHost.TitlePrefix + "Windows Forms",
            StartPosition = Forms.FormStartPosition.Manual,
            Location = new Drawing.Point(left, top),
            ClientSize = new Drawing.Size(420, 90),
            AutoScaleMode = Forms.AutoScaleMode.None
        };
        _form.Controls.Add(textBox);
        _form.Controls.Add(passwordBox);
        _form.Show();

        Handle = _form.Handle;
        TextBox = Describe("Windows Forms TextBox", textBox);
        PasswordBox = Describe("Windows Forms password TextBox", passwordBox);
    }

    public IntPtr Handle { get; }

    public TargetControl TextBox { get; }

    public TargetControl PasswordBox { get; }

    public void Dispose() => _form.Dispose();

    private TargetControl Describe(string name, Forms.TextBox box) => new()
    {
        Name = name,
        TopLevel = _form.Handle,
        FocusWindow = box.Handle,
        SetText = text => box.Text = text,
        ReadText = () => box.Text,
        Focus = () =>
        {
            _form.Activate();
            box.Select();
            box.Focus();
        },
        HasFocus = () => box.Focused,
        PlaceCaret = index => box.Select(index, 0),
        Selection = () => (box.SelectionStart, box.SelectionLength)
    };
}
