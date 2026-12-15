using System.Runtime.Serialization;
using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32;
using System.Runtime.InteropServices;
using System.ComponentModel;

namespace MinecraftGuardian
{
    internal sealed class MachineClock : IMonotonicClock
    {
        public MachineClock()
        {
            using (var key = Registry.LocalMachine.CreateSubKey(@"SOFTWARE\MinecraftTimeGuardian\Boot",
                RegistryKeyPermissionCheck.ReadWriteSubTree, RegistryOptions.Volatile))
            {
                Boot = key.GetValue("Id") as string;
                if (Boot == null)
                {
                    Boot = Guid.NewGuid().ToString("N");
                    key.SetValue("Id", Boot);
                }
            }
        }

        public string Boot { get; }
        public long Milliseconds
        {
            get
            {
                if (!QueryUnbiasedInterruptTime(out ulong time)) throw new Win32Exception();
                return checked((long)(time / 10000));
            }
        }

        [DllImport("kernel32.dll")]
        internal static extern ulong GetTickCount64();

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool QueryUnbiasedInterruptTime(out ulong unbiasedTime);
    }

    internal sealed class Store
    {
        public static readonly string Root = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "MinecraftTimeGuardian");

        [DataContract]
        public sealed class Envelope
        {
            [DataMember]
            public int Version { get; set; }
            [DataMember]
            public byte[] Payload { get; set; }
        }

        public bool Exists(string file) => File.Exists(Path.Combine(Root, file));
        public string AccountSid => File.ReadAllText(Path.Combine(Root, "account.sid")).Trim();

        public T Read<T>(string file, Func<T, bool> valid) where T : class
        {
            var path = Path.Combine(Root, file);
            if (!File.Exists(path)) return null;
            var info = new FileInfo(path);
            if (info.Length > 65536) return null;
            try
            {
                var envelope = Json.Read<Envelope>(File.ReadAllBytes(path));
                if (envelope?.Version != 1 || envelope.Payload == null) return null;
                var bytes = ProtectedData.Unprotect(envelope.Payload, Entropy(file), DataProtectionScope.CurrentUser);
                var result = Json.Read<T>(bytes);
                return result != null && valid(result) ? result : null;
            }
            catch (Exception ex) when (ex is IOException || ex is CryptographicException ||
                ex is System.Runtime.Serialization.SerializationException || ex is ArgumentException)
            {
                return null;
            }
        }

        private static byte[] Entropy(string file) => Encoding.UTF8.GetBytes("MinecraftTimeGuardian:" + file);

        public void Write<T>(string file, T value)
        {
            var payload = ProtectedData.Protect(Json.Write(value), Entropy(file), DataProtectionScope.CurrentUser);
            byte[] encoded = Json.Write(new Envelope { Version = 1, Payload = payload });
            string path = Path.Combine(Root, file);
            string pending = path + ".pending";
            using (var stream = new FileStream(pending, FileMode.Create, FileAccess.Write,
                FileShare.None, 4096, FileOptions.WriteThrough))
            {
                stream.Write(encoded, 0, encoded.Length);
                stream.Flush(true);
            }
            if (File.Exists(path))
                File.Replace(pending, path, path + ".bak", false);
            else
                File.Move(pending, path);
        }
    }
}
