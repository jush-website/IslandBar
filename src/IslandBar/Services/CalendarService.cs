using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace IslandBar.Services
{
    public sealed class CalEvent
    {
        public DateTime Start { get; set; }   // 本地時間
        public DateTime End { get; set; }
        public string Summary { get; set; } = "";
        public bool AllDay { get; set; }
        public string Color { get; set; }    // 行程顏色（#RRGGBB），沒有就用預設色
        /// <summary>線上會議連結（Google Meet、Teams、Zoom、Webex），沒有就是 null</summary>
        public string MeetingUrl { get; set; }
        /// <summary>會議是哪一種：Meet、Teams、Zoom、Webex</summary>
        public string MeetingKind => MeetingLinks.Kind(MeetingUrl);
    }

    /// <summary>從行程的地點、說明、網址裡找線上會議連結</summary>
    public static class MeetingLinks
    {
        private static readonly System.Text.RegularExpressions.Regex Rx = new System.Text.RegularExpressions.Regex(
            @"https://(?:meet\.google\.com/[a-z]{3,4}-[a-z]{4}-[a-z]{3,4}" +
            @"|teams\.microsoft\.com/(?:l/meetup-join|meet)/[^\s""<>\\]+" +
            @"|teams\.live\.com/meet/[^\s""<>\\]+" +
            @"|(?:[\w-]+\.)?zoom\.us/(?:j|my|w)/[^\s""<>\\]+" +
            @"|[\w-]+\.webex\.com/[^\s""<>\\]+)",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);

        public static string Find(params string[] texts)
        {
            foreach (var t in texts)
            {
                if (string.IsNullOrEmpty(t)) continue;
                var m = Rx.Match(t.Replace("\\n", " ").Replace("\\,", ",").Replace("\\;", ";"));
                if (m.Success) return m.Value.TrimEnd('.', ',', ';', ')', '>');
            }
            return null;
        }

        public static string Kind(string url)
        {
            if (string.IsNullOrEmpty(url)) return null;
            if (url.Contains("meet.google.com")) return "Google Meet";
            if (url.Contains("teams.")) return "Teams";
            if (url.Contains("zoom.us")) return "Zoom";
            if (url.Contains("webex.com")) return "Webex";
            return "會議";
        }
    }

    /// <summary>
    /// 讀 iCal（.ics）網址，例如 Google 日曆「設定 → 整合日曆 → iCal 格式的私人網址」。
    /// 支援時區、全天事件、每日 / 每週 / 每月 / 每年重複（INTERVAL、COUNT、UNTIL、BYDAY）、EXDATE、單次修改（RECURRENCE-ID）。
    /// </summary>
    public sealed class CalendarService
    {
        private static readonly HttpClient Http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        private CancellationTokenSource _cts;

        public List<CalEvent> Events { get; private set; } = new List<CalEvent>();
        public string LastError { get; private set; }
        public event Action Updated;
        public Func<string> UrlProvider { get; set; } = () => "";

        public void Start()
        {
            _cts = new CancellationTokenSource();
            var token = _cts.Token;
            Task.Run(async () =>
            {
                while (!token.IsCancellationRequested)
                {
                    await RefreshAsync();
                    try { await Task.Delay(TimeSpan.FromMinutes(10), token); } catch { }
                }
            });
        }

        public void Stop() => _cts?.Cancel();

        /// <summary>Google 日曆的「公開網址」（…/public/basic.ics）：日曆沒設成公開時抓不到任何行程</summary>
        public static bool IsGooglePublicUrl(string url) =>
            (url ?? "").Contains("calendar.google.com", StringComparison.OrdinalIgnoreCase) &&
            (url ?? "").Contains("/public/", StringComparison.OrdinalIgnoreCase);

        public async Task RefreshAsync()
        {
            var from = DateTime.Now.AddDays(-1);
            var to = DateTime.Now.AddDays(62);
            var all = new List<CalEvent>();
            var errors = new List<string>();

            // iCal 網址
            string url = (UrlProvider() ?? "").Trim();
            if (!string.IsNullOrEmpty(url))
            {
                if (url.StartsWith("webcal://", StringComparison.OrdinalIgnoreCase)) url = "https://" + url.Substring(9);
                try
                {
                    string ics = await Http.GetStringAsync(url);
                    var list = Parse(ics, from, to);
                    Log.Write($"iCal：{list.Count} 個行程");
                    all.AddRange(list);
                }
                catch (Exception ex) { errors.Add("iCal：" + ex.Message); Log.Error("Calendar.iCal", ex); }
            }

            Events = all.OrderBy(e => e.Start).ToList();
            LastError = errors.Count > 0 ? string.Join("；", errors) : null;
            Updated?.Invoke();
        }

        // ================================================================
        //  解析
        // ================================================================

        private sealed class Raw
        {
            public string Uid = "", Summary = "", RRule, Status, Location, Description, Url, Conference;
            public DateTime Start, End;   // 本地時間
            public DateTime Wall;         // 行程自己那個時區的開始時間（重複行程要在原本的時區推算，日光節約時間才不會差一小時）
            public TimeZoneInfo Zone;
            public bool AllDay, HasEnd;
            public DateTime? RecurrenceId;
            public List<DateTime> ExDates = new List<DateTime>();
        }

        public static List<CalEvent> Parse(string ics, DateTime from, DateTime to)
        {
            // 展開折行（下一行開頭是空白 / Tab）
            var lines = new List<string>();
            foreach (var l in ics.Replace("\r\n", "\n").Split('\n'))
            {
                if ((l.StartsWith(" ") || l.StartsWith("\t")) && lines.Count > 0) lines[lines.Count - 1] += l.Substring(1);
                else lines.Add(l);
            }

            var raws = new List<Raw>();
            Raw cur = null;
            foreach (var line in lines)
            {
                if (line == "BEGIN:VEVENT") { cur = new Raw(); continue; }
                if (line == "END:VEVENT") { if (cur != null) raws.Add(cur); cur = null; continue; }
                if (cur == null) continue;
                int colon = ColonAt(line);
                if (colon < 0) continue;
                string head = line.Substring(0, colon), value = line.Substring(colon + 1);
                string prop = head.Split(';')[0].ToUpperInvariant();
                switch (prop)
                {
                    case "UID": cur.Uid = value; break;
                    case "SUMMARY": cur.Summary = Unescape(value); break;
                    case "RRULE": cur.RRule = value; break;
                    case "STATUS": cur.Status = value.ToUpperInvariant(); break;
                    case "LOCATION": cur.Location = value; break;
                    case "DESCRIPTION": cur.Description = value; break;
                    case "URL": cur.Url = value; break;
                    case "X-GOOGLE-CONFERENCE": cur.Conference = value; break;
                    case "DTSTART":
                        cur.Wall = ParseWall(head, value, out cur.AllDay, out cur.Zone);
                        cur.Start = ToLocal(cur.Wall, cur.Zone);
                        break;
                    case "DTEND": cur.End = ParseTime(head, value, out _); cur.HasEnd = true; break;
                    case "RECURRENCE-ID": cur.RecurrenceId = ParseTime(head, value, out _); break;
                    case "EXDATE":
                        foreach (var v in value.Split(',')) cur.ExDates.Add(ParseTime(head, v, out _));
                        break;
                }
            }

            // 開始時間看不懂的不要；其中一筆有問題也不要讓整份行事曆都讀不出來
            raws.RemoveAll(r => r.Start == DateTime.MinValue);
            var result = new List<CalEvent>();
            int bad = 0;
            var overrides = new HashSet<string>(raws.Where(r => r.RecurrenceId.HasValue).Select(r => r.Uid + "|" + r.RecurrenceId.Value.ToString("s")));

            foreach (var r in raws)
            {
                if (r.Status == "CANCELLED") continue;
                try
                {
                    if (!r.HasEnd || r.End < r.Start) r.End = r.AllDay ? r.Start.AddDays(1) : r.Start.AddHours(1);
                    var dur = r.End - r.Start;
                    string meet = MeetingLinks.Find(r.Conference, r.Location, r.Url, r.Description);

                    if (string.IsNullOrEmpty(r.RRule) || r.RecurrenceId.HasValue)
                    {
                        if (r.End >= from && r.Start <= to) result.Add(new CalEvent { Start = r.Start, End = r.End, Summary = r.Summary, AllDay = r.AllDay, MeetingUrl = meet });
                        continue;
                    }

                    foreach (var wall in Expand(r, from.AddDays(-2) - dur, to.AddDays(2)))   // 前後多算兩天：換成本地時間後可能差一天
                    {
                        var start = ToLocal(wall, r.Zone);
                        if (start > to || start + dur < from) continue;
                        if (r.ExDates.Any(x => r.AllDay ? x.Date == start.Date : Math.Abs((x - start).TotalMinutes) < 1)) continue;
                        if (overrides.Contains(r.Uid + "|" + start.ToString("s"))) continue;
                        result.Add(new CalEvent { Start = start, End = start + dur, Summary = r.Summary, AllDay = r.AllDay, MeetingUrl = meet });
                    }
                }
                catch (Exception ex) { if (bad++ == 0) Log.Error("Calendar.Event", ex); }
            }
            if (bad > 0) Log.Write($"行事曆：{bad} 筆看不懂，已略過");
            return result.OrderBy(e => e.Start).ToList();
        }

        /// <summary>
        /// 把重複規則展開成一個一個的開始時間（行程自己的時區）。支援：每天／每週／每月／每年、間隔、次數、結束日、
        /// 星期幾（含「第二個星期二」「最後一個星期五」）、每月幾號（含最後一天）、第幾個（BYSETPOS）、哪幾個月。
        /// </summary>
        private static IEnumerable<DateTime> Expand(Raw r, DateTime from, DateTime to)
        {
            var rule = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var part in r.RRule.Split(';')) { int eq = part.IndexOf('='); if (eq > 0) rule[part.Substring(0, eq).Trim()] = part.Substring(eq + 1).Trim(); }
            string Get(string k) => rule.TryGetValue(k, out var v) ? v : null;
            List<int> Ints(string k) => (Get(k) ?? "").Split(',').Select(x => int.TryParse(x, out int n) ? n : 0).Where(n => n != 0).ToList();

            string freq = (Get("FREQ") ?? "DAILY").ToUpperInvariant();
            int interval = int.TryParse(Get("INTERVAL"), out int ivn) && ivn > 0 ? ivn : 1;
            int? count = int.TryParse(Get("COUNT"), out int cn) ? cn : (int?)null;
            DateTime? until = null;
            if (Get("UNTIL") is string u)
            {
                var w = ParseWall("UNTIL", u, out bool dateOnly, out var uz);
                if (w == DateTime.MinValue) { }                                   // 看不懂就當作沒有結束日
                else if (dateOnly) until = w.AddDays(1).AddTicks(-1);               // 只寫日期＝到那天結束
                else if (uz == null) until = w;
                else until = r.Zone == null ? ToLocal(w, uz)                        // 寫 UTC 時間的，換成行程自己的時區再比
                    : TimeZoneInfo.ConvertTime(DateTime.SpecifyKind(w, DateTimeKind.Unspecified), uz, r.Zone);
            }
            // BYDAY：MO、2TU（第二個星期二）、-1FR（最後一個星期五）
            var byDay = new List<(int nth, DayOfWeek day)>();
            foreach (var d in (Get("BYDAY") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries))
            {
                var t = d.Trim();
                if (t.Length < 2 || DayOf(t.Substring(t.Length - 2)) is not DayOfWeek dow) continue;
                byDay.Add((int.TryParse(t.Substring(0, t.Length - 2), out int nth) ? nth : 0, dow));
            }
            var monthDays = Ints("BYMONTHDAY");
            var setPos = Ints("BYSETPOS");
            var months = Ints("BYMONTH").Where(m => m >= 1 && m <= 12).OrderBy(m => m).ToList();
            var start = r.Wall;
            var time = start.TimeOfDay;

            // 某年某月裡符合規則的日子（由小到大）
            List<int> DaysIn(int year, int month)
            {
                int n = DateTime.DaysInMonth(year, month);
                var days = new List<int>();
                if (monthDays.Count > 0) days.AddRange(monthDays.Select(d => d > 0 ? d : n + 1 + d).Where(d => d >= 1 && d <= n));
                else if (byDay.Count == 0) { if (start.Day <= n) days.Add(start.Day); }   // 31 號、2/29：沒有那一天的月份就跳過
                if (byDay.Count > 0)
                {
                    var match = new List<int>();
                    foreach (var (nth, dow) in byDay)
                    {
                        var all = Enumerable.Range(1, n).Where(d => new DateTime(year, month, d).DayOfWeek == dow).ToList();
                        if (nth == 0) match.AddRange(all);
                        else if (nth > 0 && nth <= all.Count) match.Add(all[nth - 1]);
                        else if (nth < 0 && -nth <= all.Count) match.Add(all[all.Count + nth]);
                    }
                    days = monthDays.Count > 0 ? days.Intersect(match).ToList() : match;
                }
                days = days.Distinct().OrderBy(d => d).ToList();
                if (setPos.Count > 0) days = setPos.Select(p => p > 0 ? p - 1 : days.Count + p).Where(i => i >= 0 && i < days.Count).Select(i => days[i]).Distinct().OrderBy(d => d).ToList();
                return days;
            }

            IEnumerable<DateTime> All()
            {
                switch (freq)
                {
                    case "WEEKLY":
                    {
                        var days = byDay.Count > 0 ? byDay.Select(x => x.day).Distinct().ToList() : new List<DayOfWeek> { start.DayOfWeek };
                        var weekStart = DayOf(Get("WKST") ?? "MO") ?? DayOfWeek.Monday;
                        int Off(DayOfWeek d) => ((int)d - (int)weekStart + 7) % 7;
                        var ws = start.Date.AddDays(-Off(start.DayOfWeek));
                        for (int w = 0; w < 20_000; w += interval)
                            foreach (var d in days.OrderBy(Off)) yield return ws.AddDays(7 * w + Off(d)) + time;
                        break;
                    }
                    case "MONTHLY":
                        for (int m = 0; m < 2400; m += interval)
                        {
                            var first = new DateTime(start.Year, start.Month, 1).AddMonths(m);
                            foreach (int d in DaysIn(first.Year, first.Month)) yield return new DateTime(first.Year, first.Month, d) + time;
                        }
                        break;
                    case "YEARLY":
                        for (int y = 0; y < 200 && start.Year + y < 9999; y += interval)
                            foreach (int m in months.Count > 0 ? months : new List<int> { start.Month })
                                foreach (int d in DaysIn(start.Year + y, m)) yield return new DateTime(start.Year + y, m, d) + time;
                        break;
                    default:   // DAILY
                        for (int i = 0; i < 40_000; i += interval)
                        {
                            var day = start.AddDays(i);
                            if (byDay.Count == 0 || byDay.Any(x => x.day == day.DayOfWeek)) yield return day;
                        }
                        break;
                }
            }

            int produced = 0;
            foreach (var occ in All())
            {
                if (occ < start || months.Count > 0 && !months.Contains(occ.Month)) continue;
                if (occ > to || until.HasValue && occ > until.Value || count.HasValue && produced >= count.Value) yield break;
                produced++;
                if (occ >= from) yield return occ;
            }
        }

        /// <summary>「屬性:值」的冒號在哪（TZID="(UTC+08:00) Taipei" 這種引號裡的不算）</summary>
        private static int ColonAt(string line)
        {
            bool quoted = false;
            for (int i = 0; i < line.Length; i++)
            {
                if (line[i] == '"') quoted = !quoted;
                else if (line[i] == ':' && !quoted) return i;
            }
            return line.IndexOf(':');
        }

        private static DayOfWeek? DayOf(string d) => d.ToUpperInvariant() switch
        {
            "SU" => DayOfWeek.Sunday, "MO" => DayOfWeek.Monday, "TU" => DayOfWeek.Tuesday, "WE" => DayOfWeek.Wednesday,
            "TH" => DayOfWeek.Thursday, "FR" => DayOfWeek.Friday, "SA" => DayOfWeek.Saturday, _ => (DayOfWeek?)null
        };

        private static string Unescape(string s) =>
            s.Replace("\\n", " ").Replace("\\N", " ").Replace("\\,", ",").Replace("\\;", ";").Replace("\\\\", "\\");

        /// <summary>回傳本地時間</summary>
        private static DateTime ParseTime(string head, string value, out bool allDay)
        {
            var wall = ParseWall(head, value, out allDay, out var zone);
            return wall == DateTime.MinValue ? wall : ToLocal(wall, zone);
        }

        private static DateTime ToLocal(DateTime wall, TimeZoneInfo zone)
        {
            if (zone == null) return wall;   // 整天、浮動時間 = 本地時間
            var w = DateTime.SpecifyKind(wall, DateTimeKind.Unspecified);
            if (zone.IsInvalidTime(w)) w = w.AddHours(1);   // 日光節約時間跳過的那一小時，沒有這個時間
            return DateTime.SpecifyKind(TimeZoneInfo.ConvertTime(w, zone, TimeZoneInfo.Local), DateTimeKind.Unspecified);
        }

        /// <summary>照原本寫的時間讀出來，另外傳回它是哪個時區的（null＝整天或沒寫時區）</summary>
        private static DateTime ParseWall(string head, string value, out bool allDay, out TimeZoneInfo zone)
        {
            zone = null;
            value = value.Trim();
            allDay = head.Contains("VALUE=DATE") && !head.Contains("VALUE=DATE-TIME") || value.Length == 8;
            if (allDay && DateTime.TryParseExact(value.Substring(0, Math.Min(8, value.Length)), "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d))
                return d;

            bool utc = value.EndsWith("Z");
            string v = value.TrimEnd('Z');
            if (!DateTime.TryParseExact(v, "yyyyMMdd'T'HHmmss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var t))
                return DateTime.MinValue;
            if (utc) { zone = TimeZoneInfo.Utc; return t; }

            // TZID=Asia/Taipei 之類
            int tzi = head.IndexOf("TZID=", StringComparison.OrdinalIgnoreCase);
            if (tzi >= 0)
            {
                string tzid = head.Substring(tzi + 5).Split(';')[0].Trim('"');
                try { zone = TimeZoneInfo.FindSystemTimeZoneById(tzid); }
                catch
                {
                    try { if (TimeZoneInfo.TryConvertIanaIdToWindowsId(tzid, out var win)) zone = TimeZoneInfo.FindSystemTimeZoneById(win); }
                    catch { }
                }
            }
            return t;
        }
    }
}
