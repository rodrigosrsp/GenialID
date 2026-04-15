@echo off
setlocal
title Genial Agent - Desinstalar

net session >nul 2>&1
if %errorLevel% NEQ 0 (
    echo [ERRO] Execute como Administrador.
    pause & exit /b 1
)

echo.
echo ========================================
echo  Genial Agent - Desinstalar
echo ========================================
echo.

set /p CONFIRM="Desinstalar Genial Agent? (S/N): "
if /i "%CONFIRM%" NEQ "S" exit /b 0


taskkill /F /IM GenialID.exe >nul 2>&1

echo Removendo arquivos do Genial Agent...
rd /S /Q "%ProgramData%\GenialAgent" 2>nul

echo Removendo arquivos de deploy local...
rd /S /Q "%~dp0release\bin" 2>nul
rd /S /Q "%~dp0release\app" 2>nul
rd /S /Q "%~dp0bin" 2>nul
rd /S /Q "%~dp0..\bin" 2>nul
rd /S /Q "%~dp0..\obj" 2>nul

echo Removendo DLLs...
rd /S /Q "%ProgramData%\GenialAgent\dll" 2>nul
echo Removendo DLLs do deploy local...
rd /S /Q "%~dp0release\bin\dll" 2>nul

echo Removendo GenialID.dll da raiz...
del /Q "%ProgramData%\GenialAgent\GenialID.dll" 2>nul
del /Q "%~dp0release\bin\GenialID.dll" 2>nul

echo Removendo atalho da área de trabalho...
del /Q "%USERPROFILE%\Desktop\Genial Agent.lnk" 2>nul

echo Removendo atalho do menu iniciar...
del /Q "%ProgramData%\Microsoft\Windows\Start Menu\Programs\Genial Agent.lnk" 2>nul

echo.
echo [OK] Desinstalado.
echo.
pause
