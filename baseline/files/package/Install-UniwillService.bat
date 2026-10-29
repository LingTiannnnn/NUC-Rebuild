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
echo Remove ACPI device
devcon remove ACPI\INOU0000
if errorlevel 1 (
    echo fail, errorlevel = %ERRORLEVEL%
    set /A errno=1
    goto :out
)
echo.


echo ----------------------------------------------------
call :ShowDevInfo ACPI\INOU0000
echo.


echo ----------------------------------------------------
echo Scan device
pnputil /scan-devices
if errorlevel 1 (
    echo fail, errorlevel = %ERRORLEVEL%
    set /A errno=1
    goto :out
)
echo.


echo ----------------------------------------------------
call :ShowDevInfo ACPI\INOU0000
echo.


echo ----------------------------------------------------
echo Install ACPI driver
pnputil -i -a ACPIDriver\UWACPIDriver.inf
if errorlevel 259 (
    echo driver already exist
    goto :CONTTINUE_ACPIDRIVER
)
if errorlevel 1 (
    echo fail, errorlevel = %ERRORLEVEL%
    set /A errno=1
    goto :out
)
:CONTTINUE_ACPIDRIVER
echo.


echo ----------------------------------------------------
call :ShowDevInfo ACPI\INOU0000
echo.


echo ----------------------------------------------------
echo Install UniwillService driver
pnputil -i -a UniwillService\UniwillService.inf
if errorlevel 259 (
    echo driver already exist
    goto :CONTTINUE_UniwillService
)
if errorlevel 1 (
    echo fail, errorlevel = %ERRORLEVEL%
    set /A errno=1
    goto :out
)
:CONTTINUE_UniwillService
echo.


:out

cd %WORK_DIR%



(endlocal & REM -- RETURN VALUES
set /A errno=%errno%
)

exit /b %errno%


REM ---------------------------------------------------------------------------


:ShowDevInfo
    setlocal

    set hwid=%~1
    echo checking hwid: %hwid%

    echo Find device:
    devcon findall     %hwid%
    devcon find        %hwid%
    echo.

    echo Driver files:
    devcon driverfiles %hwid%
    echo.

    echo Driver nodes:
    devcon drivernodes %hwid%
    echo.

    echo Device status:
    devcon status      %hwid%
    echo.

    echo Enum device with extra info:
    pnputil /enum-devices /ids /relations /drivers /instanceid "%hwid%\0"
    echo.

    endlocal
