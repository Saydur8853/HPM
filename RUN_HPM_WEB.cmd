@echo off
setlocal EnableExtensions
title HPM Web Server (Port 5180)
cd /d "%~dp0"

echo ======================================================================
echo                     HPM WEB LAUNCHER ^& MANAGER
echo ======================================================================
echo.

set "HPM_URL=http://localhost:5180"
set "HPM_PORT=5180"
set "HPM_SQL_SERVICE=MSSQL$SQLEXPRESS"

rem Native commands avoid PowerShell startup hangs on this PC.
echo [1/3] Checking .NET and the existing local server...
where dotnet >nul 2>&1
if errorlevel 1 (
    echo ERROR: .NET SDK was not found. Install the .NET SDK and try again.
    goto failed
)
if /I "%~1"=="--check" goto sqlcheck
curl.exe --silent --fail --max-time 3 "%HPM_URL%/login" >nul 2>&1
if not errorlevel 1 (
    echo HPM Web is already running at %HPM_URL%.
    echo Use its existing server window for Hot Reload. No second server was started.
    start "" "%HPM_URL%/login"
    exit /b 0
)
netstat -ano -p tcp | findstr /R /C:":%HPM_PORT% .*LISTENING" >nul
if not errorlevel 1 (
    echo ERROR: Port %HPM_PORT% is occupied but HPM health check did not pass.
    echo Close the previous HPM server window and retry. No other process was stopped.
    goto failed
)

rem 2. Check and ensure SQL Server is running
:sqlcheck
echo [2/3] Checking SQL Server (%HPM_SQL_SERVICE%)...
sc query "%HPM_SQL_SERVICE%" >nul 2>&1
if errorlevel 1 (
    rem A developer can set a per-user connection for this launcher.
    if not defined ConnectionStrings__HpmDatabase if exist "%LOCALAPPDATA%\HPM-Web\development-connection.txt" set /p "ConnectionStrings__HpmDatabase=" < "%LOCALAPPDATA%\HPM-Web\development-connection.txt"
    if defined ConnectionStrings__HpmDatabase (
        echo Using the development database connection.
        echo %ConnectionStrings__HpmDatabase% | findstr /I "HpmWebDev" >nul 2>&1
        if not errorlevel 1 sqllocaldb start HpmWebDev >nul 2>&1
        goto sqlready
    )
    echo WARNING: Named SQL service not found. HPM will use its configured connection.
    goto sqlready
)
sc query "%HPM_SQL_SERVICE%" | findstr /R /C:"STATE *: *4" >nul
if errorlevel 1 (
    echo Starting SQL Server service...
    sc start "%HPM_SQL_SERVICE%"
    if errorlevel 1 (
        echo ERROR: SQL Server could not start. Start it in Windows Services and retry.
        goto failed
    )
)
:sqlready
if /I "%~1"=="--check" goto checkbuild

rem 3. Start HPM Web with Hot Reload (UI/CSS/Razor changes apply in ~1s without rebuilding!)
echo [3/3] Starting HPM Web with Hot Reload at %HPM_URL% ...
echo.
echo ======================================================================
echo  Hot Reload is ACTIVE!
echo  - UI / CSS / Razor changes apply in ~1-2 seconds automatically.
echo  - You do NOT need to close and re-run this window after UI edits!
echo  - Database migrations apply automatically on startup/restart.
echo  - Press Ctrl+C to stop HPM Web.
echo ======================================================================
echo.

set "ASPNETCORE_ENVIRONMENT=Development"
if not defined ConnectionStrings__HpmDatabase set "ConnectionStrings__HpmDatabase=Server=localhost\SQLEXPRESS;Database=HPM_Web;Trusted_Connection=True;TrustServerCertificate=True;Encrypt=False;Connect Timeout=30"
if not exist ".aspnet-keys" mkdir ".aspnet-keys"
set "DataProtection__KeyPath=%CD%\.aspnet-keys"
set "DOTNET_WATCH_SUPPRESS_LAUNCH_BROWSER=1"
set "RESTORE_FLAG="
if exist "HPM.Web\obj\project.assets.json" set "RESTORE_FLAG=--no-restore"
start "" "%HPM_URL%/login"

dotnet watch --non-interactive %RESTORE_FLAG% run --project "HPM.Web\HPM.Web.csproj" --launch-profile http --property:UseSharedCompilation=false

if errorlevel 1 (
    echo.
    echo ======================================================================
    echo ERROR: HPM Web stopped unexpectedly. Review the error messages above.
    echo ======================================================================
    echo.
    goto failed
)
endlocal
exit /b 0

:checkbuild
echo [3/3] Checking the HPM build without starting another server...
dotnet build "HPM.Web\HPM.Web.csproj" --no-restore -m:1 -p:UseSharedCompilation=false -v minimal
if errorlevel 1 exit /b 1
exit /b 0

:failed
echo.
echo The launcher stopped. The error above identifies the step that failed.
if /I not "%~1"=="--check" pause
exit /b 1
