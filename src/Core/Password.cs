using System;
using System.Security.Cryptography;

namespace MinecraftGuardian
{
    public static class Password
    {
        public const int Iterations = 600000;

        public static PasswordRecord Create(string value)
        {
            if (value == null || value.Length < 12 || value.Length > 256)
                throw new ArgumentException("Use a password of 12 to 256 characters.");
            var salt = new byte[32];
            using (var random = RandomNumberGenerator.Create()) random.GetBytes(salt);
            return new PasswordRecord { Salt = salt, Hash = Derive(value, salt) };
        }

        public static bool Valid(PasswordRecord record) =>
            record?.Salt?.Length == 32 && record.Hash?.Length == 32;

        public static bool Verify(string value, PasswordRecord record)
        {
            if (value == null || value.Length > 256 || !Valid(record)) return false;
            var hash = Derive(value, record.Salt);
            int difference = 0;
            for (int i = 0; i < hash.Length; i++) difference |= hash[i] ^ record.Hash[i];
            Array.Clear(hash, 0, hash.Length);
            return difference == 0;
        }

        private static byte[] Derive(string value, byte[] salt)
        {
            using (var kdf = new Rfc2898DeriveBytes(value, salt, Iterations, HashAlgorithmName.SHA256))
                return kdf.GetBytes(32);
        }
    }

    public sealed class LoginThrottle
    {
        public int Failures { get; set; }
        public long UntilMs { get; set; }
        public string Boot { get; set; }

        public bool Locked(IMonotonicClock clock)
        {
            if (Failures > 0 && Boot != clock.Boot)
            {
                Boot = clock.Boot;
                UntilMs = clock.Milliseconds + Delay();
            }
            return clock.Milliseconds < UntilMs;
        }

        public void Failed(IMonotonicClock clock)
        {
            Failures = Math.Min(10, Failures + 1);
            Boot = clock.Boot;
            UntilMs = clock.Milliseconds + Delay();
        }

        public void Clear()
        {
            Failures = 0;
            UntilMs = 0;
        }

        private long Delay() => Failures >= 5 ? 300000 : 1500L * Failures;
    }
}
