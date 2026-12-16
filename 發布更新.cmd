@echo off
setlocal
cd /d "%~dp0"
where pythonw.exe >nul 2>nul
if not errorlevel 1 (
  start "" pythonw.exe -I -B "%~dp0tools\publish_collector.py" "%~1"
  exit /b
)
python.exe -I -B "%~dp0tools\publish_collector.py" "%~1"
if errorlevel 1 (
  echo Please check Python 3.10+ with Tk and the tools folder.
  pause
)
