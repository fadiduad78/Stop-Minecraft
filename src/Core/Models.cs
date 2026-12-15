using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.Serialization.Json;

namespace MinecraftGuardian
{
    public sealed class Settings
    {
        public int WeekdaySeconds { get; set; } = 5400;
        public int WeekendSeconds { get; set; } = 5400;
        public int OffsetMinutes { get; set; } = 300;
        public int ResetMinute { get; set; }
        public bool Schedule { get; set; }
        public int PlayStart { get; set; }
        public int PlayEnd { get; set; }
        public int GraceSeconds { get; set; } = 15;
        public bool Warnings { get; set; } = true;
        public string AccountSid { get; set; }
        public string TimeEndpoint { get; set; } = "https://www.google.com/generate_204";
        public bool Enabled { get; set; } = true;

        public bool Valid()
        {
            return WeekdaySeconds >= 0 && WeekdaySeconds <= 86400 &&
                WeekendSeconds >= 0 && WeekendSeconds <= 86400 &&
                OffsetMinutes >= -720 && OffsetMinutes <= 840 &&
                ResetMinute >= 0 && ResetMinute < 1440 &&
                PlayStart >= 0 && PlayStart < 1440 && PlayEnd >= 0 && PlayEnd < 1440 &&
                (!Schedule || PlayStart != PlayEnd) &&
                GraceSeconds >= 5 && GraceSeconds <= 120 &&
                !string.IsNullOrEmpty(AccountSid) && AccountSid.Length <= 184 &&
                Uri.TryCreate(TimeEndpoint, UriKind.Absolute, out var uri) &&
                uri.Scheme == Uri.UriSchemeHttps && uri.UserInfo.Length == 0 &&
                uri.Fragment.Length == 0 && TimeEndpoint.Length <= 500;
        }
    }

    public sealed class Ledger
    {
        public long UsedMs { get; set; }
        public long ReservedMs { get; set; }
        public long PlayedMs { get; set; }
        public int AdjustmentSeconds { get; set; }
        public bool ManualBlock { get; set; }
        public bool Unlocked { get; set; }
        public bool Established { get; set; }
        public bool BonusOnly { get; set; }
        public int Period { get; set; }
        public long LastVerifiedUtc { get; set; }
        public string OverrideBoot { get; set; }
        public long OverrideUntilMs { get; set; }
        public int Override { get; set; }

        public bool Valid()
        {
            return UsedMs >= 0 && UsedMs <= 172800000 && PlayedMs >= 0 &&
                ReservedMs >= 0 && ReservedMs <= 5000 &&
                AdjustmentSeconds >= -86400 && AdjustmentSeconds <= 86400 &&
                Period >= 0 && Period <= 3652058 &&
                LastVerifiedUtc >= 0 && LastVerifiedUtc <= DateTime.MaxValue.Ticks &&
                Override >= -1 && Override <= 1 && OverrideUntilMs >= 0;
        }
    }

    public sealed class PasswordRecord
    {
        public byte[] Salt { get; set; }
        public byte[] Hash { get; set; }
    }

    public sealed class Request
    {
        public string Action { get; set; }
        public string Token { get; set; }
        public string Password { get; set; }
        public string NewPassword { get; set; }
        public int Value { get; set; }
        public Settings Settings { get; set; }
    }

    public sealed class GameTarget
    {
        public int Pid { get; set; }
        public long Creation { get; set; }
    }

    public sealed class Status
    {
        public bool Initialized { get; set; }
        public bool Recovery { get; set; }
        public bool Running { get; set; }
        public bool Blocked { get; set; }
        public bool Enabled { get; set; }
        public long RemainingMs { get; set; }
        public long UsedMs { get; set; }
        public long SessionMs { get; set; }
        public long AllowanceMs { get; set; }
        public string Client { get; set; }
        public string Reason { get; set; }
        public string TrustedTime { get; set; }
        public string NextReset { get; set; }
        public string Warning { get; set; }
        public long WarningId { get; set; }
        public List<GameTarget> Closing { get; set; }
        public Settings Settings { get; set; }
    }

    public sealed class Reply
    {
        public string Error { get; set; }
        public string Token { get; set; }
        public string History { get; set; }
        public string Csv { get; set; }
        public Status Status { get; set; }
    }

    public static class Json
    {
        public static byte[] Write<T>(T value)
        {
            using (var stream = new MemoryStream())
            {
                new DataContractJsonSerializer(typeof(T)).WriteObject(stream, value);
                return stream.ToArray();
            }
        }

        public static T Read<T>(byte[] bytes)
        {
            using (var stream = new MemoryStream(bytes, false))
                return (T)new DataContractJsonSerializer(typeof(T)).ReadObject(stream);
        }
    }

    public interface IMonotonicClock
    {
        long Milliseconds { get; }
        string Boot { get; }
    }
}
