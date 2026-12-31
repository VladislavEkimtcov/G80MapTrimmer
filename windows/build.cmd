@echo off
rem Builds the Windows app and its tests with what Windows itself ships: .NET Framework 4.8 and its in-box C# 5 compiler. No SDK, no packages.
rem   build.cmd             developer build (no self-updater) and the tests
rem   build.cmd --release   the self-updater on, the tests, then dist\G80MapTrimmer.exe
rem   build.cmd --no-test
setlocal
set FW=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319
if not exist "%FW%\csc.exe" (
    echo No in-box C# compiler at %FW%: is .NET Framework 4.8 installed?
    exit /b 1
)
cd /d "%~dp0"
set REPO=%~dp0..
set OUT=%REPO%\build\windows
set RELEASE=
set NOTEST=
:args
if "%~1"=="" goto argsdone
if "%~1"=="--release" set RELEASE=1
if "%~1"=="--no-test" set NOTEST=1
shift
goto args
:argsdone
set /p VER=<"%REPO%\VERSION"
echo G80 Map Trimmer for Windows %VER%
if exist "%OUT%" rmdir /s /q "%OUT%"
mkdir "%OUT%\newer"
call :version "%OUT%\Version.cs" %VER%
call :version "%OUT%\Version999.cs" 9.9.9
set DEFINE=
if "%RELEASE%"=="1" set DEFINE=/define:ENABLE_AUTO_UPDATE
set COMMON=/nologo /langversion:5 /warnaserror+ /optimize+ /platform:anycpu /resource:"%REPO%\shared\catalog.json",catalog.json /resource:"%REPO%\shared\geo.json",geo.json
set APP=/lib:"%FW%\WPF" /r:PresentationFramework.dll /r:PresentationCore.dll /r:WindowsBase.dll /r:System.Xaml.dll /r:UIAutomationTypes.dll /r:UIAutomationProvider.dll /resource:Resources\G80MapTrimmer.ico,G80MapTrimmer.ico /target:winexe /win32manifest:Resources\app.manifest /win32icon:Resources\G80MapTrimmer.ico
"%FW%\csc.exe" %COMMON% %APP% %DEFINE% /out:"%OUT%\G80MapTrimmer.exe" /recurse:Core\*.cs /recurse:App\*.cs "%OUT%\Version.cs"
if errorlevel 1 exit /b 1
echo built %OUT%\G80MapTrimmer.exe
if "%NOTEST%"=="1" goto dist
rem the same app saying 9.9.9: what the self-updater test downloads from its stand-in GitHub
"%FW%\csc.exe" %COMMON% %APP% %DEFINE% /out:"%OUT%\newer\G80MapTrimmer.exe" /recurse:Core\*.cs /recurse:App\*.cs "%OUT%\Version999.cs"
if errorlevel 1 exit /b 1
"%FW%\csc.exe" %COMMON% /target:exe /out:"%OUT%\g80trim.exe" /recurse:Core\*.cs Tool\Main.cs
if errorlevel 1 exit /b 1
"%FW%\csc.exe" %COMMON% /target:exe /out:"%OUT%\tests.exe" /recurse:Core\*.cs /recurse:Tests\*.cs
if errorlevel 1 exit /b 1
"%OUT%\tests.exe" "%REPO%" "%OUT%\G80MapTrimmer.exe" "%OUT%\newer\G80MapTrimmer.exe"
if errorlevel 1 exit /b 1
:dist
if not "%RELEASE%"=="1" goto done
if not exist "%REPO%\dist" mkdir "%REPO%\dist"
copy /y "%OUT%\G80MapTrimmer.exe" "%REPO%\dist\G80MapTrimmer.exe" >nul
:done
echo BUILD OK
exit /b 0

:version
> "%~1" echo [assembly: System.Reflection.AssemblyVersion("%2.0")]
>> "%~1" echo [assembly: System.Reflection.AssemblyFileVersion("%2.0")]
>> "%~1" echo [assembly: System.Reflection.AssemblyInformationalVersion("%2")]
>> "%~1" echo [assembly: System.Reflection.AssemblyTitle("G80 Map Trimmer")]
>> "%~1" echo [assembly: System.Reflection.AssemblyProduct("G80 Map Trimmer")]
>> "%~1" echo [assembly: System.Reflection.AssemblyDescription("Makes the G80's navigation card smaller")]
>> "%~1" echo [assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8", FrameworkDisplayName = ".NET Framework 4.8")]
exit /b 0
