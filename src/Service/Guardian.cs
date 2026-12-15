using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Principal;
using System.ServiceProcess;
using System.Threading;
using System.Threading.Tasks;

namespace MinecraftGuardian
{
    internal sealed class Guardian : ServiceBase
    {
        public const string Name = "MinecraftGuardianService";
        private static readonly int[] Warnings = { 10, 30, 60, 300, 600, 900 };
        private const string SettingsFile = "settings.json";
        private const string LedgerFile = "playtime.json";
        private readonly object gate = new object();
        private readonly Dictionary<uint, long> companionSeen = new Dictionary<uint, long>();
        private readonly Dictionary<uint, long> companionStarted = new Dictionary<uint, long>();
        private readonly ManualResetEvent stop = new ManualResetEvent(false);
        private Thread worker;
        private volatile bool resume;
        private GameMonitor monitor;
        private PipeServer pipes;
        private Policy policy;
        private volatile string monitoredSid;
        private Store store;
        private MachineClock clock;
        private Activity activity;
        private Authorization auth;
        private bool settingsNeedRecovery;
        private string warning;
        private long warningId;
        private long warningAt;
        private long lastRemaining = long.MaxValue;
        private string lastBlock;
        private string lastClient;
        private long sessionEndMs;
        private long nextTimeCheck;
        private long nextHistory;
        private long nextClockCheck;
        private long anomalyTime;
        private long sleepCounterBaseline;
        private DateTimeOffset? diagnosticClock;
        private TimeSpan? diagnosticOffset;
        private string sourceStatus = "Waiting for HTTPS verification";
        private Task<DateTimeOffset> timeRequest;
        private string requestedEndpoint;
        private long requestedAt;

        public Guardian()
        {
            ServiceName = Name;
            CanShutdown = true;
            CanHandlePowerEvent = true;
            AutoLog = true;
        }

        [STAThread]
        public static int Main(string[] args)
        {
            if (args.Length == 1 && (args[0] == "--install" || args[0] == "--uninstall"))
                return Installation.Run(args[0] == "--install");
            Run(new Guardian());
            return 0;
        }

        protected override void OnStart(string[] args)
        {
            worker = new Thread(Work) { IsBackground = true, Name = "Minecraft allowance" };
            worker.Start();
        }

        protected override void OnStop() => StopWorker();
        protected override void OnShutdown() => StopWorker();

        protected override bool OnPowerEvent(PowerBroadcastStatus status)
        {
            if (status == PowerBroadcastStatus.ResumeAutomatic || status == PowerBroadcastStatus.ResumeSuspend ||
                status == PowerBroadcastStatus.ResumeCritical) resume = true;
            return true;
        }

        private void StopWorker()
        {
            stop.Set();
            worker?.Join(10000);
        }

