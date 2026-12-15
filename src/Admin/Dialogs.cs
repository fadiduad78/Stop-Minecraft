using System;
using System.Drawing;
using System.Globalization;
using System.Security.Principal;
using System.Windows.Forms;

namespace MinecraftGuardian
{
    internal sealed class InputDialog : Form
    {
        private readonly TextBox value;
        private readonly TextBox confirm;
        private readonly bool number;
        public string Answer => value.Text;

        public InputDialog(string title, string prompt, bool password, bool confirmation, bool number = false)
        {
            this.number = number;
            Text = title;
            Theme.Apply(this);
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            ShowInTaskbar = false;
            MaximizeBox = false;
            MinimizeBox = false;
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;
            var layout = new FlowLayoutPanel
            {
                AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Dock = DockStyle.Fill,
                FlowDirection = FlowDirection.TopDown, WrapContents = false, Padding = new Padding(22)
            };
            layout.Controls.Add(Theme.Label(prompt));
            value = Theme.TextBox();
            value.Width = 335;
            value.MaxLength = password ? 256 : 4;
            value.UseSystemPasswordChar = password;
            layout.Controls.Add(value);
            if (confirmation)
            {
                layout.Controls.Add(Theme.Label("Confirm password"));
                confirm = Theme.TextBox();
                confirm.Width = value.Width;
                confirm.MaxLength = 256;
                confirm.UseSystemPasswordChar = true;
                layout.Controls.Add(confirm);
            }
            var buttons = Theme.Row();
            var accept = Theme.Button("Continue", true);
            accept.Click += (s, e) => Confirm();
            var cancel = Theme.Button("Cancel");
            cancel.DialogResult = DialogResult.Cancel;
            buttons.Controls.Add(accept);
            buttons.Controls.Add(cancel);
            layout.Controls.Add(buttons);
            AcceptButton = accept;
            CancelButton = cancel;
            Controls.Add(layout);
        }

        private void Confirm()
        {
            string error = null;
            if (confirm != null && (value.Text.Length < 12 || confirm.Text != value.Text))
                error = "Use at least 12 characters and enter the same password twice.";
            if (number && (!int.TryParse(value.Text, out int minutes) || minutes < 1 || minutes > 1440))
                error = "Enter an amount from 1 to 1440 minutes.";
            if (error != null)
            {
                MessageBox.Show(this, error, Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            DialogResult = DialogResult.OK;
        }
    }

    internal sealed class SettingsDialog : Form
    {
        private readonly TextBox account, endpoint, reset, start, end, offset;
        private readonly NumericUpDown weekday, weekend, grace;
        private readonly CheckBox schedule, warnings, enabled;
        public Settings Result { get; private set; }

        public SettingsDialog(Settings current)
        {
            Text = "Guardian settings";
            Theme.Apply(this);
            StartPosition = FormStartPosition.CenterParent;
            MinimumSize = new Size(550, 555);
            ClientSize = new Size(570, 560);
            ShowInTaskbar = false;
            var grid = new TableLayoutPanel
            {
                AutoScroll = true, Dock = DockStyle.Fill, ColumnCount = 2, Padding = new Padding(20)
            };
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 47));
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 53));
            Controls.Add(grid);
            account = Theme.TextBox(AccountName(current.AccountSid));
            account.MaxLength = 184;
            endpoint = Theme.TextBox(current.TimeEndpoint);
            endpoint.MaxLength = 500;
            reset = Theme.TextBox(FormatMinute(current.ResetMinute));
            start = Theme.TextBox(FormatMinute(current.PlayStart));
            end = Theme.TextBox(FormatMinute(current.PlayEnd));
            offset = Theme.TextBox(current.OffsetMinutes.ToString(CultureInfo.InvariantCulture));
            weekday = Number(current.WeekdaySeconds / 60, 0, 1440);
            weekend = Number(current.WeekendSeconds / 60, 0, 1440);
            grace = Number(current.GraceSeconds, 5, 120);
            schedule = Check(current.Schedule);
            enabled = Check(current.Enabled);
            warnings = Check(current.Warnings);

