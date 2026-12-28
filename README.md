# Séparateur de pistes

Application Windows pour séparer les instruments d'une chanson, puis les écouter et les mixer. Elle sert d'interface à deux modèles :

| Modèle | Pour | Pistes |
|---|---|---|
| [DeFormer](https://github.com/facebookresearch/DeFormer) (Meta) | Chansons, musique pop | 12 |
| [MVSep Mega 53](https://github.com/ZFTurbo/Music-Source-Separation-Training/releases/tag/v1.0.21) (ZFTurbo) | Orchestre, harmonie, instrument précis | 53 |

## Télécharger

Télécharger `SeparateurDePistes.exe` dans la [dernière version](../../releases/latest). Rien à installer : le placer où on veut et double-cliquer.

Au premier lancement, Windows peut afficher « Windows a protégé votre ordinateur », parce que l'application n'est pas signée : **Informations complémentaires**, puis **Exécuter quand même**. Ne pas la lancer en administrateur, sinon le glisser-déposer ne fonctionne pas.

## Ce qu'il faut

- Windows 10 ou 11 (64 bits).
- Une carte NVIDIA (GTX 16xx, RTX ou plus récente) avec un pilote 580 ou plus.
- Au moins un des deux modèles, installé dans Windows ou dans WSL. Un seul suffit.

L'application cherche les dossiers `DeFormer` et `MSST-Mega53` à côté d'elle, à la racine des disques, dans le dossier personnel, puis dans le dossier personnel de WSL. Sinon, les indiquer dans **Réglages** (`~/DeFormer` est accepté pour WSL).

### DeFormer dans WSL (Ubuntu)

Avec [Pixi](https://pixi.sh) installé dans Ubuntu :

```bash
cd ~
git clone https://github.com/facebookresearch/DeFormer
cd DeFormer
pixi install
pixi exec --spec huggingface_hub hf download facebook/DeFormer deformer_m.pt --local-dir .
```

### DeFormer dans Windows

DeFormer ne prévoit que Linux et macOS. Après le `git clone`, modifier son `pixi.toml` :

1. Ajouter `"win-64"` à la ligne `platforms`.
2. Ajouter ce bloc avant `[tasks]` :

```toml
[target.win-64.pypi-dependencies]
torch = { version = "==2.15.0", index = "https://download.pytorch.org/whl/cu132" }
torchaudio = { version = "==2.11.1", index = "https://download.pytorch.org/whl/cu132" }
```

Lancer ensuite `pixi install`, puis télécharger [`deformer_m.pt`](https://huggingface.co/facebook/DeFormer/tree/main) dans le sous-dossier `checkpoints`.

### Mega 53 dans Windows

```powershell
git clone https://github.com/ZFTurbo/Music-Source-Separation-Training D:\MSST-Mega53
```

1. Copier les deux fichiers de [`installation/MSST-Mega53`](installation/MSST-Mega53) dans `D:\MSST-Mega53`, puis y lancer `pixi install`.
2. Créer le sous-dossier `modeles` et y mettre les deux fichiers de la [version 1.0.21](https://github.com/ZFTurbo/Music-Source-Separation-Training/releases/tag/v1.0.21) (`.ckpt` et `.yaml`).

## Utilisation

1. **Séparer** : glisser les chansons, cocher le modèle et les pistes, puis **Séparer**.
2. **Résultats** : écouter une piste, ou la glisser vers Audition ou un dossier.
3. **Multipiste** : tout écouter ensemble et mixer.

| Dans le multipiste | Effet |
|---|---|
| **M** / **S** | Muet / solo (Ctrl+clic sur S : solo exclusif) |
| Premier curseur | Volume (double-clic : 0 dB) |
| Deuxième curseur | Gauche ou droite (double-clic : centre) |
| **×** | Retire la piste du mixage, sans supprimer le fichier |
| Espace, Début, ← → | Lecture ou pause, retour au début, 5 secondes |

### Carte graphique ou processeur

La bande au bas de la page **Séparer** indique qui fait le calcul, avec des jauges en direct :

| Voyant | Signification |
|---|---|
| Vert, **GPU OK** | La carte graphique travaille |
| Ambre, **GPU À surveiller** | Mémoire vidéo presque pleine, ou carte très peu utilisée |
| Rouge, **CPU Pas OK** | Le processeur fait le calcul, très lentement : **Corriger...** explique pourquoi et quoi faire |

**Vérifier** fait travailler la carte quelques secondes, sans séparer de chanson.

### Mises à jour des modèles

Les modèles se mettent à jour automatiquement (option dans **Réglages**). Un nouveau modèle est vérifié et essayé avant d'être installé, et l'ancien est conservé.

## Compiler

Aucun outil à installer : lancer `compiler.cmd`, qui utilise le compilateur C# inclus dans Windows. Sous Linux, avec Mono : `./compiler.sh`.

| Fichier | Rôle |
|---|---|
| `src/Separateur.cs` | Fenêtre principale, réglages, lancement des modèles |
| `src/Voyant.cs` | Voyant et jauges : carte graphique ou processeur |
| `src/Grille.cs` | Cases à cocher des pistes |
| `src/Multipiste.cs`, `src/VuePistes.cs` | Page Multipiste et son affichage |
| `src/Audio.cs` | Lecture FLAC et WAV, mixage, sortie audio, export |
| `src/MiseAJour.cs` | Mise à jour des modèles |
| `src/Wsl.cs` | Installations dans WSL |
| `src/moteur.py` | Lancé dans l'environnement du modèle, fait la séparation |
| `src/separate_lowmem.py` | DeFormer par tranches : environ 6,4 Go de mémoire vidéo au lieu de 24 |

## Licences

Ce dépôt ne contient ni le code ni les poids des modèles. DeFormer est sous CC-BY-NC 4.0 : usage non commercial seulement.
