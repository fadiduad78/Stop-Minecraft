using System;
using System.Collections.Generic;
using MinecraftGuardian;

internal static class Program
{
    private static readonly DateTimeOffset Today = new DateTimeOffset(2026, 12, 14, 7, 0, 0, TimeSpan.Zero);
    private const long DefaultMs = 5400000;
    private static readonly IProcessClassifier Classifier = new Detection();

    private sealed class Clock : IMonotonicClock
    {
        public long Milliseconds { get; set; }
        public string Boot { get; set; } = "boot-a";
        public DateTimeOffset WindowsWall { get; set; } = Today;
    }

    private sealed class Machine
    {
        public Clock Clock { get; } = new Clock();
        public Settings Settings { get; } = new Settings { AccountSid = "S-1-5-21-1-2-3-4" };
        public Policy Policy { get; private set; }
        public byte[] Disk { get; set; }
        public int Games { get; set; }
        public bool FailWrites { get; set; }

        public Machine(bool verify = true)
        {
            Disk = Json.Write(new Ledger());
            Restart();
            if (verify) Equal(true, Policy.Verify(Today));
        }

        public void Restart(bool reboot = false)
        {
            if (reboot)
            {
                Clock.Milliseconds = 0;
                Clock.Boot = "boot-b";
            }
            Ledger ledger = null;
            if (Disk != null)
            {
                try
                {
                    var decoded = Json.Read<Ledger>(Disk);
                    if (decoded != null && decoded.Valid()) ledger = decoded;
                }
                catch (System.Runtime.Serialization.SerializationException) { }
            }
            Policy = new Policy(Clock, Settings, ledger, value =>
            {
                if (FailWrites) throw new System.IO.IOException("simulated disk fault");
                Disk = Json.Write(value);
            });
            Policy.Tick(Games);
        }

        public void Count(int count)
        {
            Games = count;
            Policy.Tick(Games);
        }

        public void Awake(long ms)
        {
            while (ms > 0)
            {
                var step = Math.Min(1000, ms);
                Clock.Milliseconds += step;
                Clock.WindowsWall = Clock.WindowsWall.AddMilliseconds(step);
                Policy.Tick(Games);
                ms -= step;
            }
        }

        public void Play(int seconds)
        {
            Count(1);
            Awake(seconds * 1000L);
            Count(0);
        }
    }

