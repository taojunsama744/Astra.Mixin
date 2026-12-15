@echo off
setlocal EnableExtensions DisableDelayedExpansion
pushd "%~dp0" || exit /b 1
title Astra Mixin - RC1 offline upgrade lab
set "DOTNET_CLI_TELEMETRY_OPTOUT=1"
set "DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE=1"
set "DOTNET_NOLOGO=1"
set "DOTNET_ADD_GLOBAL_TOOLS_TO_PATH=false"
set "DOTNET_GENERATE_ASPNET_CERTIFICATE=false"
set "EXE=dotnet.exe"
if defined DOTNET_ROOT if exist "%DOTNET_ROOT%\dotnet.exe" set "EXE=%DOTNET_ROOT%\dotnet.exe"
if exist "%USERPROFILE%\.dotnet\dotnet.exe" set "EXE=%USERPROFILE%\.dotnet\dotnet.exe"
if exist "%ProgramFiles%\dotnet\dotnet.exe" set "EXE=%ProgramFiles%\dotnet\dotnet.exe"
if defined ProgramW6432 if exist "%ProgramW6432%\dotnet\dotnet.exe" set "EXE=%ProgramW6432%\dotnet\dotnet.exe"
if defined DOTNET_ROOT_X64 if exist "%DOTNET_ROOT_X64%\dotnet.exe" set "EXE=%DOTNET_ROOT_X64%\dotnet.exe"
if not "%EXE%"=="dotnet.exe" for %%F in ("%EXE%") do set "PATH=%%~dpF;%PATH%"
if not exist "Rehearse.proj" goto missing
if not exist "packages\Astra.Mixin.Runtime.1.0.0-rc.1.nupkg" goto missing
"%EXE%" --version || goto sdk
"%EXE%" msbuild Rehearse.proj -nologo -m:1 -v:minimal
set "STATUS=%errorlevel%"
if not "%STATUS%"=="0" echo FAILED - See the first error above. No data is uploaded.
goto done
:missing
echo Extract the entire upgrade lab ZIP first.
set "STATUS=1"
goto done
:sdk
echo This lab needs the .NET 11 SDK x64, 11.0.101 or a later stable 11.0.x.
set "STATUS=1"
:done
popd
if /i not "%~1"=="--no-pause" pause
exit /b %STATUS%
