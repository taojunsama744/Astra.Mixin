@echo off
call "%~dp0Play.cmd" --new %*
exit /b %errorlevel%
