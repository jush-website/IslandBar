using System;
using System.Collections.Generic;
using System.Linq;
using IslandBar.Services;
using Xunit;

namespace IslandBar.Tests
{
    /// <summary>行事曆（ICS）：重複規則、時區、例外。用月份固定的區間測，跟今天是幾號無關</summary>
    public class CalendarTests
    {
        private static List<CalEvent> Parse(string events, string from, string to) =>
            CalendarService.Parse("BEGIN:VCALENDAR\r\n" + events.Trim().Replace("\r\n", "\n").Replace("\n", "\r\n") + "\r\nEND:VCALENDAR\r\n", DateTime.Parse(from), DateTime.Parse(to));

        private static string Days(IEnumerable<CalEvent> list) => string.Join(" ", list.Select(e => e.Start.ToString("MM/dd")));

        private static List<CalEvent> Rule(string start, string rule, string from = "2026-01-01", string to = "2026-12-31") => Parse($@"
BEGIN:VEVENT
UID:a
SUMMARY:x
DTSTART:{start}
RRULE:{rule}
END:VEVENT", from, to);

        [Fact]
        public void 單次行程()
        {
            var e = Assert.Single(Parse(@"
BEGIN:VEVENT
UID:1
SUMMARY:跟教授開會\, 帶筆電
LOCATION:https://meet.google.com/abc-defg-hij
DTSTART:20260110T140000
DTEND:20260110T153000
END:VEVENT", "2026-01-01", "2026-02-01"));
            Assert.Equal("跟教授開會, 帶筆電", e.Summary);
            Assert.Equal(new DateTime(2026, 1, 10, 14, 0, 0), e.Start);
            Assert.Equal(new DateTime(2026, 1, 10, 15, 30, 0), e.End);
            Assert.Equal("Google Meet", e.MeetingKind);
            Assert.False(e.AllDay);
        }

        [Fact]
        public void 折行的標題會接回來()
        {
            var e = Assert.Single(Parse("BEGIN:VEVENT\nUID:1\nSUMMARY:很長的\n 標題\nDTSTART;VALUE=DATE:20260110\nEND:VEVENT", "2026-01-01", "2026-02-01"));
            Assert.Equal("很長的標題", e.Summary);
            Assert.True(e.AllDay);
            Assert.Equal(TimeSpan.FromDays(1), e.End - e.Start);
        }

        // 每月第二個星期二、最後一個星期五、最後一天：以前都被當成「每月同一天」，日期會錯
        [Theory]
        [InlineData("20260113T100000", "FREQ=MONTHLY;BYDAY=2TU;COUNT=4", "01/13 02/10 03/10 04/14")]
        [InlineData("20260130T100000", "FREQ=MONTHLY;BYDAY=-1FR;COUNT=4", "01/30 02/27 03/27 04/24")]
        [InlineData("20260131T100000", "FREQ=MONTHLY;BYMONTHDAY=-1;COUNT=4", "01/31 02/28 03/31 04/30")]
        [InlineData("20260105T100000", "FREQ=MONTHLY;BYMONTHDAY=5,20;COUNT=4", "01/05 01/20 02/05 02/20")]
        [InlineData("20260101T100000", "FREQ=MONTHLY;BYDAY=MO,TU,WE,TH,FR;BYSETPOS=1;COUNT=3", "01/01 02/02 03/02")]   // 每月第一個上班日
        [InlineData("20260130T100000", "FREQ=MONTHLY;BYDAY=MO,TU,WE,TH,FR;BYSETPOS=-1;COUNT=3", "01/30 02/27 03/31")]
        [InlineData("20260131T100000", "FREQ=MONTHLY;COUNT=3", "01/31 03/31 05/31")]                 // 31 號：沒有 31 號的月份跳過
        [InlineData("20260115T100000", "FREQ=MONTHLY;INTERVAL=3", "01/15 04/15 07/15 10/15")]
        [InlineData("20260511T100000", "FREQ=YEARLY;BYMONTH=5;BYDAY=2SU", "")]                       // 2026 的母親節 5/10 在開始日之前
        [InlineData("20250511T100000", "FREQ=YEARLY;BYMONTH=5;BYDAY=2SU", "05/10")]
        [InlineData("20200229T100000", "FREQ=YEARLY", "")]                                         // 2/29：平年沒有
        public void 每月每年(string start, string rule, string expected) => Assert.Equal(expected, Days(Rule(start, rule)));

        [Theory]
        [InlineData("20260105T090000", "FREQ=WEEKLY;BYDAY=MO,WE,FR;COUNT=5", "01/05 01/07 01/09 01/12 01/14")]
        [InlineData("20260107T090000", "FREQ=WEEKLY;INTERVAL=2;BYDAY=MO,WE;COUNT=4", "01/07 01/19 01/21 02/02")]
        [InlineData("20260104T090000", "FREQ=WEEKLY;INTERVAL=2;WKST=SU;BYDAY=SU,MO;COUNT=4", "01/04 01/05 01/18 01/19")]
        [InlineData("20260106T090000", "FREQ=WEEKLY;UNTIL=20260120", "01/06 01/13 01/20")]            // 結束日當天也算
        [InlineData("20260101T090000", "FREQ=DAILY;INTERVAL=10;COUNT=3", "01/01 01/11 01/21")]
        [InlineData("20260101T090000", "FREQ=DAILY;BYDAY=SA,SU;COUNT=3", "01/03 01/04 01/10")]
        [InlineData("20260101T090000", "FREQ=DAILY;UNTIL=20260103T090000", "01/01 01/02 01/03")]
        public void 每天每週(string start, string rule, string expected) => Assert.Equal(expected, Days(Rule(start, rule)));

        [Fact]
        public void 很久以前開始的每日行程還是算得到今年() =>
            Assert.Equal(31, Rule("20080101T090000", "FREQ=DAILY", "2026-01-01", "2026-01-31 23:59").Count);

        [Fact]
        public void 重複行程跟著原本時區的日光節約時間走()
        {
            // 紐約每週日 09:00：3/8 換成夏令時間，之後的 UTC 時間要早一小時
            var list = Parse(@"
BEGIN:VEVENT
UID:ny
SUMMARY:x
DTSTART;TZID=America/New_York:20260301T090000
RRULE:FREQ=WEEKLY;COUNT=3
END:VEVENT", "2026-02-01", "2026-04-01");
            var utc = new[] { new DateTime(2026, 3, 1, 14, 0, 0), new DateTime(2026, 3, 8, 13, 0, 0), new DateTime(2026, 3, 15, 13, 0, 0) };
            Assert.Equal(utc.Select(u => DateTime.SpecifyKind(u, DateTimeKind.Utc).ToLocalTime().ToString("s")), list.Select(e => e.Start.ToString("s")));
        }

        [Fact]
        public void 台北時區與UTC都換成本地時間()
        {
            var list = Parse(@"
BEGIN:VEVENT
UID:1
SUMMARY:a
DTSTART;TZID=Asia/Taipei:20260110T090000
END:VEVENT
BEGIN:VEVENT
UID:2
SUMMARY:b
DTSTART:20260110T010000Z
END:VEVENT
BEGIN:VEVENT
UID:3
SUMMARY:c
DTSTART;TZID=""Taipei Standard Time"":20260110T090000
END:VEVENT", "2026-01-01", "2026-02-01");
            string expected = new DateTime(2026, 1, 10, 1, 0, 0, DateTimeKind.Utc).ToLocalTime().ToString("s");
            Assert.Equal(3, list.Count);
            Assert.All(list, e => Assert.Equal(expected, e.Start.ToString("s")));
        }

        [Fact]
        public void 刪掉的那次與改時間的那次()
        {
            var list = Parse(@"
BEGIN:VEVENT
UID:a
SUMMARY:週會
DTSTART:20260105T100000
RRULE:FREQ=WEEKLY;COUNT=4
EXDATE:20260112T100000
END:VEVENT
BEGIN:VEVENT
UID:a
SUMMARY:週會（改時間）
RECURRENCE-ID:20260119T100000
DTSTART:20260120T150000
END:VEVENT
BEGIN:VEVENT
UID:a
SUMMARY:週會
STATUS:CANCELLED
RECURRENCE-ID:20260126T100000
DTSTART:20260126T100000
END:VEVENT", "2026-01-01", "2026-02-28");
            Assert.Equal("01/05 01/20", Days(list));
            Assert.Equal("週會（改時間）", list[1].Summary);
        }

        [Fact]
        public void 已經開始還沒結束的重複行程也要出現()
        {
            // 每週一到週五整週的行程，查詢區間從週四開始
            var list = Parse(@"
BEGIN:VEVENT
UID:a
SUMMARY:x
DTSTART;VALUE=DATE:20260105
DTEND;VALUE=DATE:20260110
RRULE:FREQ=WEEKLY;COUNT=2
END:VEVENT", "2026-01-08", "2026-01-11");
            Assert.Equal("01/05", Days(list));
        }

        [Fact]
        public void 其中一筆看不懂不影響其他()
        {
            var list = Parse(@"
BEGIN:VEVENT
UID:bad
SUMMARY:壞掉的
DTSTART:沒有時間
RRULE:FREQ=WEEKLY;WKST=SU
END:VEVENT
BEGIN:VEVENT
UID:odd
SUMMARY:規則怪怪的
DTSTART:20260106T100000
RRULE:FREQ=;INTERVAL=abc;;=;COUNT=1
END:VEVENT
BEGIN:VEVENT
UID:ok
SUMMARY:好的
DTSTART:20260110T100000
END:VEVENT", "2026-01-01", "2026-02-01");
            Assert.Contains(list, e => e.Summary == "好的");
            Assert.DoesNotContain(list, e => e.Summary == "壞掉的");
        }

        [Theory]
        [InlineData("會議連結 https://teams.microsoft.com/l/meetup-join/abc123.", "Teams", "https://teams.microsoft.com/l/meetup-join/abc123")]
        [InlineData("https://us02web.zoom.us/j/123456?pwd=x", "Zoom", "https://us02web.zoom.us/j/123456?pwd=x")]
        [InlineData("https://evil.example/meet.google.com/abc-defg-hij", null, null)]
        public void 會議連結(string text, string kind, string url)
        {
            Assert.Equal(url, MeetingLinks.Find(null, "", text));
            Assert.Equal(kind, MeetingLinks.Kind(MeetingLinks.Find(text)));
        }

        [Fact]
        public void 新增活動的網址()
        {
            var start = new DateTime(2026, 1, 10, 1, 0, 0, DateTimeKind.Utc).ToLocalTime();
            string g = CloudCalendar.NewEventUrl(CloudCalendar.Kind.Google, "開會 & 討論", start, TimeSpan.FromMinutes(30), "");
            Assert.Contains("dates=20260110T010000Z/20260110T013000Z", g);
            Assert.Contains("text=" + Uri.EscapeDataString("開會 & 討論"), g);
            Assert.Equal(CloudCalendar.Kind.OutlookWork, CloudCalendar.Detect("https://outlook.office365.com/owa/calendar/x/calendar.ics"));
        }
    }
}
