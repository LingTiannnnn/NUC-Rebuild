@echo off
setlocal
pushd "%~dp0"

set "CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if not exist "%CSC%" set "CSC=%WINDIR%\Microsoft.NET\Framework\v4.0.30319\csc.exe"
if not exist "%CSC%" (
    echo [FAILED] csc.exe not found
    exit /b 1
)
for %%I in ("%CSC%") do set "CSCDIR=%%~dpI"

set "APPICON=LOGO\FinalV1\nuc-console-app.ico"

if not exist "src\NUCFix.Patcher\bin" mkdir "src\NUCFix.Patcher\bin"
if not exist "src\NUCFix.Contracts\bin" mkdir "src\NUCFix.Contracts\bin"

"%CSC%" /nologo /target:library /platform:anycpu /optimize+ ^
  /out:"src\NUCFix.Contracts\bin\NUCFix.Contracts.dll" ^
  /r:System.dll /r:System.ServiceModel.dll ^
  src\NUCFix.Contracts\*.cs
if errorlevel 1 exit /b 1

"%CSC%" /nologo /target:exe /platform:anycpu /optimize+ ^
  /out:"src\NUCFix.Patcher\bin\NUCFix.Patcher.exe" ^
  /win32icon:"%APPICON%" ^
  /r:System.dll /r:System.Core.dll /r:System.ServiceProcess.dll /r:System.Web.Extensions.dll ^
  /r:System.ServiceModel.dll /r:"tools\lib\cecil_pkg\lib\net40\Mono.Cecil.dll" ^
  src\Shared\*.cs src\NUCFix.Patcher\*.cs
if errorlevel 1 exit /b 1

if exist "tools\lib\cecil_pkg\lib\net40\Mono.Cecil.dll" copy /y "tools\lib\cecil_pkg\lib\net40\Mono.Cecil.dll" "src\NUCFix.Patcher\bin\Mono.Cecil.dll" >nul
if errorlevel 1 exit /b 1

if not exist "src\NUCFix.Core\bin" mkdir "src\NUCFix.Core\bin"
if not exist "tools\core-cli\bin" mkdir "tools\core-cli\bin"

"%CSC%" /nologo /target:exe /platform:anycpu /optimize+ ^
  /out:"src\NUCFix.Core\bin\NUCFix.Core.exe" ^
  /win32icon:"%APPICON%" ^
  /r:System.dll /r:System.Core.dll /r:System.ServiceProcess.dll /r:System.Web.Extensions.dll ^
  /r:System.ServiceModel.dll /r:"src\NUCFix.Contracts\bin\NUCFix.Contracts.dll" ^
  src\Shared\*.cs src\NUCFix.Core\*.cs
if errorlevel 1 exit /b 1
copy /y "src\NUCFix.Contracts\bin\NUCFix.Contracts.dll" "src\NUCFix.Core\bin\NUCFix.Contracts.dll" >nul
if errorlevel 1 exit /b 1

if not exist "src\NUCFix.Tray\bin" mkdir "src\NUCFix.Tray\bin"

"%CSC%" /nologo /target:winexe /platform:anycpu /optimize+ ^
  /out:"src\NUCFix.Tray\bin\NUCFix.Tray.exe" ^
  /win32icon:"%APPICON%" ^
  /r:System.dll /r:System.Core.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll ^
  /r:System.ServiceProcess.dll /r:System.Web.Extensions.dll ^
  /resource:"LOGO\FinalV1\logo-black.ico",NUCFix.Tray.logo-black ^
  /resource:"LOGO\FinalV1\logo-white.ico",NUCFix.Tray.logo-white ^
  src\Shared\ConsoleNames.cs src\Shared\ThemePrefs.cs src\Shared\UiWake.cs src\NUCFix.Tray\*.cs
if errorlevel 1 exit /b 1

copy /y "src\NUCFix.Tray\bin\NUCFix.Tray.exe" "src\NUCFix.Core\bin\NUCFix.Tray.exe" >nul
if errorlevel 1 exit /b 1

"%CSC%" /nologo /target:exe /platform:anycpu /optimize+ ^
  /out:"tools\core-cli\bin\CoreCli.exe" ^
  /r:System.dll /r:System.Core.dll /r:System.Web.Extensions.dll ^
  tools\core-cli\CoreCli.cs
