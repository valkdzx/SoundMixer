@echo off
setlocal
set VSWHERE="%ProgramFiles(x86)%\Microsoft Visual Studio\Installer\vswhere.exe"
for /f "usebackq delims=" %%i in (`%VSWHERE% -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath`) do set VSDIR=%%i
if not defined VSDIR (echo Build Tools not found & exit /b 1)
call "%VSDIR%\VC\Auxiliary\Build\vcvars64.bat" >nul || exit /b 1
cd /d "%~dp0"
if not exist out mkdir out
rc /nologo /fo out\setup.res setup.rc || exit /b 1
cl /nologo /O1 /EHsc /MT /W3 /utf-8 setup.cpp out\setup.res /Fo:out\ /Fe:..\dist\SoundMixer-Setup.exe ^
   /link /SUBSYSTEM:WINDOWS /MANIFEST:EMBED /MANIFESTINPUT:setup.manifest /MANIFESTUAC:NO ^
   user32.lib gdi32.lib shell32.lib ole32.lib advapi32.lib comctl32.lib urlmon.lib wintrust.lib uuid.lib || exit /b 1
echo OK: %~dp0..\dist\SoundMixer-Setup.exe
