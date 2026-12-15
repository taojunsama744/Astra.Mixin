@echo off
setlocal EnableExtensions DisableDelayedExpansion
set "GAME="
if not "%~1"=="" if /i not "%~1"=="--no-pause" set "GAME=%~f1"
pushd "%~dp0" || exit /b 1
set "DOTNET_CLI_TELEMETRY_OPTOUT=1"
set "DOTNET_NOLOGO=1"
set "DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE=1"
set "DOTNET_GENERATE_ASPNET_CERTIFICATE=false"
if defined DOTNET_ROOT set "PATH=%DOTNET_ROOT%;%PATH%"
if exist "%ProgramFiles%\dotnet\dotnet.exe" set "PATH=%ProgramFiles%\dotnet;%PATH%"
if defined ProgramW6432 if exist "%ProgramW6432%\dotnet\dotnet.exe" set "PATH=%ProgramW6432%\dotnet;%PATH%"
set "CLI=cli\Astra.Mixin.Cli.dll"
if not exist "%CLI%" set "CLI=src\Astra.Mixin.Cli\bin\Release\net11.0\Astra.Mixin.Cli.dll"
if not exist "%CLI%" goto missing
if defined GAME goto game
dotnet "%CLI%" new --interactive
goto done
:game
dotnet "%CLI%" new --interactive --game "%GAME%"
goto done
:missing
echo Extract the full Astra Mixin archive or build and pack the Release solution first.
popd
if /i not "%~1"=="--no-pause" pause
exit /b 1
:done
set "STATUS=%errorlevel%"
popd
if /i not "%~1"=="--no-pause" if /i not "%~2"=="--no-pause" pause
exit /b %STATUS%
