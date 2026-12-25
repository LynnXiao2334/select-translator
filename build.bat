@echo off
chcp 65001 >nul
setlocal
cd /d "%~dp0"

set "CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if not exist "%CSC%" set "CSC=%WINDIR%\Microsoft.NET\Framework\v4.0.30319\csc.exe"
if not exist "%CSC%" (
  echo [错误] 没找到 Windows 自带的 C# 编译器 csc.exe。
  echo 请确认系统里有 .NET Framework 4.x（Win10/11 默认自带）。
  pause
  exit /b 1
)

rem 框选翻译用到 Windows 自带的文字识别（OCR），需要引用系统里的 WinRT 元数据
for %%I in ("%CSC%") do set "FW=%%~dpI"
set "WM=%WINDIR%\System32\WinMetadata"
if not exist "%WM%\Windows.Media.winmd" (
  echo [错误] 没找到 %WM%\Windows.Media.winmd，框选翻译需要 Windows 10 或更新的系统。
  pause
  exit /b 1
)

taskkill /im HuaciTranslator.exe /f >nul 2>&1

echo 正在编译……
"%CSC%" /nologo /target:winexe /optimize+ /codepage:65001 /out:HuaciTranslator.exe ^
  /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Web.Extensions.dll ^
  /r:"%FW%System.Runtime.dll" /r:"%FW%System.Runtime.WindowsRuntime.dll" ^
  /r:"%WM%\Windows.Foundation.winmd" /r:"%WM%\Windows.Globalization.winmd" /r:"%WM%\Windows.Graphics.winmd" ^
  /r:"%WM%\Windows.Media.winmd" /r:"%WM%\Windows.Security.winmd" /r:"%WM%\Windows.Storage.winmd" /r:"%WM%\Windows.ApplicationModel.winmd" ^
  HuaciTranslator.cs
if errorlevel 1 (
  echo.
  echo [错误] 编译失败，请把上面的报错截图发给 Claude。
  pause
  exit /b 1
)

echo.
echo 编译成功：%~dp0HuaciTranslator.exe
echo 现在启动它，右下角托盘会出现一个绿色的“译”字图标（橙色表示静默模式）。
start "" "%~dp0HuaciTranslator.exe"
pause
