using System.Runtime.Serialization;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace MinecraftGuardian
{
    internal sealed class Activity
    {
        private const int LogBytes = 72 * 1024;
        private readonly object gate = new object();
        private readonly Dictionary<int, long> days;
        private readonly Store store;
        private string PathName => Path.Combine(Store.Root, "activity.log");
        private string Previous => PathName + ".1";

        [DataContract]
        public sealed class Day
        {
            [DataMember]
            public int Period { get; set; }
            [DataMember]
            public long Milliseconds { get; set; }
        }

        public Activity(Store store)
        {
            this.store = store;
            var saved = store.Read<List<Day>>("history.json", rows => rows.Count <= 400 &&
                rows.All(row => row != null && row.Period > 0 && row.Period < 3652059 &&
                    row.Milliseconds >= 0) && rows.Select(row => row.Period).Distinct().Count() == rows.Count);
            days = saved?.ToDictionary(row => row.Period, row => row.Milliseconds) ??
                new Dictionary<int, long>();
        }

        public void DayTotal(int period, long milliseconds)
        {
            if (period == 0 || milliseconds < 0) return;
            lock (gate)
            {
                if (days.TryGetValue(period, out long existing) && existing >= milliseconds) return;
                var updated = new Dictionary<int, long>(days) { [period] = milliseconds };
                while (updated.Count > 400) updated.Remove(updated.Keys.Min());
                store.Write("history.json", updated.OrderBy(pair => pair.Key)
                    .Select(pair => new Day { Period = pair.Key, Milliseconds = pair.Value }).ToList());
                days.Clear();
                foreach (var pair in updated) days.Add(pair.Key, pair.Value);
            }
        }

        public void Log(string action)
        {
            // This wall-clock timestamp is diagnostic only. Summary periods use verified time.
            string row = DateTimeOffset.UtcNow.ToString("u", CultureInfo.InvariantCulture) + "  " +
                action.Replace('\r', ' ').Replace('\n', ' ') + Environment.NewLine;
            lock (gate)
            {
                try
                {
                    if (File.Exists(PathName) && new FileInfo(PathName).Length >= LogBytes)
                    {
                        if (File.Exists(Previous)) File.Delete(Previous);
                        File.Move(PathName, Previous);
                    }
                    File.AppendAllText(PathName, row, Encoding.UTF8);
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    // Log failure must not interrupt enforcement. The storage fault is surfaced separately.
                }
            }
        }

        public Reply Read(bool csv, int currentPeriod, long currentPlayed)
        {
            lock (gate)
            {
                var totals = new Dictionary<int, long>(days);
                if (currentPeriod > 0)
                {
                    totals.TryGetValue(currentPeriod, out long prior);
                    totals[currentPeriod] = Math.Max(prior, currentPlayed);
                }
                if (csv)
                {
                    var data = new StringBuilder("record_type,period_date,gameplay_seconds,windows_utc,event\r\n");
                    foreach (var day in totals.OrderBy(pair => pair.Key))
                        data.Append("daily_total,").Append(AsDate(day.Key).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture))
                            .Append(',').Append((day.Value / 1000m).ToString(CultureInfo.InvariantCulture))
                            .Append(",,\r\n");
                    foreach (string line in ReadActivity())
                    {
                        int split = line.IndexOf("  ", StringComparison.Ordinal);
                        if (split < 0) continue;
                        data.Append("activity,,,").Append(CsvCell(line.Substring(0, split))).Append(',')
                            .Append(CsvCell(line.Substring(split + 2))).Append("\r\n");
                    }
                    return new Reply { Csv = data.ToString() };
                }

                var text = new StringBuilder();
                foreach (var day in totals.OrderByDescending(pair => pair.Key).Take(14))
                    Summary(text, AsDate(day.Key).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), day.Value);
                text.AppendLine().AppendLine("Weekly totals (Monday start)");
                foreach (var week in totals.GroupBy(pair =>
                {
                    var date = AsDate(pair.Key);
                    return date.AddDays(-(((int)date.DayOfWeek + 6) % 7));
                }).OrderByDescending(group => group.Key).Take(10))
                    Summary(text, week.Key.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), week.Sum(p => p.Value));
                text.AppendLine().AppendLine("Monthly totals");
                foreach (var month in totals.GroupBy(pair => AsDate(pair.Key).ToString("yyyy-MM",
                    CultureInfo.InvariantCulture)).OrderByDescending(group => group.Key).Take(13))
                    Summary(text, month.Key, month.Sum(p => p.Value));
                text.AppendLine().AppendLine("Activity (Windows UTC timestamps)");
                foreach (string line in ReadActivity()) text.AppendLine(line);
                return new Reply { History = text.ToString() };
            }
        }

        private IEnumerable<string> ReadActivity()
        {
            if (File.Exists(Previous))
                foreach (string line in File.ReadLines(Previous)) yield return line;
            if (File.Exists(PathName))
                foreach (string line in File.ReadLines(PathName)) yield return line;
        }

        private static string CsvCell(string value) => "\"" + value.Replace("\"", "\"\"") + "\"";

        private static DateTime AsDate(int period) => new DateTime(period * TimeSpan.TicksPerDay);

        private static void Summary(StringBuilder text, string label, long ms)
        {
            text.Append(label).Append("  ").Append(ms / 3600000).Append("h ")
                .Append(ms / 60000 % 60).Append("m ").Append(ms / 1000 % 60).AppendLine("s");
        }
    }
}
