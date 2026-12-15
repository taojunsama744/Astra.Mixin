@echo off
setlocal EnableExtensions DisableDelayedExpansion
pushd "%~dp0" || exit /b 1
set "CLI=..\..\cli\Astra.Mixin.Cli.dll"
set "FEED=..\..\packages"
if not exist "%CLI%" (
    set "CLI=..\..\src\Astra.Mixin.Cli\bin\Release\net11.0\Astra.Mixin.Cli.dll"
    set "FEED=..\..\artifacts\packages"
)
if not defined OligopolyDll set "OligopolyDll=%CD%\Game\Oligopoly.dll"
if not exist "%OligopolyDll%" (
    echo Place the original Oligopoly.dll in Game or set OligopolyDll. See README.md.
    goto failed
)
set "ACTION=run"
if /i "%~1"=="--check" (
    set "ACTION=plan"
    shift
)
set "BIN=bin\Release\net11.0"
set "MODS=--mod Starter\%BIN%\Starter.dll --mod Sale\%BIN%\Sale.dll"
if /i "%~1"=="--original" set "MODS="
if /i "%~1"=="--starter" set "MODS=--mod Starter\%BIN%\Starter.dll"
if /i "%~1"=="--sale" set "MODS=--mod Sale\%BIN%\Sale.dll"
if not "%~1"=="" if /i not "%~1"=="--original" if /i not "%~1"=="--starter" if /i not "%~1"=="--sale" (
    echo Usage: Play.cmd [--check] [--original ^| --starter ^| --sale]
    goto failed
)
if defined MODS dotnet build Oligopoly-Lab.slnx -c Release --source "%FEED%" --disable-build-servers -v:q || goto failed
dotnet "%CLI%" %ACTION% "%OligopolyDll%" %MODS%
set "STATUS=%ERRORLEVEL%"
goto done
:failed
set "STATUS=1"
:done
popd
if /i "%ACTION%"=="run" if not "%STATUS%"=="0" pause
exit /b %STATUS%
