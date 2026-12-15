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
if not defined OPENRA_DIR set "OPENRA_DIR=%CD%\Game"
if /i "%~1"=="--new" if exist "MyMod" (
    echo MyMod already exists. Edit MyMod\Mixin.cs and run MyMod\Start.cmd. Your files were kept.
    goto failed
)
if not exist "%OPENRA_DIR%\OpenRA.Game.dll" goto missing
if not exist "%OPENRA_DIR%\mods\ra\maps\a-path-beyond.oramap" goto missing
set "CLI=cli\Astra.Mixin.Cli.dll"
set "FEED=packages"
if exist "%CLI%" goto ready
set "CLI=..\..\cli\Astra.Mixin.Cli.dll"
set "FEED=..\..\packages"
if exist "%CLI%" goto ready
set "CLI=..\..\src\Astra.Mixin.Cli\bin\Release\net11.0\Astra.Mixin.Cli.dll"
set "FEED=..\..\artifacts\packages"
:ready
set "BIN=bin\Release\net11.0"
set "ENTRY=Offline\%BIN%\Offline.dll"
set "COMMON=%OPENRA_DIR%\OpenRA.Mods.Common.dll"
set "CNC=%OPENRA_DIR%\OpenRA.Mods.Cnc.dll"
set "VIEW=Headless\%BIN%\Headless.dll"
set "ORE=DoubleOre\%BIN%\DoubleOre.dll"
set "STORAGE=Storage\%BIN%\Storage.dll"
dotnet build OpenRA-Lab.slnx -c Release --source "%FEED%" --disable-build-servers -m:2 -v:q || goto failed
if /i "%~1"=="--new" goto create
if /i "%~1"=="--client" goto client
echo.
echo [1/4] OpenRA - original economy
call :run || goto failed
echo [2/4] DoubleOre
call :run --mod "%ORE%" || goto failed
echo [3/4] Storage
call :run --mod "%STORAGE%" || goto failed
echo [4/4] DoubleOre + Storage
call :run --mod "%ORE%" --mod "%STORAGE%" || goto failed
echo.
echo Edit DoubleOre\Mixin.cs or Storage\Mixin.cs and run Play.cmd again.
goto passed
:run
dotnet "%CLI%" run "%ENTRY%" --module "%COMMON%" --module "%CNC%" --mod "%VIEW%" %*
exit /b %errorlevel%
:create
dotnet "%CLI%" new farm.custom --game "%COMMON%" --target "OpenRA.Mods.Common.Traits.PlayerResources::GiveResources(int)" --entry "%ENTRY%" --dynamic --module "%CNC%" --at head --out MyMod || goto failed
copy /y "%VIEW%" "MyMod\Mods\Headless.dll" >nul || goto failed
echo Edit MyMod\Mixin.cs, then run MyMod\Start.cmd.
goto passed
:client
set "RA_APP=%OPENRA_DIR%\RedAlert.dll"
set "RA_PLATFORM=%OPENRA_DIR%\OpenRA.Platforms.Default.dll"
set "RA_PROFILE=%CD%\ClientSupport"
set "RA_CONTENT=%RA_PROFILE%\Content\ra\v2"
set "RA_POWER=PowerPlant\%BIN%\PowerPlant.dll"
set "RA_FEE=GridFee\%BIN%\GridFee.dll"
set "RA_EARLY=EarlyFee\%BIN%\EarlyFee.dll"
set "RA_FIXED=FixedPrice\%BIN%\FixedPrice.dll"
set "RA_OBSERVER=ClientTest\%BIN%\ClientTest.dll"
set "RA_MODE=%~2"
if /i "%RA_MODE%"=="--no-pause" set "RA_MODE="
set "RA_KNOWN="
for %%M in (--original --new --custom --play --check --stack --fee-first --fee --conflict --strict --preview --play-stack) do if /i "%RA_MODE%"=="%%M" set "RA_KNOWN=1"
if defined RA_MODE if not defined RA_KNOWN (
    echo Usage: Client.cmd [--check ^| --original ^| --play ^| --new ^| --custom ^| --stack ^| --fee-first ^| --fee ^| --conflict ^| --strict ^| --preview ^| --play-stack]
    goto failed
)
for %%F in (RedAlert.dll OpenRA.Platforms.Default.dll OpenRA.Mods.Common.dll OpenRA.Mods.Cnc.dll SDL2.dll soft_oal.dll freetype6.dll lua51.dll VERSION) do (
    if not exist "%OPENRA_DIR%\%%F" (
        echo Missing game file: %%F
        goto missing
    )
)
set "RA_GAMEVERSION="
set /p "RA_GAMEVERSION=" <"%OPENRA_DIR%\VERSION"
setlocal EnableDelayedExpansion
if not "!RA_GAMEVERSION!"=="release-20250330" (
    endlocal
    goto missing
)
endlocal
if /i "%RA_MODE%"=="--new" goto newclient
if /i "%RA_MODE%"=="--strict" goto pricetest
if /i "%RA_MODE%"=="--conflict" goto pricetest
if /i "%RA_MODE%"=="--preview" goto pricetest
if /i "%RA_MODE%"=="--check" (
    dotnet "%CLI%" plan "%RA_APP%" --module "%COMMON%" --module "%CNC%" --module "%RA_PLATFORM%" --mod "%RA_POWER%" || goto failed
    goto passed
)
for %%F in (allies.mix conquer.mix hires.mix interior.mix local.mix lores.mix russian.mix snow.mix sounds.mix speech.mix temperat.mix cnc\desert.mix expand\expand2.mix expand\lores1.mix expand\hires1.mix) do (
    if not exist "%RA_CONTENT%\%%F" (
        echo Missing content: %%F
        goto content
    )
)
for %%F in (chrotnk1 fixit1 jburn1 jchrge1 jcrisp1 jdance1 jjuice1 jjump1 jlight1 jpower1 jshock1 jyes1 madchrg2 madexplo mboss1 mhear1 mhotdig1 mhowdy1 mhuh1 mlaff1 mrise1 mwrench1 myeehaw1 myes1) do (
    if not exist "%RA_CONTENT%\expand\%%F.aud" (
        echo Missing content: expand\%%F.aud
        goto content
    )
)
if /i "%RA_MODE%"=="--custom" (
    if not exist "MyPlant\Mod.csproj" (
        echo Run New-Client-Mod.cmd first.
        goto failed
    )
    dotnet build MyPlant\Mod.csproj -c Release --disable-build-servers -v:q || goto failed
    set "RA_POWER=MyPlant\%BIN%\AstraPlugin.grid.custom.dll"
)
set "PATH=%PATH%;%OPENRA_DIR%"
set "RA_RULE=--mod "%RA_POWER%""
if /i "%RA_MODE%"=="--original" set "RA_RULE="
if /i "%RA_MODE%"=="--fee" set "RA_RULE=--mod "%RA_FEE%""
if /i "%RA_MODE%"=="--stack" set "RA_RULE=--mod "%RA_POWER%" --mod "%RA_FEE%""
if /i "%RA_MODE%"=="--fee-first" set "RA_RULE=--mod "%RA_POWER%" --mod "%RA_EARLY%""
if /i "%RA_MODE%"=="--play-stack" set "RA_RULE=--mod "%RA_POWER%" --mod "%RA_FEE%""
if /i "%RA_MODE%"=="--custom" set "RA_RULE=--mod "%RA_POWER%" --mods "MyPlant\Mods""
set "RA_TEST=--mod "%RA_OBSERVER%""
set "ASTRA_OPENRA_TEST=1"
if /i "%RA_MODE%"=="--play-stack" set "RA_MODE=--play"
if /i "%RA_MODE%"=="--play" (
    set "ASTRA_OPENRA_TEST="
    set "RA_TEST="
)
echo Starting a local OpenRA game. Output and screenshots go to ClientSupport.
if defined RA_TEST echo Let the game deploy, build and exit automatically. This takes about 20 seconds.
set "RA_LOG=%RA_PROFILE%\client-%RANDOM%-%RANDOM%.log"
dotnet "%CLI%" run "%RA_APP%" --module "%COMMON%" --module "%CNC%" --module "%RA_PLATFORM%" %RA_RULE% %RA_TEST% -- ^
    Game.Mod=ra "Engine.EngineDir=%OPENRA_DIR%" "Engine.SupportDir=%RA_PROFILE%" "Engine.LaunchPath=%OPENRA_DIR%\RedAlert.exe" ^
    Launch.Map=a-path-beyond.oramap Player.Name=Astra Graphics.Mode=Windowed Graphics.WindowedSize=1100,720 ^
    Graphics.CapFramerate=True Graphics.MaxFramerate=45 Graphics.VSync=False Sound.Mute=True ^
    Game.EnableDiscordService=False Game.FetchNews=False Game.AllowDownloading=False Game.IntroductionPromptVersion=9999 ^
    Debug.CheckVersion=False Debug.SendSystemInformation=False Server.DiscoverNatDevices=False Server.AdvertiseOnline=False ^
    Server.QueryMapRepository=False Server.EnableGeoIP=False >"%RA_LOG%" 2>&1
