@echo off


:: BatchGotAdmin
:-------------------------------------
REM  --> Check for permissions
>nul 2>&1 "%SYSTEMROOT%\system32\cacls.exe" "%SYSTEMROOT%\system32\config\system"

REM --> If error flag set, we do not have admin.
if '%errorlevel%' NEQ '0' (
    echo Requesting administrative privileges...
    goto UACPrompt
) else ( goto gotAdmin )

:UACPrompt
    echo Set UAC = CreateObject^("Shell.Application"^) > "%temp%\getadmin.vbs"
    echo UAC.ShellExecute "%~s0", "", "", "runas", 1 >> "%temp%\getadmin.vbs"
    "%temp%\getadmin.vbs"
    exit /B

:gotAdmin
    if exist "%temp%\getadmin.vbs" ( del "%temp%\getadmin.vbs" )
    pushd "%CD%"
    CD /D "%~dp0"
:--------------------------------------


setlocal EnableDelayedExpansion
set /A errno=0
set WORK_DIR=%CD%
set SCRIPTPATH=%~dp0


cd /d %SCRIPTPATH%


echo ----------------------------------------------------
echo Remove Uniwill Service
sc queryex UniwillService >NUL 2>&1
if not errorlevel 1 (
    sc stop    uniwillservice
    sc delete  uniwillservice
    taskkill /im "UniwillService.exe" /f
    taskkill /im "UniwillService.exe" /f
)
reg delete HKLM\SOFTWARE\Uniwill /f 2> nul
echo.


echo ----------------------------------------------------
echo Remove Uniwill Service driver
for /r %SystemRoot%\INF\ %%i in (oem*.inf) do (
    find /i /n "UniwillService.cat" "%%i" > NUL
    if !ERRORLEVEL!==0 (
        echo Delete driver %%i
        pnputil /delete-driver %%i /uninstall /force
    )
)
echo.


echo ----------------------------------------------------
echo Remove ACPIDriver
for /r %SystemRoot%\INF\ %%i in (oem*.inf) do (
    find /i /n "ACPIDriver.cat" "%%i" > NUL
    if !ERRORLEVEL!==0 (
        echo Delete driver %%i
        pnputil /delete-driver %%i /uninstall /force
    )
)
echo.


echo ----------------------------------------------------
echo Remove ACPIDriver device
devcon remove ACPI\INOU0000
if errorlevel 1 (
    echo fail, errorlevel = !ERRORLEVEL!
    set /A errno=1
    goto :out
)
echo.


:out

cd %WORK_DIR%

(endlocal & REM -- RETURN VALUES
set /A errno=%errno%
)

exit /b %errno%
