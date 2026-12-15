using System.Drawing;
using System.Windows.Forms;

namespace MinecraftGuardian
{
    internal static class Theme
    {
        public static readonly Color Background = Color.FromArgb(20, 25, 29);
        public static readonly Color Panel = Color.FromArgb(31, 39, 45);
        public static readonly Color Text = Color.FromArgb(234, 239, 239);
        public static readonly Color Muted = Color.FromArgb(174, 189, 190);
        public static readonly Color Accent = Color.FromArgb(131, 218, 176);
        public static readonly Color Alert = Color.FromArgb(247, 169, 157);
        public static readonly Font Body = new Font("Segoe UI", 10);
        public static readonly Font Head = new Font("Segoe UI Semibold", 17);
        public static readonly Font Count = new Font("Consolas", 43, FontStyle.Bold);

        public static void Apply(Form form)
        {
            form.BackColor = Background;
            form.ForeColor = Text;
            form.Font = Body;
            form.AutoScaleMode = AutoScaleMode.Dpi;
            form.StartPosition = FormStartPosition.CenterScreen;
        }

        public static Label Label(string text, Font font = null) => new Label
        {
            Text = text, Font = font ?? Body, ForeColor = Text, AutoSize = true,
            Margin = new Padding(0, 4, 0, 4)
        };

        public static Button Button(string text, bool primary = false)
        {
            var button = new Button
            {
                Text = text, AutoSize = true, Padding = new Padding(10, 4, 10, 4),
                Margin = new Padding(0, 0, 8, 7), FlatStyle = FlatStyle.Flat,
                BackColor = primary ? Accent : Panel, ForeColor = primary ? Background : Text,
                UseVisualStyleBackColor = false
            };
            button.FlatAppearance.BorderColor = primary ? Accent : Color.FromArgb(75, 90, 96);
            return button;
        }

        public static TextBox TextBox(string text = "") => new TextBox
        {
            Text = text, BackColor = Panel, ForeColor = Text, BorderStyle = BorderStyle.FixedSingle,
            Margin = new Padding(0, 5, 0, 7)
        };

        public static FlowLayoutPanel Row() => new FlowLayoutPanel
        {
            AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Dock = DockStyle.Fill,
            Margin = new Padding(0, 2, 0, 0), WrapContents = true
        };
    }
}
