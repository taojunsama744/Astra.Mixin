@echo off
call "%~dp0Play.cmd" --client --play %*
exit /b %errorlevel%
