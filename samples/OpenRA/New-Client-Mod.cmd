@echo off
call "%~dp0Play.cmd" --client --new %*
exit /b %errorlevel%
