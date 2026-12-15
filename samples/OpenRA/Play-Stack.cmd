@echo off
call "%~dp0Play.cmd" --client --play-stack %*
exit /b %errorlevel%
