@echo off
rem Compile SeparateurDePistes.exe avec le compilateur C# inclus dans Windows.
setlocal
cd /d "%~dp0src"
set CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe
if not exist "%CSC%" (echo Compilateur introuvable : %CSC% & exit /b 1)
"%CSC%" /nologo /codepage:65001 /target:winexe /optimize /win32icon:icone.ico /r:System.Windows.Forms.dll,System.Drawing.dll,System.Web.Extensions.dll,System.Core.dll,System.IO.Compression.dll /resource:moteur.py,moteur.py /resource:separate_lowmem.py,separate_lowmem.py /resource:..\installation\DeFormer\pixi.lock,deformer.lock /resource:..\installation\MSST-Mega53\pixi.lock,mega.lock /resource:..\installation\MSST-Mega53\pixi.toml,mega.toml /resource:..\installation\MSST-Mega53\separer.py,mega.py /out:..\SeparateurDePistes.exe *.cs
if errorlevel 1 exit /b 1
echo Pret : SeparateurDePistes.exe
