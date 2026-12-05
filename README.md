# 划词翻译 HuaciTranslator

**中文** | [English](#english)

一个 Windows 上的划词翻译小工具：在**任何软件**里选中文字，点旁边出现的“译”按钮（或按 `Ctrl+Alt+T`），鼠标旁就会弹出译文。中文自动译成英文，英文自动译成中文。

- **两种翻译引擎**：谷歌翻译（默认，免费，无需 Key）/ DeepSeek（需要自己的 API Key，翻译更自然），可随时切换
- **选中即译**：拖选或双击文字后出现小“译”按钮，点一下就翻译；也支持热键
- **单词释义**：选中单个英文单词时显示词性和常用释义
- **不打扰**：取词后自动还原剪贴板；弹窗跟随系统深色/浅色模式，点别处即关闭
- **零依赖**：一个 C# 源文件，用 Windows 自带的 .NET Framework 编译器编译，不需要安装 Python、Node 或 Visual Studio

### 快速开始

1. 下载本仓库（Code → Download ZIP）并解压，例如到 `C:\Tools\HuaciTranslator`。
2. 双击 `build.bat`，编译成功后程序自动启动，托盘出现蓝色“译”字图标。
3. 选中任意文字，点旁边的“译”按钮。
4. （可选）想用 DeepSeek：双击托盘图标打开 `config.ini`，填入你的 `api_key`，再在托盘菜单里切换引擎。

详细用法、配置项和常见问题见 **[使用说明.md](使用说明.md)**。

### 注意

- 谷歌翻译使用的是网页版的免费接口，不是官方付费 API，可能被限流；在中国大陆通常需要开启系统代理。
- `config.ini` 里保存着你的 API Key，已在 `.gitignore` 中排除，**请勿上传**。
- 程序会监听鼠标并模拟 `Ctrl+C` 来取词，且未做数字签名，个别杀毒软件可能误报。

---

<a id="english"></a>

## English

A small Windows selection translator: select text in **any app**, click the little "译" button that pops up next to it (or press `Ctrl+Alt+T`), and the translation appears next to your cursor. Chinese is translated to English and English to Chinese automatically.

- **Two engines**: Google Translate (default, free, no key) or DeepSeek (bring your own API key, more natural output), switchable at any time
- **Select to translate**: a small "译" button appears after you drag-select or double-click text; a hotkey works too
- **Word lookup**: selecting a single English word shows parts of speech and common meanings
- **Unobtrusive**: your clipboard is restored after grabbing the text; the popup follows the system dark/light theme and closes when you click elsewhere
- **No dependencies**: one C# source file, compiled with the .NET Framework compiler that ships with Windows. No Python, Node or Visual Studio needed

### Quick start

1. Download this repository (Code → Download ZIP) and unzip it, e.g. to `C:\Tools\HuaciTranslator`.
2. Double-click `build.bat`. When the build succeeds the app starts and a blue "译" icon appears in the system tray.
3. Select any text and click the "译" button next to it.
4. (Optional) To use DeepSeek: double-click the tray icon to open `config.ini`, fill in `api_key`, then switch the engine from the tray menu.

See **[使用说明.md](使用说明.md)** (Chinese and English) for usage, settings and FAQ.

### Notes

- Google Translate is used through the free web endpoint, not the official paid API, so it may be rate-limited. In mainland China it usually needs a system proxy.
- `config.ini` stores your API key. It is excluded in `.gitignore`; **do not commit it**.
- The app watches mouse clicks and simulates `Ctrl+C` to read the selection, and it is not code-signed, so some antivirus tools may flag it.

### Requirements

Windows 10 / 11 with .NET Framework 4.x (installed by default).
