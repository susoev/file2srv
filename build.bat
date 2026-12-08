@echo off
rem Сборка File2Srv.exe компилятором, встроенным в Windows (.NET Framework 4.8). Перед сборкой закрой File2Srv.
chcp 65001 >nul
cd /d "%~dp0"
"%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /target:winexe /platform:anycpu /optimize+ /codepage:65001 /win32icon:app.ico /out:File2Srv.exe /r:System.Web.Extensions.dll /r:System.Windows.Forms.dll /r:System.Drawing.dll src\*.cs
if errorlevel 1 (
  echo Ошибка сборки
  if not defined CI pause
  exit /b 1
)
echo Готово: File2Srv.exe
