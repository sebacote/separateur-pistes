#!/bin/sh
# Compile SeparateurDePistes.exe avec Mono (paquet mono-complete).
set -e
cd "$(dirname "$0")/src"
mcs -codepage:utf8 -langversion:5 -target:winexe -sdk:4.5 -optimize -win32icon:icone.ico \
  -r:System.Windows.Forms,System.Drawing,System.Web.Extensions,System.Core \
  -resource:moteur.py,moteur.py -resource:separate_lowmem.py,separate_lowmem.py \
  -out:../SeparateurDePistes.exe *.cs