        private void Work()
        {
            string marker = Path.Combine(Store.Root, "running.flag");
            try
            {
                store = new Store();
                clock = new MachineClock();
                activity = new Activity(store);
                auth = new Authorization(store, clock, activity);
                if (File.Exists(marker)) activity.Log("Previous service instance did not shut down cleanly");
                File.WriteAllText(marker, clock.Boot);
                var loaded = store.Read<Settings>(SettingsFile, ValidSettings);
                settingsNeedRecovery = loaded == null;
                Settings settings = loaded ?? new Settings { AccountSid = ReadInstalledAccount() };
                monitoredSid = settings.AccountSid;
                var ledger = store.Read<Ledger>(LedgerFile, value => value.Valid());
                policy = new Policy(clock, settings, ledger, SaveLedger);
                if (loaded == null) policy.FailClosed();
                    lastRemaining = policy.RemainingMs;
                sleepCounterBaseline = (long)MachineClock.GetTickCount64() - clock.Milliseconds;
                monitor = new GameMonitor(() => monitoredSid, activity.Log, new Detection());
                pipes = new PipeServer(Handle, activity.Log);
                activity.Log("Service started");

                while (!stop.WaitOne(0))
                {
                    try
                    {
                        lock (gate)
                        {
                            long sleepCounter = (long)MachineClock.GetTickCount64() - clock.Milliseconds;
                            if (resume || sleepCounter - sleepCounterBaseline > 2000)
                            {
                                sleepCounterBaseline = sleepCounter;
                                resume = false;
                                policy.InvalidateSample();
                                diagnosticClock = null;
                                nextTimeCheck = 0;
                                if (timeRequest != null) requestedEndpoint = null;
                                sourceStatus = "Checking after resume";
                            }
                            monitor.Inspect(Tick);
                            UpdateTime();
                            ObserveWindowsClock();
                            SaveHistory();
                        }
                    }
                    catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException ||
                        ex is System.Security.Cryptography.CryptographicException)
                    {
                        activity.Log("Protected storage operation failed: " + ex.GetType().Name);
                    }
                    stop.WaitOne(500);
                }

                lock (gate)
                {
                    if (policy.Running)
                        activity.Log("Minecraft session ended at service shutdown, awake seconds " + policy.SessionMs / 1000);
                    policy.Flush();
                    RecordDay();
                }
                File.Delete(marker);
                activity.Log("Service stopped normally");
                pipes.Dispose();
                monitor.Dispose();
            }
            catch (Exception ex)
            {
                activity?.Log("Unexpected service failure: " + ex.GetType().Name);
                try { EventLog.WriteEntry("Minecraft Time Guardian service failure: " + ex.GetType().Name,
                    System.Diagnostics.EventLogEntryType.Error); }
                catch (Exception) { }
                Environment.Exit(1);
            }
        }

        private void Tick(List<Game> games)
        {
            bool runningBefore = policy.Running;
            if (!runningBefore && games.Count > 0)
            {
                lastRemaining = long.MaxValue;
                activity.Log("Minecraft session started: " + games[0].Client);
            }
            if (policy.Running) sessionEndMs = policy.SessionMs;
            bool ended = policy.Running && games.Count == 0;
            policy.Tick(games.Count);
            lastClient = games.Count > 0 ? string.Join(", ", games.Select(g => g.Client).Distinct()) : null;
            if (ended)
            {
                activity.Log("Minecraft session ended, awake seconds " + sessionEndMs / 1000 +
                    ", period total seconds " + policy.PlayedMs / 1000);
                policy.Persist();
                RecordDay();
            }
            long now = clock.Milliseconds;
            string block = policy.BlockReason;
            bool saveGrace = block != null && lastBlock == null && runningBefore;
            bool newBlock = block != null && lastBlock != block;
            if (newBlock) activity.Log("Minecraft blocked: " + block);
            lastBlock = block;
            if (block == null)
            {
                foreach (var game in games)
                {
                    game.CloseAt = null;
                    game.GracefullyClosed = false;
                }
                if (games.Count > 0 && policy.Settings.Warnings && policy.Settings.Enabled &&
                    policy.ActiveOverride == 0 && !policy.State.Unlocked)
                {
                    long remaining = policy.RemainingMs;
                    int crossing = Warnings.FirstOrDefault(t => lastRemaining > t * 1000L && remaining <= t * 1000L);
                    if (crossing != 0)
                    {
                        string duration = crossing >= 60 ? (crossing / 60) + (crossing == 60 ? " minute" : " minutes")
                            : crossing + " seconds";
                        Warn("Your Minecraft playtime ends in " + duration + ". Please save your progress.", games);
                    }
                }
                lastRemaining = policy.RemainingMs;
                return;
            }

            bool newClosing = games.Any(g => !g.CloseAt.HasValue);
            if (newClosing)
            {
                if (saveGrace || warningId == 0 || now - warningAt >= 30000)
                    Warn(block + (saveGrace ? ". Please save your progress. Minecraft will close shortly." :
                        ". Minecraft is closing."), games);
                else EnsureCompanion(games);
                activity.Log("Closing confirmed Minecraft gameplay");
            }
            foreach (var game in games)
            {
                if (!game.CloseAt.HasValue)
                    game.CloseAt = now + (saveGrace ? policy.Settings.GraceSeconds * 1000L : 2000L);
                long closeAt = game.CloseAt.Value;
                if (!game.GracefullyClosed && now >= closeAt - 5000)
                    game.GracefullyClosed = true;
                if (now >= closeAt && (game.LastKill == long.MinValue || now - game.LastKill >= 5000))
                {
                    game.LastKill = now;
                    try { game.Kill(); }
                    catch (System.ComponentModel.Win32Exception)
                    {
                        activity.Log("Windows refused termination of a confirmed Minecraft process");
                    }
                }
            }
        }

