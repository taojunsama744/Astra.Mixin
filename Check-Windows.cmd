@echo off
setlocal EnableExtensions DisableDelayedExpansion
title Astra Mixin - Windows x64 SDK check
pushd "%~dp0" || exit /b 1
set "DOTNET_NOLOGO=1"
set "DOTNET_CLI_TELEMETRY_OPTOUT=1"
set "DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE=1"
set "SDK=%ProgramFiles%\dotnet\dotnet.exe"
if defined ProgramW6432 set "SDK=%ProgramW6432%\dotnet\dotnet.exe"
if not exist "%SDK%" set "SDK=%USERPROFILE%\.dotnet\dotnet.exe"
if not exist "%SDK%" if defined DOTNET_ROOT set "SDK=%DOTNET_ROOT%\dotnet.exe"
if not exist "%SDK%" goto missing
if not exist "cli\Astra.Mixin.Cli.dll" goto unpack
if not exist "global.json" goto unpack
if not exist "packages\Astra.Mixin.*.nupkg" goto unpack
echo [1/4] Checking the SDK required by global.json ...
"%SDK%" --version || goto missing
set "APP=cli\Astra.Mixin.Cli.dll"
set "LAB=%TEMP%\AstraSDK-%RANDOM%-%RANDOM%-%RANDOM%"
mkdir "%LAB%" || goto failed
set "NUGET_PACKAGES=%LAB%\pkgs"
"%SDK%" "%APP%" --version --json >"%LAB%\version.json" || goto failed
type "%LAB%\version.json"
"%SystemRoot%\System32\findstr.exe" /L /C:"win-x64" "%LAB%\version.json" >nul || goto missing
echo [2/4] Creating and building a plugin using only the bundled packages ...
"%SDK%" "%APP%" new demo.check --out "%LAB%\First" || goto failed
"%SDK%" build "%LAB%\First\Plugin\Plugin.csproj" -c Release --source "%CD%\packages" --disable-build-servers -m:1 -v:q || goto failed
set "HOSTDLL=%LAB%\First\Host\bin\Release\net11.0\Pulse.App.dll"
set "PROFILE=%LAB%\First\profile.json"
echo [3/4] Saving and checking the baseline ...
"%SDK%" "%APP%" plan "%HOSTDLL%" --profile "%PROFILE%" --out "%LAB%\plan.json" || goto failed
"%SDK%" "%APP%" audit "%HOSTDLL%" --profile "%PROFILE%" --baseline "%LAB%\plan.json" --html "%LAB%\report.html" || goto failed
echo [4/4] Running the plugin ...
"%SDK%" "%APP%" run "%HOSTDLL%" --profile "%PROFILE%" --baseline "%LAB%\plan.json" >"%LAB%\result.txt" || goto failed
type "%LAB%\result.txt"
"%SystemRoot%\System32\findstr.exe" /X /L /C:"readings=4,13,2,18 units=1,17 accepted=4" "%LAB%\result.txt" >nul || goto failed
echo.
echo PASSED - .NET 11 SDK and the Astra sample are working.
echo Local project and report: "%LAB%"
set "STATUS=0"
goto done
:missing
echo Install Microsoft's .NET 11 SDK for Windows x64 first. Then run this check again.
echo https://builds.dotnet.microsoft.com/dotnet/Sdk/11.0.101/dotnet-sdk-11.0.101-win-x64.exe
goto failed
:unpack
echo Extract the full Astra Mixin archive before running this check.
:failed
echo FAILED - See the first error above. No report is uploaded.
set "STATUS=1"
:done
popd
if /i not "%~1"=="--no-pause" pause
exit /b %STATUS%
