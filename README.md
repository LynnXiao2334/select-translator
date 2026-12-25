# 划词翻译 使用说明 / User Guide（v1.1）

**中文** | [English](#english)

在任何软件里选中一段文字，旁边会冒出一个蓝色的小 **“译”** 按钮，点一下就在鼠标旁弹出译文。也可以用热键 **Ctrl+Alt+T**。中文自动译成英文，英文自动译成中文；选中单个英文单词时显示词典式释义；选中英文单词或短语时还会显示英/美音标，点一下就能听发音。

图片、扫描版 PDF、视频字幕这类**选不中的文字**，按 **Alt+Q** 框选一块屏幕区域，程序用 Windows 自带的文字识别（OCR）认出文字并翻译，**译文直接盖在原文位置上**，表格、PPT 的排版保持不变。详见下文[框选翻译（截图识字）](#框选翻译截图识字)。

## 安装与启动

1. 把整个文件夹放到你想放的位置，例如 `C:\Tools\HuaciTranslator`。
2. 双击 `build.bat`。看到“编译成功”后程序自动启动，托盘出现绿色“译”字图标（可能在任务栏右下角的 ^ 折叠区里）。图标变成橙色表示处于静默模式；**双击托盘图标**可在静默 / 工作之间切换。
3. 选中一段文字，点旁边的“译”按钮试试。
4. 以后直接双击 `HuaciTranslator.exe` 启动即可；也可以在托盘菜单里勾选「开机自动启动」。
5. 升级时，把新的 `HuaciTranslator.cs` 覆盖进来，再双击 `build.bat`，它会自动关掉旧版。`config.ini` 会保留。

## 翻译引擎

- **谷歌翻译（默认）**：免费，不用 Key。
- **DeepSeek**：需要你自己的 API Key，译文通常更自然。在 <https://platform.deepseek.com/api_keys> 创建 Key（形如 `sk-xxxx`）并充值少量余额，然后右键托盘图标点「编辑配置」打开 `config.ini`，填到 `api_key` 后保存，几秒内自动生效。
- **通义千问**：在阿里云百炼 <https://bailian.console.aliyun.com> 创建 API Key（形如 `sk-xxxx`），填到 `config.ini` 的 `qwen_api_key`。默认模型 `qwen-plus`，可在 `qwen_model` 改成 `qwen-flash`（更便宜）或 `qwen-max`（更强）。国际站（新加坡）的 Key 要把 `qwen_base_url` 换成 `https://dashscope-intl.aliyuncs.com/compatible-mode/v1`。
- **弹窗上显示哪个 AI**：一个 AI Key 都没填时，只显示「谷歌」；填了一个就显示那一个；两个都填了，只显示优先级最高的那个。优先级在托盘菜单「翻译引擎 → AI 优先级」里选，或者在 `config.ini` 里改 `ai_priority`（如 `qwen, deepseek` 表示千问优先）。
- **切换方式**：托盘图标右键 →「翻译引擎」；或者在弹窗右上角点「谷歌」或 AI 按钮，会立刻用另一个引擎重翻，并记住你的选择。
- **自动兜底**：谷歌连不上时，如果填了 AI 的 Key，会自动改用优先级最高的 AI，并在弹窗底部提示；接下来 3 分钟内直接用 AI，不再每次都等谷歌超时。

关于谷歌翻译：用的是谷歌翻译网页版的免费接口，**不是官方付费接口**，偶尔可能被限流。**中国大陆网络通常要开代理才能连上谷歌**；本程序走 Windows 的“系统代理”设置，代理软件里打开“系统代理”模式即可。

关于费用：DeepSeek 和千问都按用量计费，`deepseek-flash` 模型下一次几十到几百字的划词翻译花费极低，具体以 [DeepSeek 官网价格](https://api-docs.deepseek.com/quick_start/pricing) 为准。

## 弹窗操作

- 右上角：切换引擎、复制译文、关闭。翻译失败时，「复制」的位置会变成「重试」。
- 音标行（英文单词或 3 个词以内的短语）：显示 `英 /ˈlaɪbrəri/` 和 `美 /ˈlaɪbreri/`，点哪个就播放英式或美式真人发音。音标和发音来自有道词典的免费接口，弹窗出现时就提前下载好英美两种发音，之后有缓存；连不上或没有录音时改用 Windows 自带的英文语音朗读。
- **朗读快捷键 `F3`**：只在有音标的翻译框开着时生效，把框里的单词按英式、美式依次各读一遍；翻译框关掉后 F3 还给其他软件。翻译框有焦点时（没锁定的弹窗刚弹出来时）按**空格**也行。可在 `config.ini` 的 `speak_hotkey` 里修改；联想等笔记本如果 F3 默认是功能键，需要按 `Fn+F3`，或者换一个键。
- 译文可以直接用鼠标选中一部分复制。
- 按 `Esc` 或点弹窗外面就关闭。

## 框选翻译（截图识字）

图片、扫描版 PDF、视频字幕、软件界面这类**选不中的文字**，可以框选一块区域来翻译：

1. 按 `Alt+Q`（或右键托盘图标 →「框选翻译（截图识字）」），所有屏幕变暗。
2. 按住鼠标左键拖一个框，松开。按 `Esc` 或右键取消。松开后框的下方马上显示进度，失败时可以点「重试」。
3. 框里的文字用 **Windows 自带的文字识别（OCR）** 认出来，再翻译，**译文直接盖在原文的位置上**：表格、PPT、双栏这些排版都保持原样，每个单元格、标题、段落换成中文，底色、文字颜色和粗体也跟原文一致。

译文图下面有一个小工具条：

| 操作 | 作用 |
|---|---|
| 按住**空格** / 点「看原文」 | 临时看原文，松开（再点）回到译文 |
| 复制译文 | 按块复制全部译文（每个单元格、标题一行） |
| 文字版 | 改用普通翻译框显示整段文字 |
| 按住译文图拖动 | 挪开，看后面被挡住的内容 |
| `Esc`、右键或 × | 关闭 |

- 只框了一个单词或一小段时，直接用普通翻译框（有音标和词典释义）。
- 识别在本机完成，不联网、不收费，通常不到一秒；翻译走你选的引擎（谷歌一次请求翻完所有单元格）。
- 支持英文和简体中文（需要系统装有对应的语言包，Win10/11 中文版一般都有）；中英混排也能认。已经是中文的单元格、纯数字和缩写保持原样。
- 字很小、很模糊、艺术字时可能认错。框选时把框画得紧一点、或先把页面放大，效果更好。
- 译文图是一张“静态截图”，原网页滚动了它不会跟着动，需要重新框选。
- 想要以前那种“翻译框里显示整段文字”，在 `config.ini` 里设 `region_mode = popup`。
- 快捷键可在 `config.ini` 的 `region_hotkey` 里修改；静默模式下也会暂停。

## 托盘菜单

| 菜单项 | 作用 |
|---|---|
| 静默模式（暂停划词翻译） | 勾上后划词不弹“译”按钮、不自动翻译，热键也暂停，托盘图标变橙色；再点一次恢复（绿色）。也可以直接**双击托盘图标**切换。会记住，重启后保持 |
| 翻译引擎 | 谷歌（免费）/ AI 翻译（DeepSeek 或千问，需要 Key）；「AI 优先级」选填了多个 Key 时用哪个 |
| 选中文字后显示“译”按钮 | 开 / 关浮动按钮 |
| 框选翻译（截图识字） | 拖框选一块屏幕区域，识别其中的文字再翻译（快捷键 `Alt+Q`） |
| 翻译剪贴板里的文字 | 某些软件取不到选中内容时，先手动 Ctrl+C，再点这里 |
| 编辑配置 | 打开 config.ini，**保存后自动生效** |
| 重新加载配置 | 一般用不到；保存后没有生效时点一下 |
| 开机自动启动 | 打勾后开机自动运行 |
| 退出 | 关闭程序 |

## 配置项（config.ini）

首次运行时自动生成，和 exe 放在同一个文件夹。改完保存就生效，不用重启。

| 项 | 默认 | 说明 |
|---|---|---|
| `engine` | `google` | `google` 或 `ai` |
| `api_key` | 空 | DeepSeek Key，只用谷歌可以不填；也可以改用环境变量 `DEEPSEEK_API_KEY` |
| `selection_button` | 1 | 选中后显示“译”按钮，0 关闭 |
| `hotkey` | `Ctrl+Alt+T` | 例：`Alt+Q`、`Ctrl+Shift+F1`；留空则不用热键 |
| `fallback` | 1 | 谷歌连不上时自动改用 AI |
| `model` | `deepseek-flash` | 可改 `deepseek-v4-pro`（更强，也更贵） |
| `base_url` | `https://api.deepseek.com` | 一般不用改 |
| `qwen_api_key` | 空 | 千问 Key；也可以用环境变量 `DASHSCOPE_API_KEY` |
| `qwen_model` | `qwen-plus` | 可改 `qwen-flash`、`qwen-max` |
| `qwen_base_url` | 中国站地址 | 国际站 Key 改成 `https://dashscope-intl.aliyuncs.com/compatible-mode/v1` |
| `ai_priority` | `deepseek, qwen` | 填了多个 Key 时，排在前面的优先 |
| `max_chars` | 4000 | 单次最多翻译字数，防止误选整篇；超出时弹窗会提示只翻译了前面一部分 |
| `word_mode` | 1 | 单个英文单词显示词典释义 |
| `phonetic` | 1 | 英文单词/短语显示英美音标和发音按钮 |
| `speak_hotkey` | F3 | 朗读快捷键（只在翻译框开着时生效），留空则不用 |
| `region_hotkey` | Alt+Q | 框选翻译快捷键，留空则不用（Alt+Q 会占用 Office 里的“搜索”，可改成 `Alt+W`、``Alt+` `` 等） |
| `region_mode` | overlay | 框选翻译的显示方式：`overlay` 译文原地盖在原文上，`popup` 显示在翻译框里 |
| `font_size` | 11 | 浮窗字号 |

## 常见问题

- **“译”按钮没出现**：按钮只在窗口的内容区拖选或双击时出现；在标题栏、桌面、任务栏、文件夹窗口里不会出现。也可以随时用热键。
- **没选中文字也出现了按钮**：程序看不到你到底有没有选中文字，只能根据“拖动 / 双击”来判断；按钮几秒后会自己消失。
- **提示“没有取到选中的文字”**：少数软件（部分游戏、以管理员身份运行的程序）不接受模拟复制。可以先手动 Ctrl+C，再用托盘菜单「翻译剪贴板里的文字」。
- **程序会联网发送什么**：只有你主动翻译的文字会发给所选的翻译引擎，查单词时单词会发给有道查音标和发音；框选的截图只在本机识别，不会上传。选中文字时程序会提前和翻译服务器建立连接（为了更快出结果），这一步不发送任何文字或 Key。
- **热键没反应**：可能被其他软件占用（启动时会弹提示），在配置里换一个。
- **谷歌一直失败**：检查代理是否开启了“系统代理”，或者换用 AI 翻译。
- **401 / 402 错误**：AI 的 Key 不对 / 余额不足。千问报 401 时，还要检查 Key 和 `qwen_base_url` 是不是同一个站（中国站 / 国际站）。
- **杀毒软件报警**：程序会监听鼠标、模拟按键来取词，且没有数字签名，个别杀软可能误报，添加信任即可。源码全部在 `HuaciTranslator.cs` 里。
- **程序意外退出**：v0.3 起程序会自动重新启动并弹出提示，原因记在程序目录的 `error.log` 里。如果反复出现，把 `error.log` 发给 Claude 即可。
- **框选后提示“没有识别到文字”**：框里的字太小、太模糊或是艺术字。把框画得紧一点，或先把页面放大再框。
- **框选后提示“没有安装可用的 Windows 文字识别语言包”**：打开 设置 → 时间和语言 → 语言和区域，添加“English”或“中文（简体）”语言（勾选“光学字符识别”），装完后重试。
- **Alt+Q 在 Office 里不好用了**：Alt+Q 是 Office 的“搜索”快捷键，被本程序占用了。在 `config.ini` 里把 `region_hotkey` 改成 `Alt+W` 等其他键，保存后自动生效。
- **找不到编译器**：`build.bat` 使用系统自带的 `C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe`，Win10 / 11 默认都有。

## 文件清单

- `HuaciTranslator.cs`：全部源码
- `build.bat`：一键编译并启动
- `HuaciTranslator.exe`：编译后生成
- `error.log`：出错时才会生成，记录出错原因
- `config.ini`：首次运行时自动生成，**含有你的 Key，不要分享或上传**
- `LICENSE`：MIT 许可证

## 许可证

本项目以 [MIT 许可证](LICENSE) 开源：可以免费使用、修改、分发和商用，只需保留版权声明。

---

<a id="english"></a>

# English

Select text in any app and a small blue **"译"** button appears next to it. Click it and the translation pops up next to your cursor. You can also press **Ctrl+Alt+T**. Chinese is translated to English and English to Chinese automatically. Selecting a single English word shows a dictionary-style entry. English words and short phrases also show UK/US phonetics; click one to hear it.

For **text you can't select**, such as images, scanned PDFs or video subtitles, press **Alt+Q** and drag a box over part of the screen. The text is read with Windows' built-in OCR, translated, and **drawn back over the original in place**, so tables and slides keep their layout. See [Region translation (OCR)](#region-translation-ocr) below.

## Install and run

1. Put the folder wherever you like, for example `C:\Tools\HuaciTranslator`.
2. Double-click `build.bat`. When it says the build succeeded, the app starts and a green "译" icon appears in the system tray (it may be hidden under the ^ arrow at the bottom right of the taskbar). An orange icon means silent mode is on; **double-click the tray icon** to switch between silent and active.
3. Select some text and click the "译" button next to it.
4. Afterwards, start it by double-clicking `HuaciTranslator.exe`, or tick "开机自动启动" (start with Windows) in the tray menu.
5. To upgrade, replace `HuaciTranslator.cs` with the new one and double-click `build.bat` again. It closes the running copy first. Your `config.ini` is kept.

## Translation engines

- **Google Translate (default)**: free, no key needed.
- **DeepSeek**: needs your own API key and usually gives more natural translations. Create a key (it looks like `sk-xxxx`) at <https://platform.deepseek.com/api_keys> and add a small balance. Right-click the tray icon and choose "编辑配置" (edit settings) to open `config.ini`, put the key after `api_key`, and save. It takes effect by itself within a few seconds.
- **Qwen (通义千问)**: create an API key in Alibaba Cloud Model Studio <https://bailian.console.aliyun.com> and put it after `qwen_api_key` in `config.ini`. The default model is `qwen-plus`; set `qwen_model` to `qwen-flash` (cheaper) or `qwen-max` (stronger). For an international (Singapore) key, set `qwen_base_url` to `https://dashscope-intl.aliyuncs.com/compatible-mode/v1`.
- **Which AI the popup shows**: with no AI key, only "谷歌" (Google) is shown. With one key, that AI is shown. With both, only the one with the highest priority is shown. Pick the priority in the tray menu under "翻译引擎 → AI 优先级", or set `ai_priority` in `config.ini` (`qwen, deepseek` puts Qwen first).
- **Switching**: right-click the tray icon → "翻译引擎" (engine), or click "谷歌" or the AI button in the top right of the popup. The popup switch re-translates right away and remembers your choice.
- **Automatic fallback**: if Google can't be reached and an AI key is set, the app uses the highest-priority AI for that translation and shows a note at the bottom of the popup. For the next 3 minutes it goes straight to the AI instead of waiting for Google to time out each time.

About Google Translate: the app uses the free web endpoint, **not the official paid API**, so it may occasionally be rate-limited. **In mainland China it usually needs a proxy.** The app follows the Windows system proxy setting, so turn on "system proxy" mode in your proxy tool.

About cost: DeepSeek and Qwen charge by usage. With the `deepseek-flash` model a typical selection of a few dozen to a few hundred characters costs very little. See [DeepSeek pricing](https://api-docs.deepseek.com/quick_start/pricing) for current prices.

## Popup

- Top right: switch engine, copy the translation, close. If a translation fails, "重试" (retry) appears in place of the copy button.
- Phonetics row (English words or phrases of up to 3 words): shows `英 /ˈlaɪbrəri/` (UK) and `美 /ˈlaɪbreri/` (US). Click one to play a recorded UK or US pronunciation. Phonetics and audio come from Youdao Dictionary's free endpoint; both recordings are downloaded as soon as the popup opens and then cached. If Youdao can't be reached or has no recording, the built-in Windows English voice reads it instead.
- **Speak shortcut `F3`**: works only while a popup with phonetics is open, and reads its word in UK then US pronunciation. When the popup closes, F3 goes back to other apps. While the popup has focus (an unlocked popup right after it appears), **Space** works too. Change it with `speak_hotkey` in `config.ini`. On laptops where F3 is a media key by default, press `Fn+F3` or pick another key.
- You can select part of the translation with the mouse and copy it.
- Press `Esc` or click outside the popup to close it.

## Region translation (OCR)

For text you can't select, such as images, scanned PDFs, video subtitles or app interfaces, you can drag a box over it:

1. Press `Alt+Q` (or right-click the tray icon → 「框选翻译（截图识字）」). All screens dim.
2. Drag a box with the left mouse button and release. Press `Esc` or right-click to cancel. Progress shows right below the box after you release; if something fails, click 「重试」 (retry).
3. The text inside is read with **Windows' built-in OCR**, translated, and **drawn back over the original in place**. Tables, slides and multi-column layouts keep their layout: each cell, heading and paragraph is replaced by its translation, matching the background, text color and bold.

A small toolbar sits under the translated image:

| Action | What it does |
|---|---|
| Hold **Space** / click 「看原文」 | Show the original; release (or click again) for the translation |
| 复制译文 (Copy translation) | Copy all translations, one line per cell or heading |
| 文字版 (Text version) | Show the whole text in the normal popup instead |
| Drag the image | Move it aside to see what is behind |
| `Esc`, right-click or × | Close |

- If you box a single word or a short phrase, the normal popup is used (with phonetics and dictionary meanings).
- Recognition runs on your PC: no internet, no cost, usually under a second. Translation uses your chosen engine (Google translates all cells in one request).
- Reads English and Simplified Chinese (the matching Windows language packs must be installed; Chinese editions of Windows 10/11 usually have both). Mixed Chinese and English works. Cells that are already Chinese, numbers and acronyms are left as they are.
- Very small, blurry or decorative text may be misread. A tighter box, or zooming the page first, helps.
- The translated image is a static snapshot: if the page scrolls, box it again.
- To get the old "whole text in a popup" behaviour, set `region_mode = popup` in `config.ini`.
- Change the shortcut with `region_hotkey` in `config.ini`. It pauses in silent mode too.

## Tray menu

| Item | What it does |
|---|---|
| 静默模式 (Silent mode) | Pauses the app: no "译" button, no auto-translate, hotkey released. The tray icon turns orange; click again to resume (green). Double-clicking the tray icon toggles it too. Remembered across restarts |
| 翻译引擎 (Engine) | Google (free) / AI (DeepSeek or Qwen, needs a key); "AI 优先级" picks which AI to use when both keys are set |
| 选中文字后显示“译”按钮 (Show button after selecting) | Turn the floating button on or off |
| 框选翻译（截图识字） (Region translation) | Drag a box over part of the screen; its text is recognized and translated (`Alt+Q`) |
| 翻译剪贴板里的文字 (Translate clipboard) | For apps where grabbing the selection fails: press Ctrl+C yourself, then click this |
| 编辑配置 (Edit settings) | Opens config.ini; **changes take effect when you save** |
| 重新加载配置 (Reload settings) | Rarely needed; click it if a saved change didn't take effect |
| 开机自动启动 (Start with Windows) | Run automatically when you sign in |
| 退出 (Exit) | Quit the app |

## Settings (config.ini)

Created on first run, in the same folder as the exe. Changes take effect when you save; no restart needed.

| Key | Default | Description |
|---|---|---|
| `engine` | `google` | `google` or `ai` |
| `api_key` | empty | DeepSeek key. Not needed for Google. The `DEEPSEEK_API_KEY` environment variable also works |
| `selection_button` | 1 | Show the "译" button after selecting; 0 turns it off |
| `hotkey` | `Ctrl+Alt+T` | e.g. `Alt+Q`, `Ctrl+Shift+F1`; leave empty for no hotkey |
| `fallback` | 1 | Use the AI when Google can't be reached |
| `model` | `deepseek-flash` | `deepseek-v4-pro` is stronger but costs more |
| `base_url` | `https://api.deepseek.com` | Normally leave as is |
| `qwen_api_key` | empty | Qwen key. The `DASHSCOPE_API_KEY` environment variable also works |
| `qwen_model` | `qwen-plus` | Or `qwen-flash`, `qwen-max` |
| `qwen_base_url` | China endpoint | For international keys use `https://dashscope-intl.aliyuncs.com/compatible-mode/v1` |
| `ai_priority` | `deepseek, qwen` | When several keys are set, the first one wins |
| `max_chars` | 4000 | Maximum characters per translation, so a huge accidental selection doesn't waste credit; the popup says so when text was cut off |
| `word_mode` | 1 | Dictionary entry for single English words |
| `phonetic` | 1 | UK/US phonetics and pronunciation buttons for English words and phrases |
| `speak_hotkey` | F3 | Speak shortcut, active only while a popup is open; leave empty to turn it off |
| `region_hotkey` | Alt+Q | Region translation shortcut; leave empty to turn it off (Alt+Q takes over Office's Search shortcut; `Alt+W` or ``Alt+` `` also work) |
| `region_mode` | overlay | How region translation is shown: `overlay` draws it over the original, `popup` uses the translation popup |
| `font_size` | 11 | Popup font size |

## FAQ

- **The "译" button doesn't appear**: it only appears after you drag-select or double-click inside a window's content area, not on title bars, the desktop, the taskbar or File Explorer windows. The hotkey always works.
- **The button appears when nothing is selected**: the app can't see whether text is actually selected, so it guesses from drags and double-clicks. The button hides itself after a few seconds.
- **"没有取到选中的文字" (no selected text found)**: a few apps (some games, apps running as administrator) ignore simulated copy. Press Ctrl+C yourself, then use "Translate clipboard" in the tray menu.
- **What is sent over the internet**: only text you choose to translate goes to the selected engine, and single words also go to Youdao for phonetics and audio. Region screenshots are read on your PC and never uploaded. When you select text the app opens a connection to the translation server in advance (to answer faster); no text or key is sent at that point.
- **The hotkey does nothing**: another app may already use it (you'll see a notice at startup). Choose another one in the settings.
- **Google keeps failing**: check that your proxy has "system proxy" turned on, or switch to AI translation.
- **Error 401 / 402**: wrong AI key / not enough balance. For Qwen 401, also check that the key and `qwen_base_url` are from the same site (China or international).
- **Antivirus warning**: the app watches mouse clicks and simulates key presses to read the selection, and it isn't code-signed, so some antivirus tools may flag it. All the code is in `HuaciTranslator.cs`.
- **The app quits unexpectedly**: from v0.3 it restarts itself and shows a notice. The cause is written to `error.log` in the app folder. If it keeps happening, send that file to Claude.
- **"没有识别到文字" (no text recognized) after boxing**: the text is too small, blurry or decorative. Draw a tighter box, or zoom the page in first.
- **"没有安装可用的 Windows 文字识别语言包" (no OCR language pack)**: open Settings → Time & language → Language & region, add English or Chinese (Simplified) with "Optical character recognition" ticked, then try again.
- **Alt+Q stopped working in Office**: Alt+Q is Office's Search shortcut and the app takes it over. Set `region_hotkey` in `config.ini` to another key such as `Alt+W` and save.
- **Compiler not found**: `build.bat` uses `C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe`, which ships with Windows 10 and 11.

## Files

- `HuaciTranslator.cs`: all source code
- `build.bat`: builds and starts the app
- `HuaciTranslator.exe`: created by the build
- `error.log`: created only when something goes wrong; records the cause
- `config.ini`: created on first run. **It holds your key; never share or upload it**
- `LICENSE`: the MIT License

## License

Released under the [MIT License](LICENSE): free to use, modify, distribute and use commercially, as long as the copyright notice is kept.
