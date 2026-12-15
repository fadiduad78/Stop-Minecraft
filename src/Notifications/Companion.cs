using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Timer = System.Windows.Forms.Timer;

namespace MinecraftGuardian
{
    internal sealed class Companion : ApplicationContext
    {
        private readonly Timer poll = new Timer { Interval = 1000 };
        private readonly Timer dismiss = new Timer { Interval = 10000 };
        private readonly HashSet<Tuple<int, long>> attempted = new HashSet<Tuple<int, long>>();
        private Notice notice;
        private long lastWarning;
        private bool busy;
        private readonly int session = CurrentSession();

        [STAThread]
        private static void Main()
        {
            using (var single = new Mutex(true, @"Local\MinecraftGuardian.Notifications", out bool first))
            {
                if (!first) return;
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                using (var app = new Companion()) Application.Run(app);
            }
        }

        public Companion()
        {
            dismiss.Tick += (sender, args) => HideNotice();
            poll.Tick += async (sender, args) => await Poll();
            poll.Start();
        }

        private async Task Poll()
        {
            if (busy) return;
            busy = true;
            try
            {
                var reply = await Task.Run(() => WindowsPipe.Call(new Request { Action = "notifications" }));
                var status = reply?.Status;
                if (status == null) return;
                if (status.Warning != null && status.WarningId != lastWarning)
                {
                    lastWarning = status.WarningId;
                    HideNotice();
                    notice = new Notice(status.Warning);
                    notice.Show();
                    dismiss.Start();
                }
                var stillClosing = new HashSet<Tuple<int, long>>();
                foreach (var game in status.Closing ?? new List<GameTarget>())
                {
                    var identity = Tuple.Create(game.Pid, game.Creation);
                    stillClosing.Add(identity);
                    if (attempted.Add(identity)) Close(game);
                }
                attempted.IntersectWith(stillClosing);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException ||
                ex is TimeoutException || ex is InvalidOperationException || ex is System.ComponentModel.Win32Exception)
            {
                attempted.Clear();
            }
            finally { busy = false; }
        }

        private static int CurrentSession()
        {
            using (var process = Process.GetCurrentProcess()) return process.SessionId;
        }

        private void Close(GameTarget game)
        {
            try
            {
                using (var process = Process.GetProcessById(game.Pid))
                {
                    if (process.StartTime.ToFileTimeUtc() == game.Creation &&
                        process.SessionId == session)
                        process.CloseMainWindow();
                }
            }
            catch (Exception ex) when (ex is ArgumentException || ex is InvalidOperationException ||
                ex is System.ComponentModel.Win32Exception) { }
        }

        private void HideNotice()
        {
            dismiss.Stop();
            notice?.Dispose();
            notice = null;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                HideNotice();
                dismiss.Dispose();
                poll.Dispose();
            }
            base.Dispose(disposing);
        }

        private sealed class Notice : Form
        {
            protected override bool ShowWithoutActivation => true;
            protected override CreateParams CreateParams
            {
                get
                {
                    var parameters = base.CreateParams;
                    parameters.ExStyle |= 0x08000000 | 0x00000080;
                    return parameters;
                }
            }

            public Notice(string message)
            {
                BackColor = Color.FromArgb(30, 39, 43);
                ForeColor = Color.WhiteSmoke;
                ClientSize = new Size(370, 110);
                FormBorderStyle = FormBorderStyle.None;
                ShowInTaskbar = false;
                TopMost = true;
                StartPosition = FormStartPosition.Manual;
                Rectangle area = Screen.FromPoint(Cursor.Position).WorkingArea;
                Location = new Point(area.Right - Width - 18, area.Bottom - Height - 18);
                Controls.Add(new Label
                {
                    Text = "Minecraft Time Guardian", ForeColor = Color.FromArgb(139, 222, 183),
                    Bounds = new Rectangle(15, 12, 340, 22), Font = new Font("Segoe UI Semibold", 11)
                });
                Controls.Add(new Label
                {
                    Text = message, Bounds = new Rectangle(15, 40, 340, 60), Font = new Font("Segoe UI", 10)
                });
            }
        }
    }
}
