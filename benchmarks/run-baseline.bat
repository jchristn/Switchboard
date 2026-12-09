@echo off
rem Switchboard benchmark standard suite (../docs/BENCHMARKING.md, "run-baseline").
rem
rem Usage: benchmarks\run-baseline.bat <round-label> [harness options forwarded to every command]
rem
rem Runs, in order: routing; load (shipped listener settings, keep-alive off); load with keep-alive on (label
rem suffix -keepalive); connect; failover (keep-alive on); then the TCP round: routing, load, connect, and
rem failover with --protocol tcp, and drain. Reports go to benchmarks\results\.
rem Environment: BENCH_CONFIGURATION (default Release).

setlocal EnableDelayedExpansion
if "%~1"=="" (
  echo Usage: benchmarks\run-baseline.bat ^<round-label^> [harness options] 1>&2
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

set STATUS=0
dotnet "%BENCH%" routing --configuration %CONFIGURATION% --label "%LABEL%" %REST%
if errorlevel 1 set STATUS=!errorlevel!
dotnet "%BENCH%" load --configuration %CONFIGURATION% --label "%LABEL%" %REST%
if errorlevel 1 set STATUS=!errorlevel!
dotnet "%BENCH%" load --configuration %CONFIGURATION% --label "%LABEL%-keepalive" --keepalive %REST%
if errorlevel 1 set STATUS=!errorlevel!
dotnet "%BENCH%" connect --configuration %CONFIGURATION% --label "%LABEL%" %REST%
if errorlevel 1 set STATUS=!errorlevel!
dotnet "%BENCH%" failover --configuration %CONFIGURATION% --label "%LABEL%-keepalive" --keepalive %REST%
if errorlevel 1 set STATUS=!errorlevel!
dotnet "%BENCH%" routing --protocol tcp --configuration %CONFIGURATION% --label "%LABEL%" %REST%
if errorlevel 1 set STATUS=!errorlevel!
dotnet "%BENCH%" load --protocol tcp --configuration %CONFIGURATION% --label "%LABEL%" %REST%
if errorlevel 1 set STATUS=!errorlevel!
dotnet "%BENCH%" connect --protocol tcp --configuration %CONFIGURATION% --label "%LABEL%" %REST%
if errorlevel 1 set STATUS=!errorlevel!
dotnet "%BENCH%" failover --protocol tcp --configuration %CONFIGURATION% --label "%LABEL%" %REST%
if errorlevel 1 set STATUS=!errorlevel!
dotnet "%BENCH%" drain --configuration %CONFIGURATION% --label "%LABEL%" %REST%
if errorlevel 1 set STATUS=!errorlevel!

echo run-baseline finished with status %STATUS%; reports in benchmarks\results\
exit /b %STATUS%
