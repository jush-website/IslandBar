using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace IslandBar.Services
{
    /// <summary>每天要做的事（會重複出現）：「閱讀 20 頁」目標 20、「運動」目標 1</summary>
    public sealed class DailyGoal
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public string Text { get; set; } = "";
        public int Target { get; set; } = 1;
        /// <summary>每天做到多少（yyyy-MM-dd → 數量）</summary>
        public Dictionary<string, int> Done { get; set; } = new Dictionary<string, int>();
    }

    /// <summary>習慣：每天有沒有做到</summary>
    public sealed class Habit
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public string Name { get; set; } = "";
        public HashSet<string> Days { get; set; } = new HashSet<string>();
    }

    /// <summary>規劃裡排的一段時間</summary>
    public sealed class PlanBlock
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public DateTime Start { get; set; }
        public DateTime End { get; set; }
        public string Title { get; set; } = "";
        /// <summary>顏色名稱：green / blue / orange / pink / purple</summary>
        public string Color { get; set; } = "green";
    }

    /// <summary>
    /// 首頁、目標與習慣、規劃的資料：存在設定資料夾的 planner.json。
    /// 全部只在這台電腦，不上傳。
    /// </summary>
    public sealed class PlannerStore
    {
        public List<DailyGoal> Goals { get; set; } = new List<DailyGoal>();
        public List<Habit> Habits { get; set; } = new List<Habit>();
        public List<PlanBlock> Blocks { get; set; } = new List<PlanBlock>();

        public static event Action Changed;
        private static PlannerStore _instance;
        public static PlannerStore Instance => _instance ??= Load();

        private static string FilePath => Path.Combine(Path.GetDirectoryName(AppSettings.FilePath) ?? "", "planner.json");

        public static string Key(DateTime d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

        // ---------------- 目標 ----------------

        public int DoneOn(DailyGoal g, DateTime d) => g.Done.TryGetValue(Key(d), out int n) ? n : 0;

        public void SetDone(DailyGoal g, DateTime d, int n)
        {
            n = Math.Clamp(n, 0, Math.Max(1, g.Target));
            if (n == 0) g.Done.Remove(Key(d)); else g.Done[Key(d)] = n;
            Save();
        }

        /// <summary>今天的完成度 0~1（每個目標照比例算）</summary>
        public double Progress(DateTime d) =>
            Goals.Count == 0 ? 0 : Goals.Average(g => Math.Min(1.0, DoneOn(g, d) / (double)Math.Max(1, g.Target)));

        public void AddGoal(string text, int target)
        {
            if (string.IsNullOrWhiteSpace(text)) return;
            Goals.Add(new DailyGoal { Text = text.Trim(), Target = Math.Clamp(target, 1, 999) });
            Save();
        }

        public void RemoveGoal(DailyGoal g) { Goals.Remove(g); Save(); }

        // ---------------- 習慣 ----------------

        public bool HabitDone(Habit h, DateTime d) => h.Days.Contains(Key(d));

        public void ToggleHabit(Habit h, DateTime d)
        {
            if (!h.Days.Remove(Key(d))) h.Days.Add(Key(d));
            Save();
        }

        /// <summary>連續幾天（今天還沒做的話從昨天往回算）</summary>
        public int Streak(Habit h, DateTime today)
        {
            var d = HabitDone(h, today) ? today : today.AddDays(-1);
            int n = 0;
            while (HabitDone(h, d)) { n++; d = d.AddDays(-1); }
            return n;
        }

        public void AddHabit(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return;
            Habits.Add(new Habit { Name = name.Trim() });
            Save();
        }

        public void RemoveHabit(Habit h) { Habits.Remove(h); Save(); }

        // ---------------- 規劃 ----------------

        public IEnumerable<PlanBlock> BlocksOn(DateTime d) => Blocks.Where(b => b.Start.Date == d.Date).OrderBy(b => b.Start);

        public void AddBlock(PlanBlock b) { Blocks.Add(b); Save(); }
        public void RemoveBlock(PlanBlock b) { Blocks.Remove(b); Save(); }
        public void Touch() => Save();

        /// <summary>第一次用：放幾個例子（可以刪）</summary>
        public void AddExamples()
        {
            if (Goals.Count == 0)
            {
                Goals.Add(new DailyGoal { Text = "規劃今天要做的事", Target = 1 });
                Goals.Add(new DailyGoal { Text = "專注工作（番茄鐘）", Target = 2 });
                Goals.Add(new DailyGoal { Text = "閱讀 20 頁", Target = 20 });
                Goals.Add(new DailyGoal { Text = "運動", Target = 1 });
            }
            if (Habits.Count == 0)
                foreach (var n in new[] { "運動", "閱讀", "早睡早起", "喝水 8 杯", "睡前不滑手機" }) Habits.Add(new Habit { Name = n });
            Save();
        }

        // ---------------- 存檔 ----------------

        private static PlannerStore Load()
        {
            try
            {
                if (File.Exists(FilePath))
                {
                    var s = JsonSerializer.Deserialize<PlannerStore>(File.ReadAllText(FilePath));
                    if (s != null)
                    {
                        s.Goals ??= new List<DailyGoal>();
                        s.Habits ??= new List<Habit>();
                        s.Blocks ??= new List<PlanBlock>();
                        // 舊的規劃只留 60 天
                        s.Blocks.RemoveAll(b => b.End < DateTime.Today.AddDays(-60));
                        return s;
                    }
                }
            }
            catch (Exception ex) { Log.Write("Planner: 讀檔失敗 " + ex.Message); }
            return new PlannerStore();
        }

        public void Save()
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath) ?? ".");
                File.WriteAllText(FilePath + ".tmp", JsonSerializer.Serialize(this));
                File.Move(FilePath + ".tmp", FilePath, true);
            }
            catch (Exception ex) { Log.Write("Planner: 存檔失敗 " + ex.Message); }
            try { Changed?.Invoke(); } catch { }
        }

        // ---------------- 背景圖：Windows 桌布 ----------------

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern bool SystemParametersInfo(uint action, uint param, System.Text.StringBuilder value, uint winIni);

        public static string WallpaperPath()
        {
            try
            {
                var sb = new System.Text.StringBuilder(520);
                if (SystemParametersInfo(0x0073 /* SPI_GETDESKWALLPAPER */, 520, sb, 0) && File.Exists(sb.ToString())) return sb.ToString();
            }
            catch { }
            string t = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Microsoft", "Windows", "Themes", "TranscodedWallpaper");
            return File.Exists(t) ? t : null;
        }
    }
}
