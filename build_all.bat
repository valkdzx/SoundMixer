@echo off
setlocal
cd /d "%~dp0"
call apo\build.bat || exit /b 1
cd /d "%~dp0app"
dotnet publish -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o ..\dist || exit /b 1
call "%~dp0setup\build.bat" || exit /b 1
