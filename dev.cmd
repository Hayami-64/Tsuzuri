@echo off
setlocal
cd /d "%~dp0"
if defined DOTNET_ROOT set "PATH=%DOTNET_ROOT%;%PATH%"
set "DOTNET_CLI_HOME=%CD%\.tools\cli"
set "NUGET_PACKAGES=%CD%\.tools\packages"
set "NUGET_HTTP_CACHE_PATH=%CD%\.tools\http"
set "DOTNET_CLI_TELEMETRY_OPTOUT=1"
set "DOTNET_NOLOGO=1"
set "DOTNET_GENERATE_ASPNET_CERTIFICATE=false"
dotnet %*
exit /b %errorlevel%