if errorlevel 1 exit /b 1

if not exist "src\NUCFix.Ui\bin" mkdir "src\NUCFix.Ui\bin"

"%CSC%" /nologo /target:winexe /platform:anycpu /optimize+ ^
  /out:"src\NUCFix.Ui\bin\NUCFix.Ui.exe" ^
  /win32icon:"%APPICON%" ^
  /lib:"%CSCDIR%WPF" ^
  /r:System.dll /r:System.Core.dll /r:System.Web.Extensions.dll /r:System.Xaml.dll /r:System.Management.dll ^
  /r:PresentationFramework.dll /r:PresentationCore.dll /r:WindowsBase.dll ^
  src\Shared\ThemePrefs.cs src\Shared\UiWake.cs src\NUCFix.Ui\*.cs
if errorlevel 1 exit /b 1

copy /y "config\console-defaults.json" "src\NUCFix.Ui\bin\console-defaults.json" >nul
if errorlevel 1 exit /b 1

if not exist "src\NUCFix.Osd\bin" mkdir "src\NUCFix.Osd\bin"

"%CSC%" /nologo /target:winexe /platform:anycpu /optimize+ ^
  /out:"src\NUCFix.Osd\bin\NUCFix.Osd.exe" ^
  /win32icon:"%APPICON%" ^
  /lib:"%CSCDIR%WPF" ^
  /r:System.dll /r:System.Core.dll /r:System.Web.Extensions.dll /r:System.Xaml.dll ^
  /r:PresentationFramework.dll /r:PresentationCore.dll /r:WindowsBase.dll ^
  src\Shared\LogStore.cs src\NUCFix.Osd\*.cs
if errorlevel 1 exit /b 1
copy /y "src\NUCFix.Osd\bin\NUCFix.Osd.exe" "src\NUCFix.Ui\bin\NUCFix.Osd.exe" >nul
if errorlevel 1 exit /b 1

if not exist "src\NUCFix.Installer\bin" mkdir "src\NUCFix.Installer\bin"

"%CSC%" /nologo /target:exe /platform:anycpu /optimize+ ^
  /out:"src\NUCFix.Installer\bin\NUCFix.Installer.exe" ^
  /win32icon:"%APPICON%" ^
  /r:System.dll /r:System.Core.dll /r:System.Management.dll /r:System.Web.Extensions.dll ^
  src\Shared\*.cs src\NUCFix.Installer\*.cs
if errorlevel 1 exit /b 1

copy /y "src\NUCFix.Core\bin\NUCFix.Core.exe" "src\NUCFix.Installer\bin\NUCFix.Core.exe" >nul
if errorlevel 1 exit /b 1
copy /y "src\NUCFix.Core\bin\NUCFix.Contracts.dll" "src\NUCFix.Installer\bin\NUCFix.Contracts.dll" >nul
if errorlevel 1 exit /b 1
copy /y "src\NUCFix.Tray\bin\NUCFix.Tray.exe" "src\NUCFix.Installer\bin\NUCFix.Tray.exe" >nul
if errorlevel 1 exit /b 1
copy /y "src\NUCFix.Ui\bin\NUCFix.Ui.exe" "src\NUCFix.Installer\bin\NUCFix.Ui.exe" >nul
if errorlevel 1 exit /b 1
copy /y "src\NUCFix.Ui\bin\console-defaults.json" "src\NUCFix.Installer\bin\console-defaults.json" >nul
if errorlevel 1 exit /b 1
copy /y "src\NUCFix.Osd\bin\NUCFix.Osd.exe" "src\NUCFix.Installer\bin\NUCFix.Osd.exe" >nul
if errorlevel 1 exit /b 1
copy /y "src\NUCFix.Patcher\bin\NUCFix.Patcher.exe" "src\NUCFix.Installer\bin\NUCFix.Patcher.exe" >nul
if errorlevel 1 exit /b 1
copy /y "src\NUCFix.Patcher\bin\Mono.Cecil.dll" "src\NUCFix.Installer\bin\Mono.Cecil.dll" >nul
if errorlevel 1 exit /b 1
copy /y "patches\uniwillservice-1.0.3.11.json" "src\NUCFix.Installer\bin\uniwillservice-1.0.3.11.json" >nul
if errorlevel 1 exit /b 1

