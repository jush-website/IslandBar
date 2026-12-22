using System;
using System.Runtime.CompilerServices;
using IslandBar.Services;

namespace IslandBar
{
    /// <summary>
    /// 程式進入點。Claude Code 每更新一次狀態列、每完成一個任務，都會開一次 IslandBar.exe（--statusline、--hook），
    /// 這些在這裡就處理完：不載入任何畫面元件，開關一次只要很短的時間，不會拖慢 Claude Code。
    /// </summary>
    internal static class Program
    {
        [STAThread]
        public static void Main(string[] args)
        {
            if (args.Length >= 1 && RunCommand(args)) return;
            // 從安裝程式（msiexec）開起來的會帶著「重新導向防護」，讀不到 junction 後面的 C:\Users\…\.claude：
            // 透過 explorer 重新開一次，變成跟從開始功能表開的一樣
            if (Stability.RelaunchWithoutRedirectionGuard(args)) return;
            RunApp();
        }

        /// <summary>不需要畫面的指令；處理了就傳回 true</summary>
        private static bool RunCommand(string[] args)
        {
            try
            {
                switch (args[0])
                {
                    case "--statusline": HookBridge.RunStatusLine(); return true;                       // 存下額度、輸出一行文字
                    case "--hook": HookBridge.RunClient(args); return true;                             // 把事件轉給正在執行的動態島
                    case "--statusline-install": HookBridge.InstallClaudeStatusLine(); return true;     // 測試／指令列用
                    case "--statusline-uninstall": HookBridge.UninstallClaudeStatusLine(); return true;
                    default: return false;
                }
            }
            catch (Exception ex) { Log.Error("指令 " + args[0], ex); return true; }
        }

        // 分開寫：上面的指令執行時，才不會為了這幾行先把整套畫面元件載進來
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void RunApp()
        {
            var app = new App();
            app.InitializeComponent();
            app.Run();
        }
    }
}
