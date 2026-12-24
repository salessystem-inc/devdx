@echo off
setlocal
cd /d "%~dp0"
dotnet run --project tests\DevDX.Smoke\DevDX.Smoke.csproj -c Release || exit /b 1
dotnet publish src\DevDX.Desktop\DevDX.Desktop.csproj -c Release -r win-x64 --self-contained true -o publish || exit /b 1
echo Output: publish\DevDX.exe