    private static int Main()
    {
        var tests = new Dictionary<string, Action>
        {
            ["Expires at exactly 5400 seconds"] = () =>
            {
                var m = new Machine();
                m.Count(1);
                m.Awake(DefaultMs - 1);
                Equal(1L, m.Policy.RemainingMs);
                Equal(null, m.Policy.BlockReason);
                m.Awake(1);
                Equal(0L, m.Policy.RemainingMs);
                Equal("Daily playtime limit reached", m.Policy.BlockReason);
                Equal(0L, Json.Read<Ledger>(m.Disk).ReservedMs);
            },
            ["Close and reopen resumes allowance"] = () =>
            {
                var m = new Machine(); m.Play(900); m.Awake(600000); m.Play(900);
                Equal(3600000L, m.Policy.RemainingMs);
            },
            ["Cumulative sessions 30 + 40 minutes"] = () =>
            {
                var m = new Machine(); m.Play(1800); m.Play(2400);
                Equal(1200000L, m.Policy.RemainingMs);
                Equal(4200000L, m.Policy.PlayedMs);
            },
            ["Concurrent instances charge once"] = () =>
            {
                var m = new Machine(); m.Count(3); m.Awake(4000); m.Count(2); m.Awake(6000);
                Equal(10000L, m.Policy.State.UsedMs);
            },
            ["Minimized process still counts"] = () => GameRemainsPresent("minimized"),
            ["Paused or idle process still counts"] = () => GameRemainsPresent("paused"),
            ["Graceful Windows restart persists exact use"] = () =>
            {
                var m = new Machine(); m.Count(1); m.Awake(12345); m.Policy.Flush(); m.Games = 0; m.Restart(true);
                Equal(12345L, m.Policy.State.UsedMs);
            },
            ["Power loss overcharges at most one reservation"] = () =>
            {
                for (int second = 0; second < 12; second++)
                {
                    var m = new Machine(); m.Count(1); m.Awake(second * 1000L);
                    long used = m.Policy.State.UsedMs; m.Games = 0; m.Restart(true);
                    Between(used, used + Policy.ReservationMs, m.Policy.State.UsedMs);
                    long recovered = m.Policy.State.UsedMs; m.Restart();
                    Equal(recovered, m.Policy.State.UsedMs);
                }
            },
            ["Forward Windows clock jump grants nothing"] = () => WallJump(TimeSpan.FromHours(12)),
            ["Backward Windows clock jump grants nothing"] = () => WallJump(TimeSpan.FromHours(-12)),
            ["Forward Windows date jump grants nothing"] = () => WallJump(TimeSpan.FromDays(3)),
            ["Windows timezone change leaves period invariant"] = () =>
            {
                var m = new Machine(); int period = m.Policy.State.Period; var reset = m.Policy.NextReset;
                m.Clock.WindowsWall = m.Clock.WindowsWall.ToOffset(TimeSpan.FromHours(-10));
                Equal(period, m.Policy.State.Period); Equal(reset, m.Policy.NextReset);
                Equal(TimeSpan.FromHours(5), m.Policy.NextReset.Value.Offset);
            },
            ["Sleep advances no gameplay"] = () =>
            {
                var m = new Machine(); m.Count(1); m.Awake(10000);
                m.Clock.WindowsWall = m.Clock.WindowsWall.AddHours(9); m.Policy.Tick(1);
                Equal(10000L, m.Policy.State.UsedMs);
            },
            ["Resume invalidates projection and accepts fresh sample"] = () =>
            {
                var m = new Machine(); m.Count(1); m.Awake(1000);
                m.Policy.InvalidateSample();
                Equal(null, m.Policy.TrustedNow);
                Equal(true, m.Policy.Verify(Today.AddHours(8)));
                m.Awake(2000);
                Equal(3000L, m.Policy.State.UsedMs);
            },
            ["Offline usage and authenticated policy reset"] = () =>
            {
                var m = new Machine(); m.Play(120); m.Restart();
                Equal(null, m.Policy.TrustedNow); m.Play(60);
                Equal(180000L, m.Policy.State.UsedMs); m.Policy.Reset(false);
                Equal(DefaultMs, m.Policy.RemainingMs);
            },
            ["Dashboard absence does not stop charging"] = () =>
            {
                var m = new Machine(); m.Count(1); m.Awake(30000);
                Equal(DefaultMs - 30000, m.Policy.RemainingMs);
            },
            ["Notification absence does not stop expiration"] = () =>
            {
                var m = new Machine(); m.Policy.Adjust(-89 * 60); m.Count(1); m.Awake(60000);
                Equal("Daily playtime limit reached", m.Policy.BlockReason);
            },
            ["Service crash persists a prepaid interval"] = () =>
            {
                var m = new Machine(); m.Count(1); m.Awake(500); var before = Json.Read<Ledger>(m.Disk);
                Equal(5000L, before.ReservedMs); Equal(0L, before.UsedMs);
            },
            ["Service recovery resumes same allowance"] = () =>
            {
                var m = new Machine(); m.Count(1); m.Awake(38000);
                long used = m.Policy.State.UsedMs; m.Restart(); m.Awake(1000);
                Between(used + 1000, used + 6000, m.Policy.State.UsedMs);
            },
            ["Password hashes and persisted throttle"] = () =>
            {
                var a = Password.Create("a long family passphrase");
                var b = Password.Create("a long family passphrase");
                Equal(true, Password.Verify("a long family passphrase", a));
                Equal(false, Password.Verify("wrong", a));
                Equal(false, Convert.ToBase64String(a.Salt) == Convert.ToBase64String(b.Salt));
                Equal(false, Password.Valid(new PasswordRecord()));
                var t = new LoginThrottle();
                var clock = new Clock();
                for (int n = 0; n < 5; n++) { t.Failed(clock); clock.Milliseconds += 8000; }
                t = Json.Read<LoginThrottle>(Json.Write(t));
                Equal(true, t.Locked(clock));
                clock.Boot = "boot-b"; clock.Milliseconds = 0;
                Equal(true, t.Locked(clock));
                clock.Milliseconds = 300000; Equal(false, t.Locked(clock));
            },
            ["Bonus time changes active allowance"] = () =>
            {
                var m = new Machine(); m.Play(300); m.Policy.Adjust(900);
                Equal(6000000L, m.Policy.RemainingMs);
            },
            ["Deduction immediately exhausts active play"] = () =>
            {
                var m = new Machine(); m.Count(1); m.Awake(60000); m.Policy.Adjust(-89 * 60);
                Equal(0L, m.Policy.RemainingMs); Equal(true, m.Policy.State.UsedMs >= 60000);
                Equal("Daily playtime limit reached", m.Policy.BlockReason);
            },
            ["Relaunches after expiration remain blocked"] = () =>
            {
                var m = new Machine(); m.Policy.Adjust(-89 * 60); m.Play(60); m.Restart(true);
                m.Count(1); m.Awake(30000); m.Count(0); m.Count(2);
                Equal("Daily playtime limit reached", m.Policy.BlockReason);
                Equal(60000L, m.Policy.State.UsedMs);
            },
            ["Vanilla client detected and launcher ancestry labels qualified clients"] = () =>
            {
                foreach (string name in new[] { "Prism Launcher", "MultiMC", "TLauncher", "SKlauncher",
                    "Lunar Client", "Badlion Client", "Modrinth", "CurseForge" })
                    Equal(name, Classifier.Classify(new[] { "javaw.exe", "net.minecraft.client.main.Main" }, true, name));
                Equal("Minecraft Java Edition", Classifier.Classify(
                    new[] { "javaw.exe", "-Xmx2G", "net.minecraft.client.main.Main" }, true, ""));
            },
            ["Forge, NeoForge, Fabric and Prism wrapper fixtures"] = () =>
            {
                Equal("Fabric", Classifier.Classify(
                    new[] { "custom-java.exe", "net.fabricmc.loader.impl.launch.knot.KnotClient" }, true, ""));
                Equal("Forge", Classifier.Classify(new[]
                {
                    "javaw.exe", "-cp", @"D:\custom\libraries\org\lwjgl\lib.jar",
                    "cpw.mods.modlauncher.Launcher", "--launchTarget", "forgeclient"
                }, true, ""));
                Equal("NeoForge", Classifier.Classify(new[]
                {
                    "javaw.exe", "net.neoforged.bootstraplauncher.BootstrapLauncher", "--launchTarget=neoforgeclient",
                    "--gameDir", "D:/portable/instance", "--version", "1.21"
                }, true, ""));
                Equal("Prism Launcher", Classifier.Classify(new[]
                {
                    "javaw.exe", "-cp", "D:/portable/NewLaunch.jar", "org.prismlauncher.EntryPoint"
                }, true, ""));
            },
            ["Unrelated Java, server, launcher, lookalike and JAR invocations are ignored"] = () =>
            {
                foreach (var args in new[]
                {
                    new[] { "java.exe", "-cp", "D:/minecraft/versions/tool.jar", "com.example.Tool", "net.minecraft.client.main.Main" },
                    new[] { "javaw.exe", "net.minecraft.server.Main" },
                    new[] { "javaw.exe", "-jar", "TLauncher.jar" },
                    new[] { "javaw.exe", "-jar", "schoolwork.jar" },
                    new[] { "javaw.exe", "cpw.mods.modlauncher.Launcher", "--launchTarget", "forgeserver", "--username", "client" },
                    new[] { "javaw.exe", "cpw.mods.modlauncher.Launcher", "--gameDir", "test", "--version", "test", "--username", "client" },
                    new[] { "javaw.exe", "com.intellij.idea.Main" },
                    new[] { "javaw.exe", "net.minecraft.client.main.MainHelper" }
                }) Equal(null, Classifier.Classify(args, true, "minecraftlauncher"));
                Equal(null, Classifier.Classify(new[] { "app.exe", "net.minecraft.client.main.Main" }, false, ""));
            },
            ["Corrupted JSON is held in recovery until explicit reset"] = () =>
            {
                var m = new Machine(); m.Disk = new byte[] { 123, 32 }; m.Restart();
                Equal(true, m.Policy.Recovery); Equal(0L, m.Policy.RemainingMs);
                Equal(true, m.Policy.Verify(Today)); Equal(0L, m.Policy.RemainingMs);
                Throws<InvalidOperationException>(() => m.Policy.Adjust(5)); m.Policy.Reset(true);
                Equal(DefaultMs, m.Policy.RemainingMs);
            },
            ["Missing or invalid ledger grants nothing"] = () =>
            {
                var m = new Machine(); m.Disk = null; m.Restart(); Equal(true, m.Policy.Recovery);
                m.Disk = Json.Write(new Ledger { UsedMs = -5 }); m.Restart(); Equal(true, m.Policy.Recovery);
            },
            ["Verified next day resets once and discards bonus"] = () =>
            {
                var m = new Machine(); m.Play(300); m.Policy.Adjust(300); m.Policy.InvalidateSample();
                Equal(true, m.Policy.Verify(Today.AddDays(1))); Equal(DefaultMs, m.Policy.RemainingMs);
                m.Play(90); Equal(true, m.Policy.Verify(Today.AddDays(1).AddSeconds(90)));
                Equal(DefaultMs - 90000, m.Policy.RemainingMs);
            },
            ["Unverified day cannot unlock an exhausted allowance"] = () =>
            {
                var m = new Machine(); m.Policy.Adjust(-89 * 60); m.Play(60);
                m.Clock.WindowsWall = m.Clock.WindowsWall.AddDays(1); m.Restart(true);
                Equal(0L, m.Policy.RemainingMs); Equal("Daily playtime limit reached", m.Policy.BlockReason);
            },
            ["Temporary unlimited expires and leaves original consumed time"] = () =>
            {
                var m = new Machine(); m.Play(60); m.Policy.SetOverride(1, 1); m.Count(1); m.Awake(60000);
                Equal(0, m.Policy.ActiveOverride); Equal(60000L, m.Policy.State.UsedMs);
                m.Awake(1000); Equal(61000L, m.Policy.State.UsedMs);
            },
            ["Override survives service restart and expires on new boot"] = () =>
            {
                var m = new Machine(); m.Policy.SetOverride(1, 10); m.Restart();
                Equal(1, m.Policy.ActiveOverride); m.Restart(true); Equal(0, m.Policy.ActiveOverride);
            },
            ["No first allowance offline without administrator action"] = () =>
            {
                var m = new Machine(false); Equal(0L, m.Policy.RemainingMs);
                Equal("Waiting for a verified allowance", m.Policy.BlockReason);
                m.Policy.Reset(false); m.Play(90);
                Equal(true, m.Policy.Verify(Today)); Equal(DefaultMs - 90000, m.Policy.RemainingMs);
            },
            ["Offline bonus grants only the requested time before a first verified allowance"] = () =>
            {
                var m = new Machine(false); m.Policy.Adjust(300);
                Equal(300000L, m.Policy.RemainingMs); m.Play(60);
                Equal(240000L, m.Policy.RemainingMs);
                Equal(true, m.Policy.Verify(Today));
                Equal(DefaultMs + 240000L, m.Policy.RemainingMs);
            },
            ["Trusted time rejects suspicious forward and backward jumps"] = () =>
            {
                var m = new Machine(); m.Play(60);
                Equal(false, m.Policy.Verify(Today.AddDays(1)));
                m.Restart(true);
                Equal(false, m.Policy.Verify(Today.AddDays(-1)));
                Equal(DefaultMs - 60000, m.Policy.RemainingMs);
            },
            ["Weekend allowance and schedule across midnight"] = () =>
            {
                var m = new Machine(false); m.Settings.WeekendSeconds = 1800; m.Settings.Schedule = true;
                m.Settings.PlayStart = 1320; m.Settings.PlayEnd = 120;
                Equal("Waiting for a verified allowance", m.Policy.BlockReason);
                var saturday = new DateTimeOffset(2026, 12, 19, 18, 45, 0, TimeSpan.Zero);
                Equal(true, m.Policy.Verify(saturday)); Equal(1800000L, m.Policy.RemainingMs);
                Equal(null, m.Policy.BlockReason); m.Awake(20 * 60000);
                Equal(null, m.Policy.BlockReason); m.Awake(11 * 60000);
                Equal("Playing hours require verified time", m.Policy.BlockReason);
                m.Policy.InvalidateSample();
                Equal(true, m.Policy.Verify(saturday.AddHours(3)));
                Equal("Outside permitted playing hours", m.Policy.BlockReason);
            },
            ["Configured reset time is independent of the local Windows calendar"] = () =>
            {
                var m = new Machine(false); m.Settings.ResetMinute = 60;
                var utc = new DateTimeOffset(2026, 12, 14, 19, 59, 0, TimeSpan.Zero);
                Equal(true, m.Policy.Verify(utc)); int old = m.Policy.State.Period;
                m.Awake(60000);
                Equal(old, m.Policy.State.Period);
                Equal(true, m.Policy.Verify(utc.AddMinutes(1)));
                Equal(old + 1, m.Policy.State.Period);
            },
            ["Manual block takes precedence over temporary unlimited"] = () =>
            {
                var m = new Machine(); m.Policy.SetOverride(1, 10); m.Policy.SetBlock(true);
                Equal("Blocked by administrator", m.Policy.BlockReason);
                m.Policy.SetBlock(false); Equal(null, m.Policy.BlockReason);
                m.Policy.SetOverride(-1, 1); Equal("Temporarily blocked", m.Policy.BlockReason);
                m.Awake(60000); Equal(null, m.Policy.BlockReason);
            },
            ["Temporary override rejects invalid values"] = () =>
            {
                var m = new Machine();
                Throws<ArgumentOutOfRangeException>(() => m.Policy.SetOverride(2, 10));
                Throws<ArgumentOutOfRangeException>(() => m.Policy.SetOverride(1, 0));
                Throws<ArgumentOutOfRangeException>(() => m.Policy.SetOverride(-1, 1441));
                Throws<ArgumentOutOfRangeException>(() => m.Policy.SetOverride(0, 1));
                Equal(0, m.Policy.ActiveOverride);
            },
            ["Explicit unlock bypasses expiration only until restore or next reset"] = () =>
            {
                var m = new Machine(); m.Policy.Adjust(-90 * 60); m.Policy.SetBlock(false);
                Equal(null, m.Policy.BlockReason); m.Policy.SetOverride(0, 0);
                Equal("Daily playtime limit reached", m.Policy.BlockReason);
                m.Policy.SetBlock(false); m.Policy.InvalidateSample();
                Equal(true, m.Policy.Verify(Today.AddDays(1)));
                Equal(false, m.Policy.State.Unlocked);
            },
            ["Storage write failure fails closed during gameplay"] = () =>
            {
                var m = new Machine(); m.FailWrites = true;
                Throws<System.IO.IOException>(() => m.Count(1));
                Equal(true, m.Policy.Recovery);
                Equal("Playtime recovery required", m.Policy.BlockReason);
            }
        };
        int failed = 0;
        foreach (var test in tests)
        {
            try { test.Value(); Console.WriteLine("PASS  " + test.Key); }
            catch (Exception ex) { failed++; Console.WriteLine("FAIL  " + test.Key + " :: " + ex.Message); }
        }
        Console.WriteLine("{0} passed, {1} failed, {2} executed", tests.Count - failed, failed, tests.Count);
        return failed == 0 ? 0 : 1;
    }

    private static void GameRemainsPresent(string windowState)
    {
        var m = new Machine();
        // Minimize and pause change window state only. The process source still reports one game.
        if (windowState == "minimized" || windowState == "paused") m.Count(1);
        m.Awake(20000);
        Equal(20000L, m.Policy.State.UsedMs);
        Equal(20000L, m.Policy.SessionMs);
    }

    private static void WallJump(TimeSpan change)
    {
        var m = new Machine(); var period = m.Policy.State.Period;
        m.Count(1); m.Awake(10000); m.Clock.WindowsWall += change; m.Awake(1000);
        Equal(11000L, m.Policy.State.UsedMs); Equal(period, m.Policy.State.Period);
    }

    private static void Equal<T>(T expected, T value)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, value))
            throw new Exception("Expected " + Show(expected) + ", got " + Show(value));
    }

    private static string Show<T>(T value) => ReferenceEquals(value, null) ? "(null)" : value.ToString();

    private static void Between(long low, long high, long value)
    {
        if (value < low || value > high) throw new Exception("Expected " + low + " to " + high + ", got " + value);
    }

    private static void Throws<T>(Action run) where T : Exception
    {
        try { run(); }
        catch (T) { return; }
        throw new Exception("Expected " + typeof(T).Name);
    }
}
