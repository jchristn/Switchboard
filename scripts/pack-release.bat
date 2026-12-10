@echo off
rem Build and check the SwitchboardApplicationProxy NuGet package from a clean Release build.
rem Never pack with --no-build and never upload from src\Switchboard.Core\bin\Release. See scripts/pack-release.sh.
rem Usage: scripts\pack-release.bat [--ci]
setlocal enabledelayedexpansion
set "CI_MODE=0"
if "%~1"=="--ci" set "CI_MODE=1"
cd /d "%~dp0.."
set "CSPROJ=src\Switchboard.Core\Switchboard.Core.csproj"

if "%CI_MODE%"=="0" (
    for /f "delims=" %%l in ('git status --porcelain --untracked-files=no ^| findstr /v /r /c:"^ *M src/[^/]*/[^/]*\.xml$"') do (
        echo error: the working tree has uncommitted changes; commit them first: %%l
        exit /b 1
    )
)

for /f "delims=" %%v in ('powershell -NoProfile -Command "([xml](Get-Content '%CSPROJ%')).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1"') do set "VERSION=%%v"
for /f "delims=" %%v in ('powershell -NoProfile -Command "(Select-String -Path 'src\Switchboard.Core\Constants.cs' -Pattern 'SoftwareVersion = \"(.*)\"').Matches[0].Groups[1].Value"') do set "SOFTWARE_VERSION=%%v"
if not "%VERSION%"=="%SOFTWARE_VERSION%" (
    echo error: Version %VERSION% and Constants.SoftwareVersion %SOFTWARE_VERSION% differ
    exit /b 1
)
for /f "delims=" %%c in ('git rev-parse HEAD') do set "COMMIT=%%c"
echo Packing SwitchboardApplicationProxy %VERSION% from %COMMIT%

if exist src\Switchboard.Core\bin\Release rmdir /s /q src\Switchboard.Core\bin\Release
if exist src\Switchboard.Core\obj\Release rmdir /s /q src\Switchboard.Core\obj\Release
set "OUT=artifacts\nuget\%VERSION%"
if exist "%OUT%" rmdir /s /q "%OUT%"
mkdir "%OUT%"
dotnet pack "%CSPROJ%" -c Release -p:ContinuousIntegrationBuild=true -p:GeneratePackageOnBuild=false -o "%OUT%" || exit /b 1

set "NUPKG=%OUT%\SwitchboardApplicationProxy.%VERSION%.nupkg"
set "SNUPKG=%OUT%\SwitchboardApplicationProxy.%VERSION%.snupkg"
python -I scripts\check-package.py "%NUPKG%" --snupkg "%SNUPKG%" --expect-version %VERSION% --expect-commit %COMMIT% || exit /b 1

echo.
certutil -hashfile "%NUPKG%" SHA256
certutil -hashfile "%SNUPKG%" SHA256
echo.
echo To publish (after approval), push the package; nuget.org takes the .snupkg next to it:
echo   dotnet nuget push "%NUPKG%" --source https://api.nuget.org/v3/index.json --api-key ^<key^>
endlocal
