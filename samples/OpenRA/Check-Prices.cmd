@echo off
call "%~dp0Play.cmd" --client --preview %*
exit /b %errorlevel%
