// 划词翻译 HuaciTranslator v1.1
// 选中文字 -> 点浮动“译”按钮 或 按热键 -> 谷歌 / DeepSeek / 千问 中英互译 -> 鼠标旁浮窗显示
// v1.1：修复剪贴板、发音、长文翻译和翻译框的问题；取词、拖框、识字更快；失败可重试；配置保存后自动生效
// v1.0：首个公开发布版（音标与发音、通义千问、静默模式、框选翻译 / 截图识字，MIT 许可证）
// v0.3：修复偶发闪退（剪贴板只备份安全格式；全局错误兜底 + error.log；崩溃后自动重启；鼠标监听定期重挂）
// 只用 .NET Framework 4.x 自带的库，用 Windows 自带的 csc.exe 编译（C# 5 语法）。

using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Net;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Security;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: System.Reflection.AssemblyTitle("HuaciTranslator")]
[assembly: System.Reflection.AssemblyVersion("1.1.0.0")]

namespace HuaciTranslator
{
    static class Program
    {
        [DllImport("user32.dll")] static extern bool SetProcessDPIAware();
        [DllImport("user32.dll")] static extern bool SetProcessDpiAwarenessContext(IntPtr ctx);
        [DllImport("shcore.dll")] static extern int SetProcessDpiAwareness(int value);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern int RegisterApplicationRestart(string args, int flags);

        static Mutex mutex;
        static int restarting;
        static bool wasRestarted;
        static readonly DateTime startedAt = DateTime.UtcNow;

        // 按“每个显示器各自的缩放”工作：多屏缩放比例不同时，鼠标坐标和窗口坐标才是同一套（物理像素）
        static void MakeDpiAware()
        {
            try { if (SetProcessDpiAwarenessContext(new IntPtr(-4) /*PER_MONITOR_AWARE_V2*/)) return; } catch { }
            try { if (SetProcessDpiAwareness(2 /*PER_MONITOR*/) == 0) return; } catch { }
            try { SetProcessDPIAware(); } catch { }
        }

        [STAThread]
        static void Main(string[] args)
        {
            bool restarted = args.Length > 0 && args[0] == "--restarted";
            wasRestarted = restarted;
            bool created = false;
            // 自动重启时旧进程可能还没完全退出，多等一会儿
            for (int i = 0; i < (restarted ? 50 : 1); i++)
            {
                try { mutex = new Mutex(true, "HuaciTranslator_SingleInstance", out created); }
                catch (AbandonedMutexException) { created = true; }
                if (created) break;
                mutex.Dispose(); mutex = null;
                Thread.Sleep(100);
            }
            if (!created)
            {
                if (!restarted) MessageBox.Show("划词翻译已经在运行了，请看右下角托盘图标。", "划词翻译");
                return;
            }

            // 兜底：任何没接住的错误都记日志；界面线程的错误忽略后继续运行，不再退出
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += delegate(object s, ThreadExceptionEventArgs e) { Log.Error("界面线程", e.Exception); };
            AppDomain.CurrentDomain.UnhandledException += delegate(object s, UnhandledExceptionEventArgs e)
            {
                Log.Error("致命错误", e.ExceptionObject as Exception);
                RestartSelf();
            };
            TaskScheduler.UnobservedTaskException += delegate(object s, UnobservedTaskExceptionEventArgs e)
            {
                Log.Error("后台任务", e.Exception);
                e.SetObserved();
            };
            // 万一是系统层面的崩溃（上面接不住），让 Windows 自动把程序重新拉起来（运行满 60 秒后生效）
            try { RegisterApplicationRestart("--restarted", 0); } catch { }

            MakeDpiAware();
            ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072; // TLS 1.2
            ServicePointManager.Expect100Continue = false;      // 发送正文前不多等一次来回
            ServicePointManager.UseNagleAlgorithm = false;
            ServicePointManager.DefaultConnectionLimit = 8;     // 默认同一网站只能同时开 2 个连接，连着查几个词，后面的就要排队
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            TrayApp app;
            try { app = new TrayApp(restarted); }
            catch (Exception ex)
            {
                // 启动阶段就出错，重启多少次都一样：说明原因后退出
                Log.Error("启动", ex);
                MessageBox.Show("划词翻译启动失败：" + ex.Message, "划词翻译", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }
            Application.Run(app);
            try { mutex.ReleaseMutex(); } catch { }
        }

        public static void RestartSelf()
        {
            if (Interlocked.Exchange(ref restarting, 1) == 1) return;
            try { mutex.ReleaseMutex(); } catch { }
            // 刚自动重启完又崩溃：再重启也一样，停下来，免得没完没了
            if (wasRestarted && (DateTime.UtcNow - startedAt).TotalSeconds < 15) return;
            try { Process.Start(Application.ExecutablePath, "--restarted"); } catch { }
        }
    }

    // ---------------------------------------------------------------- 错误日志（程序目录下 error.log，超过 512KB 自动清空）
    static class Log
    {
        static readonly object gate = new object();
        public static string FilePath { get { return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "error.log"); } }

        public static void Error(string where, Exception ex) { Write(where, (ex == null ? "(未知错误)" : ex.ToString()) + "\r\n"); }

        // 意料之中的小问题（比如有道没有这个词的录音）：只记一行
        public static void Note(string where, string what) { Write(where, what); }

        static void Write(string where, string what)
        {
            try
            {
                lock (gate)
                {
                    FileInfo fi = new FileInfo(FilePath);
                    if (fi.Exists && fi.Length > 512 * 1024) fi.Delete();
                    File.AppendAllText(FilePath,
                        DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " [" + where + "] v1.1\r\n" + what + "\r\n", new UTF8Encoding(false));
                }
            }
            catch { }
        }
    }

    // ---------------------------------------------------------------- 配置
    class Config
    {
        public string ApiKey = "";
        public string BaseUrl = "https://api.deepseek.com";
        public string Model = "deepseek-flash";
        public string Hotkey = "Ctrl+Alt+T";
        public string SpeakHotkey = "F3";           // 朗读快捷键（只在翻译框打开时生效）
        public string RegionHotkey = "Alt+Q";  // 框选翻译快捷键
        public bool RegionOverlay = true;           // 框选翻译：true = 译文原地盖在截图上；false = 显示在翻译框里
        public string Engine = "google";        // google | ai（用优先级最高、已填 Key 的 AI）
        public string QwenKey = "";
        public string QwenBaseUrl = "https://dashscope.aliyuncs.com/compatible-mode/v1";
        public string QwenModel = "qwen-plus";
        public List<string> AiPriority = new List<string>(AiIds);   // AI 优先级，前面的优先

        public static readonly string[] AiIds = { "deepseek", "qwen" };
        public static string AiName(string id) { return id == "qwen" ? "千问" : id == "deepseek" ? "DeepSeek" : "谷歌"; }
        public string KeyOf(string id) { return id == "qwen" ? QwenKey : id == "deepseek" ? ApiKey : ""; }

        // 已填 Key 的 AI 里优先级最高的那个；一个都没填返回 null
        public string ActiveAi
        {
            get { foreach (string id in AiPriority) if (KeyOf(id).Length > 0) return id; return null; }
        }

        // 实际用的引擎：选了 AI 但一个 Key 都没填时，退回谷歌
        public string EffectiveEngine { get { return Engine == "google" ? "google" : (ActiveAi ?? "google"); } }
        public bool SelectionButton = true;
        public bool Fallback = true;            // 谷歌连不上时自动改用 AI（需已填 Key）
        public int MaxChars = 4000;
        public bool WordMode = true;
        public bool Phonetic = true;            // 英文单词/短语显示音标和发音按钮
        public int FontSize = 11;
        public bool LockPosition = false;       // 翻译框锁定在固定位置
        public bool Silent = false;             // 静默模式：暂停划词和热键，不弹任何东西
        public int LockX = int.MinValue, LockY = int.MinValue;  // 锁定位置（物理像素，虚拟桌面坐标）

        public bool HasLockPoint { get { return LockX != int.MinValue && LockY != int.MinValue; } }

        public static bool Writable = true;     // 程序所在的文件夹能不能写（放在 Program Files 里就不能）

        // 所有设置拼成一串，用来判断配置文件的内容有没有变（只在内存里比较，不输出）
        public string Signature
        {
            get
            {
                return string.Join("\n", new string[] {
                    ApiKey, BaseUrl, Model, Hotkey, SpeakHotkey, RegionHotkey, RegionOverlay.ToString(), Engine, QwenKey, QwenBaseUrl, QwenModel,
                    string.Join(",", AiPriority.ToArray()), SelectionButton.ToString(), Fallback.ToString(), MaxChars.ToString(), WordMode.ToString(),
                    Phonetic.ToString(), FontSize.ToString(), LockPosition.ToString(), Silent.ToString(), LockX.ToString(), LockY.ToString() });
            }
        }

        public static string Dir { get { return AppDomain.CurrentDomain.BaseDirectory; } }
        public static string FilePath { get { return Path.Combine(Dir, "config.ini"); } }

        static bool Bool(string v) { v = v.ToLowerInvariant(); return v == "1" || v == "true" || v == "yes" || v == "on"; }

        public bool FromFile;        // 真的读到了配置文件（没有被占用、也不是正在保存的空文件）

        public static Config Load()
        {
            Config c = new Config();
            string[] all = new string[0];
            for (int i = 0; i < 5 && File.Exists(FilePath); i++)
            {
                // 文件正被记事本保存或被杀毒软件扫描时会短暂打不开，稍等重试，不再因此闪退
                try { all = File.ReadAllLines(FilePath, Encoding.UTF8); c.FromFile = all.Length > 0; break; }
                catch (IOException) { Thread.Sleep(50); }
                catch (UnauthorizedAccessException) { break; }
            }
            {
                foreach (string raw in all)
                {
                    string line = raw.Trim();
                    if (line.Length == 0 || line.StartsWith("#") || line.StartsWith(";") || line.StartsWith("[")) continue;
                    int eq = line.IndexOf('=');
                    if (eq <= 0) continue;
                    string k = line.Substring(0, eq).Trim().ToLowerInvariant();
                    string v = line.Substring(eq + 1).Trim();
                    int n;
                    switch (k)
                    {
                        case "api_key": c.ApiKey = v; break;
                        case "base_url": if (v.Length > 0) c.BaseUrl = v.TrimEnd('/'); break;
                        case "model": if (v.Length > 0) c.Model = v; break;
                        case "hotkey": c.Hotkey = v; break;
                        case "speak_hotkey": c.SpeakHotkey = v; break;
                        case "region_hotkey": c.RegionHotkey = v; break;
                        case "region_mode": c.RegionOverlay = v.ToLowerInvariant() != "popup"; break;
                        case "engine": c.Engine = v.ToLowerInvariant().StartsWith("google") || v.Length == 0 ? "google" : "ai"; break;
                        case "qwen_api_key": c.QwenKey = v; break;
                        case "qwen_base_url": if (v.Length > 0) c.QwenBaseUrl = v.TrimEnd('/'); break;
                        case "qwen_model": if (v.Length > 0) c.QwenModel = v; break;
                        case "ai_priority":
                        {
                            List<string> order = new List<string>();
                            foreach (string part in v.ToLowerInvariant().Split(new char[] { ',', '，', ' ', '>' }, StringSplitOptions.RemoveEmptyEntries))
                            {
                                string id = part.StartsWith("deep") ? "deepseek" : (part.StartsWith("qwen") || part == "千问" || part == "通义千问") ? "qwen" : null;
                                if (id != null && !order.Contains(id)) order.Add(id);
                            }
                            foreach (string id in AiIds) if (!order.Contains(id)) order.Add(id);
                            c.AiPriority = order;
                            break;
                        }
                        case "selection_button": c.SelectionButton = Bool(v); break;
                        case "fallback": c.Fallback = Bool(v); break;
                        case "max_chars": if (int.TryParse(v, out n) && n > 0) c.MaxChars = n; break;
                        case "word_mode": c.WordMode = Bool(v); break;
                        case "phonetic": c.Phonetic = Bool(v); break;
                        case "font_size": if (int.TryParse(v, out n) && n >= 8 && n <= 30) c.FontSize = n; break;
                        case "lock_position": c.LockPosition = Bool(v); break;
                        case "silent": c.Silent = Bool(v); break;
                        case "lock_x": if (int.TryParse(v, out n)) c.LockX = n; break;
                        case "lock_y": if (int.TryParse(v, out n)) c.LockY = n; break;
                    }
                }
            }
            if (c.ApiKey.Length == 0 || c.ApiKey.StartsWith("在这里"))
            {
                string env = Environment.GetEnvironmentVariable("DEEPSEEK_API_KEY");
                c.ApiKey = string.IsNullOrEmpty(env) ? "" : env.Trim();
            }
            if (c.QwenKey.Length == 0 || c.QwenKey.StartsWith("在这里"))
            {
                string env = Environment.GetEnvironmentVariable("DASHSCOPE_API_KEY");
                c.QwenKey = string.IsNullOrEmpty(env) ? "" : env.Trim();
            }
            return c;
        }

        // 修改（或追加）配置文件里的一项，保留其他内容和注释
        public static void Set(string key, string value)
        {
            for (int i = 0; i < 5; i++)
            {
                try { SetOnce(key, value); return; }
                catch (IOException) { Thread.Sleep(50); }
                catch (Exception ex) { Writable = false; Log.Error("写配置", ex); return; }
            }
        }

        static void SetOnce(string key, string value)
        {
            EnsureFile();
            List<string> lines = new List<string>(File.ReadAllLines(FilePath, Encoding.UTF8));
            bool done = false;
            for (int i = 0; i < lines.Count; i++)
            {
                string t = lines[i].Trim();
                int eq = t.IndexOf('=');
                if (t.StartsWith("#") || eq <= 0) continue;
                if (t.Substring(0, eq).Trim().ToLowerInvariant() == key) { lines[i] = key + " = " + value; done = true; break; }
            }
            if (!done) { lines.Add(""); lines.Add(key + " = " + value); }
            File.WriteAllLines(FilePath, lines.ToArray(), new UTF8Encoding(true));
        }

        public static void EnsureFile()
        {
            if (File.Exists(FilePath)) return;
            string tpl =
                "# 划词翻译 配置文件（改完保存就自动生效，不用重启程序）\r\n" +
                "\r\n" +
                "# 翻译引擎：google（免费，无需 Key）或 ai（用下面优先级最高、已填 Key 的 AI）\r\n" +
                "engine = google\r\n" +
                "\r\n" +
                "# DeepSeek API Key，在 https://platform.deepseek.com/api_keys 创建，形如 sk-xxxx（只用谷歌可以不填）\r\n" +
                "api_key = 在这里填入你的Key\r\n" +
                "\r\n" +
                "# 选中文字后，在鼠标旁显示一个“译”按钮（1 开，0 关）\r\n" +
                "selection_button = 1\r\n" +
                "\r\n" +
                "# 热键（留空则不用热键）：Ctrl / Alt / Shift / Win 加字母、数字或 F1~F12，例如 Ctrl+Alt+T\r\n" +
                "hotkey = Ctrl+Alt+T\r\n" +
                "\r\n" +
                "# 朗读快捷键（留空则不用）：只在翻译框打开、且有音标时生效，英式、美式依次各读一遍。翻译框有焦点时按空格也行\r\n" +
                "speak_hotkey = F3\r\n" +
                "\r\n" +
                "# 框选翻译快捷键（留空则不用）：按下后拖框选一块屏幕区域，识别其中的文字再翻译\r\n" +
                "# 默认 Alt+Q 会占用 Office 里 Alt+Q（搜索）的功能；不想要可以改成 Alt+W、Alt+` 或 Ctrl+Alt+R 等\r\n" +
                "region_hotkey = Alt+Q\r\n" +
                "# 框选翻译的显示方式：overlay = 译文直接盖在原文位置上（保留表格等排版）；popup = 显示在翻译框里\r\n" +
                "region_mode = overlay\r\n" +
                "\r\n" +
                "# 谷歌连不上时，自动改用 AI（需要至少填了一个 AI 的 Key）\r\n" +
                "fallback = 1\r\n" +
                "\r\n" +
                "# DeepSeek 模型：deepseek-flash（便宜快速，推荐）或 deepseek-v4-pro（更强，更贵）\r\n" +
                "model = deepseek-flash\r\n" +
                "base_url = https://api.deepseek.com\r\n" +
                "\r\n" +
                "# 单次最多翻译多少字\r\n" +
                "max_chars = 4000\r\n" +
                "\r\n" +
                "# 选中单个英文单词时，显示词典式释义（1 开，0 关）\r\n" +
                "word_mode = 1\r\n" +
                "\r\n" +
                "# 选中英文单词或短语时，显示英/美音标和发音按钮（1 开，0 关）\r\n" +
                "phonetic = 1\r\n" +
                "\r\n" +
                "# 浮窗字号\r\n" +
                "font_size = 11\r\n" +
                "\r\n" +
                "# 翻译框锁定在固定位置（1 开，0 关）。一般不用手改：拖动翻译框后点框上的「锁定」即可\r\n" +
                "lock_position = 0\r\n" +
                "\r\n" +
                "# 静默模式（1 开，0 关）：暂停划词翻译和热键，托盘图标变橙色。一般在托盘图标右键菜单里切换\r\n" +
                "silent = 0\r\n";
            // 放在没有写入权限的文件夹里时，用默认设置照常运行，由界面提示用户换个位置
            try { File.WriteAllText(FilePath, tpl + QwenBlock, new UTF8Encoding(true)); }
            catch (Exception ex) { Writable = false; Log.Error("创建配置", ex); }
        }

        const string QwenBlock =
                "\r\n" +
                "# ---- 通义千问（阿里云百炼）\r\n" +
                "# API Key 在 https://bailian.console.aliyun.com 创建，形如 sk-xxxx（不用千问可以不填）\r\n" +
                "qwen_api_key = \r\n" +
                "# 模型：qwen-plus（推荐）、qwen-flash（更便宜更快）、qwen-max（更强，更贵）\r\n" +
                "qwen_model = qwen-plus\r\n" +
                "# 国际站（新加坡）的 Key 要把地址换成 https://dashscope-intl.aliyuncs.com/compatible-mode/v1\r\n" +
                "qwen_base_url = https://dashscope.aliyuncs.com/compatible-mode/v1\r\n" +
                "\r\n" +
                "# AI 优先级：填了多个 Key 时，翻译框只显示排在最前面的那个。例：qwen, deepseek 表示千问优先\r\n" +
                "ai_priority = deepseek, qwen\r\n";

        // 老配置文件里没有千问的设置项，补到文件末尾，方便直接填写
        public static void EnsureQwenBlock()
        {
            try
            {
                if (!File.Exists(FilePath)) return;
                string all = File.ReadAllText(FilePath, Encoding.UTF8);
                if (all.Contains("qwen_api_key")) return;
                File.AppendAllText(FilePath, QwenBlock, new UTF8Encoding(false));
            }
            catch (Exception ex) { Log.Error("补充千问配置", ex); }
        }
    }

    // ---------------------------------------------------------------- 热键
    class HotkeyWindow : NativeWindow, IDisposable
    {
        [DllImport("user32.dll")] static extern bool RegisterHotKey(IntPtr hWnd, int id, uint mods, uint vk);
        [DllImport("user32.dll")] static extern bool UnregisterHotKey(IntPtr hWnd, int id);
        const int WM_HOTKEY = 0x0312;
        const int ID = 0x5A11;
        bool registered;
        public event EventHandler Pressed;

        public HotkeyWindow() { CreateHandle(new CreateParams()); }

        // 返回 null 表示成功，否则返回错误说明
        public string Register(string spec)
        {
            Unregister();
            uint mods; uint vk; string err;
            if (!Parse(spec, out mods, out vk, out err)) return err;
            mods |= 0x4000; // MOD_NOREPEAT
            if (!RegisterHotKey(Handle, ID, mods, vk))
                return "热键 " + spec + " 被其他软件占用了，请在配置里换一个。";
            registered = true;
            return null;
        }

        public void Unregister()
        {
            if (registered) { UnregisterHotKey(Handle, ID); registered = false; }
        }

        static bool Parse(string spec, out uint mods, out uint vk, out string err)
        {
            mods = 0; vk = 0; err = null;
            foreach (string p0 in spec.Split('+'))
            {
                string p = p0.Trim().ToUpperInvariant();
                if (p == "CTRL" || p == "CONTROL") mods |= 0x2;
                else if (p == "ALT") mods |= 0x1;
                else if (p == "SHIFT") mods |= 0x4;
                else if (p == "WIN") mods |= 0x8;
                else if (p.Length == 1 && ((p[0] >= 'A' && p[0] <= 'Z') || (p[0] >= '0' && p[0] <= '9'))) vk = p[0];
                else if (p.StartsWith("F") && p.Length <= 3)
                {
                    int f;
                    if (int.TryParse(p.Substring(1), out f) && f >= 1 && f <= 12) vk = (uint)(0x70 + f - 1);
                }
                else if (p == "SPACE") vk = 0x20;
                else if (p == "`" || p == "OEM3") vk = 0xC0;
            }
            if (vk == 0) { err = "热键格式看不懂：" + spec + "（例：Ctrl+Alt+T）"; return false; }
            if (mods == 0 && !(vk >= 0x70 && vk <= 0x7B)) { err = "热键至少要带一个 Ctrl/Alt/Shift/Win：" + spec; return false; }
            return true;
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_HOTKEY && m.WParam.ToInt32() == ID && Pressed != null) Pressed(this, EventArgs.Empty);
            base.WndProc(ref m);
        }