if errorlevel 1 goto clienterror
if not defined RA_TEST goto passed
findstr /x /c:"ASTRA_CLIENT_OK" "%RA_LOG%" >nul || goto clienterror
findstr /b /c:"Price trace " /c:"Power plant cost " "%RA_LOG%"
echo Completed. See ClientSupport\Screenshots and "%RA_LOG%".
goto passed
:pricetest
set "RA_POLICY="
if /i "%RA_MODE%"=="--strict" set "RA_POLICY=--strict-returns"
if /i "%RA_MODE%"=="--conflict" set "RA_FEE=%RA_FIXED%"
set "RA_REPORT=Prices-%RANDOM%-%RANDOM%.html"
dotnet "%CLI%" audit "%RA_APP%" --module "%COMMON%" --module "%CNC%" --module "%RA_PLATFORM%" --mod "%RA_POWER%" --mod "%RA_FEE%" %RA_POLICY% --html "%RA_REPORT%"
set "STATUS=%errorlevel%"
if exist "%RA_REPORT%" echo Open "%RA_REPORT%" for details. No game was started.
goto done
:clienterror
type "%RA_LOG%"
echo The game closed before the test completed. See "%RA_LOG%".
goto failed
:newclient
if exist MyPlant (
    echo MyPlant already exists. Edit MyPlant\Mixin.cs and run MyPlant\Check.cmd. Your files were kept.
    goto failed
)
dotnet "%CLI%" new grid.custom --game "%COMMON%" --entry "%RA_APP%" --dynamic --module "%CNC%" --module "%RA_PLATFORM%" --target "ProductionQueue::GetProductionCost" --at value --out MyPlant || goto failed
copy /y "ClientTest\Project.props" "MyPlant\Directory.Build.props" >nul || goto failed
echo Edit MyPlant\Mixin.cs. Preview with MyPlant\Check.cmd and test with Client.cmd --custom.
goto passed
:content
echo Copy the official OpenRA Quick Install files into "%RA_CONTENT%".
echo See README.md. Client.cmd --check works without the content pack.
goto failed
:missing
echo Place the official OpenRA release-20250330 x64 portable files in Game or set OPENRA_DIR.
echo See README.md for the exact release.
:failed
set "STATUS=1"
goto done
:passed
set "STATUS=0"
:done
popd
if /i not "%~1"=="--no-pause" if /i not "%~2"=="--no-pause" if /i not "%~3"=="--no-pause" pause
exit /b %STATUS%
