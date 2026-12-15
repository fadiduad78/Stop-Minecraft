using System.Runtime.Serialization;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;

namespace MinecraftGuardian
{
    internal sealed class Authorization
    {
        private const string FileName = "authentication.json";
        private const long SessionLifetime = 30 * 60000L;
        private readonly object gate = new object();
        private readonly Store store;
        private readonly IMonotonicClock clock;
        private readonly Activity activity;
        private readonly Dictionary<string, Session> sessions = new Dictionary<string, Session>();
        private volatile Account account;

        [DataContract]
        public sealed class Account
        {
            [DataMember]
            public PasswordRecord Password { get; set; }
            [DataMember]
            public LoginThrottle Throttle { get; set; }
        }

        private sealed class Session
        {
            public string Sid { get; set; }
            public long Expires { get; set; }
        }

        public Authorization(Store store, IMonotonicClock clock, Activity activity)
        {
            this.store = store;
            this.clock = clock;
            this.activity = activity;
            account = store.Read<Account>(FileName, a => Password.Valid(a.Password) && a.Throttle != null &&
                a.Throttle.Failures >= 0 && a.Throttle.Failures <= 10 && a.Throttle.UntilMs >= 0);
        }

        public bool Initialized => account != null;

        public string SignIn(string sid, string password)
        {
            lock (gate)
            {
                if (account == null) throw new InvalidOperationException("Complete administrator password setup.");
                if (account.Throttle.Locked(clock))
                    throw new InvalidOperationException("Sign-in is temporarily locked. Wait before trying again.");
                if (!Password.Verify(password, account.Password))
                {
                    account.Throttle.Failed(clock);
                    Save();
                    activity.Log("Failed administrator authentication");
                    throw new UnauthorizedAccessException("Incorrect administrator password.");
                }
                if (account.Throttle.Failures > 0)
                {
                    account.Throttle.Clear();
                    Save();
                }
                return Issue(sid);
            }
        }

        public string SetPassword(string sid, string value, string existingToken, bool elevatedRecovery)
        {
            lock (gate)
            {
                if (!elevatedRecovery) Require(sid, existingToken);
                var replacement = new Account { Password = Password.Create(value), Throttle = new LoginThrottle() };
                store.Write(FileName, replacement);
                account = replacement;
                sessions.Clear();
                activity.Log(elevatedRecovery ? "Windows administrator provisioned or recovered the password" :
                    "Application administrator changed the password");
                return Issue(sid);
            }
        }

        public void Require(string sid, string token)
        {
            lock (gate)
                if (token == null || token.Length != 44 || !sessions.TryGetValue(token, out var session) ||
                    session.Sid != sid || session.Expires <= clock.Milliseconds)
                    throw new UnauthorizedAccessException("Administrator sign-in is required.");
        }

        public void Revoke(string sid, string token)
        {
            lock (gate)
                if (token != null && sessions.TryGetValue(token, out var session) && session.Sid == sid)
                    sessions.Remove(token);
        }

        private void Save() => store.Write(FileName, account);

        private string Issue(string sid)
        {
            long now = clock.Milliseconds;
            foreach (var stale in sessions.Where(pair => pair.Value.Expires <= now).Select(pair => pair.Key).ToArray())
                sessions.Remove(stale);
            if (sessions.Count >= 64) sessions.Remove(sessions.OrderBy(pair => pair.Value.Expires).First().Key);
            var key = new byte[32];
            using (var random = RandomNumberGenerator.Create()) random.GetBytes(key);
            string token = Convert.ToBase64String(key);
            sessions.Add(token, new Session { Sid = sid, Expires = now + SessionLifetime });
            return token;
        }
    }
}
