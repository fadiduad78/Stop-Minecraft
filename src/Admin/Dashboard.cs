using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Security.Principal;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace MinecraftGuardian
{
    internal sealed class Dashboard : Form
    {
        private readonly bool setup;
        private readonly bool elevated;
        private readonly Label connection = Theme.Label("Connecting to the Windows service");
        private readonly Label countdown = Theme.Label("—:—:—", Theme.Count);
        private readonly Label decision = Theme.Label("Sign in to view playtime");
        private readonly Label metrics = Theme.Label("");
        private readonly Label source = Theme.Label("");
        private readonly ProgressBar progress = new ProgressBar { Maximum = 10000, Dock = DockStyle.Top, Height = 12 };
        private readonly Button signIn = Theme.Button("Sign in", true);
        private readonly Button recoverPassword = Theme.Button("Windows administrator recovery");
        private readonly Button recoverLedger = Theme.Button("Recover playtime");
        private readonly TableLayoutPanel commands;
        private readonly System.Windows.Forms.Timer refresh = new System.Windows.Forms.Timer { Interval = 2000 };
        private readonly SemaphoreSlim calls = new SemaphoreSlim(1, 1);
        private string token;
        private Status current;
        private bool initialized;
        private bool attemptedSetup;
        private bool closing;

        [STAThread]
        private static void Main(string[] args)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new Dashboard(Array.Exists(args, arg => arg == "--setup")));
        }

        public Dashboard(bool setup)
        {
            this.setup = setup;
            using (var identity = WindowsIdentity.GetCurrent())
                elevated = new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
            Text = "Minecraft Time Guardian";
            Theme.Apply(this);
            ClientSize = new Size(860, 735);
            MinimumSize = new Size(740, 630);
            var host = new Panel { Dock = DockStyle.Fill, AutoScroll = true };
            var layout = new TableLayoutPanel
            {
                Dock = DockStyle.Top, AutoSize = true, ColumnCount = 1, Padding = new Padding(25)
            };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            Controls.Add(host);
            host.Controls.Add(layout);
            layout.Controls.Add(Theme.Label("Minecraft Time Guardian", Theme.Head));
            connection.ForeColor = Theme.Muted;
            layout.Controls.Add(connection);
            var session = Theme.Row();
            session.Controls.Add(signIn);
            session.Controls.Add(recoverPassword);
            layout.Controls.Add(session);

            var card = new Panel
            {
                Dock = DockStyle.Top, BackColor = Theme.Panel, AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(18),
                Margin = new Padding(0, 8, 0, 14)
            };
            var reading = new TableLayoutPanel { Dock = DockStyle.Top, ColumnCount = 1, AutoSize = true };
            reading.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            countdown.ForeColor = Theme.Accent;
            reading.Controls.Add(Theme.Label("Remaining gameplay"));
            reading.Controls.Add(countdown);
            reading.Controls.Add(progress);
            reading.Controls.Add(decision);
            reading.Controls.Add(metrics);
            reading.Controls.Add(source);
            card.Controls.Add(reading);
            layout.Controls.Add(card);

            commands = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 1, Enabled = false };
            commands.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            layout.Controls.Add(commands);
            TimeRow("Add time", 1);
            TimeRow("Remove time", -1);

            var actions = Theme.Row();
            Add(actions, "Block now", () => Change("block"));
            Add(actions, "Unlock", () => Change("unlock"));
            Add(actions, "Reset today's allowance", () => ConfirmChange("reset", "Restore today's full allowance?"));
            recoverLedger.Click += async (sender, args) =>
                await ConfirmChange("recover", "Replace the damaged allowance with a new allowance?");
            recoverLedger.Visible = false;
            actions.Controls.Add(recoverLedger);
            commands.Controls.Add(actions);

            actions = Theme.Row();
            Add(actions, "Temporary unlimited", () => TimedOverride("unlimited"));
            Add(actions, "Temporary block", () => TimedOverride("restrict"));
            Add(actions, "Restore restrictions", () => Change("normal"));
            commands.Controls.Add(actions);

            actions = Theme.Row();
            Add(actions, "Settings", EditSettings);
            Add(actions, "Change password", () => SetPassword(false));
            Add(actions, "Activity history", History);
            Add(actions, "Export CSV", Export);
            commands.Controls.Add(actions);
            signIn.Click += async (sender, args) => await SignIn();
            recoverPassword.Click += async (sender, args) => await Recovery();
            refresh.Tick += async (sender, args) =>
            {
                if (calls.CurrentCount > 0) await UpdateDashboard();
            };
            Shown += async (sender, args) => { refresh.Start(); await UpdateDashboard(); };
            FormClosed += (sender, args) => { closing = true; refresh.Stop(); };
        }

        private void TimeRow(string title, int direction)
        {
            commands.Controls.Add(Theme.Label(title));
            var row = Theme.Row();
            foreach (int amount in new[] { 5, 10, 15, 30, 60 })
            {
                int minutes = amount * direction;
                Add(row, (direction > 0 ? "+" : "−") + amount + " min", () => Change("adjust", minutes));
            }
            Add(row, "Custom…", async () =>
            {
                int? minutes = Minutes(title);
                if (minutes.HasValue) await Change("adjust", minutes.Value * direction);
            });
            commands.Controls.Add(row);
        }

        private static void Add(FlowLayoutPanel row, string title, Func<Task> action)
        {
            var button = Theme.Button(title);
            button.Click += async (sender, args) => await action();
            row.Controls.Add(button);
        }

        private async Task<Reply> Call(Request request, bool interactive)
        {
            await calls.WaitAsync();
            try
            {
                if (closing) return null;
                request.Token = token;
                var reply = await Task.Run(() => WindowsPipe.Call(request));
                if (closing) return null;
                connection.Text = "Windows service connected";
                if (reply.Error == "Administrator sign-in is required.")
                {
                    token = null;
                    Render(null);
                }
                if (reply.Error != null)
                {
                    if (interactive) MessageBox.Show(this, reply.Error, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return null;
                }
                return reply;
            }
            catch (Exception ex) when (ex is IOException || ex is TimeoutException ||
                ex is UnauthorizedAccessException || ex is InvalidOperationException || ex is Win32Exception)
            {
                if (!closing)
                {
                    connection.Text = "Windows service unavailable";
                    Render(null);
                    if (interactive) MessageBox.Show(this, ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
                return null;
            }
            finally { calls.Release(); }
        }

        private async Task UpdateDashboard()
        {
            var reply = await Call(new Request { Action = token == null ? "discover" : "status" }, false);
            if (reply?.Status == null) return;
            initialized = reply.Status.Initialized;
            Render(token == null ? null : reply.Status);
            if (setup && elevated && !initialized && !attemptedSetup)
            {
                attemptedSetup = true;
                await SetPassword(true);
            }
        }

        private void Render(Status state)
        {
            current = state;
            bool signedIn = state != null;
            signIn.Text = signedIn ? "Sign out" : initialized ? "Sign in" : "Set up password";
            commands.Enabled = signedIn;
            recoverLedger.Visible = signedIn && state.Recovery;
            if (!signedIn)
            {
                countdown.Text = "—:—:—";
                decision.Text = initialized ? "Sign in to view playtime" : "Create the administrator password";
                metrics.Text = source.Text = "";
                progress.Value = 0;
                return;
            }
            countdown.Text = TimeText(state.RemainingMs, true);
            countdown.ForeColor = state.Blocked ? Theme.Alert : Theme.Accent;
            decision.Text = state.Blocked ? "Blocked · " + state.Reason :
                !state.Enabled ? "Enforcement disabled by administrator" :
                state.Reason == null ? "Minecraft allowed" : state.Reason;
            metrics.Text = "Consumed  " + TimeText(state.UsedMs) + "     Allowance  " + TimeText(state.AllowanceMs) +
                "     Session  " + TimeText(state.SessionMs) + Environment.NewLine +
                (state.Running ? "Running · " + state.Client : "Minecraft is closed");
            source.Text = state.TrustedTime + Environment.NewLine + "Next reset  " +
                (state.NextReset ?? "Waiting for verification");
            progress.Value = state.AllowanceMs == 0 ? 0 :
                (int)Math.Min(10000, state.RemainingMs * 10000L / state.AllowanceMs);
        }

        private static string TimeText(long ms, bool ceil = false)
        {
            long seconds = (ms + (ceil ? 999 : 0)) / 1000;
            return (seconds / 3600).ToString("00") + ":" + (seconds / 60 % 60).ToString("00") +
                ":" + (seconds % 60).ToString("00");
        }

        private async Task SignIn()
        {
            if (token != null)
            {
                await Call(new Request { Action = "logout" }, false);
                token = null;
                Render(null);
                return;
            }
            if (!initialized)
            {
                await Recovery();
                return;
            }
            using (var input = new InputDialog("Administrator sign-in", "Enter the Guardian password.", true, false))
            {
                if (input.ShowDialog(this) != DialogResult.OK) return;
                var reply = await Call(new Request { Action = "login", Password = input.Answer }, true);
                if (reply?.Token == null) return;
                token = reply.Token;
                await UpdateDashboard();
            }
        }

        private async Task Recovery()
        {
            if (elevated)
            {
                await SetPassword(true);
                return;
            }
            if (MessageBox.Show(this, "Windows administrator authorization is required to set or recover the password.",
                Text, MessageBoxButtons.OKCancel, MessageBoxIcon.Warning) != DialogResult.OK) return;
            try
            {
                Process.Start(new ProcessStartInfo(Application.ExecutablePath, "--setup")
                {
                    UseShellExecute = true, Verb = "runas"
                });
            }
            catch (Win32Exception ex)
            {
                if (ex.NativeErrorCode != 1223)
                    MessageBox.Show(this, ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        private async Task SetPassword(bool provision)
        {
            using (var input = new InputDialog(provision ? "Set administrator password" : "Change password",
                "Enter a new password of at least 12 characters.", true, true))
            {
                if (input.ShowDialog(this) != DialogResult.OK) return;
                var reply = await Call(new Request
                {
                    Action = provision ? "provision" : "password", NewPassword = input.Answer
                }, true);
                if (reply?.Token == null) return;
                token = reply.Token;
                await UpdateDashboard();
            }
        }

        private async Task Change(string action, int minutes = 0)
        {
            if (token == null) return;
            var reply = await Call(new Request { Action = action, Value = minutes }, true);
            if (reply?.Status != null) Render(reply.Status);
        }

        private async Task ConfirmChange(string action, string prompt)
        {
            if (MessageBox.Show(this, prompt, Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning) == DialogResult.Yes)
                await Change(action);
        }

        private int? Minutes(string title)
        {
            using (var input = new InputDialog(title, "Enter minutes (1 to 1440).", false, false, true))
                return input.ShowDialog(this) == DialogResult.OK
                    ? int.Parse(input.Answer, CultureInfo.InvariantCulture) : (int?)null;
        }

        private async Task TimedOverride(string action)
        {
            var amount = Minutes(action == "unlimited" ? "Temporary unlimited gameplay" : "Temporary block");
            if (amount.HasValue) await Change(action, amount.Value);
        }

        private async Task EditSettings()
        {
            if (current?.Settings == null) return;
            using (var dialog = new SettingsDialog(current.Settings))
            {
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                var reply = await Call(new Request { Action = "settings", Settings = dialog.Result }, true);
                if (reply?.Status != null) Render(reply.Status);
            }
        }

        private async Task History()
        {
            var reply = await Call(new Request { Action = "history" }, true);
            if (reply == null) return;
            using (var window = new Form { Text = "Activity history", Size = new Size(760, 550) })
            {
                Theme.Apply(window);
                window.StartPosition = FormStartPosition.CenterParent;
                var entries = Theme.TextBox(reply.History);
                entries.Multiline = true;
                entries.ReadOnly = true;
                entries.ScrollBars = ScrollBars.Both;
                entries.WordWrap = false;
                entries.Dock = DockStyle.Fill;
                window.Controls.Add(entries);
                window.ShowDialog(this);
            }
        }

        private async Task Export()
        {
            var reply = await Call(new Request { Action = "csv" }, true);
            if (reply?.Csv == null) return;
            using (var file = new SaveFileDialog { Filter = "CSV document|*.csv", FileName = "Minecraft gameplay.csv" })
            {
                if (file.ShowDialog(this) != DialogResult.OK) return;
                try
                {
                    File.WriteAllText(file.FileName, reply.Csv);
                    connection.Text = "Gameplay CSV saved";
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    MessageBox.Show(this, ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            }
        }
    }
}
