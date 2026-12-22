using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace IslandBar.Services
{
    /// <summary>
    /// GPU 使用率（與工作管理員相同：各引擎類型加總後取最大值）＋ NVIDIA 溫度與顯存。
    /// 在背景執行緒取樣：畫面上看得到時每 2 秒，平常每 6 秒（耗電估算、訓練偵測用）。
    /// 省 CPU 的做法：
    ///   ・使用率、顯示記憶體：用 PDH 一次讀回所有引擎的值（見 PdhQuery）
    ///   ・NVIDIA：直接呼叫驅動程式附的 nvml.dll（以前每 4 秒開兩次 nvidia-smi 程式）；沒有才退回 nvidia-smi
    ///   ・用 GPU 的程式清單：只有 GPU 忙的時候才查
    /// </summary>
    public sealed class GpuService : IGpuInfo
    {
        private PdhQuery _engine, _memory;
        private bool _engineTried, _memoryTried;
        /// <summary>現在有沒有地方正在顯示顯示卡資訊（決定多久取樣一次）</summary>
        public Func<bool> Watching { get; set; }
        private string _smi;
        private IntPtr _nvmlDev;
        private bool _nvml;
        private CancellationTokenSource _cts;

        public double? Usage { get; private set; }
        public int? Temperature { get; private set; }
        public double? VramUsedGb { get; private set; }
        public double? VramTotalGb { get; private set; }
        public bool VramShared { get; private set; }
        /// <summary>顯示卡名稱與功耗（NVIDIA：nvidia-smi）</summary>
        public string Name { get; private set; }
        public double? PowerW { get; private set; }

        /// <summary>正在用 GPU 的程式（NVIDIA：nvidia-smi --query-compute-apps）</summary>
        public List<(string name, double usedMb)> Processes { get; private set; } = new List<(string, double)>();
        private double? _dedicatedTotalGb;

        public void Start()
        {
            string win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            _smi = new[]
            {
                Path.Combine(win, "System32", "nvidia-smi.exe"),
                Path.Combine(pf, "NVIDIA Corporation", "NVSMI", "nvidia-smi.exe")
            }.FirstOrDefault(File.Exists);

            _nvml = NvmlInit();
            if (_nvml) Log.Write("Gpu: 使用 NVML 讀取 NVIDIA 顯示卡資訊");

            _cts = new CancellationTokenSource();
            var token = _cts.Token;
            Task.Run(async () =>
            {
                long nextInfo = 0, nextProcs = 0;
                while (!token.IsCancellationRequested)
                {
                    bool fast = false;
                    try { fast = Watching?.Invoke() ?? true; } catch { }
                    using (Perf.Track("顯示卡取樣（背景）", ui: false))
                    {
                        SampleUsage();
                        long now = Environment.TickCount64;
                        // 溫度、顯示記憶體：看得到時每 4 秒，平常每 12 秒
                        if (now >= nextInfo)
                        {
                            nextInfo = now + (fast ? 3900 : 11_900);
                            if (_nvml) SampleNvml();
                            else if (_smi != null) SampleSmi();
                            else SampleAdapterMemory();
                        }
                        // 用 GPU 的程式（判斷是不是在訓練模型）：GPU 忙的時候才查，每 20 秒一次
                        if (_smi != null && (Usage ?? 0) >= 30) { if (now >= nextProcs) { nextProcs = now + 20_000; SampleSmiProcesses(); } }
                        else if (Processes.Count > 0) Processes = new List<(string, double)>();
                    }
                    try { await Task.Delay(fast ? 2000 : 6000, token); } catch { }
                }
            });
        }

        public void Stop()
        {
            _cts?.Cancel();   // 計數器留給系統在程式結束時收走：取樣的執行緒可能還在用
            if (_nvml) { try { nvmlShutdown(); } catch { } _nvml = false; }
        }

        private void SampleUsage()
        {
            try
            {
                if (!_engineTried)
                {
                    _engineTried = true;
                    _engine = PdhQuery.Open(@"\GPU Engine(*)\Utilization Percentage");
                    if (_engine == null) Log.Write("Gpu: 這台電腦沒有顯示卡使用率的計數器");
                    return;   // 使用率要兩次才算得出來
                }
                if (_engine == null) { Usage = null; return; }
                if (!_engine.Collect()) return;
                // 同一種引擎（3D、影片解碼…）的加起來，取最忙的那一種，跟工作管理員一樣
                _byType.Clear();
                if (!_engine.Read(0, (name, v) =>
                {
                    int idx = name.IndexOf("_engtype_", StringComparison.OrdinalIgnoreCase);
                    string type = idx >= 0 ? name.Substring(idx + 9) : "other";
                    _byType[type] = (_byType.TryGetValue(type, out double cur) ? cur : 0) + v;
                }, skipZero: true)) return;
                Usage = _byType.Count > 0 ? Math.Min(100, _byType.Values.Max()) : 0;
            }
            catch (Exception ex)
            {
                Log.Error("Gpu.Usage", ex);
                Usage = null;
            }
        }

        private readonly Dictionary<string, double> _byType = new Dictionary<string, double>();

        // ---------------- NVIDIA：nvml.dll（驅動程式附的，不用開 nvidia-smi） ----------------

        [StructLayout(LayoutKind.Sequential)] private struct NvmlMemory { public ulong Total, Free, Used; }

        [DllImport("nvml.dll", EntryPoint = "nvmlInit_v2")] private static extern int nvmlInit();
        [DllImport("nvml.dll")] private static extern int nvmlShutdown();
        [DllImport("nvml.dll", EntryPoint = "nvmlDeviceGetHandleByIndex_v2")] private static extern int nvmlDeviceGetHandleByIndex(uint index, out IntPtr device);
        [DllImport("nvml.dll")] private static extern int nvmlDeviceGetTemperature(IntPtr device, int sensor, out uint temp);
        [DllImport("nvml.dll")] private static extern int nvmlDeviceGetMemoryInfo(IntPtr device, out NvmlMemory mem);
        [DllImport("nvml.dll")] private static extern int nvmlDeviceGetPowerUsage(IntPtr device, out uint milliwatts);
        [DllImport("nvml.dll", CharSet = CharSet.Ansi)] private static extern int nvmlDeviceGetName(IntPtr device, StringBuilder name, uint length);

        private bool NvmlInit()
        {
            try
            {
                // 驅動程式把 nvml.dll 放在 System32；舊版在 NVSMI 資料夾
                string nvsmi = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "NVIDIA Corporation", "NVSMI");
                if (!File.Exists(Path.Combine(Environment.SystemDirectory, "nvml.dll")) && File.Exists(Path.Combine(nvsmi, "nvml.dll")))
                    NativeLibrary.TryLoad(Path.Combine(nvsmi, "nvml.dll"), out _);
                if (nvmlInit() != 0) return false;
                if (nvmlDeviceGetHandleByIndex(0, out _nvmlDev) != 0) { nvmlShutdown(); return false; }
                var sb = new StringBuilder(96);
                if (nvmlDeviceGetName(_nvmlDev, sb, 96) == 0) Name = sb.ToString().Replace("NVIDIA ", "").Replace("GeForce ", "");
                return true;
            }
            catch { return false; }   // 沒有 NVIDIA 顯示卡或驅動太舊
        }

        private void SampleNvml()
        {
            try
            {
                if (nvmlDeviceGetTemperature(_nvmlDev, 0, out uint t) == 0) Temperature = (int)t;
                if (nvmlDeviceGetMemoryInfo(_nvmlDev, out var m) == 0 && m.Total > 0)
                {
                    VramUsedGb = m.Used / 1024.0 / 1024 / 1024;
                    VramTotalGb = m.Total / 1024.0 / 1024 / 1024;
                    VramShared = false;
                }
                PowerW = nvmlDeviceGetPowerUsage(_nvmlDev, out uint mw) == 0 ? mw / 1000.0 : (double?)null;
            }
            catch (Exception ex)
            {
                Log.Error("Gpu.Nvml", ex);
                _nvml = false;   // 之後改用 nvidia-smi
            }
        }

        /// <summary>非 NVIDIA：用效能計數器取顯存用量；總量取登錄檔最大的 qwMemorySize（多張獨顯可能不準）</summary>
        private void SampleAdapterMemory()
        {
            try
            {
                if (_dedicatedTotalGb == null)
                {
                    _dedicatedTotalGb = 0;
                    using var cls = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}");
                    if (cls != null)
                    {
                        foreach (var sub in cls.GetSubKeyNames().Where(n => n.StartsWith("0")))
                        {
                            try
                            {
                                using var k = cls.OpenSubKey(sub);
                                object v = k?.GetValue("HardwareInformation.qwMemorySize");
                                double bytes = v is long l ? l : v is byte[] b && b.Length >= 8 ? BitConverter.ToInt64(b, 0) : 0;
                                _dedicatedTotalGb = Math.Max(_dedicatedTotalGb.Value, bytes / 1024 / 1024 / 1024);
                            }
                            catch { }
                        }
                    }
                }

                if (!_memoryTried)
                {
                    _memoryTried = true;
                    _memory = PdhQuery.Open(@"\GPU Adapter Memory(*)\Dedicated Usage", @"\GPU Adapter Memory(*)\Shared Usage");
                }
                if (_memory == null || !_memory.Collect()) return;
                // 每張顯示卡：專用＋共用，取用最多的那一張
                var dedicated = new Dictionary<string, double>();
                double bestDed = 0, bestShared = 0;
                _memory.Read(0, (name, v) => dedicated[name] = v);
                _memory.Read(1, (name, v) =>
                {
                    double d = dedicated.TryGetValue(name, out double x) ? x : 0;
                    if (d + v > bestDed + bestShared) { bestDed = d; bestShared = v; }
                });
                if (bestDed > 0 && _dedicatedTotalGb > 0)
                {
                    VramUsedGb = bestDed / 1024 / 1024 / 1024; VramTotalGb = _dedicatedTotalGb; VramShared = false;
                }
                else
                {
                    // Windows 共用 GPU 記憶體上限 = RAM 的一半
                    var mem = new NativeMethods.MEMORYSTATUSEX { dwLength = (uint)System.Runtime.InteropServices.Marshal.SizeOf<NativeMethods.MEMORYSTATUSEX>() };
                    if (NativeMethods.GlobalMemoryStatusEx(ref mem))
                    {
                        VramUsedGb = bestShared / 1024 / 1024 / 1024; VramTotalGb = mem.ullTotalPhys / 2.0 / 1024 / 1024 / 1024; VramShared = true;
                    }
                }
            }
            catch (Exception ex) { Log.Error("Gpu.AdapterMemory", ex); }
        }

        private void SampleSmiProcesses()
        {
            try
            {
                var psi = new ProcessStartInfo(_smi, "--query-compute-apps=pid,process_name,used_memory --format=csv,noheader,nounits")
                {
                    CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true, StandardOutputEncoding = Encoding.UTF8
                };
                using var p = Process.Start(psi);
                string output = p.StandardOutput.ReadToEnd();
                if (!p.WaitForExit(3000)) { try { p.Kill(); } catch { } }
                var list = new List<(string, double)>();
                foreach (var line in output.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    var parts = line.Split(',').Select(x => x.Trim()).ToArray();
                    if (parts.Length < 3) continue;
                    string name = Path.GetFileNameWithoutExtension(parts[1]);
                    double.TryParse(parts[2], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double mb);
                    list.Add((name, mb));
                }
                Processes = list.OrderByDescending(x => x.Item2).ToList();
            }
            catch { }
        }

        private void SampleSmi()
        {
            try
            {
                var psi = new ProcessStartInfo(_smi, "--query-gpu=temperature.gpu,memory.used,memory.total,name,power.draw --format=csv,noheader,nounits")
                {
                    CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true, StandardOutputEncoding = Encoding.UTF8
                };
                using var p = Process.Start(psi);
                string line = p.StandardOutput.ReadLine() ?? "";
                if (!p.WaitForExit(3000)) { try { p.Kill(); } catch { } }
                var parts = line.Split(',').Select(s => s.Trim()).ToArray();
                if (parts.Length >= 3 &&
                    int.TryParse(parts[0], out int temp) &&
                    double.TryParse(parts[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double used) &&
                    double.TryParse(parts[2], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double total))
                {
                    Temperature = temp;
                    VramUsedGb = used / 1024.0;
                    VramTotalGb = total / 1024.0;
                    if (parts.Length >= 4) Name = parts[3].Replace("NVIDIA ", "").Replace("GeForce ", "");
                    PowerW = parts.Length >= 5 && double.TryParse(parts[4], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double w) ? w : (double?)null;
                }
            }
            catch (Exception ex)
            {
                Log.Error("Gpu.Smi", ex);
                _smi = null;
                Temperature = null;
            }
        }
    }
}
