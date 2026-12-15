using System;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;

namespace MinecraftGuardian
{
    internal static class WindowsAccount
    {
        public static void RequireUser(string value)
        {
            var sid = new SecurityIdentifier(value);
            var binary = new byte[sid.BinaryLength];
            sid.GetBinaryForm(binary, 0);
            uint nameLength = 0;
            uint domainLength = 0;
            LookupAccountSid(null, binary, null, ref nameLength, null, ref domainLength, out _);
            if (nameLength == 0 || nameLength > 4096 || domainLength > 4096 ||
                !LookupAccountSid(null, binary, new StringBuilder((int)nameLength), ref nameLength,
                    new StringBuilder((int)Math.Max(domainLength, 1)), ref domainLength, out int kind) || kind != 1)
                throw new ArgumentException("Windows could not resolve the monitored identity as an existing user.");
        }

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool LookupAccountSid(string system, byte[] sid, StringBuilder name, ref uint nameSize,
            StringBuilder domain, ref uint domainSize, out int kind);
    }
}
