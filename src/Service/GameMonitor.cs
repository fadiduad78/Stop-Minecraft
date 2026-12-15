using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Management;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace MinecraftGuardian
{
    internal sealed class Game : IDisposable
    {
        public Game(SafeWaitHandle handle, int pid, long created, uint session, string client)
        {
            Handle = handle;
            Target = new GameTarget { Pid = pid, Creation = created };
            Session = session;
            Client = client;
        }

        private SafeWaitHandle Handle { get; }
        public GameTarget Target { get; }
        public uint Session { get; }
        public string Client { get; }
        public bool Alive => WaitForSingleObject(Handle, 0) == 258;
        public long? CloseAt { get; set; }
        public bool GracefullyClosed { get; set; }
        public long LastKill { get; set; } = long.MinValue;

        public void Kill()
        {
            if (Alive && !TerminateProcess(Handle, 1) && Alive)
                throw new Win32Exception(Marshal.GetLastWin32Error());
        }

        public void Dispose() => Handle.Dispose();

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool TerminateProcess(SafeWaitHandle process, uint exitCode);

        [DllImport("kernel32.dll")]
        private static extern uint WaitForSingleObject(SafeWaitHandle process, uint milliseconds);
    }

    internal sealed class GameMonitor : IDisposable
    {
        private const string Columns = "Handle, ProcessId, Name, CommandLine, ExecutablePath, ParentProcessId";
        private readonly ManagementScope scope = new ManagementScope(@"\\.\root\cimv2",
            new ConnectionOptions { EnablePrivileges = true });
        private readonly ConcurrentQueue<int> starts = new ConcurrentQueue<int>();
        private readonly Dictionary<int, Game> games = new Dictionary<int, Game>();
        private readonly object gate = new object();
        private readonly ManualResetEvent stop = new ManualResetEvent(false);
        private readonly AutoResetEvent wake = new AutoResetEvent(false);
        private readonly Func<string> account;
        private readonly IProcessClassifier classifier;
        private readonly Action<string> log;
        private readonly Thread worker;
        private volatile bool rescan = true;
        private volatile bool watcherStopped;

        public GameMonitor(Func<string> account, Action<string> log, IProcessClassifier classifier)
        {
            this.account = account;
            this.log = log;
            this.classifier = classifier;
            worker = new Thread(Run) { IsBackground = true, Name = "Minecraft discovery" };
            worker.Start();
        }

        public void Reconfigure()
        {
            lock (gate)
            {
                foreach (var game in games.Values) game.Dispose();
                games.Clear();
            }
            rescan = true;
            wake.Set();
        }

        public void Inspect(Action<List<Game>> visit)
        {
            lock (gate)
            {
                foreach (var id in games.Where(pair => !pair.Value.Alive).Select(pair => pair.Key).ToArray())
                {
                    games[id].Dispose();
                    games.Remove(id);
                }
                visit(games.Values.ToList());
            }
        }

        private void Run()
        {
            ManagementEventWatcher watcher = null;
            var elapsed = Stopwatch.StartNew();
            long nextScan = 0;
            try
            {
                while (!stop.WaitOne(0))
                {
                    if (rescan || elapsed.ElapsedMilliseconds >= nextScan)
                    {
                        rescan = false;
                        nextScan = elapsed.ElapsedMilliseconds + 30000;
                        if (watcherStopped)
                        {
                            watcherStopped = false;
                            watcher?.Dispose();
                            watcher = null;
                        }
                        if (watcher == null)
                        {
                            try
                            {
                                watcher = new ManagementEventWatcher(scope, new WqlEventQuery("SELECT * FROM Win32_ProcessStartTrace"));
                                watcher.EventArrived += OnStart;
                                watcher.Stopped += (sender, args) => { watcherStopped = true; };
                                watcher.Start();
                            }
                            catch (Exception ex)
                            {
                                watcher?.Dispose();
                                watcher = null;
                                log("WMI process events unavailable: " + ex.GetType().Name);
                            }
                        }
                        Scan();
                    }
                    for (int i = 0; i < 64 && starts.TryDequeue(out int id); i++) Check(id);
                    if (starts.IsEmpty) WaitHandle.WaitAny(new WaitHandle[] { stop, wake }, 500);
                }
            }
            finally
            {
                watcher?.Dispose();
            }
        }

        private void OnStart(object sender, EventArrivedEventArgs args)
        {
            if (!IsJavaName(args.NewEvent["ProcessName"] as string) || starts.Count >= 256) return;
            starts.Enqueue(Convert.ToInt32(args.NewEvent["ProcessID"]));
            wake.Set();
        }

        private void Scan()
        {
            try
            {
                using (var query = new ManagementObjectSearcher(scope, new ObjectQuery("SELECT " + Columns + " FROM Win32_Process")))
                using (var results = query.Get())
                    foreach (ManagementObject data in results)
                        using (data)
                        {
                            if (stop.WaitOne(0)) return;
                            if (Candidate(data["CommandLine"] as string))
                                Check(Convert.ToInt32(data["ProcessId"]));
                        }
            }
            catch (Exception ex)
            {
                log("WMI reconciliation failed: " + ex.GetType().Name);
            }
        }

        private static bool Candidate(string line) => !string.IsNullOrEmpty(line) &&
            (line.IndexOf("minecraft", StringComparison.OrdinalIgnoreCase) >= 0 ||
             line.IndexOf("KnotClient", StringComparison.Ordinal) >= 0 ||
             line.IndexOf("modlauncher", StringComparison.OrdinalIgnoreCase) >= 0 ||
             line.IndexOf("bootstraplauncher", StringComparison.OrdinalIgnoreCase) >= 0 ||
             line.IndexOf("LunarMain", StringComparison.Ordinal) >= 0 ||
             line.IndexOf("org.prismlauncher.EntryPoint", StringComparison.Ordinal) >= 0 ||
             line.IndexOf("org.multimc.EntryPoint", StringComparison.Ordinal) >= 0);

        private void Check(int id)
        {
            lock (gate)
                if (games.TryGetValue(id, out var existing) && existing.Alive) return;
            SafeWaitHandle handle = null;
            try
            {
                using (var query = new ManagementObjectSearcher(scope, new ObjectQuery("SELECT " + Columns +
                    " FROM Win32_Process WHERE ProcessId=" + id.ToString(System.Globalization.CultureInfo.InvariantCulture))))
                {
                    // Hold a process handle before reading the metadata used to authorize termination.
                    handle = OpenProcess(0x00100000 | 0x1000 | 1, false, id);
                    if (handle.IsInvalid) return;
                    using (var results = query.Get())
                        foreach (ManagementObject data in results)
                            using (data)
                            {
                                var line = data["CommandLine"] as string;
                                if (!Candidate(line)) return;
                                var image = data["ExecutablePath"] as string;
                                if (!IsJava(data["Name"] as string, image)) return;
                                string client = classifier.Classify(Arguments(line), true, Ancestry(data));
                                if (client == null) return;
                                string sid = account();
                                using (var owner = data.InvokeMethod("GetOwnerSid", null, null))
                                    if (owner == null || Convert.ToUInt32(owner["ReturnValue"]) != 0 ||
                                        !string.Equals(owner["Sid"] as string, sid, StringComparison.Ordinal)) return;
                                if (!GetProcessTimes(handle, out long creation, out _, out _, out _) ||
                                    !ProcessIdToSessionId(id, out uint session)) return;
                                var game = new Game(handle, id, creation, session, client);
                                lock (gate)
                                {
                                    if (stop.WaitOne(0) || !game.Alive || account() != sid) return;
                                    if (games.TryGetValue(id, out var previous)) previous.Dispose();
                                    games[id] = game;
                                    handle = null;
                                }
                            }
                }
            }
            catch (Exception ex) when (ex is ManagementException || ex is Win32Exception ||
                ex is COMException || ex is IOException || ex is UnauthorizedAccessException ||
                ex is InvalidOperationException || ex is ArgumentException)
            {
                // Processes routinely exit before inspection is complete.
            }
            finally
            {
                handle?.Dispose();
            }
        }

        private static bool IsJavaName(string name) =>
            string.Equals(name, "java.exe", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(name, "javaw.exe", StringComparison.OrdinalIgnoreCase);

        private static bool IsJava(string name, string image)
        {
            if (IsJavaName(name)) return true;
            if (string.IsNullOrWhiteSpace(image)) return false;
            var original = FileVersionInfo.GetVersionInfo(image).OriginalFilename;
            return string.Equals(original, "java.exe", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(original, "javaw.exe", StringComparison.OrdinalIgnoreCase);
        }

        private static string Ancestry(ManagementObject data)
        {
            var parts = new List<string>();
            int parent = Convert.ToInt32(data["ParentProcessId"]);
            for (int depth = 0; parent > 0 && depth < 3; depth++)
            {
                try
                {
                    using (var process = Process.GetProcessById(parent)) parts.Add(process.ProcessName);
                    using (var next = new ManagementObject("Win32_Process.Handle='" + parent + "'"))
                    {
                        next.Get();
                        parent = Convert.ToInt32(next["ParentProcessId"]);
                    }
                }
                catch (Exception ex) when (ex is ManagementException || ex is Win32Exception ||
                    ex is InvalidOperationException || ex is ArgumentException)
                {
                    break;
                }
            }
            return string.Join(" ", parts);
        }

        private static string[] Arguments(string line)
        {
            IntPtr vector = CommandLineToArgvW(line, out int count);
            if (vector == IntPtr.Zero) return Array.Empty<string>();
            try
            {
                var result = new string[count];
                for (int i = 0; i < count; i++)
                    result[i] = Marshal.PtrToStringUni(Marshal.ReadIntPtr(vector, i * IntPtr.Size));
                return result;
            }
            finally { LocalFree(vector); }
        }

        public void Dispose()
        {
            stop.Set();
            wake.Set();
            if (worker.Join(5000))
            {
                stop.Dispose();
                wake.Dispose();
            }
            lock (gate)
            {
                foreach (var game in games.Values) game.Dispose();
                games.Clear();
            }
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern SafeWaitHandle OpenProcess(uint access, bool inherit, int pid);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetProcessTimes(SafeWaitHandle process, out long creation, out long exit,
            out long kernel, out long user);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool ProcessIdToSessionId(int pid, out uint session);
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr CommandLineToArgvW(string command, out int argc);
        [DllImport("kernel32.dll")]
        private static extern IntPtr LocalFree(IntPtr memory);
    }
}
