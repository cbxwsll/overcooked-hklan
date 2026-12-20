@echo off
title HKLAN Overcooked - Host
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0Start-OvercookedHKLAN.ps1" -Role 1
pause
