@echo off
call "%~dp0Play.cmd" --client %*
exit /b %errorlevel%
