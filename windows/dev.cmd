@echo off
rem Quick build of the command line only, for work on the core.
cd /d "%~dp0"
if not exist ..\build mkdir ..\build
"%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /langversion:5 /warnaserror+ /optimize+ /platform:anycpu /target:exe /resource:..\shared\catalog.json,catalog.json /resource:..\shared\geo.json,geo.json /out:..\build\g80trim.exe /recurse:Core\*.cs Tool\Main.cs
