@echo off
REM Instalador do Genial Agent (WinUI 3)
REM Executa como admin, copia arquivos e registra serviço se necessário

setlocal
REM Detectar caminho correto dos binários
if exist "release\bin\GenialID.exe" (
	set SRCDIR=release\bin
) else if exist "deploy\release\bin\GenialID.exe" (
	set SRCDIR=deploy\release\bin
) else (
	echo [ERRO] Não foi possível localizar os arquivos binários do GenialID.
	exit /b 1
)
set DESTDIR=%ProgramData%\GenialAgent

REM Criar pasta destino
if not exist "%DESTDIR%" mkdir "%DESTDIR%"

REM Listar arquivos para diagnostico
echo Listando arquivos em %SRCDIR%:
dir "%SRCDIR%"


REM Copiar arquivos do build
xcopy /Y /E "%SRCDIR%\*" "%DESTDIR%\"

REM Copiar config.toml para a pasta de destino
if exist "config.toml" copy /Y "config.toml" "%DESTDIR%\"

REM (Opcional) Registrar serviço do Windows
REM sc create GenialAgent binPath= "%DESTDIR%\GenialID.exe" start= auto
REM sc description GenialAgent "Genial Agent Desktop Service"


REM Criar atalho na área de trabalho
set SHORTCUT="%USERPROFILE%\Desktop\Genial Agent.lnk"
if exist %SHORTCUT% del %SHORTCUT%
powershell -Command "$s=(New-Object -COM WScript.Shell).CreateShortcut('%SHORTCUT%');$s.TargetPath='%DESTDIR%\GenialID.exe';$s.Save()"

REM Perguntar se deseja executar o GenialID.exe
set /p RUNNOW="Deseja executar o Genial Agent agora? (S/N): "
if /I "%RUNNOW%"=="S" (
	start "" "%DESTDIR%\GenialID.exe"
)

REM Copiar DLLs separadamente
xcopy /Y /E "%SRCDIR%\dll\*" "%DESTDIR%\dll\"

REM Garantir que GenialID.dll fique ao lado do executável
if exist "%DESTDIR%\dll\GenialID.dll" copy /Y "%DESTDIR%\dll\GenialID.dll" "%DESTDIR%\GenialID.dll" >nul
