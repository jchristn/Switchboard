@echo off
rem Switchboard hook overhead (../docs/BENCHMARKING.md, "Hook overhead (7.1.0)"; archive/ENHANCEMENTS_FOR_PEPPERX_PLAN.md E12).
rem
rem Usage: benchmarks\run-hook-overhead.bat <round-label> [harness options forwarded to every command]
rem
rem Runs every hook arm (--hooks) next to the arm it is compared with, each as its own server process, reference arms
rem excluded (--direct false, --proxy-v2 false):
rem   HTTP GET 1 KiB      load closed 1,64 and open 1000,10000      off, none, decision, completion
rem   HTTP POST 4 KiB     load --method POST --size 4096, closed 1,64 and open 1000      none, body-transform, decision, body-filter
rem   HTTP POST 16 MiB    load --method POST --size 16777216, closed 1,4                 decision, body-filter
rem   WebSocket 1 KiB     load --protocol websocket, closed 1,16    none, websocket
rem   TCP echo 1 KiB      load --protocol tcp, closed 1,64          off, none, tcp-handler, completion, inbound
rem   TCP connections     connect --protocol tcp --hold 0           off, none, tcp-handler, completion, inbound
rem where inbound is --hooks off --inbound-proxy-v2 true. Labels are <round>-<shape>-<arm>. With
rem BENCH_HOOK_ORDER=reverse each group runs its arms in the opposite order. About 14 minutes per round.
rem Reports go to benchmarks\results\. Environment: BENCH_CONFIGURATION (default Release), BENCH_HOOK_ORDER.

setlocal EnableDelayedExpansion
if "%~1"=="" (
  echo Usage: benchmarks\run-hook-overhead.bat ^<round-label^> [harness options] 1>&2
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
call :group http "load --modes closed,open --concurrency 1,64 --rates 1000,10000 --direct false" "off none decision completion"
call :group post4k "load --method POST --size 4096 --modes closed,open --concurrency 1,64 --rates 1000 --direct false" "none body-transform decision body-filter"
call :group post16m "load --method POST --size 16777216 --modes closed --concurrency 1,4 --direct false" "decision body-filter"
call :group ws "load --protocol websocket --concurrency 1,16 --direct false" "none websocket"
call :group tcp "load --protocol tcp --modes closed --concurrency 1,64 --direct false --proxy-v2 false" "off none tcp-handler completion inbound"
call :group tcpconnect "connect --protocol tcp --hold 0 --direct false --proxy-v2 false" "off none tcp-handler completion inbound"

echo run-hook-overhead finished with status %STATUS%; reports in benchmarks\results\ (labels %LABEL%-^<shape^>-^<arm^>)
exit /b %STATUS%

rem :group <shape> "<command and options>" "<arms>"
:group
set "SHAPE=%~1"
set "COMMAND=%~2"
set "ARMS=%~3"
if /i "%BENCH_HOOK_ORDER%"=="reverse" (
  set "REVERSED="
  for %%A in (!ARMS!) do set "REVERSED=%%A !REVERSED!"
  set "ARMS=!REVERSED!"
)
for %%A in (!ARMS!) do (
  if "%%A"=="inbound" (set "ARMARGS=--hooks off --inbound-proxy-v2 true") else (set "ARMARGS=--hooks %%A")
  dotnet "%BENCH%" !COMMAND! --configuration %CONFIGURATION% --label "%LABEL%-!SHAPE!-%%A" !ARMARGS! %REST%
  if errorlevel 1 set STATUS=!errorlevel!
)
exit /b 0
