// 划词翻译 HuaciTranslator v0.3
// 选中文字 -> 点浮动“译”按钮 或 按热键 -> 谷歌 / DeepSeek / 千问 中英互译 -> 鼠标旁浮窗显示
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
[assembly: System.Reflection.AssemblyVersion("0.3.0.0")]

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
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new TrayApp(restarted));
            try { mutex.ReleaseMutex(); } catch { }
        }

        public static void RestartSelf()
        {
            if (Interlocked.Exchange(ref restarting, 1) == 1) return;
            try { mutex.ReleaseMutex(); } catch { }
            try { Process.Start(Application.ExecutablePath, "--restarted"); } catch { }
        }
    }

    // ---------------------------------------------------------------- 错误日志（程序目录下 error.log，超过 512KB 自动清空）
    static class Log
    {
        static readonly object gate = new object();
        public static string FilePath { get { return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "error.log"); } }

        public static void Error(string where, Exception ex)
        {
            try
            {
                lock (gate)
                {
                    FileInfo fi = new FileInfo(FilePath);
                    if (fi.Exists && fi.Length > 512 * 1024) fi.Delete();
                    File.AppendAllText(FilePath,
                        DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " [" + where + "] v0.3\r\n" +
                        (ex == null ? "(未知错误)" : ex.ToString()) + "\r\n\r\n", new UTF8Encoding(false));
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

        public bool HasKey { get { return ApiKey.Length > 0; } }

        public static string Dir { get { return AppDomain.CurrentDomain.BaseDirectory; } }
        public static string FilePath { get { return Path.Combine(Dir, "config.ini"); } }

        static bool Bool(string v) { v = v.ToLowerInvariant(); return v == "1" || v == "true" || v == "yes" || v == "on"; }

        public static Config Load()
        {
            Config c = new Config();
            string[] all = new string[0];
            for (int i = 0; i < 5 && File.Exists(FilePath); i++)
            {
                // 文件正被记事本保存或被杀毒软件扫描时会短暂打不开，稍等重试，不再因此闪退
                try { all = File.ReadAllLines(FilePath, Encoding.UTF8); break; }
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
                catch (Exception ex) { Log.Error("写配置", ex); return; }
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
                "# 划词翻译 配置文件（改完保存后，在托盘图标右键点「重新加载配置」）\r\n" +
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
            File.WriteAllText(FilePath, tpl + QwenBlock, new UTF8Encoding(true));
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
        const uint KEYUP = 0x2;

        // 带上硬件扫描码：有些软件按扫描码认键，扫描码为 0 时会漏掉 Ctrl
        static void Key(byte vk, bool up)
        {
            keybd_event(vk, (byte)MapVirtualKey(vk, 0 /*MAPVK_VK_TO_VSC*/), up ? KEYUP : 0, UIntPtr.Zero);
        }

        static bool Down(int vk) { return (GetAsyncKeyState(vk) & 0x8000) != 0; }

        static bool AnyModifierDown()
        {
            return Down(0x10) || Down(0x11) || Down(0x12) || Down(0x5B) || Down(0x5C);
        }

        // 只备份这些常见、安全的格式。v0.2 会把剪贴板里所有格式（图元文件、Office 私有格式、
        // 虚拟文件等）都读一遍，读到某些格式时会在系统底层崩溃，导致整个程序直接消失。
        static readonly string[] SafeFormats =
        {
            DataFormats.UnicodeText, DataFormats.Text, DataFormats.Rtf, DataFormats.Html,
            DataFormats.CommaSeparatedValue, DataFormats.FileDrop, DataFormats.Bitmap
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
                    return count > 0 ? copy : null;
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

        // 在 UI 线程调用
        public static async Task<string> GrabAsync()
        {
            // 等用户松开热键（否则 Ctrl+C 会变成 Ctrl+Alt+C）
            for (int i = 0; i < 75 && AnyModifierDown(); i++) await Task.Delay(20);
            if (AnyModifierDown())
            {
                // 还按着就强制抬起，避免组合键串味
                foreach (byte vk in new byte[] { 0x12, 0x10, 0x5B, 0x5C })
                    if (Down(vk)) keybd_event(vk, 0, KEYUP, UIntPtr.Zero);
            }

            IDataObject saved = Backup();
            try { Clipboard.Clear(); } catch { }

            // 模拟 Ctrl+C。以前四个按键一口气发出去，有些软件（实时查询按键状态的）处理到 C 时
            // Ctrl 已经抬起，收到的就是普通的 c，会把选中的单词替换成 c。
            // 现在按键之间留出间隔，并且一直按住 Ctrl，直到复制完成或等够时间再抬起。
            string text = null;
            bool ctrlHeld = true;
            Key(0x11, false);                               // Ctrl down
            try
            {
                await Task.Delay(30);
                Key(0x43, false);                           // C down
                await Task.Delay(30);
                Key(0x43, true);                            // C up
                for (int i = 0; i < 40; i++)                // 最多等约 800ms
                {
                    await Task.Delay(20);
                    if (i == 4) { Key(0x11, true); ctrlHeld = false; }   // 约 100ms 后抬起 Ctrl，不影响用户后续打字
                    text = TryGetText();
                    if (!string.IsNullOrEmpty(text)) break;
                }
            }
            finally { if (ctrlHeld) Key(0x11, true); }      // 无论如何都要抬起 Ctrl
            await Task.Delay(30);
            Restore(saved);
            return text;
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

        public static void Run(Config cfg, string engine, string text, bool toEnglish, bool malay, bool wordMode, Job job)
        {
            try
            {
                if (engine == "deepseek" || engine == "qwen") Chat(cfg, engine, text, toEnglish, malay, wordMode, job);
                else Google(text, toEnglish, malay, wordMode, job);
            }
            catch (WebException ex)
            {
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
            StringBuilder all = new StringBuilder();
            List<string> chunks = Chunk(text, 1800);
            for (int ci = 0; ci < chunks.Count; ci++)
            {
                if (job.Cancelled()) return;
                string url = "https://translate.googleapis.com/translate_a/single?client=gtx&sl=" + sl + "&tl=" + tl +
                             "&dt=t" + (wordMode ? "&dt=bd" : "") + "&dj=1&ie=UTF-8&oe=UTF-8&q=" + Uri.EscapeDataString(chunks[ci]);
                HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
                req.UserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64)";
                req.Timeout = 8000;
                req.ReadWriteTimeout = 15000;
                string body;
                using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
                using (StreamReader sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                    body = sr.ReadToEnd();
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
                if (ci > 0) all.Append("\n");
                all.Append(sb.ToString());
                job.OnDelta((ci > 0 ? "\n" : "") + sb.ToString());
            }
            job.OnDone();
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

        // 按行切块，避免网址过长
        static List<string> Chunk(string text, int max)
        {
            List<string> r = new List<string>();
            StringBuilder cur = new StringBuilder();
            foreach (string line in text.Replace("\r\n", "\n").Split('\n'))
            {
                string l = line;
                while (l.Length > max) { if (cur.Length > 0) { r.Add(cur.ToString()); cur.Length = 0; } r.Add(l.Substring(0, max)); l = l.Substring(max); }
                if (cur.Length + l.Length + 1 > max && cur.Length > 0) { r.Add(cur.ToString()); cur.Length = 0; }
                if (cur.Length > 0) cur.Append('\n');
                cur.Append(l);
            }
            if (cur.Length > 0) r.Add(cur.ToString());
            return r;
        }

        static string DescribeGoogleError(WebException ex)
        {
            HttpWebResponse r = ex.Response as HttpWebResponse;
            if (r != null && (int)r.StatusCode == 429) return "谷歌暂时限制了访问（请求太频繁），过一会再试，或换用 AI 翻译。";
            if (r != null) return "谷歌翻译返回错误 " + (int)r.StatusCode + "，可以先换用 AI 翻译。";
            return "连不上谷歌翻译。国内网络一般要开代理（并开启“系统代理”）才能用，或者换用 AI 翻译（在配置里填 DeepSeek 或千问的 Key）。";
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
            body["messages"] = new object[] { Msg("system", SystemPrompt(toEnglish, malay, wordMode)), Msg("user", text) };
            byte[] payload = Encoding.UTF8.GetBytes(js.Serialize(body));

            HttpWebRequest req = (HttpWebRequest)WebRequest.Create((qwen ? cfg.QwenBaseUrl : cfg.BaseUrl) + "/chat/completions");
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

        // 返回 { 英式, 美式 }，查不到返回 null
        public static string[] Lookup(string q)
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
            string uk = First(w, "ukphone"), us = First(w, "usphone");
            if (uk == null && us == null) return null;
            return new string[] { uk, us };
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

        static Control ui;
        static int seq;
        static object sapi;
        static string CacheDir { get { return Path.Combine(Path.GetTempPath(), "HuaciTranslator-voice"); } }

        public static void Init(Control uiControl) { ui = uiControl; }

        static readonly Queue<string> queue = new Queue<string>();
        static System.Windows.Forms.Timer poll;
        static int pollSeq, gapTicks;

        // 在 UI 线程调用。types 依次播放：1 = 英式，2 = 美式（如 {1, 2} 先英后美）。
        // 单词和短语用有道真人发音；取不到、或者是整句话时，用 Windows 自带的英文语音朗读
        public static void Speak(string text, params int[] types)
        {
            if (ui == null || string.IsNullOrEmpty(text) || types == null || types.Length == 0) return;
            text = text.Trim();
            int my = Interlocked.Increment(ref seq);   // 新的朗读打断旧的
            StopPlayback();
            if (!Phonetics.Eligible(text)) { Safe(delegate { SapiSpeak(text); }); return; }
            ThreadPool.QueueUserWorkItem(delegate
            {
                // 英式、美式分别下载；有道偶尔对其中一个报错，就只放拿到的那个，一个都没拿到才用 Windows 语音
                List<string> files = new List<string>();
                foreach (int t in types)
                {
                    try { string f = Fetch(text, t); if (f != null) files.Add(f); }
                    catch (Exception ex) { Log.Error("下载发音（" + (t == 1 ? "英" : "美") + "）" + text, ex); }
                }
                if (files.Count == 0) files = null;
                try
                {
                    ui.BeginInvoke((MethodInvoker)delegate
                    {
                        if (my != seq) return;   // 连按时只读最后一次
                        Safe(delegate
                        {
                            if (files == null) { SapiSpeak(text); return; }
                            foreach (string f in files) queue.Enqueue(f);
                            PlayNext(my);
                        });
                    });
                }
                catch { }
            });
        }

        static void Safe(MethodInvoker a)
        {
            try { a(); } catch (Exception ex) { Log.Error("播放发音", ex); }
        }

        static void PlayNext(int my)
        {
            if (my != seq) return;
            bool played = false;
            while (queue.Count > 0 && !played)   // 某个文件放不了，就接着放下一个
            {
                string f = queue.Dequeue();
                played = PlayFile(f);
                if (!played) Log.Error("播放发音", new Exception("打不开音频文件 " + Path.GetFileName(f)));
            }
            if (!played || queue.Count == 0) return;
            if (poll == null)
            {
                poll = new System.Windows.Forms.Timer();
                poll.Interval = 100;
                poll.Tick += delegate
                {
                    StringBuilder mode = new StringBuilder(32);
                    mciSendString("status huacivoice mode", mode, mode.Capacity, IntPtr.Zero);
                    if (mode.ToString() == "playing") { gapTicks = 0; return; }
                    if (++gapTicks < 3) return;          // 两遍之间停顿约 0.3 秒
                    poll.Stop();
                    Safe(delegate { PlayNext(pollSeq); });
                };
            }
            pollSeq = my; gapTicks = 0;
            poll.Start();
        }

        static void StopPlayback()
        {
            queue.Clear();
            if (poll != null) poll.Stop();
            mciSendString("close huacivoice", null, 0, IntPtr.Zero);
        }

        static string Fetch(string text, int type)
        {
            Directory.CreateDirectory(CacheDir);
            StringBuilder name = new StringBuilder();
            foreach (char ch in text.ToLowerInvariant()) name.Append(char.IsLetter(ch) ? ch : '_');
            string stem = Path.Combine(CacheDir, name + "_" + type);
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
                    string tmp = path + ".part";
                    File.WriteAllBytes(tmp, data);
                    if (File.Exists(path)) File.Delete(path);
                    File.Move(tmp, path);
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

        public static void Stop()
        {
            try { mciSendString("close huacivoice", null, 0, IntPtr.Zero); } catch { }
        }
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

    // ---------------------------------------------------------------- 译文浮窗
    class Popup : Form
    {
        readonly Theme th;
        float s;
        readonly int fontSize;
        readonly Label dir, note;
        readonly TextBox box;
        readonly Pill gBtn, dBtn, copyBtn, closeBtn, lockBtn;
        readonly System.Windows.Forms.Timer clickWatch, fade;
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
        public event Action<bool, Point> LockChanged;   // 点了锁定/解锁，或锁定状态下拖到了新位置
        public event Action<int> SpeakRequested;
        public event Action SpeakAllRequested;          // 翻译框有焦点时按空格：英式、美式依次读        // 点了发音按钮：1 = 英式，2 = 美式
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
            closeBtn = new Pill("✕", th, small);
            lockBtn = new Pill("锁定", th, small);
            SyncLockBtn();
            foreach (Pill p in new Pill[] { gBtn, dBtn, copyBtn, closeBtn, lockBtn }) p.FitWidth(s);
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

            box = new TextBox();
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

            Controls.AddRange(new Control[] { dir, lockBtn, gBtn, dBtn, copyBtn, closeBtn, box, note });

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
                if (armed && !moving && !locked && Control.MouseButtons != MouseButtons.None && !Bounds.Contains(Cursor.Position)) Close();
            };

            fade = new System.Windows.Forms.Timer();
            fade.Interval = 15;
            fade.Tick += delegate
            {
                double o = Opacity + 0.2;
                if (o >= 1) { Opacity = 1; fade.Stop(); } else Opacity = o;
            };

            SetBody("", false);
        }

        // ---- 公开接口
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
            Relayout();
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
            jobWidth = 0;
            copyBtn.Visible = false;
            dir.Text = dirText + " · 翻译中…";
            box.ForeColor = th.Text;
            SetNote(null);
            SetBody("", false);
            return Generation;
        }

        public void Append(int gen, string piece)
        {
            if (IsGone || gen != Generation) return;
            sb.Append(piece);
            SetBody(sb.ToString(), false);
        }

        public void Finish(int gen)
        {
            if (IsGone || gen != Generation) return;
            dir.Text = dirText;
            if (sb.Length == 0) { SetBody("（没有返回译文）", false); return; }
            copyBtn.Text = "复制";
            copyBtn.Visible = true;
            SetBody(sb.ToString().Trim(), true);
        }

        public void Fail(int gen, string msg, bool warnOnly)
        {
            if (IsGone || gen != Generation) return;
            dir.Text = dirText;
            box.ForeColor = warnOnly ? th.Warn : th.Error;
            SetBody(msg, true);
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
            foreach (Pill p in new Pill[] { gBtn, dBtn, copyBtn, closeBtn, lockBtn }) { p.Font = small; p.FitWidth(s); }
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
        void SetBody(string text, bool final)
        {
            string t = text.Replace("\r\n", "\n").Replace("\n", "\r\n");
            box.Text = t.Length == 0 ? "" : t;
            if (final) box.Select(0, 0);
            Relayout();
        }

        void Relayout()
        {
            int p = P;
            const TextFormatFlags flags = TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl | TextFormatFlags.NoPadding;
            string t = box.Text.Length == 0 ? "…" : box.Text;

            int minW = (int)(330 * s), maxW = (int)(480 * s);
            int natural = TextRenderer.MeasureText(t, box.Font).Width;
            int W = Math.Max(minW, Math.Min(maxW, natural + 2 * p + (int)(12 * s)));
            // 顶栏放得下：方向文字 + 各个按钮
            int headerNeed = 2 * p + dir.PreferredWidth + lockBtn.Width + gBtn.Width + (dBtn.Visible ? dBtn.Width : 0) + closeBtn.Width +
                             (copyBtn.Visible ? copyBtn.Width + (int)(8 * s) : 0) + (int)(24 * s);
            if (W < headerNeed) W = headerNeed;
            int phoneNeed = 2 * p;
            foreach (Pill b in phoneBtns) phoneNeed += b.Width + (int)(8 * s);
            if (phoneBtns.Count > 0 && W < phoneNeed) W = phoneNeed;
            if (W < jobWidth) W = jobWidth;
            jobWidth = W;

            int textW = W - 2 * p;
            int textH = TextRenderer.MeasureText(t, box.Font, new Size(textW - (int)(6 * s), int.MaxValue), flags).Height + (int)(4 * s);
            int maxH = (int)(360 * s);
            box.ScrollBars = textH > maxH ? ScrollBars.Vertical : ScrollBars.None;
            textH = Math.Min(textH, maxH);

            // 顶栏
            int y0 = p - (int)(4 * s);
            closeBtn.Location = new Point(W - p - closeBtn.Width + (int)(6 * s), y0);
            int x = closeBtn.Left - (int)(2 * s);
            if (copyBtn.Visible) { copyBtn.Location = new Point(x - copyBtn.Width, y0); x = copyBtn.Left - (int)(8 * s); }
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
                int nh = TextRenderer.MeasureText(note.Text, note.Font, new Size(textW, int.MaxValue), flags).Height;
                note.Bounds = new Rectangle(p, y + (int)(6 * s), textW, nh + 2);
                y = note.Bottom;
            }
            Size = new Size(W, y + p);
            if (!dwmRounded && IsHandleCreated) ApplyRegion();
            Reposition();
            Invalidate();
        }

        void Reposition()
        {
            if (moving) return;   // 拖动中由系统决定位置
            if (fixedMode)
            {
                // 停在固定位置；内容变长超出屏幕时往回收，但不改动记住的位置
                Rectangle fa = Screen.FromRectangle(new Rectangle(fixedPos, Size)).WorkingArea;
                int fx = Math.Max(fa.Left, Math.Min(fixedPos.X, fa.Right - Width));
                int fy = Math.Max(fa.Top, Math.Min(fixedPos.Y, fa.Bottom - Height));
                Location = new Point(fx, fy);
                return;
            }
            Rectangle wa = Screen.FromPoint(anchor).WorkingArea;
            int x = anchor.X + (int)(4 * s), y = anchor.Y + (int)(18 * s);
            if (x + Width > wa.Right) x = wa.Right - Width - 8;
            if (y + Height > wa.Bottom) y = anchor.Y - Height - (int)(12 * s);
            if (x < wa.Left) x = wa.Left + 8;
            if (y < wa.Top) y = wa.Top + 8;
            Location = new Point(x, y);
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
                if (e.Button != MouseButtons.Left) return;
                HideNow();
                if (Pressed != null) Pressed(this, EventArgs.Empty);
            };
        }

        void RestartLife(int ms) { life.Stop(); life.Interval = ms; life.Start(); }

        public void ShowNear(Point p)
        {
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

        public void HideNow() { life.Stop(); hover = false; if (Visible) Hide(); }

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
                TextRenderer.DrawText(g, "译", f, ClientRectangle, fg,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
        }
    }

    // ---------------------------------------------------------------- 全局鼠标监听：判断“刚选中了文字”
    class SelectionWatcher : IDisposable
    {
        delegate IntPtr HookProc(int code, IntPtr w, IntPtr l);
        [DllImport("user32.dll")] static extern IntPtr SetWindowsHookEx(int id, HookProc proc, IntPtr mod, uint tid);
        [DllImport("user32.dll")] static extern bool UnhookWindowsHookEx(IntPtr h);
        [DllImport("user32.dll")] static extern IntPtr CallNextHookEx(IntPtr h, int code, IntPtr w, IntPtr l);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr GetModuleHandle(string name);

        readonly HookProc proc;   // 保持引用，防止被回收
        readonly Control invoker;
        IntPtr hook;
        Point downPt, lastUpPt;
        int lastUpTick;
        bool downOk;

        public event Action<Point> MouseDown;
        public event Action<Point> SelectionLikely;

        public SelectionWatcher(Control uiInvoker)
        {
            invoker = uiInvoker;
            proc = Callback;
            hook = SetWindowsHookEx(14 /*WH_MOUSE_LL*/, proc, GetModuleHandle(null), 0);
        }

        public bool Ok { get { return hook != IntPtr.Zero; } }

        // 程序卡住超过约 1 秒时，Windows 会悄悄摘掉全局鼠标监听，“译”按钮就再也不出来了。
        // 所以定期重新挂一次（很轻量，用户无感）。
        public void Rehook()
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
            if (code >= 0)
            {
                int msg = w.ToInt32();
                if (msg == 0x201 || msg == 0x202)
                {
                    Point pt = new Point(Marshal.ReadInt32(l, 0), Marshal.ReadInt32(l, 4));
                    int flags = Marshal.ReadInt32(l, 12);
                    if ((flags & 1) == 0)  // 忽略程序模拟的点击
                    {
                        int tick = Environment.TickCount;
                        try
                        {
                            if (msg == 0x201) invoker.BeginInvoke((MethodInvoker)delegate { OnDown(pt); });
                            else invoker.BeginInvoke((MethodInvoker)delegate { OnUp(pt, tick); });
                        }
                        catch { }
                    }
                }
            }
        }

        void OnDown(Point pt)
        {
            downPt = pt;
            downOk = IsTextishTarget(pt);
            if (MouseDown != null) MouseDown(pt);
        }

        void OnUp(Point pt, int tick)
        {
            bool drag = Math.Abs(pt.X - downPt.X) + Math.Abs(pt.Y - downPt.Y) >= 8;
            bool dbl = tick - lastUpTick <= (int)Win.GetDoubleClickTime() &&
                       Math.Abs(pt.X - lastUpPt.X) <= 4 && Math.Abs(pt.Y - lastUpPt.Y) <= 4;
            lastUpPt = pt; lastUpTick = tick;
            if (downOk && (drag || dbl) && SelectionLikely != null) SelectionLikely(pt);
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
            if (hook != IntPtr.Zero) { UnhookWindowsHookEx(hook); hook = IntPtr.Zero; }
        }
    }

    // ---------------------------------------------------------------- 托盘主程序
    class TrayApp : ApplicationContext
    {
        readonly NotifyIcon tray;
        readonly HotkeyWindow hotkey, speakKey;
        readonly ToolStripMenuItem autoStartItem, engGoogle, engAi, prioDeep, prioQwen, selBtnItem, lockItem, silentItem;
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

        readonly System.Windows.Forms.Timer rehook;

        public TrayApp(bool restarted)
        {
            Config.EnsureFile();
            Config.EnsureQwenBlock();
            cfg = Config.Load();

            invoker = new Control();
            invoker.CreateControl();
            Speaker.Init(invoker);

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

            floatBtn = new FloatButton();
            floatBtn.Pressed += OnFloatPressed;

            watcher = new SelectionWatcher(invoker);
            watcher.MouseDown += delegate(Point p)
            {
                if (floatBtn.Visible && !floatBtn.Bounds.Contains(p)) floatBtn.HideNow();
            };
            watcher.SelectionLikely += delegate(Point p)
            {
                if (busy || cfg.Silent) return;
                if (current != null && !current.IsGone && current.Bounds.Contains(p)) return;
                if (cfg.LockPosition) { AutoTranslate(); return; }   // 锁定时：划词直接翻译，不用再点“译”
                if (!cfg.SelectionButton) return;
                floatBtn.ShowNear(p);
            };

            // 每 30 秒重新挂一次鼠标监听，防止被系统悄悄摘掉
            rehook = new System.Windows.Forms.Timer();
            rehook.Interval = 30000;
            rehook.Tick += delegate { try { watcher.Rehook(); } catch (Exception ex) { Log.Error("重挂监听", ex); } };
            rehook.Start();

            Reload(false, restarted);
        }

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
            autoStartItem.Checked = IsAutoStart();
            tray.Icon = cfg.Silent ? IconSilent : IconOn;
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
                tray.ShowBalloonTip(3000, "划词翻译", "配置已加载。" + how + "。", ToolTipIcon.Info);
            else
                tray.ShowBalloonTip(3000, "划词翻译 已启动", how + "即可翻译。", ToolTipIcon.None);
        }

        async void OnHotkey(object sender, EventArgs e)
        {
            if (busy || cfg.Silent) return;
            busy = true;
            floatBtn.HideNow();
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

        // 锁定状态下划词即译：直接取选中文字，显示在锁定位置
        async void AutoTranslate()
        {
            if (busy) return;
            busy = true;
            floatBtn.HideNow();
            try
            {
                await Task.Delay(60);   // 等目标软件把选区更新完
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
            if (busy) return;
            busy = true;
            try
            {
                Point at = new Point(floatBtn.Left, floatBtn.Top);
                string text = await SelectionGrabber.GrabAsync();
                Start(text, at);
            }
            catch (Exception ex) { Log.Error("翻译", ex); }
            finally { busy = false; }
        }

        void TranslateClipboard()
        {
            string text = null;
            try { if (Clipboard.ContainsText()) text = Clipboard.GetText(); } catch { }
            Start(text, Cursor.Position);
        }

        void Start(string text, Point at)
        {
            cfg = Config.Load();
            SyncMenu();
            Popup old = current;

            text = text == null ? "" : text.Trim();
            bool toEn = Translator.ToEnglish(text);
            bool malay = !toEn && Translator.IsMalay(text);
            bool wordMode = cfg.WordMode && !toEn && Translator.IsSingleWord(text);
            string direction = toEn ? "中 → 英" : DirectionLabel(malay ? "ms" : "en", wordMode);
            // 锁定位置所在的屏幕还在（外接屏可能被拔掉了），就显示在锁定位置，否则照常显示在鼠标旁
            bool useLock = cfg.LockPosition && cfg.HasLockPoint && Win.OnAnyScreen(new Point(cfg.LockX + 8, cfg.LockY + 8));
            Point lockPt = new Point(cfg.LockX, cfg.LockY);
            Popup p = new Popup(Theme.Current(), cfg.FontSize, direction, useLock ? new Point(lockPt.X + 8, lockPt.Y + 8) : at, cfg.LockPosition, cfg.ActiveAi);
            current = p;
            p.LockChanged += delegate(bool on, Point where) { SetLock(on, where); };

            if (text.Length > cfg.MaxChars) text = text.Substring(0, cfg.MaxChars);
            string src = text;
            p.EngineRequested += delegate(string eng)
            {
                SetEngine(eng);
                RunJob(p, src, eng, toEn, malay, wordMode, false);
            };
            if (cfg.Phonetic && !toEn && !malay && Phonetics.Eligible(text))
            {
                p.SpeakText = src;
                p.SpeakHint = "点击朗读" + (cfg.SpeakHotkey.Length > 0 ? "；按 " + cfg.SpeakHotkey + " 英式、美式依次读一遍" : "");
                p.SpeakRequested += delegate(int type) { Speaker.Speak(src, type); };
                p.SpeakAllRequested += delegate { Speaker.Speak(src, p.SpeakOrder); };
                ThreadPool.QueueUserWorkItem(delegate
                {
                    string[] ph = null;
                    try { ph = Phonetics.Lookup(src); } catch (Exception ex) { Log.Error("查音标", ex); }
                    Ui(p, delegate { p.SetPhonetics(ph == null ? null : ph[0], ph == null ? null : ph[1]); });
                });
            }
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
            int gen = p.BeginJob(engine);
            if (engine != "google" && cfg.KeyOf(engine).Length == 0)
            {
                p.Fail(gen, Config.AiName(engine) + " 需要 API Key。右键托盘图标 →「编辑配置」填写；或者点上面的「谷歌」免费翻译。", true);
                return;
            }
            Config c = cfg;
            Job job = new Job();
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
                        p.SetNote("谷歌暂时用不了，这次已自动改用 " + Config.AiName(backup) + "。");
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
            Speaker.Stop();
            rehook.Stop();
            watcher.Dispose();
            hotkey.Dispose();
            speakKey.Dispose();
            floatBtn.Close();
            tray.Visible = false;
            tray.Dispose();
            base.ExitThreadCore();
        }
    }
}