        public void Dispose() { Unregister(); DestroyHandle(); }
    }

    // ---------------------------------------------------------------- 取选中文字
    static class SelectionGrabber
    {
        [DllImport("user32.dll")] static extern short GetAsyncKeyState(int vk);
        [DllImport("user32.dll")] static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);
        [DllImport("user32.dll")] static extern uint MapVirtualKey(uint code, uint mapType);
        [DllImport("user32.dll")] static extern uint GetClipboardSequenceNumber();
        [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
        const uint KEYUP = 0x2, EXTENDED = 0x1;

        // 带上硬件扫描码：有些软件按扫描码认键，扫描码为 0 时会漏掉 Ctrl
        static void Key(byte vk, bool up)
        {
            keybd_event(vk, (byte)MapVirtualKey(vk, 0 /*MAPVK_VK_TO_VSC*/), (up ? KEYUP : 0) | (vk == 0x2D ? EXTENDED : 0), UIntPtr.Zero);
        }

        // 这些窗口用 Ctrl+Insert 复制，不用 Ctrl+C：
        // 命令行里没选中文字时，Ctrl+C 的意思是“中断正在运行的程序”；Word 忙的时候可能把 Ctrl+C 当成打了个字母 c，替换掉选中的单词
        static readonly HashSet<string> Terminals = new HashSet<string>(new string[] {
            "ConsoleWindowClass", "CASCADIA_HOSTING_WINDOW_CLASS", "mintty", "PuTTY", "VirtualConsoleClass"
        });

        static byte CopyKey(IntPtr window)
        {
            string cls = Win.ClassOf(window);
            bool insert = Terminals.Contains(cls) || (cls == "OpusApp" && Win.ProcessOf(window) == "winword");   // WPS 的窗口类名也叫 OpusApp，它照旧用 Ctrl+C
            return insert ? (byte)0x2D : (byte)0x43;
        }

        static bool Down(int vk) { return (GetAsyncKeyState(vk) & 0x8000) != 0; }

        // 用 Alt+某键 做热键时：那个键被本程序拿走了，前台软件只看到“按下 Alt 又松开”，会以为要打开菜单栏
        //（记事本、Word 会亮出菜单，下一个按键就被菜单吃掉）。趁 Alt 还按着补发一个没有用处的按键，就不会这样了
        public static void MaskAltRelease()
        {
            if (Down(0x12) && !Down(0x11)) { keybd_event(0xE8, 0, 0, UIntPtr.Zero); keybd_event(0xE8, 0, KEYUP, UIntPtr.Zero); }
        }

        static bool AnyModifierDown()
        {
            return Down(0x10) || Down(0x11) || Down(0x12) || Down(0x5B) || Down(0x5C);
        }

        // 只备份这些常见、安全的格式。v0.2 会把剪贴板里所有格式（图元文件、Office 私有格式、
        // 虚拟文件等）都读一遍，读到某些格式时会在系统底层崩溃，导致整个程序直接消失。
        static readonly string[] SafeFormats =
        {
            DataFormats.UnicodeText, DataFormats.Text, DataFormats.Rtf, DataFormats.Html,
            DataFormats.CommaSeparatedValue, DataFormats.FileDrop, DataFormats.Bitmap,
            "Preferred DropEffect"      // 区分“剪切”和“复制”文件，不带上的话剪切的文件会变成复制
        };

        [HandleProcessCorruptedStateExceptions, SecurityCritical]
        static IDataObject Backup()
        {
            for (int i = 0; i < 5; i++)
            {
                try
                {
                    IDataObject src = Clipboard.GetDataObject();
                    if (src == null) return null;
                    DataObject copy = new DataObject();
                    int count = 0;
                    foreach (string f in SafeFormats)
                    {
                        try
                        {
                            if (!src.GetDataPresent(f, false)) continue;
                            object o = src.GetData(f, false);
                            if (o != null) { copy.SetData(f, false, o); count++; }
                        }
                        catch (Exception ex) { Log.Error("备份剪贴板 " + f, ex); }
                    }
                    if (count == 0) return null;
                    // 还原的内容不再进 Win+V 历史：它原来就在历史里；密码管理器特意标了“不要记录”的密码，更不能因为还原而被记下来
                    foreach (string f in new string[] { "ExcludeClipboardContentFromMonitorProcessing", "CanIncludeInClipboardHistory", "CanUploadToCloudClipboard" })
                        copy.SetData(f, false, new MemoryStream(new byte[4]));
                    return copy;
                }
                catch (ExternalException) { Thread.Sleep(30); }
                catch (Exception ex) { Log.Error("备份剪贴板", ex); return null; }
            }
            return null;
        }

        [HandleProcessCorruptedStateExceptions, SecurityCritical]
        static void Restore(IDataObject data)
        {
            for (int i = 0; i < 5; i++)
            {
                try
                {
                    if (data == null) Clipboard.Clear();
                    else Clipboard.SetDataObject(data, true, 3, 50);
                    return;
                }
                catch (Exception) { Thread.Sleep(30); }
            }
        }

        static string TryGetText()
        {
            try { return Clipboard.ContainsText() ? Clipboard.GetText() : null; }
            catch (ExternalException) { return null; }
        }

        static Task restoring;      // 上一次取词后，剪贴板还没还原完

        // 在 UI 线程调用
        public static async Task<string> GrabAsync()
        {
            if (restoring != null) await restoring;
            // 等用户松开热键（否则 Ctrl+C 会变成 Ctrl+Alt+C）
            for (int i = 0; i < 75 && AnyModifierDown(); i++) await Task.Delay(20);
            if (AnyModifierDown())
            {
                // 还按着就强制抬起，避免组合键串味
                foreach (byte vk in new byte[] { 0x12, 0x10, 0x5B, 0x5C })
                    if (Down(vk)) keybd_event(vk, 0, KEYUP, UIntPtr.Zero);
            }

            DateTimeOffset began = DateTimeOffset.Now;
            IDataObject saved = Backup();
            // 用系统的“剪贴板改动次数”判断复制有没有成功，不用先把剪贴板清空：
            // 什么都没选中时，用户剪贴板里的东西（包括 Excel 单元格这类没法完整备份的）原封不动
            uint seq = GetClipboardSequenceNumber();
            byte copyKey = CopyKey(GetForegroundWindow());

            // 模拟 Ctrl+C。以前四个按键一口气发出去，有些软件（实时查询按键状态的）处理到 C 时
            // Ctrl 已经抬起，收到的就是普通的 c，会把选中的单词替换成 c。
            // 现在按键之间留出间隔，并且一直按住 Ctrl，直到复制完成或等够时间再抬起。
            string text = null;
            bool ctrlHeld = true;
            Key(0x11, false);                               // Ctrl down
            try
            {
                await Task.Delay(30);
                Key(copyKey, false);
                await Task.Delay(30);
                Key(copyKey, true);
                Stopwatch w = Stopwatch.StartNew();
                while (w.ElapsedMilliseconds < 800)
                {
                    await Task.Delay(10);
                    if (ctrlHeld && w.ElapsedMilliseconds >= 100) { Key(0x11, true); ctrlHeld = false; }   // 约 100ms 后抬起 Ctrl，不影响用户后续打字
                    // 剪贴板没变就不去打开它：免得挡住正在往里写的软件，也不会把原来的内容误当成选中的文字
                    if (GetClipboardSequenceNumber() == seq) continue;
                    text = TryGetText();
                    if (!string.IsNullOrEmpty(text)) break;
                }
            }
            finally { if (ctrlHeld) Key(0x11, true); }      // 无论如何都要抬起 Ctrl
            if (GetClipboardSequenceNumber() != seq) restoring = RestoreLater(saved, text, began);   // 先把文字交出去翻译，剪贴板随后还原
            return text;
        }

        static async Task RestoreLater(IDataObject saved, string text, DateTimeOffset began)
        {
            try
            {
                await Task.Delay(30);                       // 等对方软件把其余格式写完
                Restore(saved);
                if (!string.IsNullOrEmpty(text)) ClipHistory.Forget(text, began);
            }
            catch (Exception ex) { Log.Error("还原剪贴板", ex); }
        }
    }

    // ---------------------------------------------------------------- Win+V 剪贴板历史
    // 取词时模拟的复制会在历史里留一条，而历史最多只存 25 条：查 25 个词，用户自己复制过的东西就全被挤掉了。
    // 所以取完词把这一条从历史里删掉。
    static class ClipHistory
    {
        public static void Forget(string text, DateTimeOffset since)
        {
            try { Run(text, since); } catch { }             // Windows 10 1809 以前没有剪贴板历史
        }

        static string Norm(string s) { return s.Replace("\r", "").Trim(); }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        static async void Run(string text, DateTimeOffset since)
        {
            try
            {
                if (!Windows.ApplicationModel.DataTransfer.Clipboard.IsHistoryEnabled()) return;
                foreach (int wait in new int[] { 150, 400, 1000 })      // 系统记录历史会慢一点
                {
                    await Task.Delay(wait);
                    Windows.ApplicationModel.DataTransfer.ClipboardHistoryItemsResult r =
                        await ScreenOcr.Await(Windows.ApplicationModel.DataTransfer.Clipboard.GetHistoryItemsAsync());
                    if (r.Status != Windows.ApplicationModel.DataTransfer.ClipboardHistoryItemsResultStatus.Success) return;
                    for (int i = 0; i < r.Items.Count && i < 3; i++)
                    {
                        Windows.ApplicationModel.DataTransfer.ClipboardHistoryItem it = r.Items[i];
                        if (it.Timestamp < since.AddSeconds(-1) || !it.Content.Contains("Text")) continue;    // 只删这次取词留下的
                        if (Norm(await ScreenOcr.Await(it.Content.GetTextAsync())) != Norm(text)) continue;
                        Windows.ApplicationModel.DataTransfer.Clipboard.DeleteItemFromHistory(it);
                        return;
                    }
                }
            }
            catch { }                                       // 清理不了不影响翻译
        }
    }

    // ---------------------------------------------------------------- 翻译引擎
    class Job
    {
        public Action<string> OnDelta;
        public Action<string> OnError;
        public Action OnDone;
        public Action<string> OnSource;   // 谷歌识别出的原文语言（如 ms、id、en）
        public Func<bool> Cancelled;
        public Action<int> OnLine;        // 框选翻译：AI 已经返回了几行（显示进度用）

        readonly List<HttpWebRequest> requests = new List<HttpWebRequest>();
        bool aborted;

        public HttpWebRequest Track(HttpWebRequest r)
        {
            lock (requests) { if (!aborted) { requests.Add(r); return r; } }
            r.Abort();
            return r;
        }

        // 翻译框关了或换了引擎：马上断开，不让用不着的请求占着连接
        public void Abort()
        {
            HttpWebRequest[] all;
            lock (requests) { aborted = true; all = requests.ToArray(); requests.Clear(); }
            foreach (HttpWebRequest r in all) try { r.Abort(); } catch { }
        }
    }

    static class Translator
    {
        static bool IsCjk(char ch)
        {
            return (ch >= '一' && ch <= '鿿') || (ch >= '㐀' && ch <= '䶿') || (ch >= '豈' && ch <= '﫿');
        }

        // true = 译成英文；false = 译成中文
        public static bool ToEnglish(string s)
        {
            int cjk = 0, latin = 0;
            foreach (char ch in s)
            {
                if (IsCjk(ch)) cjk++;
                else if ((ch >= 'a' && ch <= 'z') || (ch >= 'A' && ch <= 'Z')) latin++;
            }
            if (cjk == 0) return false;
            return cjk * 3 >= latin;
        }

        // 马来语常用虚词/邮件常用词（英文里基本不会出现）
        static readonly HashSet<string> MalayWords = new HashSet<string>(new string[] {
            "yang","dan","untuk","dengan","ini","itu","tidak","adalah","ialah","kepada","dalam","akan","telah","sudah",
            "boleh","saya","kami","kita","anda","mereka","pada","oleh","dari","daripada","atau","juga","bagi","sila",
            "terima","kasih","encik","puan","tuan","murid","pelajar","sekolah","ibu","bapa","penjaga","mesyuarat","cuti",
            "tarikh","masa","maklumat","makluman","sebarang","segala","semua","setiap","sahaja","sebagai","iaitu","bahawa",
            "jika","kerana","tetapi","serta","belum","perlu","mohon","harap","pertanyaan","berikut","ke","di","ada","hari",
            "minggu","bulan","tahun","kelas","guru","waktu","sebelum","selepas","antara","tersebut","diminta","dimaklumkan",
            "hendaklah","adakah","bagaimana","kenapa","mengapa","apa","siapa","bila","mana","sini","sana","lagi",
            "kerjasama","perhatian","sekian","pihak","jabatan","kementerian","pendidikan","peperiksaan","keputusan"
        });

        // 粗略判断是不是马来语：拉丁字母文本里马来语常用词占比够高
        public static bool IsMalay(string s)
        {
            List<string> words = new List<string>();
            StringBuilder w = new StringBuilder();
            foreach (char ch in s + " ")
            {
                if ((ch >= 'a' && ch <= 'z') || (ch >= 'A' && ch <= 'Z')) w.Append(char.ToLowerInvariant(ch));
                else if (w.Length > 0) { words.Add(w.ToString()); w.Length = 0; }
            }
            if (words.Count == 0) return false;
            int hits = 0;
            foreach (string x in words) if (MalayWords.Contains(x)) hits++;
            if (words.Count <= 2) return hits == words.Count;
            return hits >= 2 && hits * 5 >= words.Count;
        }

        public static bool IsSingleWord(string s)
        {
            string t = s.Trim();
            if (t.Length == 0 || t.Length > 40) return false;
            foreach (char ch in t)
                if (!((ch >= 'a' && ch <= 'z') || (ch >= 'A' && ch <= 'Z') || ch == '-' || ch == '\'')) return false;
            return true;
        }

        // 选单词时常会带上旁边的标点，如 “library,” 或 “(library)”：去掉后还是英文单词/短语，就按单词处理（才有词典释义和音标）
        public static string CleanWord(string s)
        {
            string t = s.Trim().Replace('’', '\'').Replace('‘', '\'');
            t = t.TrimStart(' ', '"', '“', '”', '\'', '(', '[', '{', '<', '（', '【', '《', '「').TrimEnd(' ', '"', '“', '”', '\'', ')', ']', '}', '>', '）', '】', '》', '」', ',', '.', ';', ':', '!', '?', '，', '。', '；', '：', '！', '？', '、', '…');
            return Phonetics.Eligible(t) ? t : s;
        }

        // ---------- 提前建好到翻译服务器的加密连接。新建一次要 0.3~1 秒，等真正翻译时就不用再等
        static readonly Dictionary<string, DateTime> lastUse = new Dictionary<string, DateTime>();

        static bool RecentlyUsed(string engine, bool mark)
        {
            lock (lastUse)
            {
                DateTime t;
                bool recent = lastUse.TryGetValue(engine, out t) && (DateTime.UtcNow - t).TotalSeconds < 40;   // 闲置太久服务器会断开
                if (mark) lastUse[engine] = DateTime.UtcNow;
                return recent;
            }
        }

        // 只建立连接，不发送任何选中的文字
        public static void Warm(Config cfg)
        {
            string engine = cfg.EffectiveEngine;
            WarmOne(cfg, engine);
            if (engine == "google" && GoogleDown && cfg.Fallback && cfg.ActiveAi != null) WarmOne(cfg, cfg.ActiveAi);
        }

        static void WarmOne(Config cfg, string engine)
        {
            if (RecentlyUsed(engine, true)) return;
            string host = engine == "google" ? "https://translate.googleapis.com/generate_204" : engine == "qwen" ? cfg.QwenBaseUrl : cfg.BaseUrl;
            ThreadPool.QueueUserWorkItem(delegate
            {
                try
                {
                    HttpWebRequest req = (HttpWebRequest)WebRequest.Create(engine == "google" ? new Uri(host) : new Uri(new Uri(host), "/"));
                    req.Method = "HEAD";
                    req.UserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64)";
                    req.Timeout = 6000;
                    using (WebResponse resp = req.GetResponse()) { }
                    if (engine == "google") googleDownUntil = DateTime.MinValue;
                }
                catch (WebException ex)
                {
                    // 没带 Key、也没指定要做什么，服务器回 401 或 404 是正常的：连接已经建好了
                    if (ex.Response != null) { ex.Response.Close(); if (engine == "google") googleDownUntil = DateTime.MinValue; }
                    else { lock (lastUse) lastUse.Remove(engine); if (engine == "google") NoteGoogle(ex); }
                }
                catch { }
            });
        }

        // 谷歌刚刚连不上：接下来 3 分钟直接用 AI，不再每次都先干等 8 秒
        static DateTime googleDownUntil = DateTime.MinValue;
        public static bool GoogleDown { get { return DateTime.UtcNow < googleDownUntil; } }

        static void NoteGoogle(WebException ex)
        {
            if (ex.Status == WebExceptionStatus.RequestCanceled) return;    // 是我们自己取消的
            if (ex.Response == null) googleDownUntil = DateTime.UtcNow.AddMinutes(3);
        }

        public static void Run(Config cfg, string engine, string text, bool toEnglish, bool malay, bool wordMode, Job job)
        {
            try
            {
                RecentlyUsed(engine, true);
                if (engine == "deepseek" || engine == "qwen") Chat(cfg, engine, text, toEnglish, malay, wordMode, job);
                else { Google(text, toEnglish, malay, wordMode, job); googleDownUntil = DateTime.MinValue; }
                RecentlyUsed(engine, true);
            }
            catch (WebException ex)
            {
                if (engine == "google") NoteGoogle(ex);
                job.OnError(engine == "google" ? DescribeGoogleError(ex) : DescribeAiError(engine, ex));
            }
            catch (Exception ex)
            {
                job.OnError("出错了：" + ex.Message);
            }
        }

        // ---------- 谷歌（免费网页接口，无需 Key）
        static void Google(string text, bool toEnglish, bool malay, bool wordMode, Job job)
        {
            JavaScriptSerializer js = new JavaScriptSerializer();
            string tl = toEnglish ? "en" : "zh-CN";
            string sl = malay ? "ms" : "auto";
            // 译成中文、但原文里夹着中文（框选截图时很常见）：自动识别会判成“已经是中文”而原样返回，所以指定源语言为英文
            if (!toEnglish && !malay)
                foreach (char ch in text) if (IsCjk(ch)) { sl = "en"; break; }
            string head = "https://translate.googleapis.com/translate_a/single?client=gtx&sl=" + sl + "&tl=" + tl +
                          "&dt=t" + (wordMode ? "&dt=bd" : "") + "&dj=1&ie=UTF-8&oe=UTF-8&q=";
            // 长文切成几段同时翻，再按顺序输出
            List<Piece> chunks = Chunk(text, 1800);
            Task<string>[] bodies = new Task<string>[chunks.Count];
            SemaphoreSlim slots = new SemaphoreSlim(4);
            for (int i = 0; i < chunks.Count && chunks.Count > 1; i++)
            {
                if (chunks[i].Text.Trim().Length == 0) continue;
                string url = head + Uri.EscapeDataString(chunks[i].Text);
                bodies[i] = Task.Run(delegate { slots.Wait(); try { return GoogleFetch(url, job); } finally { slots.Release(); } });
                bodies[i].ContinueWith(delegate(Task<string> t) { Exception seen = t.Exception; }, TaskContinuationOptions.OnlyOnFaulted);   // 前面一段出错时，后面的错误不用再报
            }
            for (int ci = 0; ci < chunks.Count; ci++)
            {
                if (job.Cancelled()) return;
                if (chunks[ci].Text.Trim().Length == 0) { job.OnDelta(chunks[ci].Cont ? "" : "\n" + chunks[ci].Text.Trim(' ')); continue; }   // 只有空行，不用翻
                string body = bodies[ci] == null ? GoogleFetch(head + Uri.EscapeDataString(chunks[ci].Text), job) : bodies[ci].GetAwaiter().GetResult();
                if (body.TrimStart().StartsWith("<"))
                    throw new Exception("谷歌暂时限制了访问（请求太频繁），过一会再试，或换用 AI 翻译。");

                Dictionary<string, object> o = js.DeserializeObject(body) as Dictionary<string, object>;
                if (o == null) throw new Exception("谷歌返回了看不懂的内容。");
                if (ci == 0 && job.OnSource != null && o.ContainsKey("src")) job.OnSource(o["src"] as string);
                StringBuilder sb = new StringBuilder();
                IList sentences = o.ContainsKey("sentences") ? o["sentences"] as IList : null;
                if (sentences != null)
                    foreach (object so in sentences)
                    {
                        Dictionary<string, object> s = so as Dictionary<string, object>;
                        if (s != null && s.ContainsKey("trans")) sb.Append(s["trans"] as string);
                    }

                if (wordMode && o.ContainsKey("dict"))
                {
                    IList dict = o["dict"] as IList;
                    if (dict != null && dict.Count > 0)
                    {
                        sb.Append("\n");
                        int shown = 0;
                        foreach (object eo in dict)
                        {
                            Dictionary<string, object> e = eo as Dictionary<string, object>;
                            if (e == null || !e.ContainsKey("terms")) continue;
                            IList terms = e["terms"] as IList;
                            if (terms == null) continue;
                            List<string> ts = new List<string>();
                            foreach (object t in terms) { if (ts.Count >= 5) break; ts.Add(t as string); }
                            string pos = e.ContainsKey("pos") ? e["pos"] as string : "";
                            sb.Append("\n").Append(PosAbbr(pos)).Append(string.Join("；", ts.ToArray()));
                            if (++shown >= 4) break;
                        }
                    }
                }
                // 同一段话被切开的，译文直接接上；原来就换行的，译文也换行
                job.OnDelta((ci == 0 ? "" : !chunks[ci].Cont ? "\n" : toEnglish ? " " : "") + sb.ToString());
            }
            job.OnDone();
        }

        static string GoogleFetch(string url, Job job)
        {
            HttpWebRequest req = job.Track((HttpWebRequest)WebRequest.Create(url));
            req.UserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64)";
            req.Timeout = 8000;
            req.ReadWriteTimeout = 15000;
            using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
            using (StreamReader sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                return sr.ReadToEnd();
        }

        static string PosAbbr(string pos)
        {
            switch ((pos ?? "").ToLowerInvariant())
            {
                case "noun": return "n. ";
                case "verb": return "v. ";
                case "adjective": return "adj. ";
                case "adverb": return "adv. ";
                case "preposition": return "prep. ";
                case "pronoun": return "pron. ";
                case "conjunction": return "conj. ";
                case "interjection": return "int. ";
                case "abbreviation": return "abbr. ";
                case "": return "";
                default: return pos + ". ";
            }
        }

        class Piece
        {
            public string Text;
            public bool Cont;      // 和前一块原本是同一行（太长才切开的）
            public Piece(string text, bool cont) { Text = text; Cont = cont; }
        }

        // 切块，避免网址过长：先按行，一行太长就在句子结尾处切，不把句子拦腰切断
        static List<Piece> Chunk(string text, int max)
        {
            List<Piece> r = new List<Piece>();
            StringBuilder cur = null;           // 正在攒的一块，null = 还没开始
            bool curCont = false;
            foreach (string line in text.Replace("\r\n", "\n").Split('\n'))
            {
                string l = line;
                bool cont = false;
                while (l.Length > max)
                {
                    if (cur != null) { r.Add(new Piece(cur.ToString(), curCont)); cur = null; }
                    int cut = CutAt(l, max);
                    r.Add(new Piece(l.Substring(0, cut), cont));
                    l = l.Substring(cut);
                    cont = true;
                }
                if (cur != null && cur.Length + l.Length + 1 > max) { r.Add(new Piece(cur.ToString(), curCont)); cur = null; }
                if (cur == null) { cur = new StringBuilder(); curCont = cont; }
                else cur.Append('\n');
                cur.Append(l);
            }
            if (cur != null) r.Add(new Piece(cur.ToString(), curCont));
            return r;
        }

        // 在 max 以内找最靠后的合适切点：句子结尾 > 逗号 > 空格 > 硬切
        static int CutAt(string l, int max)
        {
            for (int i = max - 1; i >= max / 2; i--)
                if ("。！？；!?;".IndexOf(l[i]) >= 0 || (l[i] == '.' && i + 1 < l.Length && l[i + 1] == ' ')) return i + 1;
            for (int i = max - 1; i >= max / 2; i--) if ("，、,：:".IndexOf(l[i]) >= 0) return i + 1;
            for (int i = max - 1; i >= max / 2; i--) if (char.IsWhiteSpace(l[i])) return i + 1;
            return char.IsHighSurrogate(l[max - 1]) ? max - 1 : max;
        }

        static string DescribeGoogleError(WebException ex)
        {
            HttpWebResponse r = ex.Response as HttpWebResponse;
            if (r != null && (int)r.StatusCode == 429) return "谷歌暂时限制了访问（请求太频繁），过一会再试，或换用 AI 翻译。";
            if (r != null) return "谷歌翻译返回错误 " + (int)r.StatusCode + "，可以先换用 AI 翻译。";
            return "连不上谷歌翻译。国内网络一般要开代理（并开启“系统代理”）才能用，或者换用 AI 翻译（在配置里填 DeepSeek 或千问的 Key）。";
        }

        // ---------- 一次翻译多段（框选翻译用：每个表格单元格、标题各是一段）。失败返回 null 并给出 error
        public static string[] TranslateList(Config cfg, string engine, List<string> items, bool toEnglish, bool malay, Job outer, out string error)
        {
            error = null;
            try
            {
                RecentlyUsed(engine, true);
                if (engine == "deepseek" || engine == "qwen") return ChatList(cfg, engine, items, toEnglish, malay, outer);
                string[] res = GoogleList(items, toEnglish, malay, outer);
                googleDownUntil = DateTime.MinValue;
                return res;
            }
            catch (WebException ex)
            {
                if (engine == "google") NoteGoogle(ex);
                error = engine == "google" ? DescribeGoogleError(ex) : DescribeAiError(engine, ex);
            }
            catch (Exception ex) { error = "出错了：" + ex.Message; }
            return null;
        }

        // 借用外面那个 Job（可以随时取消），把输出收集成一整段
        static string Collect(Job outer, Action<Job> run)
        {
            StringBuilder sb = new StringBuilder();
            int lines = 0;
            outer.OnDelta = delegate(string d)
            {
                sb.Append(d);
                int n = 0;
                foreach (char ch in d) if (ch == '\n') n++;
                if (n > 0 && outer.OnLine != null) outer.OnLine(lines += n);
            };
            outer.OnDone = delegate { };
            outer.OnError = delegate(string e) { throw new Exception(e); };
            run(outer);
            return sb.ToString();
        }

        static string[] GoogleList(List<string> items, bool toEnglish, bool malay, Job outer)
        {
            // 每段一行，一次发出去；谷歌会保留换行，按行拆回来
            string all = Collect(outer, delegate(Job j) { Google(string.Join("\n", items.ToArray()), toEnglish, malay, false, j); });
            string[] parts = all.Replace("\r", "").Split('\n');
            if (parts.Length == items.Count)
            {
                for (int i = 0; i < parts.Length; i++) parts[i] = parts[i].Trim();
                return parts;
            }
            // 行数对不上就一段一段翻
            string[] res = new string[items.Count];
            for (int i = 0; i < items.Count; i++)
            {
                string one = items[i];
                res[i] = Collect(outer, delegate(Job j) { Google(one, toEnglish, malay, false, j); }).Replace("\n", " ").Trim();
            }
            return res;
        }

        static string[] ChatList(Config cfg, string engine, List<string> items, bool toEnglish, bool malay, Job outer)
        {
            string system = toEnglish
                ? "You are a professional translator. Each input line is a separate piece of text taken from a screenshot (a table cell, heading or paragraph) and starts with its number, like \"3. \". Translate every line into natural, concise English. Output exactly one line per input line, in the same order, each starting with the same number and \". \". Never merge, split or skip lines. Output nothing else."
                : "你是专业翻译。输入的每一行是从截图里识别出的一段独立文字（表格单元格、标题或段落），行首有编号，例如“3. ”。" +
                  (malay ? "原文是马来语（可能夹杂英文）。" : "") +
                  "把每一行翻译成自然、简洁的简体中文。输出的行数必须和输入相同、顺序相同，每行以相同的编号和“. ”开头。不要合并、拆分或跳过任何一行，专有名词和缩写保持原样，不要输出其他内容。";
            StringBuilder input = new StringBuilder();
            for (int i = 0; i < items.Count; i++) input.Append(i + 1).Append(". ").Append(items[i].Replace("\n", " ")).Append('\n');
            string all = Collect(outer, delegate(Job j) { ChatWith(cfg, engine, system, input.ToString(), j); });
            string[] res = new string[items.Count];
            foreach (string raw in all.Replace("\r", "").Split('\n'))
            {
                string line = raw.Trim();
                int k = 0;
                while (k < line.Length && char.IsDigit(line[k])) k++;
                if (k == 0 || k >= line.Length || ".．、:：)）".IndexOf(line[k]) < 0) continue;
                int n;
                if (!int.TryParse(line.Substring(0, k), out n) || n < 1 || n > items.Count) continue;
                res[n - 1] = line.Substring(k + 1).Trim();
            }
            return res;
        }

        // ---------- AI 翻译：DeepSeek / 千问（都是 OpenAI 兼容接口，流式）
        static string SystemPrompt(bool toEnglish, bool malay, bool wordMode)
        {
            if (wordMode && malay)
                return "你是马来语-汉语词典。用户给出一个马来语单词，请用简洁中文输出：第一行为词根（如有前后缀变化），之后每行一个“词性. 释义”，最多4行，最后给1个简短例句及中文翻译。不要输出其他内容。";
            if (wordMode)
                return "你是英汉词典。用户给出一个英文单词，请用简洁中文输出：每行一个“词性. 释义”，最多4行，最后给1个简短例句及中文翻译。不要输出其他内容。";
            if (toEnglish)
                return "You are a professional translator. Translate the user's text into natural, fluent English. Output only the translation, with no explanations, notes or quotation marks. Keep the original line breaks and formatting. Leave code, URLs and proper nouns as they are.";
            if (malay)
                return "你是专业翻译。用户给出的是马来语文本（可能夹杂英文），请翻译成自然、通顺的简体中文。只输出译文，不要解释、不要加引号或注释。保留原文的换行和格式，代码、网址、人名、机构名等专有名词保持原样。";
            return "你是专业翻译。把用户给出的文本翻译成自然、通顺的简体中文。只输出译文，不要解释、不要加引号或注释。保留原文的换行和格式，代码、网址和专有名词保持原样。";
        }

        static void Chat(Config cfg, string engine, string text, bool toEnglish, bool malay, bool wordMode, Job job)
        {
            ChatWith(cfg, engine, SystemPrompt(toEnglish, malay, wordMode), text, job);
        }

        static void ChatWith(Config cfg, string engine, string system, string text, Job job)
        {
            bool qwen = engine == "qwen";
            JavaScriptSerializer js = new JavaScriptSerializer();
            js.MaxJsonLength = int.MaxValue;
            Dictionary<string, object> body = new Dictionary<string, object>();
            body["model"] = qwen ? cfg.QwenModel : cfg.Model;
            body["stream"] = true;
            if (qwen)
            {
                body["enable_thinking"] = false;  // 翻译不需要思考模式，关掉更快更省
            }
            else
            {
                body["temperature"] = 1.3;  // DeepSeek 文档对翻译场景建议 1.3
                Dictionary<string, object> thinking = new Dictionary<string, object>();
                thinking["type"] = "disabled";  // 翻译不需要思考模式，关掉更快更省
                body["thinking"] = thinking;
            }
            body["messages"] = new object[] { Msg("system", system), Msg("user", text) };
            byte[] payload = Encoding.UTF8.GetBytes(js.Serialize(body));

            HttpWebRequest req = job.Track((HttpWebRequest)WebRequest.Create((qwen ? cfg.QwenBaseUrl : cfg.BaseUrl) + "/chat/completions"));
            req.Method = "POST";
            req.ContentType = "application/json";
            req.Accept = "text/event-stream";
            req.Headers["Authorization"] = "Bearer " + cfg.KeyOf(engine);
            req.Timeout = 30000;
            req.ReadWriteTimeout = 60000;
            req.ContentLength = payload.Length;
            using (Stream rs = req.GetRequestStream()) rs.Write(payload, 0, payload.Length);

            using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
            using (StreamReader sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
            {
                string line;
                while ((line = sr.ReadLine()) != null)
                {
                    if (job.Cancelled()) return;
                    if (!line.StartsWith("data:")) continue;
                    string data = line.Substring(5).Trim();
                    if (data == "[DONE]") break;
                    string piece = ExtractDelta(js, data);
                    if (!string.IsNullOrEmpty(piece)) job.OnDelta(piece);
                }
            }
            job.OnDone();
        }

        static Dictionary<string, object> Msg(string role, string content)
        {
            Dictionary<string, object> m = new Dictionary<string, object>();
            m["role"] = role; m["content"] = content;
            return m;
        }

        static string ExtractDelta(JavaScriptSerializer js, string json)
        {
            try
            {
                Dictionary<string, object> o = js.DeserializeObject(json) as Dictionary<string, object>;
                if (o == null || !o.ContainsKey("choices")) return null;
                IList choices = o["choices"] as IList;
                if (choices == null || choices.Count == 0) return null;
                Dictionary<string, object> c0 = choices[0] as Dictionary<string, object>;
                if (c0 == null || !c0.ContainsKey("delta")) return null;
                Dictionary<string, object> delta = c0["delta"] as Dictionary<string, object>;
                if (delta == null || !delta.ContainsKey("content")) return null;
                return delta["content"] as string;
            }
            catch { return null; }
        }

        static string DescribeAiError(string engine, WebException ex)
        {
            string name = Config.AiName(engine);
            HttpWebResponse r = ex.Response as HttpWebResponse;
            if (r == null)
            {
                if (ex.Status == WebExceptionStatus.Timeout) return "连接 " + name + " 超时，请检查网络。";
                return "连不上 " + name + "：" + ex.Message;
            }
            int code = (int)r.StatusCode;
            string detail = "";
            try { using (StreamReader sr = new StreamReader(r.GetResponseStream(), Encoding.UTF8)) detail = sr.ReadToEnd(); } catch { }
            if (detail.Length > 300) detail = detail.Substring(0, 300);
            if (engine == "qwen")
            {
                if (code == 401) return "千问 API Key 无效（401）。请在「编辑配置」里检查 qwen_api_key；国际站的 Key 还要把 qwen_base_url 换成国际站地址。";
                if (code == 429) return "千问请求太频繁（429），稍等一下再试。";
                if (detail.Contains("Arrearage")) return "千问账户欠费，请到阿里云百炼控制台充值。";
                if (detail.Contains("model_not_found") || detail.Contains("Model not exist")) return "千问模型名不对，请检查配置里的 qwen_model（例如 qwen-plus）。";
                return "千问返回错误 " + code + "：" + detail;
            }
            switch (code)
            {
                case 401: return "DeepSeek API Key 无效（401）。请在托盘菜单「编辑配置」里检查 api_key。";
                case 402: return "DeepSeek 账户余额不足（402），请到 platform.deepseek.com 充值。";
                case 429: return "DeepSeek 请求太频繁（429），稍等一下再试。";
                default: return "DeepSeek 返回错误 " + code + "：" + detail;
            }
        }
    }

    // ---------------------------------------------------------------- 外观
    // ---------------------------------------------------------------- 音标与发音（有道词典免费接口）
    static class Phonetics
    {
        // 适合查音标的：英文单词或不超过 3 个词的短语
        public static bool Eligible(string s)
        {
            string t = s.Trim();
            if (t.Length == 0 || t.Length > 40) return false;
            int words = 1;
            for (int i = 0; i < t.Length; i++)
            {
                char ch = t[i];
                if (ch == ' ') { if (i > 0 && t[i - 1] != ' ') words++; continue; }
                if (!((ch >= 'a' && ch <= 'z') || (ch >= 'A' && ch <= 'Z') || ch == '-' || ch == '\'')) return false;
            }
            return words <= 3;
        }

        public class Entry
        {
            public string Uk, Us;     // 音标，没有就是 null
            public string Word;       // 词典里的标准写法（Stochastic → stochastic，NASA → NASA），取录音要用它
        }

        // 查不到这个词返回 null
        public static Entry Lookup(string q)
        {
            string url = "https://dict.youdao.com/jsonapi_s?doctype=json&jsonversion=4&q=" + Uri.EscapeDataString(q.Trim());
            HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
            req.UserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64)";
            req.Timeout = 6000;
            req.ReadWriteTimeout = 8000;
            string body;
            using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
            using (StreamReader sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                body = sr.ReadToEnd();
            Dictionary<string, object> o = new JavaScriptSerializer().DeserializeObject(body) as Dictionary<string, object>;
            if (o == null || !o.ContainsKey("simple")) return null;
            Dictionary<string, object> simple = o["simple"] as Dictionary<string, object>;
            IList words = simple != null && simple.ContainsKey("word") ? simple["word"] as IList : null;
            Dictionary<string, object> w = words != null && words.Count > 0 ? words[0] as Dictionary<string, object> : null;
            if (w == null) return null;
            Entry en = new Entry();
            en.Word = w.ContainsKey("return-phrase") ? w["return-phrase"] as string : null;
            if (string.IsNullOrEmpty(en.Word)) en.Word = null;
            else if (Letters(en.Word) != Letters(q)) return null;      // 有道偶尔会答非所问（查 don't 返回别的词），不能拿来用
            en.Uk = First(w, "ukphone"); en.Us = First(w, "usphone");
            if (en.Uk == null && en.Us == null) en.Uk = en.Us = First(w, "phone");
            return en;
        }

        static string Letters(string s)
        {
            StringBuilder b = new StringBuilder();
            foreach (char ch in s) if (char.IsLetter(ch)) b.Append(char.ToLowerInvariant(ch));
            return b.ToString();
        }

        // 句首大写的单词还原成小写再取录音（有道按词条存：Stochastic 会报错或给出合成音，stochastic 才是词典录音）；IT、NASA 这类缩写不动
        public static string Plain(string s)
        {
            return s.Length <= 5 && s.ToUpperInvariant() == s ? s : s.ToLowerInvariant();
        }

        // 有的词有两种读法（如 ˈlaɪbrəri; ˈlaɪbri），只取第一种
        static string First(Dictionary<string, object> w, string key)
        {
            string v = w.ContainsKey(key) ? w[key] as string : null;
            if (string.IsNullOrEmpty(v)) return null;
            int i = v.IndexOf(';');
            if (i > 0) v = v.Substring(0, i);
            v = v.Trim();
            return v.Length == 0 ? null : v;
        }
    }

    static class Speaker
    {
        [DllImport("winmm.dll", CharSet = CharSet.Unicode)]
        static extern int mciSendString(string command, StringBuilder ret, int retLen, IntPtr callback);

        static int seq;
        static object sapi;
        static string CacheDir { get { return Path.Combine(Path.GetTempPath(), "HuaciTranslator-voice"); } }

        const string CachePrefix = "v2_";

        // 清理自己的录音缓存：旧版存的（首字母大写的词，存的可能是合成音）和两个月没更新的
        static void CleanCache()
        {
            try
            {
                if (!Directory.Exists(CacheDir)) return;
                foreach (string f in Directory.GetFiles(CacheDir))
                    if (!Path.GetFileName(f).StartsWith(CachePrefix) || File.GetLastWriteTimeUtc(f) < DateTime.UtcNow.AddDays(-60))
                        try { File.Delete(f); } catch { }
            }
            catch { }
        }

        // 播放全在这个线程里做：第一次打开音频要 0.4 秒左右，放在界面线程里会让翻译框和鼠标一起卡住
        static readonly System.Collections.Concurrent.BlockingCollection<Action> work = new System.Collections.Concurrent.BlockingCollection<Action>();

        public static void Init()
        {
            Thread t = new Thread(delegate()
            {
                foreach (Action a in work.GetConsumingEnumerable())
                    try { a(); } catch (Exception ex) { Log.Error("播放发音", ex); }
            });
            t.SetApartmentState(ApartmentState.STA);
            t.IsBackground = true;
            t.Name = "voice";
            t.Start();
            work.Add(CleanCache);
        }

        // types 依次播放：1 = 英式，2 = 美式（如 {1, 2} 先英后美）。
        // 单词和短语用有道的录音；取不到、或者是整句话时，用 Windows 自带的英文语音朗读
        public static void Speak(string text, params int[] types)
        {
            if (string.IsNullOrEmpty(text) || types == null || types.Length == 0) return;
            text = text.Trim();
            int my = Interlocked.Increment(ref seq);   // 新的朗读打断旧的
            Task<string>[] files = new Task<string>[Phonetics.Eligible(text) ? types.Length : 0];
            for (int i = 0; i < files.Length; i++) files[i] = Audio(text, types[i]);
            work.Add(delegate { Session(my, text, files); });
        }

        // 有音标的翻译框一弹出来，就在后台把录音取好，按朗读时马上能出声
        public static void Prefetch(string text, int[] types)
        {
            if (Phonetics.Eligible(text)) foreach (int t in types) Audio(text, t);
        }

        static void Session(int my, string text, Task<string>[] files)
        {
            StopPlayback();
            bool any = false;
            foreach (Task<string> t in files)
            {
                while (!t.Wait(30)) if (my != seq) return;      // 连按时只读最后一次
                if (my != seq) return;
                if (t.Result == null) continue;                  // 这个口音没有录音，就只放另一个
                if (any && !Pause(300, my)) return;              // 两遍之间停顿约 0.3 秒
                if (PlayFile(t.Result)) { any = true; if (!WaitEnd(my)) return; }
                else Log.Note("播放发音", "打不开音频文件 " + Path.GetFileName(t.Result));
            }
            if (!any && my == seq) SapiSpeak(text);
        }

        static bool Pause(int ms, int my)
        {
            for (int i = 0; i < ms; i += 30) { Thread.Sleep(30); if (my != seq) { StopPlayback(); return false; } }
            return true;
        }

        static bool WaitEnd(int my)
        {
            StringBuilder mode = new StringBuilder(32);
            while (true)
            {
                if (!Pause(30, my)) return false;
                mode.Length = 0;
                mciSendString("status huacivoice mode", mode, mode.Capacity, IntPtr.Zero);
                if (mode.ToString() != "playing") return true;
            }
        }

        static void StopPlayback()
        {
            mciSendString("close huacivoice", null, 0, IntPtr.Zero);
            if (sapi != null) try { SapiSpeak(""); } catch { }
        }

        // ---- 录音：同一个词同一种口音只下载一次；有道明确说没有的，10 分钟内不再去问
        static readonly Dictionary<string, Task<string>> audio = new Dictionary<string, Task<string>>();
        static readonly Dictionary<string, DateTime> missing = new Dictionary<string, DateTime>();

        // 返回本地文件路径，没有录音返回 null（不会抛错）
        static Task<string> Audio(string text, int type)
        {
            string key = text + "|" + type;
            lock (audio)
            {
                Task<string> t;
                if (audio.TryGetValue(key, out t) && (!t.IsCompleted || (t.Result != null && File.Exists(t.Result)))) return t;
                if (audio.Count > 300) audio.Clear();
                t = Task.Run(delegate { return Find(text, type); });
                audio[key] = t;
                return t;
            }
        }

        static string Find(string text, int type)
        {
            // 传进来的一般是词典里的标准写法（Polish 和 polish 读音不同，录音也不同），先按它取；没有再试小写
            string lower = text.ToLowerInvariant();
            foreach (string w in lower == text ? new string[] { text } : new string[] { text, lower })
            {
                string key = w + "|" + type;
                lock (missing) { DateTime until; if (missing.TryGetValue(key, out until) && DateTime.UtcNow < until) continue; }
                try
                {
                    string f = Fetch(w, type);
                    if (f != null) return f;
                }
                catch (WebException ex)
                {
                    if (ex.Response == null) { Log.Note("下载发音", (type == 1 ? "英 " : "美 ") + w + "：" + ex.Message); return null; }   // 网络问题，下次再试
                    ex.Response.Close();
                }
                catch (Exception ex) { Log.Error("下载发音 " + w, ex); return null; }
                lock (missing) missing[key] = DateTime.UtcNow.AddMinutes(10);
            }
            return null;
        }

        static string Fetch(string text, int type)
        {
            Directory.CreateDirectory(CacheDir);
            StringBuilder name = new StringBuilder();
            foreach (char ch in text) name.Append(char.IsLetter(ch) ? ch : '_');
            // 大写的缩写（US、IT）和小写的单词（us、it）读音不同，分开存
            string stem = Path.Combine(CacheDir, CachePrefix + name + (text == text.ToLowerInvariant() ? "_" : "_cap_") + type);
            // 有道大多返回 mp3，个别词（如 adaptation）返回的是 wav，按实际格式存扩展名，否则播放器打不开
            string mp3 = stem + ".mp3", wav = stem + ".wav";
            if (File.Exists(mp3) && IsWav(mp3)) { try { if (File.Exists(wav)) File.Delete(wav); File.Move(mp3, wav); } catch { } }
            if (File.Exists(wav) && new FileInfo(wav).Length > 500) return wav;
            if (File.Exists(mp3) && new FileInfo(mp3).Length > 500) return mp3;

            string url = "https://dict.youdao.com/dictvoice?audio=" + Uri.EscapeDataString(text) + "&type=" + type;
            HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
            req.UserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64)";
            req.Timeout = 6000;
            req.ReadWriteTimeout = 8000;
            using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
            {
                if (resp.ContentType == null || !resp.ContentType.StartsWith("audio")) return null;
                using (MemoryStream ms = new MemoryStream())
                {
                    resp.GetResponseStream().CopyTo(ms);
                    if (ms.Length < 500) return null;
                    byte[] data = ms.ToArray();
                    bool isWav = data.Length > 12 && data[0] == 'R' && data[1] == 'I' && data[2] == 'F' && data[3] == 'F' &&
                                 data[8] == 'W' && data[9] == 'A' && data[10] == 'V' && data[11] == 'E';
                    string path = isWav ? wav : mp3;
                    string tmp = path + "." + Guid.NewGuid().ToString("N").Substring(0, 6) + ".part";
                    File.WriteAllBytes(tmp, data);
                    try { if (File.Exists(path)) File.Delete(path); File.Move(tmp, path); }
                    catch (IOException) { try { File.Delete(tmp); } catch { } if (!File.Exists(path)) throw; }   // 正在播放或刚被另一次下载写好
                    return path;
                }
            }
        }

        static bool IsWav(string file)
        {
            try
            {
                byte[] h = new byte[12];
                using (FileStream fs = File.OpenRead(file)) if (fs.Read(h, 0, 12) < 12) return false;
                return Encoding.ASCII.GetString(h, 0, 4) == "RIFF" && Encoding.ASCII.GetString(h, 8, 4) == "WAVE";
            }
            catch { return false; }
        }

        static bool PlayFile(string path)
        {
            mciSendString("close huacivoice", null, 0, IntPtr.Zero);
            string kind = path.EndsWith(".wav", StringComparison.OrdinalIgnoreCase) ? "waveaudio" : "mpegvideo";
            if (mciSendString("open \"" + path + "\" type " + kind + " alias huacivoice", null, 0, IntPtr.Zero) != 0) return false;
            return mciSendString("play huacivoice from 0", null, 0, IntPtr.Zero) == 0;
        }

        // Windows 自带语音（SAPI），优先挑英文语音
        static void SapiSpeak(string text)
        {
            Type t = Type.GetTypeFromProgID("SAPI.SpVoice");
            if (t == null) return;
            const System.Reflection.BindingFlags Call = System.Reflection.BindingFlags.InvokeMethod;
            if (sapi == null)
            {
                sapi = Activator.CreateInstance(t);
                try
                {
                    object voices = t.InvokeMember("GetVoices", Call, null, sapi, new object[] { "Language=409", "" });
                    int n = (int)voices.GetType().InvokeMember("Count", System.Reflection.BindingFlags.GetProperty, null, voices, null);
                    if (n > 0)
                    {
                        object v = voices.GetType().InvokeMember("Item", Call, null, voices, new object[] { 0 });
                        t.InvokeMember("Voice", System.Reflection.BindingFlags.SetProperty, null, sapi, new object[] { v });
                    }
                }
                catch { }
            }
            t.InvokeMember("Speak", Call, null, sapi, new object[] { text, 1 | 2 });   // 异步 + 打断上一次
        }

        public static void Stop() { Interlocked.Increment(ref seq); }      // 正在放的那一遍会在 0.03 秒内停下
    }

    class Theme
    {
        public Color Bg, Text, Sub, Border, Hover, Accent, AccentBg, AccentHover, Error, Warn;
        public bool Dark;

        public static Theme Current()
        {
            bool dark = false;
            try
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                    if (k != null) { object v = k.GetValue("AppsUseLightTheme"); dark = v is int && (int)v == 0; }
            }
            catch { }
            Theme t = new Theme();
            t.Dark = dark;
            if (dark)
            {
                t.Bg = Color.FromArgb(32, 33, 36); t.Text = Color.FromArgb(232, 234, 237); t.Sub = Color.FromArgb(154, 160, 166);
                t.Border = Color.FromArgb(60, 64, 67); t.Hover = Color.FromArgb(48, 49, 52);
                t.Accent = Color.FromArgb(138, 180, 248); t.AccentBg = Color.FromArgb(40, 52, 74); t.AccentHover = Color.FromArgb(160, 196, 252);
                t.Error = Color.FromArgb(242, 139, 130); t.Warn = Color.FromArgb(253, 214, 99);
            }
            else
            {
                t.Bg = Color.White; t.Text = Color.FromArgb(31, 35, 40); t.Sub = Color.FromArgb(107, 114, 128);
                t.Border = Color.FromArgb(226, 229, 234); t.Hover = Color.FromArgb(243, 244, 246);
                t.Accent = Color.FromArgb(37, 99, 235); t.AccentBg = Color.FromArgb(234, 241, 255); t.AccentHover = Color.FromArgb(29, 78, 216);
                t.Error = Color.FromArgb(200, 40, 40); t.Warn = Color.FromArgb(180, 100, 0);
            }
            return t;
        }
    }

    static class Win
    {
        [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr h, int attr, ref int val, int size);
        [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
        [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
        [DllImport("user32.dll")] public static extern IntPtr WindowFromPoint(Point p);
        [DllImport("user32.dll")] public static extern IntPtr GetAncestor(IntPtr h, uint flags);
        [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetClassName(IntPtr h, StringBuilder sb, int max);
        [DllImport("user32.dll")] public static extern IntPtr SendMessageTimeout(IntPtr h, uint msg, IntPtr w, IntPtr l, uint flags, uint timeout, out IntPtr result);
        [DllImport("user32.dll")] public static extern uint GetDoubleClickTime();
        [DllImport("user32.dll")] public static extern bool ReleaseCapture();
        [DllImport("user32.dll")] public static extern IntPtr SendMessage(IntPtr h, uint msg, IntPtr w, IntPtr l);

        [StructLayout(LayoutKind.Sequential)]
        struct GuiThreadInfo { public int Size, Flags; public IntPtr Active, Focus, Capture, MenuOwner, MoveSize, Caret; public int L, T, R, B; }
        [DllImport("user32.dll")] static extern bool GetGUIThreadInfo(uint thread, ref GuiThreadInfo info);
        [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
        [DllImport("dwmapi.dll")] static extern int DwmFlush();

        // 鼠标正被本程序的窗口占着：在译文里拖着选字、拖出了边框，或者右键菜单开着。这时鼠标按在框外，不算“点了别处”
        public static bool HoldsMouse()
        {
            GuiThreadInfo gi = new GuiThreadInfo();
            gi.Size = Marshal.SizeOf(typeof(GuiThreadInfo));
            return GetGUIThreadInfo(GetCurrentThreadId(), ref gi) && (gi.Capture != IntPtr.Zero || (gi.Flags & (0x4 | 0x10)) != 0 /*菜单打开中*/);
        }

        // 等屏幕把刚才的变化（比如隐藏窗口）真正画出来，截图前用
        public static void WaitPainted() { try { DwmFlush(); } catch { } }

        // 某个点是否在任意一块显示器的工作区内（外接屏拔掉后，原来的坐标就不在了）
        public static bool OnAnyScreen(Point p)
        {
            foreach (Screen sc in Screen.AllScreens) if (sc.WorkingArea.Contains(p)) return true;
            return false;
        }

        // Win11：系统圆角 + 柔和边框；Win10 返回 false，由调用者用 Region 裁圆角
        public static bool TryRoundCorners(IntPtr h, bool small, Color border)
        {
            try
            {
                int pref = small ? 3 : 2;
                if (DwmSetWindowAttribute(h, 33, ref pref, 4) != 0) return false;
                int c = border.R | (border.G << 8) | (border.B << 16);
                DwmSetWindowAttribute(h, 34, ref c, 4);
                return true;
            }
            catch { return false; }
        }

        public static GraphicsPath RoundRect(RectangleF r, float rad)
        {
            GraphicsPath p = new GraphicsPath();
            float d = rad * 2;
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        // 窗口属于哪个程序（小写、不带 .exe）
        public static string ProcessOf(IntPtr h)
        {
            try
            {
                uint pid;
                GetWindowThreadProcessId(h, out pid);
                using (Process p = Process.GetProcessById((int)pid)) return p.ProcessName.ToLowerInvariant();
            }
            catch { return ""; }
        }

        public static string ClassOf(IntPtr h)
        {
            StringBuilder sb = new StringBuilder(256);
            GetClassName(h, sb, 256);
            return sb.ToString();
        }

        static readonly uint SelfPid = (uint)Process.GetCurrentProcess().Id;

        public static bool IsOwnWindow(IntPtr h)
        {
            uint pid;
            GetWindowThreadProcessId(h, out pid);
            return pid == SelfPid;
        }

        [DllImport("user32.dll")] static extern IntPtr MonitorFromPoint(Point p, uint flags);
        [DllImport("shcore.dll")] static extern int GetDpiForMonitor(IntPtr mon, int type, out uint dpiX, out uint dpiY);

        // 某个点所在显示器的缩放比例（1.0 = 100%）
        public static float ScaleAt(Point p)
        {
            try
            {
                uint dx, dy;
                IntPtr mon = MonitorFromPoint(p, 2 /*NEAREST*/);
                if (GetDpiForMonitor(mon, 0 /*EFFECTIVE*/, out dx, out dy) == 0 && dx > 0) return dx / 96f;
            }
            catch { }
            using (Graphics g = Graphics.FromHwnd(IntPtr.Zero)) return g.DpiX / 96f;
        }

        // 按像素建字体，字号跟随目标显示器的缩放，而不是主屏的缩放
        public static Font UiFont(float points, float scale, FontStyle style)
        {
            return new Font("Microsoft YaHei UI", points * 96f / 72f * scale, style, GraphicsUnit.Pixel);
        }
    }

    // 小圆角按钮（自绘）
    class Pill : Control
    {
        public Theme Th;
        public bool Active;
        public bool Solid;
        bool hover;

        public Pill(string text, Theme th, Font font)
        {
            Text = text; Th = th; Font = font;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            SetStyle(ControlStyles.Selectable, false);
            Cursor = Cursors.Hand;
            BackColor = th.Bg;
        }

        public void FitWidth(float s)
        {
            Size t = TextRenderer.MeasureText(Text, Font);
            Size = new Size(t.Width + (int)(14 * s), (int)(24 * s));
        }

        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnTextChanged(EventArgs e) { Invalidate(); base.OnTextChanged(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(Th.Bg);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Color fill = Th.Bg, fg = Th.Sub;
            if (Solid) { fill = hover ? Th.AccentHover : Th.Accent; fg = Th.Dark ? Color.FromArgb(32, 33, 36) : Color.White; }
            else if (Active) { fill = Th.AccentBg; fg = Th.Accent; }
            else if (hover) { fill = Th.Hover; fg = Th.Text; }
            if (fill != Th.Bg)
                using (GraphicsPath p = Win.RoundRect(new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f), Height / 2f - 1))
                using (SolidBrush b = new SolidBrush(fill)) g.FillPath(b, p);
            TextRenderer.DrawText(g, Text, Font, ClientRectangle, fg,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
        }
    }

    // 显示译文的文本框：先在内存里画好，再一次贴上屏幕。系统文本框是先擦白、再写字，译文一段段出来时会一闪一闪
    class SmoothBox : TextBox
    {
        [StructLayout(LayoutKind.Sequential)]
        struct PaintStruct { public IntPtr Dc; public int Erase, L, T, R, B, Restore, IncUpdate; [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)] public byte[] Reserved; }
        [DllImport("user32.dll")] static extern IntPtr BeginPaint(IntPtr h, out PaintStruct ps);
        [DllImport("user32.dll")] static extern bool EndPaint(IntPtr h, ref PaintStruct ps);

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x14 /*WM_ERASEBKGND*/) { m.Result = new IntPtr(1); return; }
            if (m.Msg == 0x205 /*WM_RBUTTONUP*/)
            {
                // 右键菜单开着的时候，翻译框可能已经被关掉了（比如点了别的软件），这时不能再碰这个控件，否则会报错
                DefWndProc(ref m);
                if (!IsDisposed && IsHandleCreated) Capture = false;
                return;
            }
            if (m.Msg == 0x0F /*WM_PAINT*/ && m.WParam == IntPtr.Zero && ClientSize.Width > 0 && ClientSize.Height > 0)
            {
                PaintStruct ps;
                IntPtr dc = BeginPaint(Handle, out ps);
                try
                {
                    using (BufferedGraphics buf = BufferedGraphicsManager.Current.Allocate(dc, ClientRectangle))
                    {
                        buf.Graphics.Clear(BackColor);
                        IntPtr mem = buf.Graphics.GetHdc();
                        try
                        {
                            Message p = Message.Create(Handle, 0x318 /*WM_PRINTCLIENT*/, mem, new IntPtr(4 /*PRF_CLIENT*/));
                            DefWndProc(ref p);
                        }
                        finally { buf.Graphics.ReleaseHdc(mem); }
                        buf.Render(dc);
                    }
                }
                finally { EndPaint(Handle, ref ps); }
                m.Result = IntPtr.Zero;
                return;
            }
            base.WndProc(ref m);
        }

        // 换掉文字，但保持滚动位置和选中的部分：译文还在往外出时，也能往下滚着看、选中复制
        public void SetSmooth(string t)
        {
            if (Text == t) return;
            if (!IsHandleCreated) { Text = t; return; }
            int top = Win.SendMessage(Handle, 0xCE /*EM_GETFIRSTVISIBLELINE*/, IntPtr.Zero, IntPtr.Zero).ToInt32();
            int start = SelectionStart, len = SelectionLength;
            Win.SendMessage(Handle, 0x0B /*WM_SETREDRAW*/, IntPtr.Zero, IntPtr.Zero);
            Text = t;
            if (start + len > 0) { start = Math.Min(start, t.Length); Select(start, Math.Min(len, t.Length - start)); }
            int now = Win.SendMessage(Handle, 0xCE, IntPtr.Zero, IntPtr.Zero).ToInt32();
            if (now != top) Win.SendMessage(Handle, 0xB6 /*EM_LINESCROLL*/, IntPtr.Zero, new IntPtr(top - now));
            Win.SendMessage(Handle, 0x0B, new IntPtr(1), IntPtr.Zero);
            Invalidate();
        }
    }

    // ---------------------------------------------------------------- 译文浮窗
    class Popup : Form
    {
        readonly Theme th;
        float s;
        readonly int fontSize;
        readonly Label dir, note;
        readonly SmoothBox box;
        readonly Pill gBtn, dBtn, copyBtn, retryBtn, closeBtn, lockBtn;
        readonly System.Windows.Forms.Timer clickWatch, fade, flush;
        bool dirty;          // 有新到的译文还没画出来
        readonly StringBuilder sb = new StringBuilder();
        string dirText;
        bool dwmRounded, armed;
        int jobWidth;
        Point anchor;
        bool fixedMode;      // true = 停在 fixedPos（用户拖过，或者锁定位置），不再跟着鼠标
        Point fixedPos;
        bool moving;         // 正在被拖动
        bool locked;
        public volatile bool IsGone;
        public volatile int Generation;
        public event Action<string> EngineRequested;
        public event Action RetryRequested;             // 翻译失败后点了“重试”
        public event Action<bool, Point> LockChanged;   // 点了锁定/解锁，或锁定状态下拖到了新位置
        public event Action<int> SpeakRequested;        // 点了发音按钮：1 = 英式，2 = 美式
        public event Action SpeakAllRequested;          // 翻译框有焦点时按空格：英式、美式依次读
        readonly List<Pill> phoneBtns = new List<Pill>();
        readonly List<int> phoneTypes = new List<int>();
        public string SpeakText;                         // 可以朗读的英文（单词/短语），null 表示没有
        public string SpeakHint;                         // 发音按钮的提示文字（含快捷键）
        public int[] SpeakOrder { get { return phoneTypes.Count > 0 ? phoneTypes.ToArray() : new int[] { 1, 2 }; } }
        readonly ToolTip tips = new ToolTip();
        Font phoneFont;

        int P { get { return (int)(14 * s); } }
        int HeaderH { get { return (int)(26 * s); } }

        readonly string aiId;   // 翻译框上显示的 AI（优先级最高、已填 Key 的），null = 不显示 AI 按钮

        public Popup(Theme theme, int fontSize, string direction, Point at, bool isLocked, string ai)
        {
            aiId = ai;
            th = theme;
            this.fontSize = fontSize;
            locked = isLocked;
            dirText = direction;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            BackColor = th.Bg;
            KeyPreview = true;
            DoubleBuffered = true;
            MaximizeBox = false;   // 防止双击可拖动区域时被最大化
            MinimizeBox = false;
            s = Win.ScaleAt(at);

            Font small = Win.UiFont(9f, s, FontStyle.Regular);
            Font = small;
            dir = new Label();
            dir.Cursor = Cursors.SizeAll;
            dir.MouseDown += StartDrag;
            dir.AutoSize = true;
            dir.ForeColor = th.Sub;
            dir.BackColor = th.Bg;
            dir.Font = small;
            dir.Text = direction;

            gBtn = new Pill("谷歌", th, small);
            dBtn = new Pill(Config.AiName(ai), th, small);
            dBtn.Visible = ai != null;
            copyBtn = new Pill("复制", th, small);
            retryBtn = new Pill("重试", th, small);
            retryBtn.Active = true;
            retryBtn.Visible = false;
            retryBtn.Click += delegate { if (RetryRequested != null) RetryRequested(); };
            closeBtn = new Pill("✕", th, small);
            lockBtn = new Pill("锁定", th, small);
            SyncLockBtn();
            foreach (Pill p in AllPills()) p.FitWidth(s);
            closeBtn.Width = closeBtn.Height;
            lockBtn.Click += delegate
            {
                locked = !locked;
                SyncLockBtn();
                lockBtn.FitWidth(s);
                if (locked) { fixedMode = true; fixedPos = Location; }
                Relayout();
                if (LockChanged != null) LockChanged(locked, Location);
            };
            copyBtn.Visible = false;
            gBtn.Click += delegate { if (EngineRequested != null && !gBtn.Active) EngineRequested("google"); };
            dBtn.Click += delegate { if (EngineRequested != null && !dBtn.Active && aiId != null) EngineRequested(aiId); };
            copyBtn.Click += delegate { CopyResult(); };
            closeBtn.Click += delegate { Close(); };

            box = new SmoothBox();
            box.Multiline = true;
            box.ReadOnly = true;
            box.BorderStyle = BorderStyle.None;
            box.BackColor = th.Bg;
            box.ForeColor = th.Text;
            box.Font = Win.UiFont(fontSize, s, FontStyle.Regular);
            box.WordWrap = true;
            box.TabStop = false;

            note = new Label();
            note.AutoSize = false;
            note.ForeColor = th.Warn;
            note.BackColor = th.Bg;
            note.Font = small;
            note.Visible = false;
            note.MouseDown += StartDrag;

            Controls.AddRange(new Control[] { dir, lockBtn, gBtn, dBtn, copyBtn, retryBtn, closeBtn, box, note });

            KeyDown += delegate(object o, KeyEventArgs e)
            {
                if (e.KeyCode == Keys.Escape) Close();
                else if (e.KeyCode == Keys.Space && SpeakText != null && SpeakAllRequested != null) { SpeakAllRequested(); e.Handled = true; e.SuppressKeyPress = true; }
                else if (e.Control && e.KeyCode == Keys.C && box.SelectionLength == 0) CopyResult();
            };
            // 锁定后翻译框常驻：点别处不关闭，只能点 ✕ 或按 Esc 关闭
            Deactivate += delegate { if (armed && !locked) Close(); };

            clickWatch = new System.Windows.Forms.Timer();
            clickWatch.Interval = 80;
            clickWatch.Tick += delegate
            {
                if (armed && !moving && !locked && Control.MouseButtons != MouseButtons.None && !Bounds.Contains(Cursor.Position) && !Win.HoldsMouse()) Close();
            };

            // 译文一段段到达时，最多每 50 毫秒重画一次
            flush = new System.Windows.Forms.Timer();
            flush.Interval = 50;
            flush.Tick += delegate
            {
                if (!dirty) { flush.Stop(); return; }
                dirty = false;
                SetBody(sb.ToString());
            };

            fade = new System.Windows.Forms.Timer();
            fade.Interval = 15;
            fade.Tick += delegate
            {
                double o = Opacity + 0.2;
                if (o >= 1) { Opacity = 1; fade.Stop(); } else Opacity = o;
            };

            SetBody("");
        }

        Pill[] AllPills() { return new Pill[] { gBtn, dBtn, copyBtn, retryBtn, closeBtn, lockBtn }; }

        // ---- 公开接口
        public string BaseNote;      // 每次翻译都要显示的提示（比如“文字太长，只翻译前面一部分”）
        public Job Job;              // 正在进行的翻译
        public void AddNote(string msg) { SetNote(string.IsNullOrEmpty(BaseNote) ? msg : BaseNote + "\r\n" + msg); }
        int expectW, expectH;        // 预计的大小
        int holdH;                   // 重新翻译期间保持原来的高度，不先缩成一行再长回来
        bool placed;                 // 已经选好位置
        int topY;

        // 按原文长度估计译文有多大，一开始就用合适的宽度、放在合适的位置。
        // 否则译文一段段出来时，窗口会一路变宽，长到屏幕底边时还会突然跳到鼠标上方去
        public void Expect(string src, bool toEnglish, bool wordMode)
        {
            float em = fontSize * 96f / 72f * s;            // 一个汉字的宽度
            float full = 480 * s - 2 * P - 6 * s;
            float longest = 0;
            int lines = 0;
            foreach (string l in src.Split('\n'))
            {
                float w = l.Trim().Length * em * (toEnglish ? 1.6f : 0.36f);   // 英文 100 个字母约译成 36 个汉字；1 个汉字约译成 3 个多字母
                longest = Math.Max(longest, w);
                lines += Math.Max(1, (int)Math.Ceiling(w / full));
            }
            if (wordMode) lines = Math.Max(lines, 5);
            expectW = longest > full ? (int)(480 * s) : 0;
            expectH = 2 * P + HeaderH + (int)(4 * s) + (SpeakText != null ? (int)(33 * s) : 0) + Math.Min((int)(360 * s), lines * box.Font.Height + (int)(4 * s));
        }

        public void ShowAt(Point p)
        {
            anchor = p;
            ShowCore();
        }

        // 显示在固定位置（锁定位置），左上角对齐 topLeft
        public void ShowFixed(Point topLeft)
        {
            anchor = topLeft;
            fixedMode = true;
            fixedPos = topLeft;
            ShowCore();
        }

        bool noActivate;
        protected override bool ShowWithoutActivation { get { return noActivate; } }

        void ShowCore()
        {
            // 锁定时不抢焦点：划词后可以继续在原软件里操作
            noActivate = locked && fixedMode;
            // 锁定时直接显示，不做淡入，连续划词时翻译框不闪
            Opacity = locked && fixedMode ? 1 : 0;
            jobWidth = expectW;
            Relayout();
            placed = true;
            Show();
            if (!noActivate)
            {
                Win.SetForegroundWindow(Handle);
                Activate();
            }
            fade.Start();
            clickWatch.Start();
            System.Windows.Forms.Timer t = new System.Windows.Forms.Timer();
            t.Interval = 300;
            t.Tick += delegate { t.Stop(); t.Dispose(); armed = true; };
            t.Start();
        }

        public int BeginJob(string engine)
        {
            Generation++;
            gBtn.Active = engine == "google";
            dBtn.Active = engine != "google";
            gBtn.Invalidate(); dBtn.Invalidate();
            sb.Length = 0;
            flush.Stop(); dirty = false;
            holdH = placed && Generation > 1 ? box.Height : 0;
            jobWidth = expectW;
            copyBtn.Visible = retryBtn.Visible = false;
            dir.Text = dirText + " · 翻译中…";
            box.ForeColor = th.Text;
            SetNote(BaseNote);
            SetBody("");
            return Generation;
        }

        public void Append(int gen, string piece)
        {
            if (IsGone || gen != Generation) return;
            sb.Append(piece);
            if (flush.Enabled) { dirty = true; return; }
            SetBody(sb.ToString());        // 第一段马上显示
            flush.Start();
        }

        public void Finish(int gen)
        {
            if (IsGone || gen != Generation) return;
            flush.Stop(); dirty = false; holdH = 0;
            dir.Text = dirText;
            if (sb.ToString().Trim().Length == 0) { retryBtn.Visible = true; SetBody("（没有返回译文）"); return; }
            copyBtn.Text = "复制";
            copyBtn.FitWidth(s);
            copyBtn.Visible = true;
            SetBody(sb.ToString().Trim());
            // 最后一行只剩一个字（常常是个孤零零的句号）时，把窗口加宽一个字，让它回到上一行
            int em = (int)(fontSize * 96f / 72f * s * 1.1f);
            if (box.ScrollBars == ScrollBars.None && BodyHeight(jobWidth + em) < BodyHeight(jobWidth)) { jobWidth += em; Relayout(); }
        }

        public void Fail(int gen, string msg, bool warnOnly)
        {
            if (IsGone || gen != Generation) return;
            flush.Stop(); dirty = false; holdH = 0;
            dir.Text = dirText;
            box.ForeColor = warnOnly ? th.Warn : th.Error;
            retryBtn.Visible = !warnOnly;
            SetBody(msg);
        }

        public void SetDirection(string direction)
        {
            if (direction == dirText) return;
            bool busy = dir.Text.EndsWith("翻译中…");
            dirText = direction;
            dir.Text = busy ? direction + " · 翻译中…" : direction;
            Relayout();
        }

        // 托盘菜单里切换锁定时，同步正在显示的翻译框
        public void SetLocked(bool on)
        {
            if (locked == on) return;
            locked = on;
            SyncLockBtn();
            lockBtn.FitWidth(s);
            if (locked) { fixedMode = true; fixedPos = Location; }
            Relayout();
        }

        void SyncLockBtn()
        {
            lockBtn.Text = locked ? "已锁定" : "锁定";
            lockBtn.Active = locked;
            lockBtn.Invalidate();
        }

        // 在标签上按下鼠标也能拖动整个翻译框
        void StartDrag(object sender, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left) return;
            Win.ReleaseCapture();
            Win.SendMessage(Handle, 0xA1 /*WM_NCLBUTTONDOWN*/, new IntPtr(2 /*HTCAPTION*/), IntPtr.Zero);
        }

        // 换到缩放比例不同的屏幕时，按新屏幕的缩放重建字体和尺寸
        void ApplyScale(float ns)
        {
            if (Math.Abs(ns - s) < 0.01f) return;
            s = ns;
            Font oldSmall = dir.Font, oldBox = box.Font;
            Font small = Win.UiFont(9f, s, FontStyle.Regular);
            Font = small;
            dir.Font = small; note.Font = small;
            foreach (Pill p in AllPills()) { p.Font = small; p.FitWidth(s); }
            closeBtn.Width = closeBtn.Height;
            box.Font = Win.UiFont(fontSize, s, FontStyle.Regular);
            if (phoneBtns.Count > 0)
            {
                Font oldPhone = phoneFont;
                phoneFont = PhoneFont();
                foreach (Pill b in phoneBtns) { b.Font = phoneFont; b.FitWidth(s); }
                if (oldPhone != null) oldPhone.Dispose();
            }
            jobWidth = 0;
            if (oldSmall != null) oldSmall.Dispose();
            if (oldBox != null) oldBox.Dispose();
            Relayout();
        }

        protected override void WndProc(ref Message m)
        {
            switch (m.Msg)
            {
                case 0x84: // WM_NCHITTEST：空白处当作标题栏，按住就能拖
                    base.WndProc(ref m);
                    if (m.Result.ToInt64() == 1 /*HTCLIENT*/) m.Result = new IntPtr(2 /*HTCAPTION*/);
                    return;
                case 0xA3: // WM_NCLBUTTONDBLCLK：不响应双击（避免最大化）
                    m.Result = IntPtr.Zero;
                    return;
                case 0x231: // WM_ENTERSIZEMOVE
                    moving = true;
                    break;
                case 0x232: // WM_EXITSIZEMOVE
                    moving = false;
                    fixedMode = true;
                    fixedPos = Location;
                    Relayout();   // 如果拖到了屏幕边缘外，收回到屏幕内
                    fixedPos = Location;
                    if (locked && LockChanged != null) LockChanged(true, Location);
                    break;
                case 0x02E0: // WM_DPICHANGED：拖到了缩放比例不同的屏幕
                {
                    int dpi = m.WParam.ToInt32() & 0xFFFF;
                    Rectangle r = RectFromPtr(m.LParam);
                    ApplyScale(dpi / 96f);
                    Win.SetWindowPos(Handle, IntPtr.Zero, r.Left, r.Top, 0, 0, 0x0001 /*NOSIZE*/ | 0x0004 /*NOZORDER*/ | 0x0010 /*NOACTIVATE*/);
                    if (!moving) { fixedPos = Location; }
                    m.Result = IntPtr.Zero;
                    return;
                }
            }
            base.WndProc(ref m);
        }

        static Rectangle RectFromPtr(IntPtr p)
        {
            int l = Marshal.ReadInt32(p, 0), t = Marshal.ReadInt32(p, 4), r = Marshal.ReadInt32(p, 8), b = Marshal.ReadInt32(p, 12);
            return Rectangle.FromLTRB(l, t, r, b);
        }

        // 音标行：英 /…/ 🔊  美 /…/ 🔊；查不到音标时只给一个朗读按钮
        public void SetPhonetics(string uk, string us)
        {
            if (IsGone || phoneBtns.Count > 0) return;
            phoneFont = PhoneFont();
            if (uk == null && us == null) AddPhone("🔊 朗读", 2);
            else if (uk == null || us == null || uk == us) AddPhone("英/美 /" + (uk ?? us) + "/  🔊", us != null ? 2 : 1);
            else { AddPhone("英 /" + uk + "/  🔊", 1); AddPhone("美 /" + us + "/  🔊", 2); }
            Relayout();
        }

        void AddPhone(string text, int type)
        {
            Pill b = new Pill(text, th, phoneFont);
            b.Active = true;
            b.FitWidth(s);
            b.Click += delegate { if (SpeakRequested != null) SpeakRequested(type); };
            if (!string.IsNullOrEmpty(SpeakHint)) tips.SetToolTip(b, SpeakHint);
            phoneBtns.Add(b);
            phoneTypes.Add(type);
            Controls.Add(b);
        }

        // 音标用 Segoe UI：国际音标符号显示得比雅黑完整
        Font PhoneFont() { return new Font("Segoe UI", 10f * 96f / 72f * s, FontStyle.Regular, GraphicsUnit.Pixel); }

        public void SetNote(string msg)
        {
            note.Text = msg ?? "";
            note.Visible = !string.IsNullOrEmpty(msg);
            Relayout();
        }

        // ---- 布局
        void SetBody(string text)
        {
            box.SetSmooth(text.Replace("\r\n", "\n").Replace("\n", "\r\n"));
            Relayout();
        }

        const TextFormatFlags WrapFlags = TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl | TextFormatFlags.NoPadding;

        // 窗口宽 W 时，译文折行后有多高
        int BodyHeight(int W)
        {
            string t = box.Text.Length == 0 ? "…" : box.Text;
            return TextRenderer.MeasureText(t, box.Font, new Size(W - 2 * P - (int)(6 * s), int.MaxValue), WrapFlags).Height + (int)(4 * s);
        }

        void Relayout()
        {
            int p = P;
            string t = box.Text.Length == 0 ? "…" : box.Text;

            int minW = (int)(330 * s), maxW = (int)(480 * s);
            int natural = TextRenderer.MeasureText(t, box.Font).Width;
            int W = Math.Max(minW, Math.Min(maxW, natural + 2 * p + (int)(12 * s)));
            // 顶栏放得下：方向文字 + 各个按钮（“复制”和“重试”不会同时出现，共用一个位置）
            Pill extra = retryBtn.Visible ? retryBtn : copyBtn;
            int headerNeed = 2 * p + dir.PreferredWidth + lockBtn.Width + gBtn.Width + (dBtn.Visible ? dBtn.Width : 0) + closeBtn.Width +
                             (extra.Visible ? extra.Width + (int)(8 * s) : 0) + (int)(24 * s);
            if (W < headerNeed) W = headerNeed;
            int phoneNeed = 2 * p;
            foreach (Pill b in phoneBtns) phoneNeed += b.Width + (int)(8 * s);
            if (phoneBtns.Count > 0 && W < phoneNeed) W = phoneNeed;
            if (W < jobWidth) W = jobWidth;
            jobWidth = W;

            int textW = W - 2 * p;
            int textH = BodyHeight(W);
            int maxH = (int)(360 * s);
            box.ScrollBars = textH > maxH ? ScrollBars.Vertical : ScrollBars.None;
            textH = Math.Max(holdH, Math.Min(textH, maxH));

            // 顶栏
            int y0 = p - (int)(4 * s);
            closeBtn.Location = new Point(W - p - closeBtn.Width + (int)(6 * s), y0);
            int x = closeBtn.Left - (int)(2 * s);
            if (extra.Visible) { extra.Location = new Point(x - extra.Width, y0); x = extra.Left - (int)(8 * s); }
            if (dBtn.Visible)
            {
                dBtn.Location = new Point(x - dBtn.Width, y0);
                x = dBtn.Left - (int)(2 * s);
            }
            gBtn.Location = new Point(x - gBtn.Width, y0);
            lockBtn.Location = new Point(gBtn.Left - lockBtn.Width - (int)(8 * s), y0);
            dir.Location = new Point(p - (int)(2 * s), y0 + (gBtn.Height - dir.PreferredHeight) / 2);

            int y = y0 + HeaderH + (int)(8 * s);
            if (phoneBtns.Count > 0)
            {
                int px = p - (int)(6 * s);
                foreach (Pill b in phoneBtns) { b.Location = new Point(px, y - (int)(2 * s)); px = b.Right + (int)(8 * s); }
                y += phoneBtns[0].Height + (int)(9 * s);
            }
            box.Bounds = new Rectangle(p, y, textW, textH);
            y += textH;
            if (note.Visible)
            {
                int nh = TextRenderer.MeasureText(note.Text, note.Font, new Size(textW, int.MaxValue), WrapFlags).Height;
                note.Bounds = new Rectangle(p, y + (int)(6 * s), textW, nh + 2);
                y = note.Bottom;
            }
            // 大小和位置一次改好，不分两步
            Size size = new Size(W, y + p);
            Point at = moving ? Location : Place(size);     // 拖动中由系统决定位置
            if (size != Size || at != Location)
            {
                SetBounds(at.X, at.Y, size.Width, size.Height);
                if (!dwmRounded && IsHandleCreated) ApplyRegion();
            }
            Invalidate();
        }

        Point Place(Size sz)
        {
            if (fixedMode)
            {
                // 停在固定位置；内容变长超出屏幕时往回收，但不改动记住的位置
                Rectangle fa = Screen.FromRectangle(new Rectangle(fixedPos, sz)).WorkingArea;
                return new Point(Math.Max(fa.Left, Math.Min(fixedPos.X, fa.Right - sz.Width)), Math.Max(fa.Top, Math.Min(fixedPos.Y, fa.Bottom - sz.Height)));
            }
            Rectangle wa = Screen.FromPoint(anchor).WorkingArea;
            if (!placed)
            {
                // 按预计的最终高度选：鼠标下方放得下就放下方，否则放上方，都放不下就贴着屏幕底边。之后只往下长，不再换地方
                int h = Math.Min(wa.Height, Math.Max(sz.Height, expectH));
                int below = anchor.Y + (int)(18 * s), above = anchor.Y - h - (int)(12 * s);
                topY = below + h <= wa.Bottom ? below : above >= wa.Top ? above : wa.Bottom - h;
            }
            int x = anchor.X + (int)(4 * s);
            if (x + sz.Width > wa.Right) x = wa.Right - sz.Width - 8;
            return new Point(Math.Max(wa.Left + 8, x), Math.Max(wa.Top, Math.Min(topY, wa.Bottom - sz.Height)));
        }

        void ApplyRegion()
        {
            Region old = Region;
            using (GraphicsPath gp = Win.RoundRect(new RectangleF(0, 0, Width, Height), 8 * s))
                Region = new Region(gp);
            if (old != null) old.Dispose();
        }

        void CopyResult()
        {
            string t = box.Text;
            if (string.IsNullOrEmpty(t)) return;
            try { Clipboard.SetText(t); copyBtn.Text = "已复制 ✓"; }
            catch { copyBtn.Text = "复制失败"; }
            copyBtn.FitWidth(s);
            Relayout();
        }

        // ---- 绘制与窗口样式
        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            dwmRounded = Win.TryRoundCorners(Handle, false, th.Border);
            if (!dwmRounded) ApplyRegion();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            if (!dwmRounded)
                using (GraphicsPath gp = Win.RoundRect(new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f), 8 * s))
                using (Pen pen = new Pen(th.Border)) g.DrawPath(pen, gp);
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= 0x80;        // WS_EX_TOOLWINDOW
                cp.ClassStyle |= 0x20000;  // CS_DROPSHADOW
                return cp;
            }
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            IsGone = true;
            tips.Dispose();
            clickWatch.Stop(); clickWatch.Dispose();
            fade.Stop(); fade.Dispose();
            flush.Stop(); flush.Dispose();
            base.OnFormClosed(e);
        }
    }

    // ---------------------------------------------------------------- 选中后出现的“译”按钮
    class FloatButton : Form
    {
        readonly Theme th;
        float s;
        readonly System.Windows.Forms.Timer life;
        bool hover, dwmRounded;
        bool working;                // 点过了，正在取词：显示“…”，免得以为没点上
        public event EventHandler Pressed;

        public FloatButton()
        {
            th = Theme.Current();
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            DoubleBuffered = true;
            s = Win.ScaleAt(Cursor.Position);
            Size = new Size((int)(30 * s), (int)(30 * s));
            BackColor = th.Accent;
            Cursor = Cursors.Hand;

            life = new System.Windows.Forms.Timer();
            life.Tick += delegate { HideNow(); };
            MouseEnter += delegate { hover = true; life.Stop(); Invalidate(); };
            MouseLeave += delegate { hover = false; RestartLife(1500); Invalidate(); };
            MouseUp += delegate(object o, MouseEventArgs e)
            {
                if (e.Button != MouseButtons.Left || working) return;
                working = true;
                Refresh();
                if (Pressed != null) Pressed(this, EventArgs.Empty);
            };
        }

        void RestartLife(int ms) { life.Stop(); life.Interval = ms; life.Start(); }

        public void ShowNear(Point p)
        {
            working = false;
            Theme now = Theme.Current();
            th.Accent = now.Accent; th.AccentHover = now.AccentHover; th.Dark = now.Dark;
            // 不同显示器缩放不同：按鼠标所在屏重新算按钮大小
            float ns = Win.ScaleAt(p);
            if (Math.Abs(ns - s) > 0.01f)
            {
                s = ns;
                Size = new Size((int)(30 * s), (int)(30 * s));
                if (!dwmRounded && IsHandleCreated)
                    using (GraphicsPath gp = Win.RoundRect(new RectangleF(0, 0, Width, Height), 8 * s)) Region = new Region(gp);
            }
            // 始终限制在鼠标所在屏幕的工作区里，不会跑到相邻屏幕
            Rectangle wa = Screen.FromPoint(p).WorkingArea;
            int x = p.X + (int)(10 * s), y = p.Y + (int)(12 * s);
            if (x + Width > wa.Right) x = p.X - Width - (int)(10 * s);
            if (y + Height > wa.Bottom) y = p.Y - Height - (int)(12 * s);
            x = Math.Max(wa.Left, Math.Min(x, wa.Right - Width));
            y = Math.Max(wa.Top, Math.Min(y, wa.Bottom - Height));
            Location = new Point(x, y);
            if (!Visible) Show();
            // 置顶但不抢焦点：保证原软件里的选区不丢
            Win.SetWindowPos(Handle, new IntPtr(-1), x, y, Width, Height, 0x0010 /*NOACTIVATE*/ | 0x0040 /*SHOWWINDOW*/);
            Invalidate();
            RestartLife(3500);
        }

        public void HideNow() { life.Stop(); hover = working = false; if (Visible) Hide(); }

        protected override bool ShowWithoutActivation { get { return true; } }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= 0x08000000 | 0x80 | 0x8;   // NOACTIVATE | TOOLWINDOW | TOPMOST
                cp.ClassStyle |= 0x20000;                // 阴影
                return cp;
            }
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x21) { m.Result = (IntPtr)3; return; }  // WM_MOUSEACTIVATE -> MA_NOACTIVATE
            base.WndProc(ref m);
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            dwmRounded = Win.TryRoundCorners(Handle, false, th.Accent);
            if (!dwmRounded)
                using (GraphicsPath gp = Win.RoundRect(new RectangleF(0, 0, Width, Height), 8 * s)) Region = new Region(gp);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(hover ? th.AccentHover : th.Accent);
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            Color fg = th.Dark ? Color.FromArgb(32, 33, 36) : Color.White;
            using (Font f = Win.UiFont(11f, s, FontStyle.Bold))
                TextRenderer.DrawText(g, working ? "…" : "译", f, ClientRectangle, fg,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
        }
    }

    // ---------------------------------------------------------------- 全局鼠标监听：判断“刚选中了文字”
    // 监听放在单独的线程里：鼠标每动一下，系统都要等这个线程处理完才移动指针。
    // 以前和界面共用一个线程，界面忙的时候（打开音频、截图、读剪贴板），整个系统的鼠标会跟着卡住。
    class SelectionWatcher : IDisposable
    {
        delegate IntPtr HookProc(int code, IntPtr w, IntPtr l);
        [DllImport("user32.dll")] static extern IntPtr SetWindowsHookEx(int id, HookProc proc, IntPtr mod, uint tid);
        [DllImport("user32.dll")] static extern bool UnhookWindowsHookEx(IntPtr h);
        [DllImport("user32.dll")] static extern IntPtr CallNextHookEx(IntPtr h, int code, IntPtr w, IntPtr l);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr GetModuleHandle(string name);
        [StructLayout(LayoutKind.Sequential)] struct CursorInfo { public int Size, Flags; public IntPtr Cursor; public int X, Y; }
        [DllImport("user32.dll")] static extern bool GetCursorInfo(ref CursorInfo ci);
        [DllImport("user32.dll")] static extern IntPtr LoadCursor(IntPtr inst, IntPtr id);

        readonly HookProc proc;   // 保持引用，防止被回收
        readonly Control invoker;
        readonly List<IntPtr> resizeCursors = new List<IntPtr>();
        Control pump;             // 监听线程自己的消息窗口
        IntPtr hook;
        Point downPt, lastUpPt;
        int lastUpTick;
        bool downOk;

        public int Downs;                                   // 按下过几次左键（用来判断双击后有没有接着点第三下）
        public event Action<Point> MouseDown;
        public event Action<Point, bool> SelectionLikely;   // 位置；true = 双击选词，false = 拖选

        public SelectionWatcher(Control uiInvoker)
        {
            invoker = uiInvoker;
            proc = Callback;
            for (int id = 32642; id <= 32646; id++) resizeCursors.Add(LoadCursor(IntPtr.Zero, new IntPtr(id)));   // 五种“调整大小 / 移动”光标
            ManualResetEvent ready = new ManualResetEvent(false);
            Thread t = new Thread(delegate()
            {
                pump = new Control();
                pump.CreateControl();
                IntPtr h = pump.Handle;
                hook = SetWindowsHookEx(14 /*WH_MOUSE_LL*/, proc, GetModuleHandle(null), 0);
                ready.Set();
                // 万一监听被 Windows 悄悄摘掉，“译”按钮就再也不出来了，所以每 30 秒重新挂一次（很轻量，用户无感）
                System.Windows.Forms.Timer again = new System.Windows.Forms.Timer();
                again.Interval = 30000;
                again.Tick += delegate { try { Rehook(); } catch (Exception ex) { Log.Error("重挂监听", ex); } };
                again.Start();
                Application.Run();
                if (hook != IntPtr.Zero) { UnhookWindowsHookEx(hook); hook = IntPtr.Zero; }
            });
            t.IsBackground = true;
            t.Priority = ThreadPriority.AboveNormal;
            t.Name = "mouse";
            t.SetApartmentState(ApartmentState.STA);
            t.Start();
            ready.WaitOne(3000);
        }

        public bool Ok { get { return hook != IntPtr.Zero; } }

        void Rehook()
        {
            IntPtr fresh = SetWindowsHookEx(14 /*WH_MOUSE_LL*/, proc, GetModuleHandle(null), 0);
            if (fresh == IntPtr.Zero) return;
            IntPtr old = hook;
            hook = fresh;
            if (old != IntPtr.Zero) UnhookWindowsHookEx(old);
        }

        IntPtr Callback(int code, IntPtr w, IntPtr l)
        {
            // 这里是系统直接调进来的，错误一旦漏出去整个程序就会消失，所以全部接住
            try { Handle(code, w, l); } catch { }
            return CallNextHookEx(hook, code, w, l);
        }

        void Handle(int code, IntPtr w, IntPtr l)
        {
            if (code < 0) return;
            int msg = w.ToInt32();
            if (msg != 0x201 && msg != 0x202) return;
            if ((Marshal.ReadInt32(l, 12) & 1) != 0) return;     // 忽略程序模拟的点击
            Point pt = new Point(Marshal.ReadInt32(l, 0), Marshal.ReadInt32(l, 4));
            int tick = Environment.TickCount;
            if (msg == 0x201)
            {
                bool resizing = ResizeCursor();
                invoker.BeginInvoke((MethodInvoker)delegate { OnDown(pt, resizing); });
            }
            else invoker.BeginInvoke((MethodInvoker)delegate { OnUp(pt, tick); });
        }

        // 按下时鼠标是“调整大小 / 移动”的样子：在拖分隔条、拖窗口边，不是在选文字
        bool ResizeCursor()
        {
            CursorInfo ci = new CursorInfo();
            ci.Size = Marshal.SizeOf(typeof(CursorInfo));
            return GetCursorInfo(ref ci) && resizeCursors.Contains(ci.Cursor);
        }

        void OnDown(Point pt, bool resizing)
        {
            Downs++;
            downPt = pt;
            downOk = !resizing && IsTextishTarget(pt);
            if (MouseDown != null) MouseDown(pt);
        }

        void OnUp(Point pt, int tick)
        {
            bool drag = Math.Abs(pt.X - downPt.X) + Math.Abs(pt.Y - downPt.Y) >= 8;
            bool dbl = tick - lastUpTick <= (int)Win.GetDoubleClickTime() &&
                       Math.Abs(pt.X - lastUpPt.X) <= 4 && Math.Abs(pt.Y - lastUpPt.Y) <= 4;
            lastUpPt = pt; lastUpTick = tick;
            if (downOk && (drag || dbl) && SelectionLikely != null) SelectionLikely(pt, dbl && !drag);
        }

        // 只在“普通内容区”里拖选时才出按钮：排除标题栏/边框、桌面、任务栏、资源管理器文件列表、本程序自己的窗口
        static bool IsTextishTarget(Point pt)
        {
            IntPtr h = Win.WindowFromPoint(pt);
            if (h == IntPtr.Zero || Win.IsOwnWindow(h)) return false;
            IntPtr root = Win.GetAncestor(h, 2);
            string rc = Win.ClassOf(root);
            if (rc == "Progman" || rc == "WorkerW" || rc == "Shell_TrayWnd" || rc == "Shell_SecondaryTrayWnd" ||
                rc == "CabinetWClass" || rc == "TopLevelWindowForOverflowXamlIsland" || rc == "NotifyIconOverflowWindow")
                return false;
            IntPtr res;
            IntPtr lp = new IntPtr(((pt.Y & 0xFFFF) << 16) | (pt.X & 0xFFFF));
            if (Win.SendMessageTimeout(h, 0x84 /*WM_NCHITTEST*/, IntPtr.Zero, lp, 0x0002 /*ABORTIFHUNG*/, 60, out res) == IntPtr.Zero)
                return true;  // 对方没响应，不拦
            long hit = res.ToInt64();
            return hit == 1 /*HTCLIENT*/;
        }

        public void Dispose()
        {
            try { if (pump != null && pump.IsHandleCreated) pump.BeginInvoke((MethodInvoker)delegate { Application.ExitThread(); }); } catch { }
        }
    }

    // ---------------------------------------------------------------- 框选翻译：一块屏幕的截图
    // 存两份：原样的和压暗的。拖框时直接用系统的快速贴图拼出画面，不用每动一下都重新混合一遍半透明
    sealed class ScreenShot : IDisposable
    {
        [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr h);
        [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr h, IntPtr dc);
        [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr dc);
        [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleBitmap(IntPtr dc, int w, int h);
        [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr dc, IntPtr o);
        [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr o);
        [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr dc);
        [DllImport("gdi32.dll")] static extern bool BitBlt(IntPtr dst, int x, int y, int w, int h, IntPtr src, int sx, int sy, uint rop);
        [DllImport("gdi32.dll")] static extern bool PatBlt(IntPtr dc, int x, int y, int w, int h, uint rop);
        [StructLayout(LayoutKind.Sequential, Pack = 1)] struct Blend { public byte Op, Flags, Alpha, Format; }
        [DllImport("msimg32.dll")] static extern bool AlphaBlend(IntPtr dst, int x, int y, int w, int h, IntPtr src, int sx, int sy, int sw, int sh, Blend b);
        const uint Copy = 0x00CC0020, Black = 0x00000042;

        public readonly Rectangle Bounds;      // 在虚拟桌面上的位置（物理像素）
        IntPtr bright, dim, bmBright, bmDim, oldBright, oldDim;

        public ScreenShot(Rectangle b)
        {
            Bounds = b;
            IntPtr scr = GetDC(IntPtr.Zero);
            try
            {
                bright = CreateCompatibleDC(scr); bmBright = CreateCompatibleBitmap(scr, b.Width, b.Height);
                dim = CreateCompatibleDC(scr); bmDim = CreateCompatibleBitmap(scr, b.Width, b.Height);
                if (bmBright == IntPtr.Zero || bmDim == IntPtr.Zero) throw new Exception("内存不够，截不了图。");
                oldBright = SelectObject(bright, bmBright);
                oldDim = SelectObject(dim, bmDim);
                if (!BitBlt(bright, 0, 0, b.Width, b.Height, scr, b.X, b.Y, Copy)) throw new Exception("现在不能截图（锁屏或系统权限窗口打开时会这样）。");
                PatBlt(dim, 0, 0, b.Width, b.Height, Black);
                Blend f = new Blend(); f.Alpha = 135;          // 亮度压到 53%
                AlphaBlend(dim, 0, 0, b.Width, b.Height, bright, 0, 0, b.Width, b.Height, f);
            }
            catch { Dispose(); throw; }
            finally { ReleaseDC(IntPtr.Zero, scr); }
        }

        // 把 part 这一块画到 g 上：整体压暗，选中的部分保持原样
        public void Draw(Graphics g, Rectangle part, Rectangle selected)
        {
            IntPtr h = g.GetHdc();
            try
            {
                BitBlt(h, part.X, part.Y, part.Width, part.Height, dim, part.X, part.Y, Copy);
                Rectangle s = Rectangle.Intersect(part, selected);
                if (s.Width > 0 && s.Height > 0) BitBlt(h, s.X, s.Y, s.Width, s.Height, bright, s.X, s.Y, Copy);
            }
            finally { g.ReleaseHdc(h); }
        }

        public Bitmap Crop(Rectangle r)
        {
            Bitmap b = new Bitmap(r.Width, r.Height, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(b))
            {
                IntPtr h = g.GetHdc();
                try { BitBlt(h, 0, 0, r.Width, r.Height, bright, r.X, r.Y, Copy); }
                finally { g.ReleaseHdc(h); }
            }
            return b;
        }

        public void Dispose()
        {
            if (bright != IntPtr.Zero) { if (oldBright != IntPtr.Zero) SelectObject(bright, oldBright); DeleteDC(bright); bright = IntPtr.Zero; }
            if (dim != IntPtr.Zero) { if (oldDim != IntPtr.Zero) SelectObject(dim, oldDim); DeleteDC(dim); dim = IntPtr.Zero; }
            if (bmBright != IntPtr.Zero) { DeleteObject(bmBright); bmBright = IntPtr.Zero; }
            if (bmDim != IntPtr.Zero) { DeleteObject(bmDim); bmDim = IntPtr.Zero; }
        }
    }

    // ---------------------------------------------------------------- 框选翻译：拖框选区域
    // 每个显示器盖一层“截图 + 半透明遮罩”，在任意一个屏幕上拖框，松手后把框内的截图交给 OCR
    class RegionPicker : Form
    {
        static readonly List<RegionPicker> all = new List<RegionPicker>();
        static Action<Bitmap, Rectangle> onDone;
        static bool finished;

        readonly ScreenShot shot;      // 这块屏幕的截图
        readonly Rectangle screen;     // 这块屏幕在虚拟桌面上的位置（物理像素）
        readonly float sc;
        Point start;
        Rectangle sel;
        bool dragging;

        public static bool Active { get { return all.Count > 0; } }
        Rectangle ScreenRect { get { return screen; } }

        // done(截图, 选区在桌面上的位置)；取消时 done(null, Rectangle.Empty)
        public static void Pick(Action<Bitmap, Rectangle> done)
        {
            if (Active) return;
            onDone = done;
            finished = false;
            List<ScreenShot> shots = new List<ScreenShot>();
            try { foreach (Screen scr in Screen.AllScreens) shots.Add(new ScreenShot(scr.Bounds)); }   // 先把所有屏幕截下来，再盖遮罩
            catch { foreach (ScreenShot x in shots) x.Dispose(); throw; }
            foreach (ScreenShot x in shots)
            {
                RegionPicker f = new RegionPicker(x);
                all.Add(f);
                f.Show();
            }
            // 鼠标所在屏幕的遮罩拿焦点，这样按 Esc 能取消
            foreach (RegionPicker f in all)
                if (f.ScreenRect.Contains(Cursor.Position)) { Win.SetForegroundWindow(f.Handle); f.Activate(); }
        }

        static void Finish(Bitmap crop, Rectangle where)
        {
            if (finished) return;
            finished = true;
            Action<Bitmap, Rectangle> cb = onDone;
            onDone = null;
            foreach (RegionPicker f in all.ToArray()) f.Close();
            all.Clear();
            if (cb != null) cb(crop, where);
        }

        RegionPicker(ScreenShot screenShot)
        {
            screen = screenShot.Bounds;
            shot = screenShot;
            sc = Win.ScaleAt(new Point(screen.Left + screen.Width / 2, screen.Top + screen.Height / 2));
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = false;
            TopMost = true;
            DoubleBuffered = true;
            KeyPreview = true;
            Cursor = Cursors.Cross;
            Bounds = screen;
            KeyDown += delegate(object o, KeyEventArgs e) { if (e.KeyCode == Keys.Escape) Finish(null, Rectangle.Empty); };
        }

        protected override CreateParams CreateParams
        {
            get { CreateParams cp = base.CreateParams; cp.ExStyle |= 0x80; /*WS_EX_TOOLWINDOW*/ return cp; }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            // 不同缩放的屏幕上，窗体位置以物理像素为准，不让系统自动缩放
            Win.SetWindowPos(Handle, new IntPtr(-1) /*TOPMOST*/, screen.Left, screen.Top, screen.Width, screen.Height, 0x0010 /*NOACTIVATE*/);
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x02E0) { m.Result = IntPtr.Zero; return; }   // WM_DPICHANGED：忽略，保持铺满本屏
            base.WndProc(ref m);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Right) { Finish(null, Rectangle.Empty); return; }
            if (e.Button != MouseButtons.Left) return;
            dragging = true;
            start = e.Location;
            sel = new Rectangle(start, Size.Empty);
            Invalidate();
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (!dragging) return;
            int x1 = Math.Max(0, Math.Min(ClientSize.Width, e.X)), y1 = Math.Max(0, Math.Min(ClientSize.Height, e.Y));
            Rectangle old = sel;
            sel = Rectangle.FromLTRB(Math.Min(start.X, x1), Math.Min(start.Y, y1), Math.Max(start.X, x1), Math.Max(start.Y, y1));
            if (sel == old) return;
            // 只重画选框附近变了的部分；刚开始拖时要擦掉顶上的提示，整屏画一次
            if (Empty(old) || Empty(sel)) Invalidate(); else Invalidate(Rectangle.Union(Touched(old), Touched(sel)));
        }

        static bool Empty(Rectangle r) { return r.Width <= 0 || r.Height <= 0; }

        // 画一个选框会动到的范围：边框，加上旁边的尺寸文字
        Rectangle Touched(Rectangle r)
        {
            int m = (int)(4 * sc), label = (int)(32 * sc);
            return Rectangle.FromLTRB(r.Left - m, r.Top - label, Math.Max(r.Right, r.Left + (int)(160 * sc)) + m, r.Bottom + label);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left || !dragging) return;
            dragging = false;
            if (sel.Width < 8 || sel.Height < 8) { sel = Rectangle.Empty; Invalidate(); return; }   // 只是点了一下，继续等拖框
            Rectangle r = Rectangle.Intersect(sel, new Rectangle(Point.Empty, screen.Size));
            Bitmap crop = shot.Crop(r);
            Finish(crop, new Rectangle(screen.Left + r.Left, screen.Top + r.Top, r.Width, r.Height));
        }

        protected override void OnPaintBackground(PaintEventArgs e) { }     // OnPaint 会画满，不用先刷底色

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            shot.Draw(g, e.ClipRectangle, sel);
            if (!Empty(sel))
            {
                using (Pen pen = new Pen(Color.FromArgb(37, 99, 235), Math.Max(2f, 2f * sc)))
                    g.DrawRectangle(pen, sel);
                using (Font f = Win.UiFont(9f, sc, FontStyle.Regular))
                {
                    string size = sel.Width + " × " + sel.Height;
                    int ty = sel.Top - f.Height - (int)(6 * sc);
                    if (ty < 0) ty = sel.Bottom + (int)(4 * sc);
                    TextRenderer.DrawText(g, size, f, new Point(sel.Left, ty), Color.White);
                }
            }
            else
            {
                using (Font f = Win.UiFont(12f, sc, FontStyle.Regular))
                {
                    string hint = "拖动鼠标，框选要翻译的区域     Esc 或右键取消";
                    Size ts = TextRenderer.MeasureText(hint, f);
                    Rectangle box = new Rectangle((ClientSize.Width - ts.Width) / 2 - (int)(16 * sc), (int)(40 * sc), ts.Width + (int)(32 * sc), ts.Height + (int)(16 * sc));
                    using (GraphicsPath gp = Win.RoundRect(box, 8 * sc))
                    using (SolidBrush bg = new SolidBrush(Color.FromArgb(220, 32, 33, 36)))
                    {
                        g.SmoothingMode = SmoothingMode.AntiAlias;
                        g.FillPath(bg, gp);
                    }
                    TextRenderer.DrawText(g, hint, f, box, Color.White, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                }
            }
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            shot.Dispose();
            all.Remove(this);
            base.OnFormClosed(e);
            if (all.Count == 0 && !finished) Finish(null, Rectangle.Empty);   // 被别的方式关掉时也要回调
        }
    }

    // ---------------------------------------------------------------- 框选翻译：Windows 自带 OCR
    static class ScreenOcr
    {
        public class OWord { public string Text; public RectangleF R; }
        public class Line
        {
            public List<OWord> Words = new List<OWord>();
            public string Text;
            public float Left, Top, Right, Bottom;
            public float Size;   // 估计的字高（从上伸部到下伸部），和这一行碰巧有哪些字母无关
            public float H { get { return Bottom - Top; } }
        }
        public class Block
        {
            public List<Line> Lines = new List<Line>();
            public string Text;      // 原文（多行已接成一段）
            public Rectangle Rect;   // 在截图里的位置
            public bool Translate;   // 需要翻译（已经是目标语言、纯数字的块不翻）
            public string Trans;     // 译文
        }

        // 等待 WinRT 的异步操作（不依赖只在 Windows SDK 里才有的 Windows.winmd）
        public static Task<T> Await<T>(Windows.Foundation.IAsyncOperation<T> op)
        {
            TaskCompletionSource<T> tcs = new TaskCompletionSource<T>();
            op.Completed = delegate(Windows.Foundation.IAsyncOperation<T> o, Windows.Foundation.AsyncStatus st)
            {
                if (st == Windows.Foundation.AsyncStatus.Completed) tcs.TrySetResult(o.GetResults());
                else if (st == Windows.Foundation.AsyncStatus.Error) tcs.TrySetException(o.ErrorCode);
                else tcs.TrySetCanceled();
            };
            return tcs.Task;
        }

        static Windows.Media.Ocr.OcrEngine Engine(string lang)
        {
            try { return Windows.Media.Ocr.OcrEngine.TryCreateFromLanguage(new Windows.Globalization.Language(lang)); }
            catch { return null; }
        }

        public static bool IsCjk(char ch)
        {
            return (ch >= '一' && ch <= '鿿') || (ch >= '㐀' && ch <= '䶿') || (ch >= '　' && ch <= '〿') || (ch >= '＀' && ch <= '￯');
        }

        // 中文行：有汉字，且不是“英文里夹了一个认错的汉字”
        static bool IsZhLine(string t)
        {
            int cjk = CountCjk(t), latin = 0;
            foreach (char ch in t) if ((ch >= 'a' && ch <= 'z') || (ch >= 'A' && ch <= 'Z')) latin++;
            return cjk > 0 && (latin == 0 || (cjk >= 2 && cjk * 3 >= latin));
        }

        static int CountCjk(string t)
        {
            int n = 0;
            foreach (char ch in t) if (ch >= '一' && ch <= '鿿') n++;
            return n;
        }

        // 在后台线程调用。返回识别出的文字（已整理成段落），没有文字返回空串
        public static string Recognize(Bitmap src)
        {
            return Layout(Analyze(src));
        }

        static volatile bool enlargeFirst;      // 上一次框选的是中文或很小的字，需要放大了才认得准

        // 在后台线程调用。返回识别出的行（坐标是截图里的像素），表格的不同列会拆成不同的行
        public static List<Line> Analyze(Bitmap src)
        {
            Windows.Media.Ocr.OcrEngine zh = Engine("zh-Hans-CN"), en = Engine("en-US");
            if (zh == null && en == null)
            {
                Windows.Media.Ocr.OcrEngine any = Windows.Media.Ocr.OcrEngine.TryCreateFromUserProfileLanguages();
                if (any == null) throw new Exception("这台电脑没有安装可用的 Windows 文字识别语言包（设置 → 时间和语言 → 语言 里添加英语或中文）。");
                en = any;
            }
            Pix pix = new Pix(src);
            // 一般先按原尺寸认：很快，还能看出有没有中文、字有多大。上一次需要放大，这一次就直接放大了认
            bool enlarge = enlargeFirst;
            int k;
            Windows.Media.Ocr.OcrResult[] r;
            using (Bitmap bmp = Prepare(src, enlarge, out k)) r = Recognize(bmp, zh, en);
            List<Line> zhLines = Lines(r[0], k, pix), enLines = Lines(r[1], k, pix);
            bool anyZh = zhLines.Exists(delegate(Line l) { return IsZhLine(l.Text); });
            // 英文字高 13 像素以上，放大与否认得一样准（高分屏上基本都是）；更小的英文、所有中文，放大 2 倍更准
            enlargeFirst = anyZh || en == null || enLines.Count == 0 || WordHeight(r[1]) < 13 * k;
            if (enlargeFirst && !enlarge)
            {
                int k2;
                using (Bitmap bmp = Prepare(src, true, out k2))
                {
                    if (k2 > k)
                    {
                        r = Recognize(bmp, anyZh || en == null || enLines.Count == 0 ? zh : null, en);
                        List<Line> z2 = Lines(r[0], k2, pix), e2 = Lines(r[1], k2, pix);
                        if (z2.Count > 0) zhLines = z2;
                        if (e2.Count > 0) enLines = e2;
                        anyZh = anyZh || z2.Exists(delegate(Line l) { return IsZhLine(l.Text); });
                    }
                }
            }
            // 没有中文：直接用英文识别器（认英文更准）
            if (!anyZh) return MergeRows(enLines.Count > 0 ? enLines : zhLines, pix);
            // 有中文：以中文识别器为准（它能认中英文），其中英文的行换成英文识别器认出的同一行
            //（中文识别器读英文时偶尔会把字母认成一个汉字，比如 IT → 仃）
            for (int i = 0; i < zhLines.Count; i++)
            {
                Line l = zhLines[i];
                if (IsZhLine(l.Text)) continue;
                Line best = null; float bestOverlap = 0;
                foreach (Line e in enLines)
                {
                    float ov = Math.Min(l.Bottom, e.Bottom) - Math.Max(l.Top, e.Top);
                    float hov = Math.Min(l.Right, e.Right) - Math.Max(l.Left, e.Left);
                    if (ov > 0.5f * Math.Min(l.H, e.H) && hov > 0 && ov > bestOverlap) { best = e; bestOverlap = ov; }
                }
                if (best != null && !IsZhLine(best.Text)) zhLines[i] = best;
            }
            return MergeRows(zhLines, pix);
        }

        // 几个识别器同时认同一张图；没有的识别器（null）结果也是 null
        static Windows.Media.Ocr.OcrResult[] Recognize(Bitmap bmp, params Windows.Media.Ocr.OcrEngine[] engines)
        {
            using (Windows.Graphics.Imaging.SoftwareBitmap sb = ToSoftwareBitmap(bmp))
            {
                Task<Windows.Media.Ocr.OcrResult>[] t = new Task<Windows.Media.Ocr.OcrResult>[engines.Length];
                for (int i = 0; i < t.Length; i++)
                    t[i] = engines[i] == null ? Task.FromResult<Windows.Media.Ocr.OcrResult>(null) : Await(engines[i].RecognizeAsync(sb));
                Task.WaitAll(t);
                Windows.Media.Ocr.OcrResult[] r = new Windows.Media.Ocr.OcrResult[t.Length];
                for (int i = 0; i < t.Length; i++) r[i] = t[i].Result;
                return r;
            }
        }

        // 所有词的高度的中位数（像素），没有词返回 0
        static double WordHeight(Windows.Media.Ocr.OcrResult r)
        {
            List<double> h = new List<double>();
            if (r != null) foreach (Windows.Media.Ocr.OcrLine l in r.Lines) foreach (Windows.Media.Ocr.OcrWord w in l.Words) h.Add(w.BoundingRect.Height);
            h.Sort();
            return h.Count == 0 ? 0 : h[h.Count / 2];
        }

        // 给识别器用的图：原尺寸，或者放大 2 倍（图太大就不放大，k 返回实际倍数）
        static Bitmap Prepare(Bitmap src, bool enlarge, out int k)
        {
            int max = (int)Windows.Media.Ocr.OcrEngine.MaxImageDimension;
            k = enlarge && src.Width * 2 <= max && src.Height * 2 <= max && (long)src.Width * src.Height <= 4000000L ? 2 : 1;
            if (k == 1 && src.Width <= max && src.Height <= max)
                return src.Clone(new Rectangle(0, 0, src.Width, src.Height), System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            int w = Math.Min(src.Width * k, max), h = Math.Min(src.Height * k, max);
            Bitmap b = new Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(b))
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.DrawImage(src, new Rectangle(0, 0, w, h));
            }
            return b;
        }

        static Windows.Graphics.Imaging.SoftwareBitmap ToSoftwareBitmap(Bitmap bmp)
        {
            System.Drawing.Imaging.BitmapData bd = bmp.LockBits(new Rectangle(0, 0, bmp.Width, bmp.Height),
                System.Drawing.Imaging.ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            byte[] px = new byte[bd.Stride * bmp.Height];
            Marshal.Copy(bd.Scan0, px, 0, px.Length);
            bmp.UnlockBits(bd);
            return Windows.Graphics.Imaging.SoftwareBitmap.CreateCopyFromBuffer(
                Windows.Security.Cryptography.CryptographicBuffer.CreateFromByteArray(px),
                Windows.Graphics.Imaging.BitmapPixelFormat.Bgra8, bmp.Width, bmp.Height,
                Windows.Graphics.Imaging.BitmapAlphaMode.Premultiplied);
        }

        // 截图的像素：用来判断两段文字之间的空隙里有没有东西（没认出来的字、代码块），还是真的空着（表格的两列）
        class Pix
        {
            public readonly int[] P;
            public readonly int W, H;

            public Pix(Bitmap b)
            {
                W = b.Width; H = b.Height; P = new int[W * H];
                System.Drawing.Imaging.BitmapData bd = b.LockBits(new Rectangle(0, 0, W, H), System.Drawing.Imaging.ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                for (int y = 0; y < H; y++) Marshal.Copy(new IntPtr(bd.Scan0.ToInt64() + (long)y * bd.Stride), P, y * W, W);
                b.UnlockBits(bd);
            }

            static int Lum(int c) { return (((c >> 16) & 255) * 299 + ((c >> 8) & 255) * 587 + (c & 255) * 114) / 1000; }

            // 这块区域里“有内容”的列占多少（和这块区域的主色差别明显的像素所在的列）
            public float InkShare(float x0, float x1, float y0, float y1)
            {
                int xa = Math.Max(0, (int)Math.Ceiling(x0) + 1), xb = Math.Min(W, (int)Math.Floor(x1) - 1);
                int ya = Math.Max(0, (int)Math.Ceiling(y0)), yb = Math.Min(H, (int)Math.Floor(y1));
                if (xb - xa < 2 || yb - ya < 2) return 0;
                List<int> lums = new List<int>();
                for (int y = ya; y < yb; y += 2) for (int x = xa; x < xb; x += 2) lums.Add(Lum(P[y * W + x]));
                lums.Sort();
                int m = lums[lums.Count / 2], cols = 0;
                for (int x = xa; x < xb; x++)
                    for (int y = ya; y < yb; y++)
                        if (Math.Abs(Lum(P[y * W + x]) - m) > 60) { cols++; break; }
                return cols / (float)(xb - xa);
            }
        }

        const string Bullets = "•●▪■◦·∙・。.-–—*‧○◆◇►▸";

        // OCR 的行 → 我们的行。同一行里词与词之间空得很开、空隙里又没有别的东西（表格的两列被认成一行）时拆开
        static List<Line> Lines(Windows.Media.Ocr.OcrResult r, int k, Pix pix)
        {
            List<Line> list = new List<Line>();
            if (r == null) return list;
            foreach (Windows.Media.Ocr.OcrLine ol in r.Lines)
            {
                List<OWord> ws = new List<OWord>();
                float maxH = 0;
                foreach (Windows.Media.Ocr.OcrWord w in ol.Words)
                {
                    if (string.IsNullOrEmpty(w.Text)) continue;
                    OWord o = new OWord();
                    o.Text = w.Text;
                    o.R = new RectangleF((float)w.BoundingRect.X / k, (float)w.BoundingRect.Y / k, (float)w.BoundingRect.Width / k, (float)w.BoundingRect.Height / k);
                    ws.Add(o);
                    maxH = Math.Max(maxH, o.R.Height);
                }
                // 行首的项目符号（• · - 等，中文识别器常认成“。”）不算文字，免得译文把它盖掉
                if (ws.Count >= 2 && ws[0].Text.Length == 1 && Bullets.IndexOf(ws[0].Text[0]) >= 0
                    && ws[0].R.Height < 0.6f * maxH && ws[1].R.Left - ws[0].R.Right > 0.2f * maxH)
                    ws.RemoveAt(0);
                Line cur = null;
                foreach (OWord o in ws)
                {
                    if (cur != null)
                    {
                        OWord prev = cur.Words[cur.Words.Count - 1];
                        if (o.R.Left - prev.R.Right > 1.8f * maxH &&
                            pix.InkShare(prev.R.Right, o.R.Left, Math.Min(prev.R.Top, o.R.Top), Math.Max(prev.R.Bottom, o.R.Bottom)) < 0.3f)
                        { Finish(cur); list.Add(cur); cur = null; }
                    }
                    if (cur == null) cur = new Line();
                    cur.Words.Add(o);
                }
                if (cur != null) { Finish(cur); list.Add(cur); }
            }
            return list;
        }

        // 同一行被 OCR 拆成了两段（中间有没认出来的东西，比如代码块）：接回成一行
        static List<Line> MergeRows(List<Line> lines, Pix pix)
        {
            bool merged = true;
            while (merged)
            {
                merged = false;
                for (int i = 0; i < lines.Count && !merged; i++)
                    for (int j = i + 1; j < lines.Count && !merged; j++)
                    {
                        Line a = lines[i], b = lines[j];
                        float h = Math.Max(a.H, b.H);
                        float vov = Math.Min(a.Bottom, b.Bottom) - Math.Max(a.Top, b.Top);
                        if (vov < 0.6f * Math.Min(a.H, b.H)) continue;
                        Line L = a.Left <= b.Left ? a : b, R = L == a ? b : a;
                        float gap = R.Left - L.Right;
                        if (gap < -0.2f * h) continue;
                        bool join = gap <= 0.6f * h ||
                            (gap <= 6f * h && pix.InkShare(L.Right, R.Left, Math.Max(a.Top, b.Top), Math.Min(a.Bottom, b.Bottom)) >= 0.3f);
                        if (!join) continue;
                        L.Words.AddRange(R.Words);
                        L.Words.Sort(delegate(OWord x, OWord y) { return x.R.Left.CompareTo(y.R.Left); });
                        Finish(L);
                        lines[i] = L;
                        lines.RemoveAt(j);
                        merged = true;
                    }
            }
            return lines;
        }

        static void Finish(Line l)
        {
            StringBuilder sb = new StringBuilder();
            l.Left = l.Top = float.MaxValue; l.Right = l.Bottom = float.MinValue;
            foreach (OWord w in l.Words)
            {
                // 行内的词：中文字之间不要空格，英文词之间留空格
                if (sb.Length > 0 && !(IsCjk(sb[sb.Length - 1]) || IsCjk(w.Text[0]))) sb.Append(' ');
                sb.Append(w.Text);
                l.Left = Math.Min(l.Left, w.R.Left); l.Top = Math.Min(l.Top, w.R.Top);
                l.Right = Math.Max(l.Right, w.R.Right); l.Bottom = Math.Max(l.Bottom, w.R.Bottom);
            }
            l.Text = sb.ToString().Trim();
            List<float> est = new List<float>();
            foreach (OWord w in l.Words) est.Add(w.R.Height / HeightShare(w.Text));
            est.Sort();
            l.Size = est.Count > 0 ? est[est.Count / 2] : l.H;
        }

        // 一个词的框占整个字高（上伸部顶到下伸部底）的大致比例：
        // 有上伸部又有下伸部（如 Body）≈ 1；只有上伸部或大写、数字（如 Law、2021）≈ 0.78；
        // 只有下伸部（如 gap）≈ 0.78；都没有（如 scams）≈ 0.55；汉字 ≈ 0.95
        static float HeightShare(string t)
        {
            bool asc = false, desc = false, cjk = false;
            foreach (char ch in t)
            {
                if (IsCjk(ch)) cjk = true;
                else if ("gjpqy()[]{}|;,".IndexOf(ch) >= 0) desc = true;
                else if (char.IsUpper(ch) || char.IsDigit(ch) || "bdfhiklt'\"&/!?%$#@".IndexOf(ch) >= 0) asc = true;
            }
            if (cjk) return 0.95f;
            if (asc && desc) return 1f;
            if (asc || desc) return 0.78f;
            return 0.55f;
        }

        // 把一行接到前一行后面：英文加空格、中文直接连、行尾连字符断开的单词接回去
        static void Append(StringBuilder sb, string text)
        {
            if (sb.Length > 0 && text.Length > 0)
            {
                char last = sb[sb.Length - 1], first = text[0];
                if (last == '-' && char.IsLower(first)) sb.Length--;
                else if (!IsCjk(last) && !IsCjk(first)) sb.Append(' ');
            }
            sb.Append(text);
        }

        // 整理成段落文字（给翻译框用）：同一段的行接起来，行距明显变大处分段
        public static string Layout(List<Line> lines)
        {
            StringBuilder sb = new StringBuilder();
            float prevBottom = float.NaN, prevH = 0;
            foreach (Line l in lines)
            {
                if (l.Text.Length == 0) continue;
                if (sb.Length > 0 && !float.IsNaN(prevBottom) && Math.Abs(l.Top - prevBottom) > 0.8f * Math.Max(l.H, prevH)) sb.Append('\n');
                Append(sb, l.Text);
                prevBottom = l.Bottom; prevH = l.H;
            }
            return sb.ToString().Trim();
        }

        static float Center(Line l) { return (l.Top + l.Bottom) / 2f; }

        // 把行分成块（一个表格单元格、一个标题、一段文字）：上下紧挨、左右对得上、字号相近的行归为一块
        public static List<Block> Blocks(List<Line> lines)
        {
            List<Block> blocks = new List<Block>();
            List<RectangleF> rects = new List<RectangleF>();
            foreach (Line l in lines)
            {
                if (l.Text.Length == 0) continue;
                int found = -1;
                for (int i = blocks.Count - 1; i >= 0; i--)
                {
                    Line last = blocks[i].Lines[blocks[i].Lines.Count - 1];
                    float h = l.H;
                    foreach (Line bl in blocks[i].Lines) h = Math.Max(h, bl.H);
                    float gap = l.Top - last.Bottom;
                    if (gap < -0.3f * h || gap > 1.0f * h) continue;
                    if (l.H > 2f * last.H || last.H > 2f * l.H) continue;   // 字号差很多：标题和正文分开（没有上下伸部的词看起来会矮一些，所以放宽到 2 倍）
                    List<Line> bls = blocks[i].Lines;
                    if (bls.Count >= 2)   // 行距突然变大（列表的下一项、下一段）：另起一块
                    {
                        float pitch = Center(last) - Center(bls[bls.Count - 2]);
                        if (Center(l) - Center(last) > 1.2f * pitch + 1) continue;
                    }
                    RectangleF br = rects[i];
                    float hov = Math.Min(l.Right, br.Right) - Math.Max(l.Left, br.Left);
                    if (hov <= 0 && Math.Abs(l.Left - last.Left) > h) continue;
                    found = i; break;
                }
                if (found < 0)
                {
                    blocks.Add(new Block());
                    rects.Add(RectangleF.FromLTRB(l.Left, l.Top, l.Right, l.Bottom));
                    found = blocks.Count - 1;
                }
                blocks[found].Lines.Add(l);
                RectangleF r = rects[found];
                rects[found] = RectangleF.FromLTRB(Math.Min(r.Left, l.Left), Math.Min(r.Top, l.Top), Math.Max(r.Right, l.Right), Math.Max(r.Bottom, l.Bottom));
            }
            for (int i = 0; i < blocks.Count; i++)
            {
                StringBuilder sb = new StringBuilder();
                foreach (Line l in blocks[i].Lines) Append(sb, l.Text);
                blocks[i].Text = sb.ToString().Trim();
                RectangleF r = rects[i];
                blocks[i].Rect = Rectangle.FromLTRB((int)Math.Floor(r.Left), (int)Math.Floor(r.Top), (int)Math.Ceiling(r.Right), (int)Math.Ceiling(r.Bottom));
            }
            return blocks;
        }

        // 这块要不要翻：译成中文时，只翻含英文字母、且不是以中文为主的块；译成英文时，只翻含中文的块
        public static bool NeedsTranslate(string t, bool toEnglish)
        {
            int cjk = 0, latin = 0;
            foreach (char ch in t)
            {
                if (ch >= '一' && ch <= '鿿') cjk++;
                else if ((ch >= 'a' && ch <= 'z') || (ch >= 'A' && ch <= 'Z')) latin++;
            }
            if (toEnglish) return cjk > 0;
            return latin >= 2 && !Translator.ToEnglish(t);
        }
    }

    // ---------------------------------------------------------------- 框选翻译：把译文画回截图上
    static class RegionRender
    {
        static int Lum(int c) { return (((c >> 16) & 255) * 299 + ((c >> 8) & 255) * 587 + (c & 255) * 114) / 1000; }
        static int Diff(int c, Color bg) { return Math.Abs(((c >> 16) & 255) - bg.R) + Math.Abs(((c >> 8) & 255) - bg.G) + Math.Abs((c & 255) - bg.B); }

        class Info
        {
            public Color Bg, Fg;
            public float Size;
            public bool Bold;
            public List<float> WordW = new List<float>(), Stroke = new List<float>();
        }

        // 一块译文怎么画：字体、拆好的行、每行中线的位置
        class Plan
        {
            public ScreenOcr.Block B;
            public Info I;
            public Font F;
            public List<string> Lines;
            public float[] Centers;
            public float Left, LineH;
        }

        // 用截图的副本作画（不要和界面线程同时用同一张图）
        public static Bitmap Render(Bitmap src, List<ScreenOcr.Block> blocks, bool toEnglish)
        {
            Bitmap bmp = new Bitmap(src.Width, src.Height, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            using (Graphics g0 = Graphics.FromImage(bmp)) g0.DrawImage(src, new Rectangle(0, 0, src.Width, src.Height));
            int W = bmp.Width, H = bmp.Height;
            int[] px = new int[W * H];
            System.Drawing.Imaging.BitmapData bd = bmp.LockBits(new Rectangle(0, 0, W, H), System.Drawing.Imaging.ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            for (int y = 0; y < H; y++) Marshal.Copy(new IntPtr(bd.Scan0.ToInt64() + (long)y * bd.Stride), px, y * W, W);
            bmp.UnlockBits(bd);

            List<ScreenOcr.Block> todo = new List<ScreenOcr.Block>();
            foreach (ScreenOcr.Block b in blocks)
                if (b.Translate && !string.IsNullOrEmpty(b.Trans) && !Same(b.Text, b.Trans)) todo.Add(b);   // 译文和原文一样（缩写、代号）：保留原图
            Rectangle all = new Rectangle(0, 0, W, H);
            Info[] info = new Info[todo.Count];
            List<float> vals = new List<float>(), wts = new List<float>();
            for (int i = 0; i < todo.Count; i++)
            {
                Info inf = new Info();
                Rectangle r = Rectangle.Intersect(Rectangle.Inflate(todo[i].Rect, 2, 2), all);
                inf.Bg = Background(px, W, H, r);
                inf.Fg = Ink(px, W, r, inf.Bg, todo[i], all, inf);
                List<float> ls = new List<float>();
                foreach (ScreenOcr.Line l in todo[i].Lines) ls.Add(l.Size);
                ls.Sort();
                inf.Size = ls[ls.Count / 2];
                vals.AddRange(inf.Stroke); wts.AddRange(inf.WordW);
                info[i] = inf;
            }
            // 粗体：按笔画粗细把所有词分成两档，一块里大部分是粗的就用粗体
            float cut = BoldCut(vals, wts);
            foreach (Info inf in info)
            {
                float bw = 0, tw = 0;
                for (int q = 0; q < inf.Stroke.Count; q++) { tw += inf.WordW[q]; if (inf.Stroke[q] > cut) bw += inf.WordW[q]; }
                inf.Bold = tw > 0 && bw >= 0.6f * tw;
            }
            // 字号相近（相差 15% 以内）的块用同一个字号，表格里各格的字才一样大
            int[] order = new int[todo.Count];
            for (int i = 0; i < order.Length; i++) order[i] = i;
            Array.Sort(order, delegate(int a, int b) { return info[a].Size.CompareTo(info[b].Size); });
            for (int st = 0; st < order.Length; )
            {
                int en = st + 1;
                while (en < order.Length && info[order[en]].Size <= info[order[st]].Size * 1.15f) en++;
                float med = info[order[(st + en - 1) / 2]].Size;
                for (int q = st; q < en; q++) info[order[q]].Size = med;
                st = en;
            }

            using (Graphics g = Graphics.FromImage(bmp))
            using (StringFormat sf = (StringFormat)StringFormat.GenericTypographic.Clone())
            {
                g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PageUnit = GraphicsUnit.Pixel;
                // 原文的行距（以字高为单位），给只有一行、译文却要排两行的块用
                List<float> ratios = new List<float>();
                foreach (ScreenOcr.Block b in blocks)
                    for (int q = 1; q < b.Lines.Count; q++)
                    {
                        ScreenOcr.Line a = b.Lines[q - 1], c = b.Lines[q];
                        float hh = Math.Max(a.H, c.H);
                        if (hh > 0) ratios.Add(((c.Top + c.Bottom) - (a.Top + a.Bottom)) / 2f / hh);
                    }
                ratios.Sort();
                float ratio = ratios.Count > 0 ? Math.Max(1.1f, Math.Min(2.5f, ratios[ratios.Count / 2])) : 1.5f;
                List<Plan> plans = new List<Plan>();
                for (int i = 0; i < todo.Count; i++) plans.Add(MakePlan(g, sf, px, W, H, todo[i], info[i], toEnglish, ratio));
                // 先把所有原文和译文要占的地方都擦成底色，再统一写字（免得后擦的把先写的字擦掉一截）
                foreach (Plan pl in plans)
                    using (SolidBrush bg = new SolidBrush(pl.I.Bg))
                    {
                        foreach (ScreenOcr.Line l in pl.B.Lines)
                            g.FillRectangle(bg, Grow(px, W, H, l, pl.I.Bg));
                        for (int k = 0; k < pl.Lines.Count; k++)
                        {
                            float w = g.MeasureString(pl.Lines[k], pl.F, PointF.Empty, sf).Width;
                            g.FillRectangle(bg, RectangleF.Intersect(new RectangleF(pl.Left - 2, pl.Centers[k] - pl.LineH / 2f, w + 4, pl.LineH), all));
                        }
                    }
                foreach (Plan pl in plans)
                {
                    FontFamily ff = pl.F.FontFamily;
                    float asc = pl.F.Size * ff.GetCellAscent(pl.F.Style) / ff.GetEmHeight(pl.F.Style);
                    using (SolidBrush fg = new SolidBrush(pl.I.Fg))
                        for (int k = 0; k < pl.Lines.Count; k++)
                        {
                            // 让译文的字和原文那一行的字在同一高度：中线对齐
                            float baseline = pl.Centers[k] + (toEnglish ? 0.3f : 0.38f) * pl.F.Size;
                            g.DrawString(pl.Lines[k], pl.F, fg, pl.Left, baseline - asc, sf);
                        }
                    pl.F.Dispose();
                }
            }
            return bmp;
        }

        // 排一块译文。尽量保持原文的字号：先按原文的宽度排；行数多了就往右边的空白处加宽；还不够就往下面的空白处多排几行；都不行才缩小字号
        static Plan MakePlan(Graphics g, StringFormat sf, int[] px, int W, int H, ScreenOcr.Block b, Info inf, bool toEnglish, float ratio)
        {
            string family = toEnglish ? "Segoe UI" : "Microsoft YaHei UI";
            FontStyle style = inf.Bold ? FontStyle.Bold : FontStyle.Regular;
            float em0 = Math.Max(9f, inf.Size * (toEnglish ? 1.0f : 0.85f));
            List<ScreenOcr.Line> ls = new List<ScreenOcr.Line>(b.Lines);
            ls.Sort(delegate(ScreenOcr.Line x, ScreenOcr.Line y) { return x.Top.CompareTo(y.Top); });
            float[] c = new float[ls.Count];
            float lineH = 0;
            for (int i = 0; i < ls.Count; i++) { c[i] = (ls[i].Top + ls[i].Bottom) / 2f; lineH = Math.Max(lineH, ls[i].H); }
            float pitch = 0;
            if (c.Length >= 2)
            {
                List<float> d = new List<float>();
                for (int i = 1; i < c.Length; i++) d.Add(c[i] - c[i - 1]);
                d.Sort();
                pitch = d[d.Count / 2];
            }
            float left = b.Rect.Left;
            int w0 = Math.Max(1, b.Rect.Width);
            int rightFree = FreeRight(px, W, b.Rect, inf.Bg, (int)(0.3f * em0), (int)Math.Max(4, 0.5f * em0));
            int wMax = Math.Max(w0, rightFree - (int)left);
            string text = b.Trans.Replace("\r", "").Replace('\n', ' ').Trim();
            float lastBottom = ls[ls.Count - 1].Bottom;

            Plan p = new Plan();
            p.B = b; p.I = inf; p.Left = left;
            float minEm = Math.Max(9f, em0 * 0.6f);
            for (float em = em0; em >= minEm - 0.01f; em *= 0.93f)
            {
                Font f = new Font(family, em, style, GraphicsUnit.Pixel);
                float lh = f.GetHeight(g);
                float extra = Math.Max(lh, pitch > 0 ? pitch : ratio * lineH);
                List<string> lines = Wrap(g, sf, text, f, w0, toEnglish);
                if (lines.Count > c.Length && wMax > w0) lines = Wrap(g, sf, text, f, wMax, toEnglish);
                float[] centers = Centers(c, lines.Count, extra);
                bool ok = lines.Count <= c.Length;
                if (!ok)
                {
                    float used = 0;
                    foreach (string s in lines) used = Math.Max(used, g.MeasureString(s, f, PointF.Empty, sf).Width);
                    float bottomFree = FreeBottom(px, W, H, (int)left, (int)(left + used), (int)(lastBottom + 0.35f * lineH) + 1, inf.Bg);
                    ok = centers[centers.Length - 1] + lh / 2f <= bottomFree;
                }
                if (ok)
                {
                    p.F = f; p.Lines = lines; p.Centers = centers; p.LineH = lh;
                    return p;
                }
                f.Dispose();
            }
            // 实在放不下：最小字号、行距收紧，照样画出来
            {
                Font f = new Font(family, minEm, style, GraphicsUnit.Pixel);
                List<string> lines = Wrap(g, sf, text, f, wMax, toEnglish);
                float lh = f.GetHeight(g);
                float[] centers = new float[lines.Count];
                for (int k = 0; k < lines.Count; k++) centers[k] = c[0] + k * lh * 1.05f;
                p.F = f; p.Lines = lines; p.Centers = centers; p.LineH = lh;
                return p;
            }
        }

        // 原文一行要擦掉的范围：字框四周各往外扩一点（行内代码块的底色、下划线比字大一圈），碰到表格线就停
        static Rectangle Grow(int[] px, int W, int H, ScreenOcr.Line l, Color bg)
        {
            float c = (l.Top + l.Bottom) / 2f, half = l.H / 2f + 3;
            int x0 = Math.Max(0, (int)Math.Floor(l.Left) - 2), x1 = Math.Min(W - 1, (int)Math.Ceiling(l.Right) + 2);
            int y0 = Math.Max(0, (int)Math.Floor(c - half)), y1 = Math.Min(H - 1, (int)Math.Ceiling(c + half));
            int ext = Math.Max(3, (int)(0.35f * l.H));
            for (int k = 0; k < ext && y0 > 0 && !RowIsRule(px, W, x0, x1, y0 - 1, bg); k++) y0--;
            for (int k = 0; k < ext && y1 < H - 1 && !RowIsRule(px, W, x0, x1, y1 + 1, bg); k++) y1++;
            for (int k = 0; k < ext && x0 > 0 && !ColIsRule(px, W, y0, y1, x0 - 1, bg); k++) x0--;
            for (int k = 0; k < ext && x1 < W - 1 && !ColIsRule(px, W, y0, y1, x1 + 1, bg); k++) x1++;
            return Rectangle.FromLTRB(x0, y0, x1 + 1, y1 + 1);
        }

        // 这一行（一列）像素是不是一条线：一大半都和底色不一样
        static bool RowIsRule(int[] px, int W, int x0, int x1, int y, Color bg)
        {
            int on = 0;
            for (int x = x0; x <= x1; x++) if (Diff(px[y * W + x], bg) > 36) on++;
            return on * 2 > x1 - x0 + 1;
        }

        static bool ColIsRule(int[] px, int W, int y0, int y1, int x, Color bg)
        {
            int on = 0;
            for (int y = y0; y <= y1; y++) if (Diff(px[y * W + x], bg) > 36) on++;
            return on * 2 > y1 - y0 + 1;
        }

        // 每行译文的中线：前几行对齐原文各行，多出来的行按原文行距往下排
        static float[] Centers(float[] c, int n, float extra)
        {
            float[] r = new float[Math.Max(1, n)];
            for (int k = 0; k < r.Length; k++) r[k] = k < c.Length ? c[k] : c[c.Length - 1] + (k - c.Length + 1) * extra;
            return r;
        }

        // 块的右边，一直到碰上别的东西（字、表格线）之前，都是空白
        static int FreeRight(int[] px, int W, Rectangle r, Color bg, int skip, int pad)
        {
            for (int x = Math.Min(W - 1, r.Right + skip); x < W; x++)
                for (int y = Math.Max(0, r.Top); y < r.Bottom && y < px.Length / W; y++)
                    if (Diff(px[y * W + x], bg) > 36) return Math.Max(r.Right, x - pad);
            return W - 2;
        }

        // 块的下面，一直到碰上别的东西之前的最后一行
        static float FreeBottom(int[] px, int W, int H, int x0, int x1, int y0, Color bg)
        {
            x0 = Math.Max(0, x0); x1 = Math.Min(W - 1, x1);
            for (int y = Math.Max(0, y0); y < H; y++)
                for (int x = x0; x <= x1; x++)
                    if (Diff(px[y * W + x], bg) > 36) return y - 2;
            return H - 1;
        }

        // 折行：英文按词，中文按字（英文单词、数字不拆开）；逗号句号这类标点不放在行首
        static List<string> Wrap(Graphics g, StringFormat sf, string text, Font f, float width, bool toEnglish)
        {
            List<string> tokens = new List<string>();
            StringBuilder tok = new StringBuilder();
            foreach (char ch in text)
            {
                bool word = ch < 128 && !char.IsWhiteSpace(ch);
                if (char.IsWhiteSpace(ch)) { tok.Append(' '); tokens.Add(tok.ToString()); tok.Length = 0; continue; }
                if (word) { tok.Append(ch); continue; }
                if (tok.Length > 0) { tokens.Add(tok.ToString()); tok.Length = 0; }
                tokens.Add(ch.ToString());
            }
            if (tok.Length > 0) tokens.Add(tok.ToString());

            List<string> lines = new List<string>();
            string cur = "";
            foreach (string t in tokens)
            {
                string cand = cur + t;
                if (cur.Length == 0 || g.MeasureString(cand.TrimEnd(), f, PointF.Empty, sf).Width <= width) { cur = cand; continue; }
                if ("，。、；：？！）》」』”’…,.;:?!)%".IndexOf(t[0]) >= 0) { cur = cand; continue; }   // 行首禁则
                lines.Add(cur.TrimEnd());
                cur = t.TrimStart();
                // 一个词比整行还宽：按字拆开
                while (cur.Length > 1 && g.MeasureString(cur.TrimEnd(), f, PointF.Empty, sf).Width > width)
                {
                    int n = cur.Length - 1;
                    while (n > 1 && g.MeasureString(cur.Substring(0, n), f, PointF.Empty, sf).Width > width) n--;
                    lines.Add(cur.Substring(0, n));
                    cur = cur.Substring(n);
                }
            }
            if (cur.Trim().Length > 0 || lines.Count == 0) lines.Add(cur.TrimEnd());
            return lines;
        }

        static bool Same(string a, string b)
        {
            StringBuilder x = new StringBuilder(), y = new StringBuilder();
            foreach (char ch in a) if (char.IsLetterOrDigit(ch)) x.Append(char.ToLowerInvariant(ch));
            foreach (char ch in b) if (char.IsLetterOrDigit(ch)) y.Append(char.ToLowerInvariant(ch));
            return x.ToString() == y.ToString();
        }

        // 块周围一圈像素的中位色 = 底色
        static Color Background(int[] px, int W, int H, Rectangle r)
        {
            Rectangle o = Rectangle.Intersect(Rectangle.Inflate(r, 2, 2), new Rectangle(0, 0, W, H));
            List<int> ring = new List<int>();
            for (int x = o.Left; x < o.Right; x++) { ring.Add(px[o.Top * W + x]); ring.Add(px[(o.Bottom - 1) * W + x]); }
            for (int y = o.Top; y < o.Bottom; y++) { ring.Add(px[y * W + o.Left]); ring.Add(px[y * W + o.Right - 1]); }
            if (ring.Count == 0) return Color.White;
            ring.Sort(delegate(int a, int b) { return Lum(a).CompareTo(Lum(b)); });
            int cc = ring[ring.Count / 2];
            return Color.FromArgb(255, (cc >> 16) & 255, (cc >> 8) & 255, cc & 255);
        }

        // 和底色反差最大的那些像素的平均色 = 文字颜色；顺便量出每个词的笔画粗细（和字高之比），用来判断粗体
        static Color Ink(int[] px, int W, Rectangle r, Color bg, ScreenOcr.Block b, Rectangle all, Info inf)
        {
            int bl = (bg.R * 299 + bg.G * 587 + bg.B * 114) / 1000;
            int maxD = 0;
            for (int y = r.Top; y < r.Bottom; y++)
                for (int x = r.Left; x < r.Right; x++) maxD = Math.Max(maxD, Math.Abs(Lum(px[y * W + x]) - bl));
            if (maxD < 40) return bl > 128 ? Color.FromArgb(31, 35, 40) : Color.White;
            long sr = 0, sg = 0, sb = 0; int n = 0;
            for (int y = r.Top; y < r.Bottom; y++)
                for (int x = r.Left; x < r.Right; x++)
                {
                    int c = px[y * W + x];
                    if (Math.Abs(Lum(c) - bl) >= maxD * 0.75) { sr += (c >> 16) & 255; sg += (c >> 8) & 255; sb += c & 255; n++; }
                }
            foreach (ScreenOcr.Line l in b.Lines)
                foreach (ScreenOcr.OWord w in l.Words)
                {
                    Rectangle wr = Rectangle.Intersect(Rectangle.Round(w.R), all);
                    List<int> runs = new List<int>();
                    for (int y = wr.Top; y < wr.Bottom; y++)
                    {
                        int run = 0;
                        for (int x = wr.Left; x <= wr.Right; x++)
                        {
                            bool on = x < wr.Right && Math.Abs(Lum(px[y * W + x]) - bl) > maxD * 0.5;
                            if (on) run++;
                            else if (run > 0) { runs.Add(run); run = 0; }
                        }
                    }
                    if (runs.Count == 0 || l.Size <= 0) continue;
                    runs.Sort();
                    // 汉字的笔画本来就比英文字母细（常规体约 0.067 比 0.11），换算到同一把尺子上再比
                    int cjk = 0;
                    foreach (char ch in w.Text) if (ScreenOcr.IsCjk(ch)) cjk++;
                    float st = runs[runs.Count / 2] / l.Size * (cjk * 2 > w.Text.Length ? 1.65f : 1f);
                    if (st > 0.45f) continue;   // 不是正常的字（代码块底色、图标）：不算
                    inf.Stroke.Add(st);
                    inf.WordW.Add(wr.Width);
                }
            return Color.FromArgb((int)(sr / n), (int)(sg / n), (int)(sb / n));
        }

        // 粗体分界：所有词的笔画粗细明显分成两档时取两档中间，否则用经验值（常规体约 0.10~0.12，粗体 0.15 以上）
        static float BoldCut(List<float> v, List<float> w)
        {
            int n = v.Count;
            if (n < 2) return 0.14f;
            int[] idx = new int[n];
            for (int i = 0; i < n; i++) idx[i] = i;
            Array.Sort(idx, delegate(int a, int b) { return v[a].CompareTo(v[b]); });
            double total = 0, totalSum = 0;
            foreach (int i in idx) { total += w[i]; totalSum += w[i] * v[i]; }
            double w0 = 0, s0 = 0, best = -1; int at = -1;
            for (int q = 0; q < n - 1; q++)
            {
                w0 += w[idx[q]]; s0 += w[idx[q]] * v[idx[q]];
                double w1 = total - w0;
                if (w0 <= 0 || w1 <= 0) continue;
                double m0 = s0 / w0, m1 = (totalSum - s0) / w1;
                double between = w0 * w1 * (m1 - m0) * (m1 - m0);
                if (between > best) { best = between; at = q; }
            }
            if (at < 0) return 0.14f;
            double lw = 0, ls = 0;
            for (int q = 0; q <= at; q++) { lw += w[idx[q]]; ls += w[idx[q]] * v[idx[q]]; }
            double lo = ls / lw, hi = (totalSum - ls) / (total - lw);
            if (hi / lo < 1.25) return 0.14f;
            // 常规体约 0.10~0.12，粗体 0.15 以上：分界只在这中间取，免得全是常规体时被硬分成两档
            return Math.Max(0.125f, Math.Min(0.16f, (v[idx[at]] + v[idx[at + 1]]) / 2f));
        }
    }

    // ---------------------------------------------------------------- 框选翻译：原地显示译文
    // 一个和选区一样大的窗口，盖在原来的位置上：先显示截图，翻译好后换成“译文版截图”
    class RegionOverlay : Form
    {
        readonly Bitmap orig;
        Bitmap trans;
        bool showOrig;
        readonly Rectangle at;
        readonly RegionBar bar;
        public event Action TextModeRequested, RetryRequested;
        public string CopyText;

        public RegionOverlay(Bitmap crop, Rectangle where, Theme th)
        {
            orig = crop; at = where;
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = false;
            TopMost = true;
            DoubleBuffered = true;
            KeyPreview = true;
            Bounds = where;
            Cursor = Cursors.SizeAll;
            bar = new RegionBar(th, Win.ScaleAt(new Point(where.Left, where.Top)));
            bar.OrigClicked += delegate { showOrig = !showOrig; bar.SetOrig(showOrig); Invalidate(); };
            bar.CopyClicked += delegate
            {
                if (string.IsNullOrEmpty(CopyText)) return;
                try { Clipboard.SetText(CopyText); bar.Flash("已复制"); } catch { }
            };
            bar.TextClicked += delegate { if (TextModeRequested != null) TextModeRequested(); };
            bar.RetryClicked += delegate { if (RetryRequested != null) RetryRequested(); };
            bar.CloseClicked += delegate { Close(); };
            bar.Clicked += delegate { if (!IsDisposed) { Win.SetForegroundWindow(Handle); Activate(); } };   // 点完工具条，键盘焦点还给译文窗口（Esc、空格才有效）
            KeyDown += delegate(object o, KeyEventArgs e)
            {
                if (e.KeyCode == Keys.Escape) Close();
                else if (e.KeyCode == Keys.Space && !showOrig && trans != null) { showOrig = true; bar.SetOrig(true); Invalidate(); }
            };
            KeyUp += delegate(object o, KeyEventArgs e)
            {
                if (e.KeyCode == Keys.Space && showOrig) { showOrig = false; bar.SetOrig(false); Invalidate(); }
            };
            LocationChanged += delegate { PlaceBar(); };
        }

        protected override CreateParams CreateParams
        {
            get { CreateParams cp = base.CreateParams; cp.ExStyle |= 0x80; /*WS_EX_TOOLWINDOW*/ return cp; }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Win.SetWindowPos(Handle, new IntPtr(-1) /*TOPMOST*/, at.Left, at.Top, at.Width, at.Height, 0x0010 /*NOACTIVATE*/);
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x02E0) { m.Result = IntPtr.Zero; return; }   // WM_DPICHANGED：保持截图 1:1 显示
            base.WndProc(ref m);
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            bar.Owner = this;
            bar.Show();
            PlaceBar();
            Win.SetForegroundWindow(Handle);
            Activate();
        }

        void PlaceBar()
        {
            if (!bar.Visible) return;
            Rectangle me = new Rectangle(Location, Size);
            Rectangle wa = Screen.FromRectangle(me).WorkingArea;
            int x = Math.Max(wa.Left, Math.Min(me.Right - bar.Width, wa.Right - bar.Width));
            int y = me.Bottom + 4;
            if (y + bar.Height > wa.Bottom) y = me.Top - bar.Height - 4;
            if (y < wa.Top) y = me.Bottom - bar.Height - 4;
            bar.Location = new Point(x, y);
        }

        // hasText：已经识别出文字，可以点“文字版”；failed：翻译失败，可以点“重试”
        public void SetStatus(string text, bool error, bool hasText, bool failed)
        {
            bar.SetButtons(false, hasText, failed);
            bar.SetStatus(text, error);
            PlaceBar();
        }

        // 没什么可看的（比如没识别到文字）：提示停留一会儿自己关掉
        public void CloseSoon(int ms)
        {
            System.Windows.Forms.Timer t = new System.Windows.Forms.Timer();
            t.Interval = ms;
            t.Tick += delegate { t.Stop(); t.Dispose(); if (!IsDisposed) Close(); };
            t.Start();
        }

        public void SetTranslated(Bitmap rendered, string status)
        {
            if (trans != null) trans.Dispose();
            trans = rendered;
            showOrig = false;
            bar.SetButtons(true, true, false);
            bar.SetStatus(status, false);
            PlaceBar();
            Invalidate();
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Right) { Close(); return; }
            if (e.Button == MouseButtons.Left)   // 拖动挪开，免得挡住后面的内容
            {
                Win.ReleaseCapture();
                Win.SendMessage(Handle, 0xA1 /*WM_NCLBUTTONDOWN*/, new IntPtr(2 /*HTCAPTION*/), IntPtr.Zero);
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            Bitmap img = showOrig || trans == null ? orig : trans;
            g.DrawImage(img, new Rectangle(0, 0, img.Width, img.Height));
            using (Pen pen = new Pen(Color.FromArgb(37, 99, 235), 2f))
                g.DrawRectangle(pen, 1, 1, Width - 2, Height - 2);
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            bar.Close();
            orig.Dispose();
            if (trans != null) trans.Dispose();
            base.OnFormClosed(e);
        }
    }

    // 框选翻译结果下面的小工具条：状态、原文、复制译文、文字版、关闭
    class RegionBar : Form
    {
        readonly Theme th;
        readonly float sc;
        readonly Font font;
        readonly Label status;
        readonly Pill origBtn, copyBtn, textBtn, retryBtn, closeBtn;
        public event Action OrigClicked, CopyClicked, TextClicked, RetryClicked, CloseClicked, Clicked;
        readonly System.Windows.Forms.Timer flashTimer = new System.Windows.Forms.Timer();
        string lastStatus = "";

        public RegionBar(Theme theme, float scale)
        {
            th = theme; sc = scale;
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = false;
            TopMost = true;
            BackColor = th.Bg;
            font = Win.UiFont(9f, sc, FontStyle.Regular);
            status = new Label();
            status.AutoSize = true;
            status.Font = font;
            status.ForeColor = th.Sub;
            status.BackColor = th.Bg;
            status.Text = "正在识别文字…";
            Controls.Add(status);
            origBtn = new Pill("看原文", th, font); origBtn.Click += delegate { if (OrigClicked != null) OrigClicked(); };
            copyBtn = new Pill("复制译文", th, font); copyBtn.Click += delegate { if (CopyClicked != null) CopyClicked(); };
            textBtn = new Pill("文字版", th, font); textBtn.Click += delegate { if (TextClicked != null) TextClicked(); };
            retryBtn = new Pill("重试", th, font); retryBtn.Active = true; retryBtn.Click += delegate { if (RetryClicked != null) RetryClicked(); };
            closeBtn = new Pill("✕", th, font); closeBtn.Click += delegate { if (CloseClicked != null) CloseClicked(); };
            origBtn.Visible = copyBtn.Visible = textBtn.Visible = retryBtn.Visible = false;
            foreach (Pill p in new Pill[] { origBtn, copyBtn, retryBtn, textBtn, closeBtn })
            {
                p.FitWidth(sc);
                p.Click += delegate { if (Clicked != null && !IsDisposed) Clicked(); };
                Controls.Add(p);
            }
            KeyPreview = true;
            KeyDown += delegate(object o, KeyEventArgs e) { if (e.KeyCode == Keys.Escape && CloseClicked != null) CloseClicked(); };
            flashTimer.Interval = 1200;
            flashTimer.Tick += delegate { flashTimer.Stop(); status.Text = lastStatus; Relayout(); };
            SetButtons(false, false, false);
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        protected override CreateParams CreateParams
        {
            get { CreateParams cp = base.CreateParams; cp.ExStyle |= 0x80 | 0x08000000; /*TOOLWINDOW | NOACTIVATE*/ return cp; }
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x02E0) { m.Result = IntPtr.Zero; return; }
            base.WndProc(ref m);
        }

        void Relayout()
        {
            int pad = (int)(6 * sc), gap = (int)(2 * sc);
            int h = (int)(32 * sc);
            int x = pad + (int)(4 * sc);
            Size ts = TextRenderer.MeasureText(status.Text, font);
            status.Location = new Point(x, (h - ts.Height) / 2);
            x += ts.Width + (int)(10 * sc);
            foreach (Pill p in new Pill[] { origBtn, copyBtn, retryBtn, textBtn, closeBtn })
            {
                if (!shown.Contains(p)) continue;
                p.Location = new Point(x, (h - p.Height) / 2);
                x += p.Width + gap;
            }
            Size = new Size(x + pad, h);
            Invalidate();
        }

        public void SetStatus(string text, bool error)
        {
            lastStatus = text;
            status.Text = text;
            status.ForeColor = error ? th.Error : th.Sub;
            Relayout();
        }

        // 窗口还没显示时，控件的 Visible 总是 false，所以自己记着哪些按钮要排进去
        readonly List<Pill> shown = new List<Pill>();

        public void SetButtons(bool ready, bool hasText, bool failed)
        {
            shown.Clear();
            origBtn.Visible = copyBtn.Visible = ready;
            retryBtn.Visible = failed;
            textBtn.Visible = hasText;
            if (ready) { shown.Add(origBtn); shown.Add(copyBtn); }
            if (failed) shown.Add(retryBtn);
            if (hasText) shown.Add(textBtn);
            shown.Add(closeBtn);
            Relayout();
        }

        public void SetOrig(bool on) { origBtn.Active = on; origBtn.Text = on ? "看译文" : "看原文"; origBtn.FitWidth(sc); Relayout(); }

        public void Flash(string text) { status.Text = text; Relayout(); flashTimer.Stop(); flashTimer.Start(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            using (Pen p = new Pen(th.Border)) e.Graphics.DrawRectangle(p, 0, 0, Width - 1, Height - 1);
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            flashTimer.Dispose();
            base.OnFormClosed(e);
        }
    }

    // ---------------------------------------------------------------- 托盘主程序
    class TrayApp : ApplicationContext
    {
        readonly NotifyIcon tray;
        readonly HotkeyWindow hotkey, speakKey, regionKey;
        readonly ToolStripMenuItem regionItem, autoStartItem, engGoogle, engAi, prioDeep, prioQwen, selBtnItem, lockItem, silentItem;
        static readonly Icon IconOn = MakeIcon(Color.FromArgb(22, 163, 74));      // 绿色：正常工作
        static readonly Icon IconSilent = MakeIcon(Color.FromArgb(234, 88, 12));  // 橙色：静默中
        readonly FloatButton floatBtn;
        readonly SelectionWatcher watcher;
        readonly Control invoker;
        Config cfg;
        Popup current;
        bool busy;
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        const string RunName = "HuaciTranslator";

        FileSystemWatcher configWatch;
        readonly System.Windows.Forms.Timer configTimer = new System.Windows.Forms.Timer();
        int configTries;

        public TrayApp(bool restarted)
        {
            Config.EnsureFile();
            Config.EnsureQwenBlock();
            cfg = Config.Load();

            invoker = new Control();
            invoker.CreateControl();
            Speaker.Init();

            ContextMenuStrip menu = new ContextMenuStrip();
            silentItem = new ToolStripMenuItem("静默模式（暂停划词翻译）");
            silentItem.Font = new Font(silentItem.Font, FontStyle.Bold);
            silentItem.Click += delegate { SetSilent(!cfg.Silent); };
            menu.Items.Add(silentItem);
            menu.Items.Add(new ToolStripSeparator());
            ToolStripMenuItem engine = new ToolStripMenuItem("翻译引擎");
            engGoogle = new ToolStripMenuItem("谷歌翻译（免费）");
            engAi = new ToolStripMenuItem("AI 翻译");
            engGoogle.Click += delegate { SetEngine("google"); };
            engAi.Click += delegate { SetEngine("ai"); };
            engine.DropDownItems.Add(engGoogle);
            engine.DropDownItems.Add(engAi);
            engine.DropDownItems.Add(new ToolStripSeparator());
            ToolStripMenuItem prio = new ToolStripMenuItem("AI 优先级（填了多个 Key 时用哪个）");
            prioDeep = new ToolStripMenuItem("DeepSeek 优先");
            prioQwen = new ToolStripMenuItem("千问优先");
            prioDeep.Click += delegate { SetPriority("deepseek"); };
            prioQwen.Click += delegate { SetPriority("qwen"); };
            prio.DropDownItems.Add(prioDeep);
            prio.DropDownItems.Add(prioQwen);
            engine.DropDownItems.Add(prio);
            menu.Items.Add(engine);
            selBtnItem = new ToolStripMenuItem("选中文字后显示“译”按钮");
            selBtnItem.Click += delegate
            {
                cfg.SelectionButton = !cfg.SelectionButton;
                Config.Set("selection_button", cfg.SelectionButton ? "1" : "0");
                if (!cfg.SelectionButton) floatBtn.HideNow();
                SyncMenu();
            };
            menu.Items.Add(selBtnItem);
            lockItem = new ToolStripMenuItem("翻译框锁定在固定位置");
            lockItem.Click += delegate
            {
                if (!cfg.LockPosition && !cfg.HasLockPoint)
                {
                    tray.ShowBalloonTip(5000, "划词翻译", "先把翻译框拖到想要的位置，再点框上的「锁定」。", ToolTipIcon.Info);
                    return;
                }
                SetLock(!cfg.LockPosition, null);
                if (current != null && !current.IsGone)
                {
                    if (cfg.LockPosition) { cfg.LockX = current.Left; cfg.LockY = current.Top; SetLock(true, current.Location); }
                    current.SetLocked(cfg.LockPosition);
                }
            };
            menu.Items.Add(lockItem);
            regionItem = new ToolStripMenuItem("框选翻译（截图识字）");
            regionItem.Click += delegate { StartRegion(true); };
            menu.Items.Add(regionItem);
            menu.Items.Add("翻译剪贴板里的文字", null, delegate { TranslateClipboard(); });
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("编辑配置（API Key、热键）", null, delegate { OpenConfig(); });
            menu.Items.Add("重新加载配置", null, delegate { Reload(true); });
            autoStartItem = new ToolStripMenuItem("开机自动启动");
            autoStartItem.Click += delegate { ToggleAutoStart(); };
            menu.Items.Add(autoStartItem);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("退出", null, delegate { ExitThread(); });

            tray = new NotifyIcon();
            tray.Icon = cfg.Silent ? IconSilent : IconOn;
            tray.ContextMenuStrip = menu;
            tray.Visible = true;
            tray.DoubleClick += delegate { SetSilent(!cfg.Silent); };   // 双击托盘图标：切换静默 / 工作

            hotkey = new HotkeyWindow();
            hotkey.Pressed += OnHotkey;
            speakKey = new HotkeyWindow();
            speakKey.Pressed += OnSpeakHotkey;
            regionKey = new HotkeyWindow();
            regionKey.Pressed += delegate { SelectionGrabber.MaskAltRelease(); StartRegion(false); };

            floatBtn = new FloatButton();
            floatBtn.Pressed += OnFloatPressed;

            watcher = new SelectionWatcher(invoker);
            watcher.MouseDown += delegate(Point p)
            {
                if (floatBtn.Visible && !floatBtn.Bounds.Contains(p)) floatBtn.HideNow();
            };
            watcher.SelectionLikely += delegate(Point p, bool dbl)
            {
                if (busy || cfg.Silent) return;
                if (current != null && !current.IsGone && current.Bounds.Contains(p)) return;
                if (cfg.LockPosition) { AutoTranslate(dbl); return; }   // 锁定时：划词直接翻译，不用再点“译”
                if (!cfg.SelectionButton) return;
                floatBtn.ShowNear(p);
                Translator.Warm(cfg);       // 趁用户还没点，先把到翻译服务器的连接建好
            };

            Reload(false, restarted);
            WatchConfig();
        }

        // 配置文件一保存就自动生效（程序自己改的不算）
        void WatchConfig()
        {
            configTimer.Interval = 400;     // 编辑器保存时会连着写好几下，等它写完
            configTimer.Tick += delegate
            {
                configTimer.Stop();
                Config now = Config.Load();
                // 文件正被占用、或刚清空还没写完：沿用现在的设置，过一会儿再读，别把 Key 和热键当成没填
                if (!now.FromFile) { if (++configTries < 20) configTimer.Start(); return; }
                configTries = 0;
                if (now.Signature != cfg.Signature) Reload(true);
            };
            try
            {
                configWatch = new FileSystemWatcher(Config.Dir, Path.GetFileName(Config.FilePath));
                configWatch.NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size;
                FileSystemEventHandler changed = delegate
                {
                    try { invoker.BeginInvoke((MethodInvoker)delegate { configTries = 0; configTimer.Stop(); configTimer.Start(); }); } catch { }
                };
                configWatch.Changed += changed;
                configWatch.Created += changed;
                configWatch.Renamed += delegate(object o, RenamedEventArgs e) { changed(o, e); };
                configWatch.EnableRaisingEvents = true;
            }
            catch (Exception ex) { configWatch = null; Log.Error("监视配置文件", ex); }
        }

        bool readOnlyWarned;
        const string ReadOnlyHint = "程序所在的文件夹不能写入，设置没法保存。请退出后把整个文件夹移到别处（例如 D:\\HuaciTranslator）再运行。";

        void SyncMenu()
        {
            string ai = cfg.ActiveAi;
            string eff = cfg.EffectiveEngine;
            engGoogle.Checked = eff == "google";
            engAi.Checked = eff != "google";
            engAi.Text = ai == null ? "AI 翻译（还没填 DeepSeek 或千问的 Key）" : "AI 翻译：" + Config.AiName(ai);
            prioDeep.Checked = cfg.AiPriority[0] == "deepseek";
            prioQwen.Checked = cfg.AiPriority[0] == "qwen";
            selBtnItem.Checked = cfg.SelectionButton;
            lockItem.Checked = cfg.LockPosition;
            silentItem.Checked = cfg.Silent;
            regionItem.ShortcutKeyDisplayString = cfg.RegionHotkey;
            autoStartItem.Checked = IsAutoStart();
            tray.Icon = cfg.Silent ? IconSilent : IconOn;
            if (!Config.Writable && !readOnlyWarned)
            {
                readOnlyWarned = true;
                tray.ShowBalloonTip(8000, "划词翻译", ReadOnlyHint, ToolTipIcon.Warning);
            }
            string t = "划词翻译 · " + (cfg.Silent ? "静默中（双击图标恢复）" : Config.AiName(cfg.EffectiveEngine));
            if (!cfg.Silent && cfg.Hotkey.Length > 0) t += " · " + cfg.Hotkey;
            tray.Text = t.Length > 63 ? t.Substring(0, 63) : t;
        }

        // 静默模式：不弹“译”按钮、不划词即译、热键也让出来；再点一次恢复
        void SetSilent(bool on)
        {
            cfg.Silent = on;
            Config.Set("silent", on ? "1" : "0");
            ApplyHotkey();
            if (on)
            {
                floatBtn.HideNow();
                if (current != null && !current.IsGone) current.Close();
            }
            SyncMenu();
            tray.ShowBalloonTip(2000, "划词翻译", on ? "已进入静默模式，划词不再弹出。再双击托盘图标即可恢复。" : "已恢复划词翻译。", ToolTipIcon.None);
        }

        string ApplyHotkey()
        {
            string err = null;
            if (cfg.Silent || cfg.Hotkey.Length == 0) hotkey.Unregister(); else err = hotkey.Register(cfg.Hotkey);
            string err3 = null;
            if (cfg.Silent || cfg.RegionHotkey.Length == 0) regionKey.Unregister(); else err3 = regionKey.Register(cfg.RegionHotkey);
            if (err3 != null) { err3 = err3.Replace("热键", "框选翻译快捷键"); err = err == null ? err3 : err + "\n" + err3; }
            speakKeyOn = false;
            speakKeySpec = null;
            UpdateSpeakKey();
            return err;
        }

        // 朗读快捷键只在“有音标的翻译框”开着时占用，框关掉就还给其他软件
        bool speakKeyOn, speakKeyWarned;
        string speakKeySpec;
        void UpdateSpeakKey()
        {
            bool want = !cfg.Silent && cfg.SpeakHotkey.Length > 0 && current != null && !current.IsGone && current.SpeakText != null;
            if (want && (!speakKeyOn || speakKeySpec != cfg.SpeakHotkey))
            {
                string err = speakKey.Register(cfg.SpeakHotkey);
                speakKeyOn = err == null;
                speakKeySpec = cfg.SpeakHotkey;
                if (err != null && !speakKeyWarned)
                {
                    speakKeyWarned = true;
                    tray.ShowBalloonTip(5000, "划词翻译", err.Replace("热键", "朗读快捷键"), ToolTipIcon.Warning);
                }
            }
            else if (!want && speakKeyOn)
            {
                speakKey.Unregister();
                speakKeyOn = false;
            }
        }

        // 朗读快捷键：读翻译框里的单词，英式、美式依次各读一遍
        void OnSpeakHotkey(object sender, EventArgs e)
        {
            if (cfg.Silent) return;
            if (current != null && !current.IsGone && current.SpeakText != null)
                Speaker.Speak(current.SpeakText, current.SpeakOrder);
        }

        void SetLock(bool on, Point? at)
        {
            cfg.LockPosition = on;
            Config.Set("lock_position", on ? "1" : "0");
            if (at.HasValue)
            {
                cfg.LockX = at.Value.X; cfg.LockY = at.Value.Y;
                Config.Set("lock_x", cfg.LockX.ToString());
                Config.Set("lock_y", cfg.LockY.ToString());
            }
            SyncMenu();
        }

        // e：google，或 ai / deepseek / qwen（都算 AI，实际用优先级最高、已填 Key 的那个）
        void SetEngine(string e)
        {
            cfg.Engine = e == "google" ? "google" : "ai";
            Config.Set("engine", cfg.Engine);
            SyncMenu();
            if (cfg.Engine == "ai" && cfg.ActiveAi == null)
                tray.ShowBalloonTip(5000, "划词翻译", "AI 翻译需要先填 Key：右键托盘图标 →「编辑配置」，填 api_key（DeepSeek）或 qwen_api_key（千问）。", ToolTipIcon.Info);
        }

        void SetPriority(string first)
        {
            List<string> order = new List<string>();
            order.Add(first);
            foreach (string id in Config.AiIds) if (id != first) order.Add(id);
            cfg.AiPriority = order;
            Config.Set("ai_priority", string.Join(", ", order.ToArray()));
            SyncMenu();
        }

        void Reload(bool announce) { Reload(announce, false); }

        void Reload(bool announce, bool restarted)
        {
            cfg = Config.Load();
            string err = null;
            err = ApplyHotkey();
            if (!Config.Writable) err = ReadOnlyHint;
            SyncMenu();
            string how = cfg.SelectionButton ? "选中文字后点旁边的“译”按钮" : "选中文字后按热键";
            if (cfg.SelectionButton && cfg.Hotkey.Length > 0) how += "，或按 " + cfg.Hotkey;
            if (restarted)
                tray.ShowBalloonTip(4000, "划词翻译", "刚才程序意外退出，已经自动重新启动。原因记在程序目录的 error.log 里。", ToolTipIcon.Info);
            else if (err != null)
                tray.ShowBalloonTip(5000, "划词翻译", err, ToolTipIcon.Warning);
            else if (cfg.Silent)
                tray.ShowBalloonTip(3000, "划词翻译 静默中", "划词不会弹出。双击托盘图标即可恢复。", ToolTipIcon.None);
            else if (!watcher.Ok && cfg.SelectionButton)
                tray.ShowBalloonTip(5000, "划词翻译", "“译”按钮功能启动失败，请先用热键翻译。", ToolTipIcon.Warning);
            else if (announce)
                tray.ShowBalloonTip(3000, "划词翻译", "新的配置已生效。" + how + "。", ToolTipIcon.Info);
            else
                tray.ShowBalloonTip(3000, "划词翻译 已启动", how + "即可翻译。", ToolTipIcon.None);
        }

        async void OnHotkey(object sender, EventArgs e)
        {
            if (busy || cfg.Silent) return;
            busy = true;
            floatBtn.HideNow();
            Translator.Warm(cfg);
            try
            {
                Point at = Cursor.Position;
                string text = await SelectionGrabber.GrabAsync();
                Start(text, at);
            }
            catch (Exception ex) { Log.Error("翻译", ex); }
            finally { busy = false; }
        }

        string lastAutoText;
        int autoSeq;

        // 锁定状态下划词即译：直接取选中文字，显示在锁定位置
        async void AutoTranslate(bool dbl)
        {
            int my = ++autoSeq, downs = watcher.Downs;
            floatBtn.HideNow();
            Translator.Warm(cfg);
            // 等目标软件把选区更新完。双击后多等一会儿：可能还要点第三下选中整段，这时抢着取词会打断它
            await Task.Delay(dbl ? 280 : 60);
            if (my != autoSeq || busy || (dbl && watcher.Downs != downs)) return;
            busy = true;
            try
            {
                string text = await SelectionGrabber.GrabAsync();
                text = text == null ? "" : text.Trim();
                if (text.Length == 0) return;   // 没选中东西（比如只是拖了一下），什么都不做
                bool showing = current != null && !current.IsGone;
                if (showing && text == lastAutoText) return;   // 同一段文字不重复翻译
                lastAutoText = text;
                Start(text, Cursor.Position);
            }
            catch (Exception ex) { Log.Error("划词即译", ex); }
            finally { busy = false; }
        }

        async void OnFloatPressed(object sender, EventArgs e)
        {
            if (busy) { floatBtn.HideNow(); return; }
            busy = true;
            try
            {
                Point at = new Point(floatBtn.Left, floatBtn.Top);
                string text = await SelectionGrabber.GrabAsync();
                Start(text, at);
            }
            catch (Exception ex) { Log.Error("翻译", ex); }
            finally { busy = false; floatBtn.HideNow(); }   // 取词时按钮显示“…”，翻译框出来了再收起
        }

        // 框选翻译：拖框 → Windows OCR 识别 → 照常翻译（锁定时显示在锁定位置，否则显示在选区左下角）
        async void StartRegion(bool fromMenu)
        {
            if (busy || RegionPicker.Active) return;
            if (!fromMenu && cfg.Silent) return;
            Translator.Warm(cfg);
            if (floatBtn.Visible) { floatBtn.HideNow(); Win.WaitPainted(); }   // 别把“译”按钮截进去
            if (fromMenu) await Task.Delay(250);   // 等托盘菜单消失，别把菜单截进去
            try { RegionPicker.Pick(OnRegionPicked); }
            catch (Exception ex) { Log.Error("框选截图", ex); tray.ShowBalloonTip(3000, "划词翻译", ex.Message, ToolTipIcon.Warning); }
        }

        RegionOverlay regionOverlay;

        async void OnRegionPicked(Bitmap crop, Rectangle where)
        {
            if (crop == null) return;   // 取消了
            if (regionOverlay != null && !regionOverlay.IsDisposed) regionOverlay.Close();
            if (current != null && !current.IsDisposed && !cfg.LockPosition) current.Close();
            Bitmap work = crop.Clone(new Rectangle(Point.Empty, crop.Size), crop.PixelFormat);   // 后台识别、作画用副本，界面上显示的那张不动
            RegionOverlay ov = new RegionOverlay(crop, where, Theme.Current());
            regionOverlay = ov;
            ov.FormClosed += delegate { if (regionOverlay == ov) regionOverlay = null; };
            ov.Show();                  // 一松手就在原处显示“正在识别文字…”，不让人对着没动静的屏幕干等

            List<ScreenOcr.Line> lines = null;
            string err = null;
            try { lines = await Task.Run(delegate { return ScreenOcr.Analyze(work); }); }
            catch (Exception ex) { err = ex.GetBaseException().Message; Log.Error("文字识别", ex); }
            if (ov.IsDisposed) { work.Dispose(); return; }      // 没等识别完就关掉了
            string text = err == null ? ScreenOcr.Layout(lines) : "";
            if (text.Length == 0)
            {
                work.Dispose();
                ov.SetStatus(err == null ? "没有识别到文字。把页面放大一点，或把框画紧一点再试" : "文字识别失败：" + err, true, false, false);
                ov.CloseSoon(err == null ? 3000 : 8000);
                return;
            }
            List<ScreenOcr.Block> blocks = ScreenOcr.Blocks(lines);
            // 只框了一个词或一小段：用翻译框（有音标、词典释义）
            if (!cfg.RegionOverlay || (blocks.Count == 1 && text.Length <= 40))
            {
                work.Dispose();
                Start(text, new Point(where.Left, where.Bottom));
                ov.Close();
                return;
            }
            ov.TextModeRequested += delegate { Start(text, new Point(where.Left, where.Bottom)); ov.Close(); };

            bool toEn = Translator.ToEnglish(text);
            bool malay = !toEn && Translator.IsMalay(text);
            List<string> items = new List<string>();
            foreach (ScreenOcr.Block b in blocks)
            {
                b.Translate = ScreenOcr.NeedsTranslate(b.Text, toEn);
                if (b.Translate) items.Add(b.Text);
            }
            if (items.Count == 0) { work.Dispose(); ov.SetStatus(toEn ? "没有需要译成英文的中文" : "没有需要翻译的外文", false, true, false); return; }

            Job job = null;
            bool running = false;
            Action run = async delegate
            {
                if (running) return;
                running = true;
                ov.SetStatus("正在翻译…", false, true, false);
                Config c = cfg;
                string engine = c.EffectiveEngine, error = null, note = null;
                if (engine == "google" && c.Fallback && c.ActiveAi != null && Translator.GoogleDown) { engine = c.ActiveAi; note = "谷歌连不上，已改用" + Config.AiName(engine); }
                string used = engine;
                job = new Job();
                job.Cancelled = delegate { return ov.IsDisposed; };
                job.OnLine = delegate(int n)
                {
                    try { ov.BeginInvoke((MethodInvoker)delegate { if (running) ov.SetStatus("正在翻译… " + Math.Min(n, items.Count) + "/" + items.Count, false, true, false); }); } catch { }
                };
                Bitmap rendered = null;
                try
                {
                    rendered = await Task.Run(delegate
                    {
                        string e1;
                        string[] res = Translator.TranslateList(c, engine, items, toEn, malay, job, out e1);
                        if (res == null && engine == "google" && c.Fallback && c.ActiveAi != null && !ov.IsDisposed)
                        {
                            string e2;
                            res = Translator.TranslateList(c, c.ActiveAi, items, toEn, malay, job, out e2);
                            if (res != null) { used = c.ActiveAi; note = "谷歌用不了，已改用" + Config.AiName(used); }
                            else e1 = e2;
                        }
                        if (res == null) { error = e1; return (Bitmap)null; }
                        int k = 0;
                        foreach (ScreenOcr.Block b in blocks) if (b.Translate) b.Trans = res[k++];
                        return RegionRender.Render(work, blocks, toEn);
                    });
                }
                catch (Exception ex) { error = "出错了：" + ex.Message; Log.Error("框选翻译", ex); }
                running = false;
                if (ov.IsDisposed) { work.Dispose(); if (rendered != null) rendered.Dispose(); return; }
                if (rendered == null) { ov.SetStatus(error ?? "翻译失败", true, true, true); return; }
                StringBuilder copy = new StringBuilder();
                foreach (ScreenOcr.Block b in blocks)
                {
                    string t = b.Translate && !string.IsNullOrEmpty(b.Trans) ? b.Trans : b.Text;
                    if (copy.Length > 0) copy.Append("\r\n");
                    copy.Append(t);
                }
                ov.CopyText = copy.ToString();
                ov.SetTranslated(rendered, note ?? (Config.AiName(used) + " · 按住空格看原文"));
            };
            ov.RetryRequested += run;
            ov.FormClosed += delegate { if (job != null) job.Abort(); if (!running) work.Dispose(); };
            run();
        }

        void TranslateClipboard()
        {
            string text = null;
            try { if (Clipboard.ContainsText()) text = Clipboard.GetText(); } catch { }
            Start(text, Cursor.Position);
        }

        void Start(string text, Point at)
        {
            if (configWatch == null) { cfg = Config.Load(); SyncMenu(); }   // 平时改了配置会自动重新读，不用每次翻译都读一遍
            Popup old = current;

            text = text == null ? "" : text.Trim();
            bool toEn = Translator.ToEnglish(text);
            string spoken = toEn ? text : Translator.CleanWord(text);        // 查音标、朗读用的：去掉两边带上的标点
            if (Translator.IsSingleWord(spoken)) text = spoken;              // 单词就按去掉标点的来翻译，才有词典释义；短语保留标点（“Are you sure?” 是问句）
            bool malay = !toEn && Translator.IsMalay(text);
            bool wordMode = cfg.WordMode && !toEn && Translator.IsSingleWord(text);
            string direction = toEn ? "中 → 英" : DirectionLabel(malay ? "ms" : "en", wordMode);
            // 锁定位置所在的屏幕还在（外接屏可能被拔掉了），就显示在锁定位置，否则照常显示在鼠标旁
            bool useLock = cfg.LockPosition && cfg.HasLockPoint && Win.OnAnyScreen(new Point(cfg.LockX + 8, cfg.LockY + 8));
            Point lockPt = new Point(cfg.LockX, cfg.LockY);
            Popup p = new Popup(Theme.Current(), cfg.FontSize, direction, useLock ? new Point(lockPt.X + 8, lockPt.Y + 8) : at, cfg.LockPosition, cfg.ActiveAi);
            current = p;
            p.LockChanged += delegate(bool on, Point where) { SetLock(on, where); };

            if (text.Length > cfg.MaxChars)
            {
                p.BaseNote = "文字太长（" + text.Length + " 字），只翻译前 " + cfg.MaxChars + " 字。上限可以在配置里改 max_chars。";
                text = text.Substring(0, cfg.MaxChars);
            }
            string src = text, engineNow = cfg.EffectiveEngine;
            p.EngineRequested += delegate(string eng)
            {
                SetEngine(eng);
                engineNow = eng;
                if (src.Length > 0) RunJob(p, src, eng, toEn, malay, wordMode, false);
            };
            p.RetryRequested += delegate { if (src.Length > 0) RunJob(p, src, engineNow, toEn, malay, wordMode, true); };
            p.FormClosed += delegate { if (p.Job != null) p.Job.Abort(); };
            if (cfg.Phonetic && !toEn && !malay && Phonetics.Eligible(spoken))
            {
                p.SpeakText = Phonetics.Plain(spoken);
                p.SpeakHint = "点击朗读" + (cfg.SpeakHotkey.Length > 0 ? "；按 " + cfg.SpeakHotkey + " 英式、美式依次读一遍" : "");
                p.SpeakRequested += delegate(int type) { Speaker.Speak(p.SpeakText, type); };
                p.SpeakAllRequested += delegate { Speaker.Speak(p.SpeakText, p.SpeakOrder); };
                ThreadPool.QueueUserWorkItem(delegate
                {
                    Phonetics.Entry ph = null;
                    try { ph = Phonetics.Lookup(spoken); } catch (Exception ex) { Log.Note("查音标", spoken + "：" + ex.Message); }
                    Ui(p, delegate
                    {
                        if (ph != null && ph.Word != null) p.SpeakText = ph.Word;    // 按词典里的标准写法取录音，和显示的音标对得上
                        p.SetPhonetics(ph == null ? null : ph.Uk, ph == null ? null : ph.Us);
                        Speaker.Prefetch(p.SpeakText, p.SpeakOrder);
                    });
                });
            }
            p.Expect(text, toEn, wordMode);
            if (useLock) p.ShowFixed(lockPt); else p.ShowAt(at);
            if (old != null && !old.IsGone) old.Close();   // 新框显示后再关旧框
            p.FormClosed += delegate { UpdateSpeakKey(); };
            UpdateSpeakKey();

            if (text.Length == 0)
            {
                int g = p.BeginJob(cfg.EffectiveEngine);
                p.Fail(g, "没有取到选中的文字。少数软件不支持，可以先手动 Ctrl+C，再用托盘菜单「翻译剪贴板里的文字」。", true);
                return;
            }
            RunJob(p, text, cfg.EffectiveEngine, toEn, malay, wordMode, true);
        }

        static string DirectionLabel(string srcLang, bool wordMode)
        {
            string from = srcLang == "ms" ? "马来" : srcLang == "id" ? "印尼" : "英";
            return from + " → 中" + (wordMode ? " · 词典" : "");
        }

        void RunJob(Popup p, string text, string engine, bool toEn, bool malay, bool wordMode, bool allowFallback)
        {
            if (p.Job != null) p.Job.Abort();
            if (engine == "google" && allowFallback && cfg.Fallback && cfg.ActiveAi != null && Translator.GoogleDown)
            {
                RunJob(p, text, cfg.ActiveAi, toEn, malay, wordMode, false);
                p.AddNote("谷歌刚才连不上，这几分钟先直接用 " + Config.AiName(cfg.ActiveAi) + "。");
                return;
            }
            int gen = p.BeginJob(engine);
            if (engine != "google" && cfg.KeyOf(engine).Length == 0)
            {
                p.Fail(gen, Config.AiName(engine) + " 需要 API Key。右键托盘图标 →「编辑配置」填写；或者点上面的「谷歌」免费翻译。", true);
                return;
            }
            Config c = cfg;
            Job job = new Job();
            p.Job = job;
            job.Cancelled = delegate { return p.IsGone || p.Generation != gen; };
            job.OnDelta = delegate(string piece) { Ui(p, delegate { p.Append(gen, piece); }); };
            job.OnDone = delegate { Ui(p, delegate { p.Finish(gen); }); };
            if (!toEn && !malay)
                job.OnSource = delegate(string lang)
                {
                    // 本地没认出来、但谷歌识别为马来语/印尼语时，更正弹窗上的方向标签
                    if (lang == "ms" || lang == "id") Ui(p, delegate { if (p.Generation == gen) p.SetDirection(DirectionLabel(lang, wordMode)); });
                };
            job.OnError = delegate(string err)
            {
                Ui(p, delegate
                {
                    string backup = c.ActiveAi;
                    if (engine == "google" && allowFallback && c.Fallback && backup != null && p.Generation == gen)
                    {
                        RunJob(p, text, backup, toEn, malay, wordMode, false);
                        p.AddNote("谷歌暂时用不了，这次已自动改用 " + Config.AiName(backup) + "。");
                    }
                    else p.Fail(gen, err, false);
                });
            };
            ThreadPool.QueueUserWorkItem(delegate
            {
                // 后台线程里漏出去的错误会让整个程序直接退出，这里兜住
                try { Translator.Run(c, engine, text, toEn, malay, wordMode, job); }
                catch (Exception ex) { Log.Error("后台翻译", ex); }
            });
        }

        static void Ui(Popup p, MethodInvoker a)
        {
            try { if (!p.IsGone && p.IsHandleCreated) p.BeginInvoke(a); } catch { }
        }

        void OpenConfig()
        {
            Config.EnsureFile();
            try { Process.Start("notepad.exe", "\"" + Config.FilePath + "\""); } catch { }
        }

        bool IsAutoStart()
        {
            try
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(RunKey))
                    return k != null && k.GetValue(RunName) != null;
            }
            catch { return false; }
        }

        void ToggleAutoStart()
        {
            try
            {
                using (RegistryKey k = Registry.CurrentUser.CreateSubKey(RunKey))
                {
                    if (IsAutoStart()) k.DeleteValue(RunName, false);
                    else k.SetValue(RunName, "\"" + Application.ExecutablePath + "\"");
                }
            }
            catch (Exception ex) { Log.Error("开机自启", ex); }
            SyncMenu();
        }

        static Icon MakeIcon(Color color)
        {
            Bitmap bmp = new Bitmap(32, 32);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                using (GraphicsPath gp = Win.RoundRect(new RectangleF(0, 0, 31, 31), 8))
                using (SolidBrush bg = new SolidBrush(color))
                    g.FillPath(bg, gp);
                using (Font f = new Font("Microsoft YaHei", 18f, FontStyle.Bold, GraphicsUnit.Pixel))
                using (StringFormat sf = new StringFormat())
                {
                    sf.Alignment = StringAlignment.Center;
                    sf.LineAlignment = StringAlignment.Center;
                    g.DrawString("译", f, Brushes.White, new RectangleF(0, 1, 32, 32), sf);
                }
            }
            return Icon.FromHandle(bmp.GetHicon());
        }

        protected override void ExitThreadCore()
        {
            if (current != null && !current.IsGone) current.Close();
            if (regionOverlay != null && !regionOverlay.IsDisposed) regionOverlay.Close();
            Speaker.Stop();
            configTimer.Stop();
            if (configWatch != null) configWatch.Dispose();
            watcher.Dispose();
            hotkey.Dispose();
            speakKey.Dispose();
            regionKey.Dispose();
            floatBtn.Close();
            tray.Visible = false;
            tray.Dispose();
            base.ExitThreadCore();
        }
    }
}
