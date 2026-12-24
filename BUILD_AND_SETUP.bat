@echo off
setlocal
cd /d "%~dp0"
where dotnet >nul 2>&1 || (echo .NET 10 SDK required & exit /b 1)
dotnet build src\DevDX.Desktop\DevDX.Desktop.csproj -c Release || exit /b 1
dotnet run --project tests\DevDX.Smoke\DevDX.Smoke.csproj -c Release || exit /b 1
dotnet run --project src\DevDX.Desktop\DevDX.Desktop.csproj -c Release --no-build
exit /b %errorlevel%
