using System;
using System.IO;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Threading;
using System.Threading.Tasks;
using System.Runtime.InteropServices;

namespace MinecraftGuardian
{
    internal static class WindowsPipe
    {
        public const string Name = "MinecraftGuardian.v1";
        public const int MaxRequest = 8192;
        public const int MaxReply = 768 * 1024;

        public static Reply Call(Request request)
        {
            using (var pipe = new NamedPipeClientStream(".", Name,
                PipeAccessRights.ReadWrite | PipeAccessRights.ReadPermissions | PipeAccessRights.Synchronize,
                PipeOptions.Asynchronous, TokenImpersonationLevel.Impersonation, HandleInheritability.None))
            {
                pipe.Connect(1500);
                var owner = (SecurityIdentifier)pipe.GetAccessControl().GetOwner(typeof(SecurityIdentifier));
                if (owner == null || !owner.IsWellKnown(WellKnownSidType.LocalSystemSid))
                    throw new UnauthorizedAccessException("The pipe is not owned by the Guardian service account.");
                Write(pipe, Json.Write(request), MaxRequest);
                return Json.Read<Reply>(Read(pipe, MaxReply));
            }
        }

        public static NamedPipeServerStream Listen()
        {
            var security = new PipeSecurity();
            var system = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
            security.SetOwner(system);
            security.SetAccessRuleProtection(true, false);
            security.AddAccessRule(new PipeAccessRule(system, PipeAccessRights.FullControl, AccessControlType.Allow));
            security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid, null),
                PipeAccessRights.FullControl, AccessControlType.Deny));
            // ReadWrite on its own is insufficient for reading the object's owner.
            // Do not add CreateNewInstance, which is also the file append bit.
            security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.InteractiveSid, null),
                PipeAccessRights.ReadWrite | PipeAccessRights.ReadPermissions | PipeAccessRights.Synchronize,
                AccessControlType.Allow));
            return new NamedPipeServerStream(Name, PipeDirection.InOut, 8, PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous, 4096, 4096, security);
        }

        public static byte[] Read(Stream stream, int maximum)
        {
            using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(4)))
            {
                var header = new byte[4];
                Fill(stream, header, timeout.Token).GetAwaiter().GetResult();
                int length = BitConverter.ToInt32(header, 0);
                if (length <= 0 || length > maximum) throw new IOException("Invalid pipe frame.");
                var bytes = new byte[length];
                Fill(stream, bytes, timeout.Token).GetAwaiter().GetResult();
                return bytes;
            }
        }

        private static async Task Fill(Stream stream, byte[] bytes, CancellationToken token)
        {
            int offset = 0;
            while (offset < bytes.Length)
            {
                int count = await Timed(stream.ReadAsync(bytes, offset, bytes.Length - offset, token), token)
                    .ConfigureAwait(false);
                if (count == 0) throw new EndOfStreamException();
                offset += count;
            }
        }

        public static void Write(Stream stream, byte[] bytes, int maximum)
        {
            if (bytes.Length > maximum) throw new IOException("Pipe response is too large.");
            using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(4)))
            {
                byte[] frame = new byte[bytes.Length + 4];
                Buffer.BlockCopy(BitConverter.GetBytes(bytes.Length), 0, frame, 0, 4);
                Buffer.BlockCopy(bytes, 0, frame, 4, bytes.Length);
                var pending = stream.WriteAsync(frame, 0, frame.Length, timeout.Token);
                Timed(pending.ContinueWith(t => { t.GetAwaiter().GetResult(); return true; },
                    CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default),
                    timeout.Token).GetAwaiter().GetResult();
            }
        }

        private static async Task<T> Timed<T>(Task<T> task, CancellationToken token)
        {
            var completed = await Task.WhenAny(task, Task.Delay(Timeout.Infinite, token)).ConfigureAwait(false);
            if (completed != task) throw new TimeoutException("The Guardian pipe timed out.");
            return await task.ConfigureAwait(false);
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        internal static extern bool GetNamedPipeClientSessionId(
            Microsoft.Win32.SafeHandles.SafePipeHandle pipe, out uint sessionId);
    }
}
