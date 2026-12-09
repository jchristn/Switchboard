@echo off
rem Switchboard analytics overhead budget (../docs/BENCHMARKING.md, "Analytics overhead budget"; ../archive/V7_ANALYTICS_PLAN.md F9.3).
rem
rem Usage: benchmarks\run-analytics-overhead.bat <round-label> [harness options forwarded to every command]
rem
rem Runs load closed loop at 64 workers with listener keep-alive on: HTTP with analytics on and off, then TCP with
rem analytics on and off (labels <round>-analytics-on and <round>-analytics-off), and compares each pair with
rem analytics off as the baseline. Budget: with analytics on, HTTP requests per second at most 3% lower and p99 at
rem most 5% higher; TCP round trips per second at most 2% lower. Reports go to benchmarks\results\.
rem Environment: BENCH_CONFIGURATION (default Release).

setlocal EnableDelayedExpansion
if "%~1"=="" (
  echo Usage: benchmarks\run-analytics-overhead.bat ^<round-label^> [harness options] 1>&2
  exit /b 2
)
set "LABEL=%~1"
shift
set "REST="
:collect
if "%~1"=="" goto collected
set "REST=!REST! %1"
shift
goto collect
:collected

set "ROOT=%~dp0.."
if "%BENCH_CONFIGURATION%"=="" (set "CONFIGURATION=Release") else (set "CONFIGURATION=%BENCH_CONFIGURATION%")

dotnet build "%ROOT%\src\Switchboard.Server\Switchboard.Server.csproj" -c %CONFIGURATION% --nologo -v q
if errorlevel 1 exit /b 1
dotnet build "%ROOT%\src\Test.BenchmarkHost\Test.BenchmarkHost.csproj" -c %CONFIGURATION% --nologo -v q
if errorlevel 1 exit /b 1
dotnet build "%ROOT%\src\Test.Benchmark\Test.Benchmark.csproj" -c %CONFIGURATION% --nologo -v q
if errorlevel 1 exit /b 1
set "BENCH=%ROOT%\src\Test.Benchmark\bin\%CONFIGURATION%\net10.0\Switchboard.Benchmark.dll"
set "COMMON=--configuration %CONFIGURATION% --keepalive --modes closed --concurrency 64 --direct false"

set STATUS=0
dotnet "%BENCH%" load %COMMON% --label "%LABEL%-analytics-on" --analytics true %REST%
if errorlevel 1 set STATUS=!errorlevel!
dotnet "%BENCH%" load %COMMON% --label "%LABEL%-analytics-off" --analytics false %REST%
if errorlevel 1 set STATUS=!errorlevel!
dotnet "%BENCH%" load --protocol tcp %COMMON% --proxy-v2 false --label "%LABEL%-analytics-on" --analytics true %REST%
if errorlevel 1 set STATUS=!errorlevel!
dotnet "%BENCH%" load --protocol tcp %COMMON% --proxy-v2 false --label "%LABEL%-analytics-off" --analytics false %REST%
if errorlevel 1 set STATUS=!errorlevel!

rem The newest report of each dataset and label: <utc>-<kind>-<dataset>-<label>.json.
for %%K in (multilistener multilistener-tcp) do (
  set "OFF="
  set "ON="
  for /f "delims=" %%F in ('dir /b /o-d "%ROOT%\benchmarks\results\*-load-%%K-%LABEL%-analytics-off.json" 2^>nul') do if not defined OFF set "OFF=%ROOT%\benchmarks\results\%%F"
  for /f "delims=" %%F in ('dir /b /o-d "%ROOT%\benchmarks\results\*-load-%%K-%LABEL%-analytics-on.json" 2^>nul') do if not defined ON set "ON=%ROOT%\benchmarks\results\%%F"
  if defined OFF if defined ON (
    dotnet "%BENCH%" compare --baseline "!OFF!" --candidate "!ON!"
  )
  if not defined OFF echo No %%K report pair found for %LABEL%; compare them by hand. 1>&2
)

echo run-analytics-overhead finished with status %STATUS%; reports in benchmarks\results\
exit /b %STATUS%