if not exist "src\NUCFix.Setup\bin" mkdir "src\NUCFix.Setup\bin"

"%CSC%" /nologo /target:winexe /platform:anycpu /optimize+ ^
  /out:"src\NUCFix.Setup\bin\NUCFix.Setup.exe" ^
  /win32icon:"%APPICON%" ^
  /lib:"%CSCDIR%WPF" ^
  /r:System.dll /r:System.Core.dll /r:System.ServiceProcess.dll /r:System.Web.Extensions.dll /r:System.Xaml.dll ^
  /r:PresentationFramework.dll /r:PresentationCore.dll /r:WindowsBase.dll ^
  /resource:"src\NUCFix.Installer\bin\NUCFix.Installer.exe",NUCFix.Setup.Payload.NUCFix.Installer.exe ^
  /resource:"src\NUCFix.Installer\bin\NUCFix.Core.exe",NUCFix.Setup.Payload.NUCFix.Core.exe ^
  /resource:"src\NUCFix.Installer\bin\NUCFix.Contracts.dll",NUCFix.Setup.Payload.NUCFix.Contracts.dll ^
  /resource:"src\NUCFix.Installer\bin\NUCFix.Ui.exe",NUCFix.Setup.Payload.NUCFix.Ui.exe ^
  /resource:"src\NUCFix.Installer\bin\NUCFix.Osd.exe",NUCFix.Setup.Payload.NUCFix.Osd.exe ^
  /resource:"src\NUCFix.Installer\bin\NUCFix.Tray.exe",NUCFix.Setup.Payload.NUCFix.Tray.exe ^
  /resource:"src\NUCFix.Installer\bin\console-defaults.json",NUCFix.Setup.Payload.console-defaults.json ^
  /resource:"src\NUCFix.Installer\bin\NUCFix.Patcher.exe",NUCFix.Setup.Payload.NUCFix.Patcher.exe ^
  /resource:"src\NUCFix.Installer\bin\Mono.Cecil.dll",NUCFix.Setup.Payload.Mono.Cecil.dll ^
  /resource:"src\NUCFix.Installer\bin\uniwillservice-1.0.3.11.json",NUCFix.Setup.Payload.uniwillservice-1.0.3.11.json ^
  src\Shared\ProductVersion.cs src\Shared\ThemePrefs.cs src\NUCFix.Setup\*.cs
if errorlevel 1 exit /b 1

"%CSC%" /nologo /target:exe /platform:anycpu /optimize+ ^
  /out:"tools\inspect\Inspector.exe" ^
  /r:System.dll /r:System.Core.dll ^
  /r:"tools\lib\cecil_pkg\lib\net40\Mono.Cecil.dll" ^
  tools\inspect\Inspector.cs
if errorlevel 1 exit /b 1
copy /y "tools\lib\cecil_pkg\lib\net40\Mono.Cecil.dll" "tools\inspect\Mono.Cecil.dll" >nul
if errorlevel 1 exit /b 1

"%CSC%" /nologo /target:exe /platform:anycpu /optimize+ ^
  /out:"tools\repro\ReproClient.exe" ^
  /r:System.dll /r:System.Core.dll /r:System.ServiceModel.dll ^
  /r:"src\NUCFix.Contracts\bin\NUCFix.Contracts.dll" ^
  tools\repro\ReproClient.cs
if errorlevel 1 exit /b 1
copy /y "src\NUCFix.Contracts\bin\NUCFix.Contracts.dll" "tools\repro\NUCFix.Contracts.dll" >nul
if errorlevel 1 exit /b 1

"%CSC%" /nologo /target:exe /platform:anycpu /optimize+ ^
  /out:"tools\repro\ContractProbe.exe" ^
  /r:System.dll /r:System.Core.dll /r:System.ServiceModel.dll ^
  /r:"src\NUCFix.Contracts\bin\NUCFix.Contracts.dll" ^
  tools\repro\ContractProbe.cs
if errorlevel 1 exit /b 1

popd
exit /b 0
