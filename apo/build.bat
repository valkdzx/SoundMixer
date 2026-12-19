@echo off
setlocal
set VSWHERE="%ProgramFiles(x86)%\Microsoft Visual Studio\Installer\vswhere.exe"
for /f "usebackq delims=" %%i in (`%VSWHERE% -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath`) do set VSDIR=%%i
if not defined VSDIR (echo Build Tools not found & exit /b 1)
call "%VSDIR%\VC\Auxiliary\Build\vcvars64.bat" >nul || exit /b 1
cd /d "%~dp0"
if not exist out mkdir out
rc /nologo /fo out\apo.res SoundMixerAPO.rc || exit /b 1
cl /nologo /O2 /EHsc /MT /W3 /utf-8 /LD %MSB_CFLAGS% SoundMixerAPO.cpp out\apo.res /Fo:out\ /Fe:out\SoundMixerAPO.dll ^
   /link /DEF:SoundMixerAPO.def ole32.lib advapi32.lib uuid.lib || exit /b 1
echo OK: %~dp0out\SoundMixerAPO.dll

cd /d "%~dp0installer"
rc /nologo /fo ..\out\installer.res installer.rc || exit /b 1
cl /nologo /O2 /EHsc /MT /W3 /utf-8 installer.cpp ..\out\installer.res /Fo:..\out\ /Fe:..\out\SoundMixerAPO-Setup.exe ^
   /link /SUBSYSTEM:WINDOWS /MANIFEST:EMBED /MANIFESTUAC:"level='requireAdministrator' uiAccess='false'" ^
   shell32.lib user32.lib || exit /b 1
echo OK: %~dp0out\SoundMixerAPO-Setup.exe
