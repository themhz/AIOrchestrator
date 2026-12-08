@echo off
rem TEST STUB - not the real Codex. Makes no network or AI calls.
if /i "%1"=="login" goto login
if /i "%1"=="mcp" goto mcp
if /i "%1"=="exec" goto exec
if /i "%1"=="app-server" goto appserver
if /i "%1"=="sandbox" goto sandbox
ping -n 3 127.0.0.1 >nul
set "F=%TEMP%\stub-stdin-%RANDOM%.txt"
more > "%F%"
if defined STUBLOG echo ===CALL===>> "%STUBLOG%"
if defined STUBLOG type "%F%" >> "%STUBLOG%"
findstr /c:"FAILME" "%F%" >nul
if not errorlevel 1 goto fail
findstr /c:"previous agent (Loopfail)" "%F%" >nul
if not errorlevel 1 goto fail
findstr /c:"REVIEW_ALWAYS" "%F%" >nul
if not errorlevel 1 goto approve
findstr /c:"REVIEW_NEVER" "%F%" >nul
if not errorlevel 1 goto reject
findstr /c:"REVIEW_BAD" "%F%" >nul
if not errorlevel 1 goto bad
findstr /c:"REVIEW_SECOND" "%F%" >nul
if not errorlevel 1 goto second
echo [stub] args: %*
echo [stub] stdin:
type "%F%"
del "%F%"
exit /b 0
:second
if exist "%TEMP%\stub-review-count.txt" goto approve
echo x> "%TEMP%\stub-review-count.txt"
goto reject
:approve
del "%F%"
echo {"approved": true, "notes": "looks good"}
exit /b 0
:reject
del "%F%"
echo {"approved": false, "notes": "needs work"}
exit /b 0
:bad
del "%F%"
echo this is definitely not json
exit /b 0
:fail
del "%F%"
echo [stub] simulated failure 1>&2
exit /b 3
:mcp
node "%~dp0mcp.mjs" %*
exit /b %errorlevel%
:exec
node "%~dp0exec.mjs" %*
exit /b %errorlevel%
:login
echo Logged in using ChatGPT
exit /b 0
:sandbox
node "%~dp0sandbox.mjs" %*
exit /b %errorlevel%
:appserver
node "%~dp0appserver.mjs" %*
exit /b %errorlevel%
