@echo off
node "%~dp0wrapper.mjs" %*
exit /b %errorlevel%
