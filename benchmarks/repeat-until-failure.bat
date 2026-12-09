@echo off
rem Repeat the HTTP open loop at 10,000 requests per second until a run fails (../docs/BENCHMARKING.md, "Open 10,000/s
rem failure"; V7_PLAN.md B1).
rem
rem Usage: benchmarks\repeat-until-failure.bat [runs (default 20)] [label (default repeat)] [harness options]
rem
rem Each run is a fresh stack (load --modes open --rates 10000 --direct false, label <label>-<n>), with diagnostics
rem on: a level with errors keeps the server's data and logs, the per-second timeline, and every health check in
rem benchmarks\results\<report>\failed-switchboard-open-10000\. The script stops at the first run that does not exit 0
rem and prints where the evidence is. Harness options after the label go to every run and win over the defaults.
rem Environment: BENCH_CONFIGURATION (default Release).

setlocal EnableDelayedExpansion
set "RUNS=%~1"
if "%RUNS%"=="" set "RUNS=20"
set "LABEL=%~2"
if "%LABEL%"=="" set "LABEL=repeat"
shift
shift
set "REST="
:collect
if "%~1"=="" goto collected
set "REST=!REST! %1"
shift
goto collect
:collected

set /a CHECK=%RUNS% 2>nul
if "%CHECK%"=="0" (
  echo Usage: benchmarks\repeat-until-failure.bat [runs] [label] [harness options] 1>&2
  exit /b 2
)

set "ROOT=%~dp0.."
if "%BENCH_CONFIGURATION%"=="" (set "CONFIGURATION=Release") else (set "CONFIGURATION=%BENCH_CONFIGURATION%")

dotnet build "%ROOT%\src\Switchboard.Server\Switchboard.Server.csproj" -c %CONFIGURATION% --nologo -v q
if errorlevel 1 exit /b 1
dotnet build "%ROOT%\src\Test.BenchmarkHost\Test.BenchmarkHost.csproj" -c %CONFIGURATION% --nologo -v q
if errorlevel 1 exit /b 1
dotnet build "%ROOT%\src\Test.Benchmark\Test.Benchmark.csproj" -c %CONFIGURATION% --nologo -v q
if errorlevel 1 exit /b 1
set "BENCH=%ROOT%\src\Test.Benchmark\bin\%CONFIGURATION%\net10.0\Switchboard.Benchmark.dll"

for /l %%I in (1,1,%RUNS%) do (
  echo === run %%I of %RUNS% ^(%LABEL%-%%I^) ===
  dotnet "%BENCH%" load --configuration %CONFIGURATION% --label "%LABEL%-%%I" --modes open --rates 10000 --direct false %REST%
  if errorlevel 1 (
    set STATUS=!errorlevel!
    echo.
    echo Run %%I of %RUNS% failed with exit code !STATUS!.
    set "REPORT="
    for /f "delims=" %%F in ('dir /b /o-d "%ROOT%\benchmarks\results\*-load-multilistener-%LABEL%-%%I.md" 2^>nul') do if not defined REPORT set "REPORT=%%~nF"
    if defined REPORT (
      echo Report:   benchmarks\results\!REPORT!.md
      set FOUND=0
      for /d %%D in ("%ROOT%\benchmarks\results\!REPORT!\failed-*") do (
        echo Evidence: benchmarks\results\!REPORT!\%%~nxD\ ^(timeline.md first, then server\logs and timeline.json^)
        set FOUND=1
      )
      if "!FOUND!"=="0" echo No evidence folder: the stack did not come up or the host slept ^(exit 3^); the report says which.
    )
    exit /b !STATUS!
  )
)

echo All %RUNS% runs clean; reports in benchmarks\results\ (label %LABEL%-^<n^>).
exit /b 0
