@echo off
setlocal
set "PROJECT_ROOT=%~dp0"
if not exist "%PROJECT_ROOT%.dotnet\dotnet.exe" (
  echo Local .NET SDK not found. Install .NET 8 SDK and run: dotnet run --project WManage\WManage.csproj
  pause
  exit /b 1
)
if not exist "%PROJECT_ROOT%WManage\bin\Debug\net8.0-windows\WManage.dll" (
  echo Build output not found. Build the project first.
  pause
  exit /b 1
)
"%PROJECT_ROOT%.dotnet\dotnet.exe" "%PROJECT_ROOT%WManage\bin\Debug\net8.0-windows\WManage.dll"
if errorlevel 1 pause
