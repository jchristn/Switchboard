@echo off
rem Switchboard benchmark CI gate (../docs/BENCHMARKING.md, "CI gate").
rem
rem Builds Switchboard.Server, the benchmark host, and the harness, then runs the deterministic subset: correct routes across every HTTP
rem listener and payload integrity (buffered and streamed bodies, both directions), then the same for every TCP
rem listener (greeting route, PROXY v2 header, echo, upload, and download), each compared against its committed
rem baseline in benchmarks\baselines\. Then the no-hook arm: the same probes through Switchboard.BenchmarkHost (the
rem daemon embedded with AutoStart false and no hook assigned, --hooks none) against the same baselines
rem (--no-hook-arm false skips it). Any failed probe fails the gate.
rem
rem Usage:
rem   benchmarks\ci-gate.bat                              compare against the committed baseline
rem   benchmarks\ci-gate.bat --update                     write a new committed baseline (commit it with a reason)
rem   benchmarks\ci-gate.bat --latency-tolerance 0.2      also gate p95 latency and req/s (20%) against a baseline
rem                                                       from this machine in benchmarks\.run\baselines\ (never committed)
rem
rem Environment: BENCH_CONFIGURATION (default Release).
rem Exit codes: 0 passed, 1 failed or regressed, 2 usage, 3 incomplete run.

setlocal
set "ROOT=%~dp0.."
if "%BENCH_CONFIGURATION%"=="" (set "CONFIGURATION=Release") else (set "CONFIGURATION=%BENCH_CONFIGURATION%")

dotnet build "%ROOT%\src\Switchboard.Server\Switchboard.Server.csproj" -c %CONFIGURATION% --nologo -v q
if errorlevel 1 exit /b 1
dotnet build "%ROOT%\src\Test.BenchmarkHost\Test.BenchmarkHost.csproj" -c %CONFIGURATION% --nologo -v q
if errorlevel 1 exit /b 1
dotnet build "%ROOT%\src\Test.Benchmark\Test.Benchmark.csproj" -c %CONFIGURATION% --nologo -v q
if errorlevel 1 exit /b 1

dotnet "%ROOT%\src\Test.Benchmark\bin\%CONFIGURATION%\net10.0\Switchboard.Benchmark.dll" gate --configuration %CONFIGURATION% %*
exit /b %errorlevel%
