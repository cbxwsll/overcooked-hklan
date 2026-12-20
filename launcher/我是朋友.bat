@echo off
title HKLAN Overcooked - Guest
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0Start-OvercookedHKLAN.ps1" -Role 2
pause
