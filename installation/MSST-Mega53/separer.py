"""Separation d'instruments avec MVSep Mega 53 Stems (code MSST de ZFTurbo, non modifie).

    pixi run separer "D:/chemin/concert.mp3"                       groupe "harmonie"
    pixi run separer concert.flac --groupe familles                bois, cuivres, cordes, percussions
    pixi run separer concert.flac --pistes tuba trombone           seulement ces instruments
    pixi run separer --liste                                       les 53 noms possibles

Le modele a une "tete" par instrument : seules celles qui sont demandees sont chargees.
"""
import argparse
import sys
import time
from pathlib import Path

import librosa
import numpy as np
import soundfile as sf
import torch

ICI = Path(__file__).resolve().parent
sys.path.insert(0, str(ICI))
from utils.model_utils import demix  # noqa: E402
from utils.settings import get_model_from_config  # noqa: E402

CONFIG = ICI / "modeles" / "mvsep_mega_model_bs_roformer_53_stems.yaml"
POIDS = ICI / "modeles" / "mvsep_mega_model_bs_roformer_53_stems_v1.ckpt"

GROUPES = {
    "familles": ["woodwind", "brass", "strings", "percussion"],
    "harmonie": ["flute", "oboe", "clarinet", "bassoon", "saxophone", "trumpet", "french-horn",
                 "trombone", "tuba", "double-bass", "timpani", "percussion", "drums", "glockenspiel"],
    "orchestre": ["violin", "viola", "cello", "double-bass", "harp", "flute", "oboe", "clarinet",
                  "bassoon", "trumpet", "french-horn", "trombone", "tuba", "timpani", "percussion"],
}


def options():
    p = argparse.ArgumentParser(description="Separe les instruments avec MVSep Mega 53 Stems.")
    p.add_argument("fichiers", nargs="*", type=Path, help="fichiers audio (mp3, flac, wav...)")
    p.add_argument("--groupe", choices=[*GROUPES, "tout"], default="harmonie")
    p.add_argument("--pistes", nargs="+", help="noms precis, remplace --groupe")
    p.add_argument("-o", "--sortie", type=Path, default=Path("sortie"))
    p.add_argument("--format", choices=["flac", "wav"], default="flac")
    p.add_argument("--liste", action="store_true", help="afficher les instruments possibles et quitter")
    return p.parse_args()


def charger(pistes, device):
    """Build the model, load the weights strictly, then keep only the requested stem heads."""
    model, config = get_model_from_config("bs_roformer", str(CONFIG))
    model.load_state_dict(torch.load(POIDS, map_location="cpu", weights_only=True, mmap=True))
    noms = list(config.training.instruments)
    model.mask_estimators = torch.nn.ModuleList([model.mask_estimators[noms.index(p)] for p in pistes])
    config.training.instruments = list(pistes)
    return model.eval().to(device), config


def main():
    args = options()
    import yaml
    with open(CONFIG, encoding="utf-8") as f:
        noms = yaml.load(f, Loader=yaml.FullLoader)["training"]["instruments"]
    if args.liste:
        print(", ".join(noms))
        return
    pistes = args.pistes or (noms if args.groupe == "tout" else GROUPES[args.groupe])
    pistes = list(dict.fromkeys(pistes))
    inconnues = [p for p in pistes if p not in noms]
    absents = [str(f) for f in args.fichiers if not f.is_file()]
    if inconnues:
        sys.exit(f"Instruments inconnus : {', '.join(inconnues)}\nPossibles : {', '.join(noms)}")
    if absents or not args.fichiers:
        sys.exit("Fichier introuvable : " + ", ".join(absents) if absents else "Indique un fichier audio.")

    device = "cuda" if torch.cuda.is_available() else "cpu"
    print(f"Appareil : {device}. Chargement du modele ({len(pistes)} pistes)...", flush=True)
    model, config = charger(pistes, device)

    for fichier in args.fichiers:
        debut = time.time()
        mix, sr = librosa.load(fichier, sr=config.audio.sample_rate, mono=False)
        mix = np.stack([mix, mix]) if mix.ndim == 1 else mix[:2]
        resultat = demix(config, model, mix, device, model_type="bs_roformer", pbar=True)
        dossier = args.sortie / fichier.stem
        dossier.mkdir(parents=True, exist_ok=True)
        ref = np.sqrt(np.mean(mix ** 2)) + 1e-9
        print(f"\n{fichier.name} -> {dossier}  ({time.time() - debut:.0f} s)")
        for nom, audio in resultat.items():
            crete = float(np.abs(audio).max())
            if args.format == "flac":
                sf.write(dossier / f"{nom}.flac", (audio / max(1.0, crete)).T, sr, subtype="PCM_24")
            else:
                sf.write(dossier / f"{nom}.wav", audio.T, sr, subtype="FLOAT")
            niveau = 20 * np.log10(np.sqrt(np.mean(audio ** 2)) / ref + 1e-9)
            print(f"  {nom:16s} {niveau:6.1f} dB{'   (presque vide)' if niveau < -40 else ''}")

    if device == "cuda":
        print(f"Memoire video maximale reservee : {torch.cuda.max_memory_reserved() / 2**30:.1f} Go")


if __name__ == "__main__":
    main()
