@echo off
setlocal
set "PROJECT_ROOT=%~dp0"
set "DOTNET_EXE=%PROJECT_ROOT%.dotnet\dotnet.exe"
if not exist "%DOTNET_EXE%" set "DOTNET_EXE=dotnet"
"%DOTNET_EXE%" --list-runtimes | findstr /B /L /C:"Microsoft.WindowsDesktop.App 8." >nul
if errorlevel 1 (
  echo Install .NET 8 Desktop Runtime or .NET 8 SDK.
  pause
  exit /b 1
)
set "APP_DLL=%PROJECT_ROOT%WManage\bin\Release\net8.0-windows10.0.19041.0\WManage.dll"
set "SIDE_DLL=%PROJECT_ROOT%WManage\bin\current\Release\net8.0-windows10.0.19041.0\WManage.dll"
if exist "%SIDE_DLL%" (
  powershell.exe -NoProfile -NonInteractive -Command "if ([IO.File]::GetLastWriteTimeUtc($env:SIDE_DLL) -gt [IO.File]::GetLastWriteTimeUtc($env:APP_DLL)) { exit 0 } else { exit 1 }"
  if not errorlevel 1 set "APP_DLL=%SIDE_DLL%"
)
if not exist "%APP_DLL%" set "APP_DLL=%PROJECT_ROOT%WManage\bin\Debug\net8.0-windows10.0.19041.0\WManage.dll"
if not exist "%APP_DLL%" (
  echo Build output not found. Build the project first.
  pause
  exit /b 1
)
"%DOTNET_EXE%" "%APP_DLL%"
if errorlevel 1 pause