        private void Warn(string message, List<Game> games)
        {
            warning = message;
            warningAt = clock.Milliseconds;
            warningId = Math.Max(warningId + 1, warningAt);
            EnsureCompanion(games);
        }

        private void EnsureCompanion(List<Game> games)
        {
            long now = clock.Milliseconds;
            string sid = monitoredSid;
            foreach (uint session in games.Select(game => game.Session).Distinct())
            {
                if (session == 0 ||
                    (companionSeen.TryGetValue(session, out long seen) && now - seen < 4000) ||
                    (companionStarted.TryGetValue(session, out long attempted) && now - attempted < 30000)) continue;
                companionStarted[session] = now;
                Task.Run(() =>
                {
                    try { InteractiveCompanion.Start(session, sid); }
                    catch (Exception ex) when (ex is System.ComponentModel.Win32Exception ||
                        ex is UnauthorizedAccessException || ex is System.Security.SecurityException)
                    {
                        activity.Log("Interactive warning or graceful close unavailable: " + ex.GetType().Name);
                    }
                });
            }
        }

        private void SaveLedger(Ledger ledger) => store.Write(LedgerFile, ledger);

        private void SaveHistory()
        {
            long now = clock.Milliseconds;
            if (now < nextHistory) return;
            nextHistory = now + 60000;
            if (policy.Running)
            {
                policy.Persist();
                RecordDay();
            }
        }

        private void RecordDay()
        {
            if (!policy.Recovery) activity.DayTotal(policy.State.Period, policy.PlayedMs);
        }

        private void UpdateTime()
        {
            long now = clock.Milliseconds;
            string endpoint = policy.Settings.TimeEndpoint;
            if (timeRequest != null)
            {
                if (!timeRequest.IsCompleted) return;
                try
                {
                    var utc = timeRequest.GetAwaiter().GetResult();
                    if (requestedEndpoint == endpoint && now - requestedAt <= 20000)
                    {
                        int oldPeriod = policy.State.Period;
                        if (policy.Period(utc) > oldPeriod) RecordDay();
                        if (!policy.Verify(utc)) throw new InvalidOperationException("Implausible time sample");
                        sourceStatus = "Verified via HTTPS";
                        if (policy.State.Period != oldPeriod)
                            activity.Log("Verified allowance period established");
                        nextTimeCheck = now + 15 * 60000L;
                    }
                    else nextTimeCheck = 0;
                }
                catch (Exception ex)
                {
                    sourceStatus = "HTTPS verification unavailable";
                    nextTimeCheck = now + 5 * 60000L;
                    activity.Log("Trusted time verification failed: " + ex.GetType().Name);
                }
                finally { timeRequest = null; }
            }
            var reset = policy.NextReset;
            if (reset.HasValue && policy.TrustedNow.HasValue &&
                policy.Period(policy.TrustedNow.Value) > policy.State.Period && !policy.Recovery &&
                sourceStatus == "Verified via HTTPS" && now - requestedAt >= 30000)
                nextTimeCheck = Math.Min(nextTimeCheck, now);
            if (now < nextTimeCheck) return;
            requestedEndpoint = endpoint;
            requestedAt = now;
            timeRequest = Task.Run(() => TrustedTime.Read(endpoint));
        }