            Add(grid, "Monitored Windows account", account);
            Add(grid, "Weekday allowance (minutes)", weekday);
            Add(grid, "Weekend allowance (minutes)", weekend);
            Add(grid, "HTTPS time endpoint", endpoint);
            Add(grid, "Fixed UTC offset (minutes)", offset);
            Add(grid, "Daily reset (HH:mm)", reset);
            Add(grid, "Use permitted hours", schedule);
            Add(grid, "Playing hours start (HH:mm)", start);
            Add(grid, "Playing hours end (HH:mm)", end);
            Add(grid, "Closing grace period (seconds)", grace);
            Add(grid, "Show countdown warnings", warnings);
            Add(grid, "Enable enforcement", enabled);
            schedule.CheckedChanged += (s, e) => { start.Enabled = end.Enabled = schedule.Checked; };
            start.Enabled = end.Enabled = schedule.Checked;

            var buttons = Theme.Row();
            var save = Theme.Button("Save settings", true);
            save.Click += (s, e) => Save();
            var cancel = Theme.Button("Cancel");
            cancel.DialogResult = DialogResult.Cancel;
            buttons.Controls.Add(save);
            buttons.Controls.Add(cancel);
            grid.Controls.Add(buttons);
            grid.SetColumnSpan(buttons, 2);
            AcceptButton = save;
            CancelButton = cancel;
        }

        private static string AccountName(string sid)
        {
            if (string.IsNullOrEmpty(sid)) return "";
            try { return new SecurityIdentifier(sid).Translate(typeof(NTAccount)).Value; }
            catch (IdentityNotMappedException) { return sid; }
        }

        private void Save()
        {
            try
            {
                string identity = account.Text.Trim();
                var sid = identity.StartsWith("S-", StringComparison.OrdinalIgnoreCase)
                    ? new SecurityIdentifier(identity)
                    : (SecurityIdentifier)new NTAccount(identity).Translate(typeof(SecurityIdentifier));
                if (!int.TryParse(offset.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int minutes))
                    throw new ArgumentException("Enter a fixed UTC offset in minutes, for example 300 for Pakistan.");
                var proposed = new Settings
                {
                    AccountSid = sid.Value, WeekdaySeconds = (int)weekday.Value * 60,
                    WeekendSeconds = (int)weekend.Value * 60, GraceSeconds = (int)grace.Value,
                    OffsetMinutes = minutes, TimeEndpoint = endpoint.Text.Trim(), ResetMinute = ReadMinute(reset.Text),
                    PlayStart = schedule.Checked ? ReadMinute(start.Text) : 0,
                    PlayEnd = schedule.Checked ? ReadMinute(end.Text) : 0,
                    Schedule = schedule.Checked, Warnings = warnings.Checked, Enabled = enabled.Checked
                };
                if (!proposed.Valid()) throw new ArgumentException("Review the HTTPS URL, offset and playing hours.");
                Result = proposed;
                DialogResult = DialogResult.OK;
            }
            catch (Exception ex) when (ex is ArgumentException || ex is IdentityNotMappedException)
            {
                MessageBox.Show(this, ex is IdentityNotMappedException ? "Windows could not find that account." :
                    ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        private static string FormatMinute(int minute) => (minute / 60).ToString("00") + ":" + (minute % 60).ToString("00");
        private static int ReadMinute(string text)
        {
            if (TimeSpan.TryParseExact(text.Trim(), @"hh\:mm", CultureInfo.InvariantCulture, out var time) &&
                time.TotalMinutes < 1440) return (int)time.TotalMinutes;
            throw new ArgumentException("Enter times in 24-hour HH:mm format.");
        }

        private static NumericUpDown Number(int value, int min, int max) => new NumericUpDown
        {
            Minimum = min, Maximum = max, Value = value, BackColor = Theme.Panel, ForeColor = Theme.Text
        };

        private static CheckBox Check(bool value) => new CheckBox { Checked = value, AutoSize = true };

        private static void Add(TableLayoutPanel grid, string label, Control control)
        {
            int row = grid.RowCount++;
            grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            grid.Controls.Add(Theme.Label(label), 0, row);
            if (!(control is CheckBox)) control.Dock = DockStyle.Fill;
            grid.Controls.Add(control, 1, row);
        }
    }
}
