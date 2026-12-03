@echo off
"%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /target:winexe /platform:x64 /optimize+ /out:"%~dp0VscodeOrganizer.exe" "%~dp0VscodeOrganizer.cs"
