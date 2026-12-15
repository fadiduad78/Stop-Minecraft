using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;

namespace MinecraftGuardian
{
    internal static class InteractiveCompanion
    {
        public static void Start(uint session, string monitoredSid)
        {
            if (!WTSQueryUserToken(session, out var token)) throw LastError();
            using (token)
            {
                using (var user = new WindowsIdentity(token.DangerousGetHandle()))
                    if (!string.Equals(user.User?.Value, monitoredSid, StringComparison.Ordinal)) return;

                string directory = AppDomain.CurrentDomain.BaseDirectory;
                string application = Path.Combine(directory, "MinecraftGuardian.Notifications.exe");
                if (!CreateEnvironmentBlock(out var environment, token, false)) throw LastError();
                try
                {
                    var startup = new StartupInfo
                    {
                        Size = Marshal.SizeOf(typeof(StartupInfo)),
                        Desktop = @"winsta0\default"
                    };
                    if (!CreateProcessAsUser(token, application, null, IntPtr.Zero, IntPtr.Zero, false, 0x400,
                        environment, directory, ref startup, out var process)) throw LastError();
                    CloseHandle(process.Thread);
                    CloseHandle(process.Process);
                }
                finally { DestroyEnvironmentBlock(environment); }
            }
        }

        private static Win32Exception LastError() => new Win32Exception(Marshal.GetLastWin32Error());

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct StartupInfo
        {
            public int Size;
            public string Reserved;
            public string Desktop;
            public string Title;
            public int X, Y, XSize, YSize, XCharacters, YCharacters, FillAttribute, Flags;
            public short ShowWindow, ReservedBytes;
            public IntPtr ReservedPointer, StdInput, StdOutput, StdError;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct ProcessInfo
        {
            public IntPtr Process, Thread;
            public int ProcessId, ThreadId;
        }

        [DllImport("wtsapi32.dll", SetLastError = true)]
        private static extern bool WTSQueryUserToken(uint session, out SafeAccessTokenHandle token);

        [DllImport("userenv.dll", SetLastError = true)]
        private static extern bool CreateEnvironmentBlock(out IntPtr environment, SafeAccessTokenHandle token, bool inherit);

        [DllImport("userenv.dll")]
        private static extern bool DestroyEnvironmentBlock(IntPtr environment);

        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool CreateProcessAsUser(SafeAccessTokenHandle token, string application, string command,
            IntPtr processSecurity, IntPtr threadSecurity, bool inheritHandles, uint flags, IntPtr environment,
            string directory, ref StartupInfo startup, out ProcessInfo process);

        [DllImport("kernel32.dll")]
        private static extern bool CloseHandle(IntPtr handle);
    }
}