        private void ObserveWindowsClock()
        {
            long now = clock.Milliseconds;
            if (now < nextClockCheck) return;
            nextClockCheck = now + 30000;
            var utc = DateTimeOffset.UtcNow;
            TimeZoneInfo.ClearCachedData();
            var offset = TimeZoneInfo.Local.GetUtcOffset(utc);
            if (diagnosticClock.HasValue && Math.Abs((utc - diagnosticClock.Value).TotalMilliseconds -
                (now - anomalyTime)) > 120000)
                activity.Log("Windows wall clock changed unexpectedly; gameplay accounting is unaffected");
            if (diagnosticOffset.HasValue && diagnosticOffset != offset)
                activity.Log("Windows time zone offset changed; reset schedule retained its configured offset");
            diagnosticClock = utc;
            diagnosticOffset = offset;
            anomalyTime = now;
        }

        private Reply Handle(Caller caller, Request request)
        {
            EnsureRunning();
            switch (request.Action)
            {
                case "discover": return new Reply { Status = new Status { Initialized = auth.Initialized } };
                case "login": return new Reply { Token = auth.SignIn(caller.Sid, request.Password) };
                case "logout":
                    auth.Revoke(caller.Sid, request.Token);
                    return new Reply();
                case "provision":
                    if (!caller.ElevatedAdministrator)
                        throw new UnauthorizedAccessException("Start the dashboard as a Windows administrator.");
                    return Provision(caller, request);
                case "password":
                    return new Reply { Token = auth.SetPassword(caller.Sid, request.NewPassword, request.Token, false) };
                case "notifications":
                    lock (gate)
                        return caller.Sid == monitoredSid ? new Reply { Status = GetStatus(caller, false) } : new Reply();
            }

            auth.Require(caller.Sid, request.Token);
            lock (gate)
            {
                EnsureRunning();
                monitor.Inspect(Tick);
                switch (request.Action)
                {
                    case "status": return new Reply { Status = GetStatus(caller, true) };
                    case "history": return activity.Read(false, policy.State.Period, policy.PlayedMs);
                    case "csv": return activity.Read(true, policy.State.Period, policy.PlayedMs);
                    case "adjust":
                        if (request.Value < -1440 || request.Value > 1440 || request.Value == 0)
                            throw new ArgumentException("Choose 1 to 1440 minutes.");
                        policy.Adjust(request.Value * 60);
                        activity.Log("Administrator adjusted playtime by " + request.Value + " minutes");
                        break;
                    case "block":
                    case "unlock":
                        policy.SetBlock(request.Action == "block");
                        activity.Log("Administrator requested " + request.Action);
                        break;
                    case "reset":
                    case "recover":
                        if (settingsNeedRecovery)
                            throw new InvalidOperationException("Save valid settings before recovering playtime.");
                        policy.Reset(request.Action == "recover");
                        activity.Log(request.Action == "recover" ? "Administrator recovered playtime ledger" :
                            "Administrator reset today's allowance");
                        break;
                    case "unlimited":
                    case "restrict":
                        if (request.Value < 1 || request.Value > 1440) throw new ArgumentException("Choose 1 to 1440 minutes.");
                        policy.SetOverride(request.Action == "unlimited" ? 1 : -1, request.Value);
                        activity.Log("Administrator set temporary " + request.Action + " for " + request.Value + " minutes");
                        break;
                    case "normal":
                        policy.SetOverride(0, 0);
                        activity.Log("Administrator restored normal allowances");
                        break;
                    case "settings":
                        ApplySettings(request.Settings);
                        break;
                    default: throw new ArgumentException("Unknown administrative operation.");
                }
                monitor.Inspect(Tick);
                return new Reply { Status = GetStatus(caller, true) };
            }
        }

        private void EnsureRunning()
        {
            if (stop.WaitOne(0)) throw new InvalidOperationException("The Guardian service is shutting down.");
        }

        private Reply Provision(Caller caller, Request request)
        {
            // Password hashing stays off the policy clock and is serialized by Authorization.
            var token = auth.SetPassword(caller.Sid, request.NewPassword, null, true);
            lock (gate)
            {
                EnsureRunning();
                if (!store.Exists("initialized.flag") && !store.Exists(SettingsFile) && !store.Exists(LedgerFile))
                {
                    ApplySettings(new Settings { AccountSid = ReadInstalledAccount() });
                    var ledger = new Ledger();
                    SaveLedger(ledger);
                    policy = new Policy(clock, policy.Settings, ledger, SaveLedger);
                    File.WriteAllText(Path.Combine(Store.Root, "initialized.flag"), "1");
                    nextTimeCheck = 0;
                    sourceStatus = "Waiting for HTTPS verification";
                }
                return new Reply { Token = token, Status = GetStatus(caller, true) };
            }
        }

