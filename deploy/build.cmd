@echo off
setlocal enabledelayedexpansion
title Genial Agent - Build

cd /d "%~dp0\.."

echo.
echo ========================================
echo  Genial Agent - Build
echo ========================================
echo.

REM --- Verificar .NET SDK ---
dotnet --version >nul 2>&1
if %errorLevel% NEQ 0 (
    echo [ERRO] .NET SDK nao encontrado.
    echo Instale em: https://dotnet.microsoft.com/download/dotnet/8.0
    pause & exit /b 1
)

REM --- Limpar ---
echo [1/3] Limpando...
if exist "deploy\bin" rd /S /Q "deploy\bin"
dotnet clean -c Release -v:quiet >nul 2>&1

REM --- Compilar ---
echo [2/3] Compilando...
dotnet build GenialID.csproj -c Release -p:Platform=x64 -v:quiet
if %errorLevel% NEQ 0 (
    echo [ERRO] Falha na compilacao.
    pause & exit /b 1
)

REM --- Publicar como self-contained para evitar dependência do runtime ---
dotnet publish GenialID.csproj -c Release -r win-x64 --self-contained true -p:Platform=x64 -p:PublishSingleFile=false -o "%DST%" >nul

REM --- Copiar para deploy\bin ---
echo [3/3] Copiando arquivos...
set "BASE=bin\x64\Release\net8.0-windows10.0.19041.0\win-x64"
set "DST=deploy\release\bin"

REM WinUI coloca os arquivos prontos dentro de AppX
if exist "%BASE%\AppX\GenialID.exe" (
    set "SRC=%BASE%\AppX"
) else if exist "%BASE%\GenialID.exe" (
    set "SRC=%BASE%"
) else (
    echo [ERRO] GenialID.exe nao encontrado.
    pause & exit /b 1
)

echo   Origem: %SRC%
mkdir "%DST%" 2>nul
xcopy /E /I /Y /Q "%SRC%\*" "%DST%\" >nul

REM --- Copiar App.config para o destino ---
if exist "App.config" copy /Y "App.config" "%DST%\GenialID.exe.config" >nul

REM --- Remover arquivos App1 e outros indesejados ---
del /q "%DST%\App1.*" 2>nul
del /q "%DST%\createdump.exe" 2>nul

REM --- Verificar DLLs criticas ---
set "OK=1"
for %%D in (GenialID.exe GenialID.dll Microsoft.UI.Xaml.dll WinRT.Runtime.dll) do (
    if not exist "%DST%\%%D" (
        echo [ERRO] %%D nao encontrado!
        set "OK=0"
    )
)

if "%OK%"=="0" (
    echo.
    echo [ERRO] Arquivos criticos faltando em deploy\bin\
    pause & exit /b 1
)

REM --- Remover pastas de idioma exceto pt-BR ---
for /D %%L in ("%DST%\*") do (
    set "F=%%~nxL"
    if /I not "!F!"=="pt-BR" if exist "%%L\Microsoft.ui.xaml.dll.mui" rd /S /Q "%%L"
)

REM --- Organizar DLLs em pasta dll ---
set "DLLDIR=%DST%\dll"
if not exist "%DLLDIR%" mkdir "%DLLDIR%"
for %%F in ("%DST%\*.dll") do move /Y "%%F" "%DLLDIR%" >nul

REM Garantir que GenialID.dll fique ao lado do executável
if exist "%DST%\dll\GenialID.dll" copy /Y "%DST%\dll\GenialID.dll" "%DST%\GenialID.dll" >nul

echo.
echo ========================================
echo  Build OK
echo ========================================
echo.
echo Arquivos em: deploy\release\bin\
echo.
echo Proximo passo:
echo   deploy\install.cmd  (como Administrador)
echo.
pause
