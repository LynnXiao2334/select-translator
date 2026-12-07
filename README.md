# 划词翻译 使用说明 / User Guide（v0.3）

**中文** | [English](#english)

在任何软件里选中一段文字，旁边会冒出一个蓝色的小 **“译”** 按钮，点一下就在鼠标旁弹出译文。也可以用热键 **Ctrl+Alt+T**。中文自动译成英文，英文自动译成中文；选中单个英文单词时显示词典式释义。

## 安装与启动

1. 把整个文件夹放到你想放的位置，例如 `C:\Tools\HuaciTranslator`。
2. 双击 `build.bat`。看到“编译成功”后程序自动启动，托盘出现绿色“译”字图标（可能在任务栏右下角的 ^ 折叠区里）。图标变成橙色表示处于静默模式；**双击托盘图标**可在静默 / 工作之间切换。
3. 选中一段文字，点旁边的“译”按钮试试。
4. 以后直接双击 `HuaciTranslator.exe` 启动即可；也可以在托盘菜单里勾选「开机自动启动」。
5. 升级时，把新的 `HuaciTranslator.cs` 覆盖进来，再双击 `build.bat`，它会自动关掉旧版。`config.ini` 会保留。

## 翻译引擎

- **谷歌翻译（默认）**：免费，不用 Key。
- **DeepSeek**：需要你自己的 API Key，译文通常更自然。在 <https://platform.deepseek.com/api_keys> 创建 Key（形如 `sk-xxxx`）并充值少量余额，然后右键托盘图标点「编辑配置」打开 `config.ini`，填到 `api_key` 后保存，再右键托盘图标点「重新加载配置」。
- **切换方式**：托盘图标右键 →「翻译引擎」；或者在弹窗右上角点「谷歌 / DeepSeek」，会立刻用另一个引擎重翻，并记住你的选择。
- **自动兜底**：谷歌连不上时，如果填了 DeepSeek Key，会自动改用 DeepSeek，并在弹窗底部提示。

关于谷歌翻译：用的是谷歌翻译网页版的免费接口，**不是官方付费接口**，偶尔可能被限流。**中国大陆网络通常要开代理才能连上谷歌**；本程序走 Windows 的“系统代理”设置，代理软件里打开“系统代理”模式即可。

关于费用：DeepSeek 按用量计费，`deepseek-flash` 模型下一次几十到几百字的划词翻译花费极低，具体以 [DeepSeek 官网价格](https://api-docs.deepseek.com/quick_start/pricing) 为准。

## 弹窗操作

- 右上角：切换引擎、复制译文、关闭。
- 译文可以直接用鼠标选中一部分复制。
- 按 `Esc` 或点弹窗外面就关闭。

## 托盘菜单

| 菜单项 | 作用 |
|---|---|
| 静默模式（暂停划词翻译） | 勾上后划词不弹“译”按钮、不自动翻译，热键也暂停，托盘图标变橙色；再点一次恢复（绿色）。也可以直接**双击托盘图标**切换。会记住，重启后保持 |
| 翻译引擎 | 谷歌（免费）/ DeepSeek（需要 Key） |
| 选中文字后显示“译”按钮 | 开 / 关浮动按钮 |
| 翻译剪贴板里的文字 | 某些软件取不到选中内容时，先手动 Ctrl+C，再点这里 |
| 编辑配置 | 打开 config.ini |
| 重新加载配置 | 改了热键或 Key 后点一下 |
| 开机自动启动 | 打勾后开机自动运行 |
| 退出 | 关闭程序 |

## 配置项（config.ini）

首次运行时自动生成，和 exe 放在同一个文件夹。

| 项 | 默认 | 说明 |
|---|---|---|
| `engine` | `google` | `google` 或 `deepseek` |
| `api_key` | 空 | DeepSeek Key，只用谷歌可以不填；也可以改用环境变量 `DEEPSEEK_API_KEY` |
| `selection_button` | 1 | 选中后显示“译”按钮，0 关闭 |
| `hotkey` | `Ctrl+Alt+T` | 例：`Alt+Q`、`Ctrl+Shift+F1`；留空则不用热键 |
| `fallback` | 1 | 谷歌连不上时自动改用 DeepSeek |
| `model` | `deepseek-flash` | 可改 `deepseek-v4-pro`（更强，也更贵） |
| `base_url` | `https://api.deepseek.com` | 一般不用改 |
| `max_chars` | 4000 | 单次最多翻译字数，防止误选整篇 |
| `word_mode` | 1 | 单个英文单词显示词典释义 |
| `font_size` | 11 | 浮窗字号 |

## 常见问题

- **“译”按钮没出现**：按钮只在窗口的内容区拖选或双击时出现；在标题栏、桌面、任务栏、文件夹窗口里不会出现。也可以随时用热键。
- **没选中文字也出现了按钮**：程序看不到你到底有没有选中文字，只能根据“拖动 / 双击”来判断；按钮几秒后会自己消失。
- **提示“没有取到选中的文字”**：少数软件（部分游戏、以管理员身份运行的程序）不接受模拟复制。可以先手动 Ctrl+C，再用托盘菜单「翻译剪贴板里的文字」。
- **热键没反应**：可能被其他软件占用（启动时会弹提示），在配置里换一个。
- **谷歌一直失败**：检查代理是否开启了“系统代理”，或者切换到 DeepSeek。
- **401 / 402 错误**：DeepSeek Key 不对 / 余额不足。
- **杀毒软件报警**：程序会监听鼠标、模拟按键来取词，且没有数字签名，个别杀软可能误报，添加信任即可。源码全部在 `HuaciTranslator.cs` 里。
- **程序意外退出**：v0.3 起程序会自动重新启动并弹出提示，原因记在程序目录的 `error.log` 里。如果反复出现，把 `error.log` 发给 Claude 即可。
- **找不到编译器**：`build.bat` 使用系统自带的 `C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe`，Win10 / 11 默认都有。

## 文件清单

- `HuaciTranslator.cs`：全部源码
- `build.bat`：一键编译并启动
- `HuaciTranslator.exe`：编译后生成
- `error.log`：出错时才会生成，记录出错原因
- `config.ini`：首次运行时自动生成，**含有你的 Key，不要分享或上传**

---

<a id="english"></a>

# English

Select text in any app and a small blue **"译"** button appears next to it. Click it and the translation pops up next to your cursor. You can also press **Ctrl+Alt+T**. Chinese is translated to English and English to Chinese automatically. Selecting a single English word shows a dictionary-style entry.

## Install and run

1. Put the folder wherever you like, for example `C:\Tools\HuaciTranslator`.
2. Double-click `build.bat`. When it says the build succeeded, the app starts and a green "译" icon appears in the system tray (it may be hidden under the ^ arrow at the bottom right of the taskbar). An orange icon means silent mode is on; **double-click the tray icon** to switch between silent and active.
3. Select some text and click the "译" button next to it.
4. Afterwards, start it by double-clicking `HuaciTranslator.exe`, or tick "开机自动启动" (start with Windows) in the tray menu.
5. To upgrade, replace `HuaciTranslator.cs` with the new one and double-click `build.bat` again. It closes the running copy first. Your `config.ini` is kept.

## Translation engines

- **Google Translate (default)**: free, no key needed.
- **DeepSeek**: needs your own API key and usually gives more natural translations. Create a key (it looks like `sk-xxxx`) at <https://platform.deepseek.com/api_keys> and add a small balance. Right-click the tray icon and choose "编辑配置" (edit settings) to open `config.ini`, put the key after `api_key`, save, then right-click the tray icon and choose "重新加载配置" (reload settings).
- **Switching**: right-click the tray icon → "翻译引擎" (engine), or click "谷歌 / DeepSeek" in the top right of the popup. The popup switch re-translates right away and remembers your choice.
- **Automatic fallback**: if Google can't be reached and a DeepSeek key is set, the app uses DeepSeek for that translation and shows a note at the bottom of the popup.

About Google Translate: the app uses the free web endpoint, **not the official paid API**, so it may occasionally be rate-limited. **In mainland China it usually needs a proxy.** The app follows the Windows system proxy setting, so turn on "system proxy" mode in your proxy tool.

About cost: DeepSeek charges by usage. With the `deepseek-flash` model a typical selection of a few dozen to a few hundred characters costs very little. See [DeepSeek pricing](https://api-docs.deepseek.com/quick_start/pricing) for current prices.

## Popup

- Top right: switch engine, copy the translation, close.
- You can select part of the translation with the mouse and copy it.
- Press `Esc` or click outside the popup to close it.

## Tray menu

| Item | What it does |
|---|---|
| 静默模式 (Silent mode) | Pauses the app: no "译" button, no auto-translate, hotkey released. The tray icon turns orange; click again to resume (green). Double-clicking the tray icon toggles it too. Remembered across restarts |
| 翻译引擎 (Engine) | Google (free) / DeepSeek (needs a key) |
| 选中文字后显示“译”按钮 (Show button after selecting) | Turn the floating button on or off |
| 翻译剪贴板里的文字 (Translate clipboard) | For apps where grabbing the selection fails: press Ctrl+C yourself, then click this |
| 编辑配置 (Edit settings) | Opens config.ini |
| 重新加载配置 (Reload settings) | Click after changing the hotkey or key |
| 开机自动启动 (Start with Windows) | Run automatically when you sign in |
| 退出 (Exit) | Quit the app |

## Settings (config.ini)

Created on first run, in the same folder as the exe.

| Key | Default | Description |
|---|---|---|
| `engine` | `google` | `google` or `deepseek` |
| `api_key` | empty | DeepSeek key. Not needed for Google. The `DEEPSEEK_API_KEY` environment variable also works |
| `selection_button` | 1 | Show the "译" button after selecting; 0 turns it off |
| `hotkey` | `Ctrl+Alt+T` | e.g. `Alt+Q`, `Ctrl+Shift+F1`; leave empty for no hotkey |
| `fallback` | 1 | Use DeepSeek when Google can't be reached |
| `model` | `deepseek-flash` | `deepseek-v4-pro` is stronger but costs more |
| `base_url` | `https://api.deepseek.com` | Normally leave as is |
| `max_chars` | 4000 | Maximum characters per translation, so a huge accidental selection doesn't waste credit |
| `word_mode` | 1 | Dictionary entry for single English words |
| `font_size` | 11 | Popup font size |

## FAQ

- **The "译" button doesn't appear**: it only appears after you drag-select or double-click inside a window's content area, not on title bars, the desktop, the taskbar or File Explorer windows. The hotkey always works.
- **The button appears when nothing is selected**: the app can't see whether text is actually selected, so it guesses from drags and double-clicks. The button hides itself after a few seconds.
- **"没有取到选中的文字" (no selected text found)**: a few apps (some games, apps running as administrator) ignore simulated copy. Press Ctrl+C yourself, then use "Translate clipboard" in the tray menu.
- **The hotkey does nothing**: another app may already use it (you'll see a notice at startup). Choose another one in the settings.
- **Google keeps failing**: check that your proxy has "system proxy" turned on, or switch to DeepSeek.
- **Error 401 / 402**: wrong DeepSeek key / not enough balance.
- **Antivirus warning**: the app watches mouse clicks and simulates key presses to read the selection, and it isn't code-signed, so some antivirus tools may flag it. All the code is in `HuaciTranslator.cs`.
- **The app quits unexpectedly**: from v0.3 it restarts itself and shows a notice. The cause is written to `error.log` in the app folder. If it keeps happening, send that file to Claude.
- **Compiler not found**: `build.bat` uses `C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe`, which ships with Windows 10 and 11.

## Files

- `HuaciTranslator.cs`: all source code
- `build.bat`: builds and starts the app
- `HuaciTranslator.exe`: created by the build
- `error.log`: created only when something goes wrong; records the cause
- `config.ini`: created on first run. **It holds your key; never share or upload it**
