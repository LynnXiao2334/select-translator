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

taskkill /im HuaciTranslator.exe /f >nul 2>&1

echo 正在编译……
"%CSC%" /nologo /target:winexe /optimize+ /codepage:65001 /out:HuaciTranslator.exe ^
  /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Web.Extensions.dll ^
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
