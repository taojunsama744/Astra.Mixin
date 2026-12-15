@echo off
setlocal EnableExtensions DisableDelayedExpansion
pushd "%~dp0" || exit /b 1
set "DOTNET_CLI_TELEMETRY_OPTOUT=1"
set "DOTNET_NOLOGO=1"
set "DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE=1"
set "DOTNET_GENERATE_ASPNET_CERTIFICATE=false"
if defined DOTNET_ROOT set "PATH=%DOTNET_ROOT%;%PATH%"
if exist "%ProgramFiles%\dotnet\dotnet.exe" set "PATH=%ProgramFiles%\dotnet;%PATH%"
if defined ProgramW6432 if exist "%ProgramW6432%\dotnet\dotnet.exe" set "PATH=%ProgramW6432%\dotnet;%PATH%"
dotnet build Basket\Mod.csproj -c Release -v:q || goto failed
dotnet build Festival\Mod.csproj -c Release -v:q || goto failed
dotnet build Apples\Mod.csproj -c Release -v:q || goto failed
echo.
echo [1/2] Orchard
dotnet demo\orchard\Orchard.dll round || goto failed
echo.
echo [2/2] Orchard + Apples + Basket + Festival
dotnet cli\Astra.Mixin.Cli.dll run demo\orchard\Orchard.dll --mod Apples\bin\Release\net11.0\AstraPlugin.farm.apples.dll --mod Basket\bin\Release\net11.0\AstraPlugin.farm.route.dll --mod Festival\bin\Release\net11.0\AstraPlugin.farm.gift.dll -- round || goto failed
echo.
echo Edit Apples\Mixin.cs and run Play.cmd again.
set "STATUS=0"
goto done
:failed
set "STATUS=1"
:done
popd
if /i not "%~1"=="--no-pause" pause
exit /b %STATUS%