        private void ApplySettings(Settings settings)
        {
            if (!ValidSettings(settings)) throw new ArgumentException("Review the account, time endpoint, and schedule.");
            string newSid = new SecurityIdentifier(settings.AccountSid).Value;
            if (newSid != monitoredSid)
            {
                // Require a resolvable Windows account on account changes.
                WindowsAccount.RequireUser(newSid);
            }
            settings.AccountSid = newSid;
            var old = policy.Settings;
            bool timeChanged = old.TimeEndpoint != settings.TimeEndpoint || old.OffsetMinutes != settings.OffsetMinutes ||
                old.ResetMinute != settings.ResetMinute;
            store.Write(SettingsFile, settings);
            policy.Settings = settings;
            settingsNeedRecovery = false;
            if (monitoredSid != newSid)
            {
                monitoredSid = newSid;
                companionSeen.Clear();
                companionStarted.Clear();
                monitor.Reconfigure();
            }
            if (timeChanged)
            {
                policy.InvalidateSample();
                nextTimeCheck = 0;
                requestedEndpoint = null;
                sourceStatus = "Waiting for HTTPS verification";
            }
            activity.Log("Administrator saved settings");
        }

        private Status GetStatus(Caller caller, bool administrator)
        {
            var state = new Status
            {
                Initialized = auth.Initialized,
                Warning = clock.Milliseconds - warningAt <= 18000 ? warning : null,
                WarningId = warningId
            };
            if (!administrator)
            {
                companionSeen[caller.Session] = clock.Milliseconds;
                state.Closing = new List<GameTarget>();
                monitor.Inspect(games => state.Closing.AddRange(games
                    .Where(g => g.Session == caller.Session && g.GracefullyClosed).Select(g => g.Target)));
                return state;
            }
            state.Running = policy.Running;
            state.Recovery = policy.Recovery;
            state.Enabled = policy.Settings.Enabled;
            state.Reason = policy.BlockReason ?? (policy.ActiveOverride > 0 ? "Temporary unlimited gameplay" :
                policy.State.Unlocked ? "Unlocked for the current allowance period" : null);
            state.Blocked = policy.BlockReason != null;
            state.RemainingMs = policy.RemainingMs;
            state.UsedMs = policy.State.UsedMs;
            state.SessionMs = policy.SessionMs;
            state.AllowanceMs = policy.LimitMs;
            state.Client = lastClient;
            state.TrustedTime = policy.TrustedNow.HasValue && sourceStatus != "Verified via HTTPS" ?
                sourceStatus + " (recent sample available)" : policy.TrustedNow.HasValue ? sourceStatus :
                    sourceStatus == "Verified via HTTPS" ? "Verified sample expired" : sourceStatus;
            var verified = policy.TrustedNow;
            state.NextReset = verified.HasValue && policy.State.Period > 0 && policy.Period(verified.Value) > policy.State.Period
                ? "Confirming the new allowance period"
                : policy.NextReset?.ToString("yyyy-MM-dd HH:mm zzz", CultureInfo.InvariantCulture);
            state.Settings = policy.Settings;
            return state;
        }

        private string ReadInstalledAccount()
        {
            try { return new SecurityIdentifier(store.AccountSid).Value; }
            catch (Exception ex) when (ex is IOException || ex is ArgumentException)
            {
                return null;
            }
        }

        private static bool ValidSettings(Settings settings)
        {
            if (settings == null || !settings.Valid()) return false;
            try
            {
                var sid = new SecurityIdentifier(settings.AccountSid);
                return sid.IsAccountSid() && !sid.IsWellKnown(WellKnownSidType.LocalSystemSid);
            }
            catch (ArgumentException) { return false; }
        }
    }
}
