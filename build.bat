@echo off
rem Builds Mp4Shrink.exe with the C# compiler bundled with Windows (.NET Framework 4).
setlocal
set FW=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319
set MD=%WINDIR%\System32\WinMetadata
pushd "%~dp0" || exit /b 1
"%FW%\csc.exe" /nologo /codepage:65001 /optimize+ /platform:anycpu /out:Mp4Shrink.exe ^
 /r:"%FW%\System.Runtime.dll" ^
 /r:"%FW%\System.Runtime.InteropServices.WindowsRuntime.dll" ^
 /r:"%FW%\System.Threading.Tasks.dll" ^
 /r:"%MD%\Windows.Foundation.winmd" ^
 /r:"%MD%\Windows.Media.winmd" ^
 /r:"%MD%\Windows.Storage.winmd" ^
 Mp4Shrink.cs
set RC=%ERRORLEVEL%
popd
if %RC%==0 (echo OK: Mp4Shrink.exe) else (echo BUILD FAILED)
exit /b %RC%
