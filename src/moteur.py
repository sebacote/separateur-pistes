"""Moteur du Separateur de pistes : lance par l'application, un processus par modele.

    python moteur.py tache.json

La tache dit quel modele, quels fichiers, quelles pistes et ou ecrire. Chaque evenement est une ligne
`@@{json}` en ASCII sur la sortie standard ; tout le reste est du journal.
"""
import json
import math
import os
import re
import subprocess
import sys
import tempfile
import threading
import time
import traceback
from pathlib import Path


def dire(evenement, **infos):
    print("@@" + json.dumps({"e": evenement, **infos}), flush=True)


class Arret(Exception):
    """Erreur previsible, avec un message pour l'utilisateur."""


def vers_linux(chemin):
    """Windows path -> path inside WSL."""
    m = re.match(r"^\\\\wsl(?:\.localhost|\$)\\[^\\]+(.*)$", chemin, re.I)
    if m:
        return m.group(1).replace("\\", "/") or "/"
    r = subprocess.run(["wslpath", "-a", "-u", chemin], capture_output=True, text=True)
    if r.returncode:
        raise Arret(f"Ubuntu (WSL) n'a pas accès à cet emplacement : {chemin}")
    return r.stdout.rstrip("\n")


def veiller():
    """In WSL, quit as soon as the application closes our input: killing wsl.exe would not stop us."""
    def attendre():
        while sys.stdin.buffer.read(1):
            pass
        os._exit(1)
    threading.Thread(target=attendre, daemon=True).start()


def lire(chemin, ffmpeg):
    """Audio file -> (float32 [2, N], sample rate). Falls back on ffmpeg for m4a, video, etc."""
    import numpy as np
    import soundfile as sf
    try:
        data, sr = sf.read(chemin, dtype="float32", always_2d=True)
    except Exception:
        if not ffmpeg or not os.path.isfile(ffmpeg):
            raise Arret("Format audio non reconnu. Convertis le fichier en WAV, FLAC ou MP3.")
        with tempfile.TemporaryDirectory() as tmp:
            wav = os.path.join(tmp, "a.wav")
            r = subprocess.run([ffmpeg, "-v", "error", "-y", "-i", chemin, "-vn", "-c:a", "pcm_f32le", wav],
                               capture_output=True, text=True, errors="replace")
            if r.returncode or not os.path.isfile(wav):
                print(r.stderr)
                raise Arret("Impossible de lire l'audio de ce fichier.")
            data, sr = sf.read(wav, dtype="float32", always_2d=True)
    if not len(data):
        raise Arret("Ce fichier ne contient pas d'audio.")
    x = np.ascontiguousarray(data.T)
    return (np.concatenate([x, x]) if x.shape[0] == 1 else x[:2]), int(sr)


def ecrire(dossier, affiche, pistes, sr, format_, reference):
    """Write every stem; in FLAC, one common gain for the song so the balance between stems is kept.
    `affiche` is the same folder as the application knows it."""
    import numpy as np
    import soundfile as sf
    os.makedirs(dossier, exist_ok=True)
    crete = max(float(np.abs(a).max()) for a in pistes.values())
    gain = 1.0 / crete if format_ == "flac" and crete > 1.0 else 1.0
    if gain < 1.0:
        dire("info", texte=f"Niveau de toutes les pistes baissé de {-20 * math.log10(gain):.1f} dB pour éviter la saturation.")
    ref = float(np.sqrt(np.mean(np.square(reference, dtype=np.float64)))) + 1e-12
    for nom, audio in pistes.items():
        chemin = os.path.join(dossier, f"{nom}.{format_}")
        sf.write(chemin, (audio * gain).T, sr, subtype="PCM_24" if format_ == "flac" else "FLOAT")
        rms = float(np.sqrt(np.mean(np.square(audio, dtype=np.float64))))
        dire("piste", nom=nom, chemin=affiche + f"{nom}.{format_}", niveau=round(20 * math.log10(rms / ref + 1e-6), 1))


class DeFormer:
    def __init__(self, tache, device):
        sys.path.insert(0, tache["dossier"])
        import separate_lowmem as low
        self.low, self.pistes = low, tache["pistes"] or None
        low.show_progress = self.avance
        from deformer import cli
        self.separateur = low.Separator(cli.load_model(tache["modele"], device))
        self.noms = list(self.separateur.cfg.sources)

    def avance(self, model, args, output):
        if output.is_cuda:
            import torch
            torch.cuda.synchronize()
        p = self.low._progress
        p["done"] = min(p["done"] + args[0].shape[0], p["total"])
        dire("avance", fait=p["done"], total=p["total"])

    def separer(self, mix, sr):
        import torch
        out = self.separateur.separate(torch.from_numpy(mix), sr, self.pistes)
        return {k: v.numpy() for k, v in out.items()}, sr


class Mega:
    def __init__(self, tache, device):
        sys.path.insert(0, tache["dossier"])
        import torch
        from utils.model_utils import demix
        from utils.settings import get_model_from_config
        self.demix, self.device, self.torch = demix, device, torch
        self.model, self.config = get_model_from_config("bs_roformer", tache["config"])
        self.model.load_state_dict(torch.load(tache["modele"], map_location="cpu", weights_only=True, mmap=True))
        noms = list(self.config.training.instruments)
        self.noms = noms
        voulues = noms[:2] if tache.get("essai") else tache["pistes"]
        absentes = [p for p in voulues if p not in noms]
        if absentes:
            dire("info", texte="Pistes absentes de cette version du modèle : " + ", ".join(absentes))
        self.tetes = {p: self.model.mask_estimators[noms.index(p)] for p in voulues if p in noms}
        if not self.tetes:
            raise Arret("Aucune des pistes cochées n'existe dans cette version du modèle.")
        self.model.mask_estimators = torch.nn.ModuleList()
        self.model.eval().to(device)
        self.model.register_forward_hook(self.avance)
        self.fait = self.total = 0

    def avance(self, *_):
        if self.device == "cuda":
            self.torch.cuda.synchronize()
        self.fait = min(self.fait + 1, self.total)
        dire("avance", fait=self.fait, total=self.total)

    def par_groupe(self, n):
        """How many stems fit in one pass (video memory for the heads, RAM for the results)."""
        maxi = int(6e9 / (n * 2 * 4 * 2))
        if self.device == "cuda":
            total = self.torch.cuda.mem_get_info()[1] / 1e9
            maxi = min(maxi, int((0.6 * total - 1.3) / 0.24))
        return max(1, maxi)

    def separer(self, mix, sr):
        taux = int(self.config.audio.sample_rate)
        if sr != taux:
            import librosa
            mix = librosa.resample(mix, orig_sr=sr, target_sr=taux)
        noms, taille = list(self.tetes), self.par_groupe(mix.shape[-1])
        groupes = [noms[i:i + taille] for i in range(0, len(noms), taille)]
        # same window count as MSST's demix: reflect padding on both sides, then one window per step
        fenetre = int(self.config.inference.chunk_size)
        pas = fenetre // int(self.config.inference.num_overlap)
        bord, n = fenetre - pas, mix.shape[-1]
        self.fait, self.total = 0, math.ceil((n + 2 * bord if n > 2 * bord > 0 else n) / pas) * len(groupes)
        if len(groupes) > 1:
            dire("info", texte=f"Travail fait en {len(groupes)} passes pour ménager la mémoire.")
        sortie = {}
        for groupe in groupes:
            self.model.mask_estimators = self.torch.nn.ModuleList([self.tetes[p] for p in groupe]).to(self.device)
            self.config.training.instruments = list(groupe)
            sortie.update(self.demix(self.config, self.model, mix, self.device, model_type="bs_roformer"))
            self.model.mask_estimators.to("cpu")
        return sortie, taux


def noms_dossiers(fichiers):
    """One folder name per song: no trailing dot or space (Windows), " (2)" when two songs share a name."""
    from pathlib import PureWindowsPath
    noms, vus = [], set()
    for f in fichiers:
        base = (PureWindowsPath(f) if re.match(r"^([A-Za-z]:|\\\\)", f) else Path(f)).stem.rstrip(" .") or "audio"
        nom, n = base, 2
        while nom.lower() in vus:
            nom, n = f"{base} ({n})", n + 1
        vus.add(nom.lower())
        noms.append(nom)
    return noms


def essayer(modele):
    """Try new weights for real on three seconds of noise, before they replace the current ones."""
    import numpy as np
    bruit = np.random.default_rng(0).normal(0, 0.1, (2, 3 * 44100)).astype("float32")
    pistes, _ = modele.separer(bruit, 44100)
    if not all(np.isfinite(a).all() for a in pistes.values()) or max(float(np.abs(a).max()) for a in pistes.values()) == 0:
        raise Arret("Le résultat de l'essai n'est pas valable.")
    dire("valide", pistes=modele.noms)


def main():
    with open(sys.argv[1], encoding="utf-8") as f:
        tache = json.load(f)
    wsl = tache.get("wsl")
    if wsl:
        veiller()
    dire("etat", texte="Chargement du modèle...")
    import torch
    device = "cuda" if torch.cuda.is_available() else "cpu"
    dire("appareil", cuda=device == "cuda", nom=torch.cuda.get_device_name() if device == "cuda" else "processeur")
    modele = (DeFormer if tache["type"] == "deformer" else Mega)(tache, device)
    if tache.get("essai"):
        essayer(modele)
        return
    noms = noms_dossiers(tache["fichiers"])
    for i, fichier in enumerate(tache["fichiers"]):
        dire("fichier", index=i, nom=re.split(r"[\\/]" if wsl else re.escape(os.sep), fichier)[-1])
        debut = time.time()
        try:
            mix, sr = lire(vers_linux(fichier) if wsl else fichier, tache.get("ffmpeg"))
            pistes, taux = modele.separer(mix, sr)
            dire("etat", texte="Écriture des pistes...")
            suite = [noms[i], tache["sous_dossier"]]
            dossier = os.path.join(vers_linux(tache["sortie"]) if wsl else tache["sortie"], *suite)
            affiche = "\\".join([tache["sortie"].rstrip("\\"), *suite]) if wsl else dossier
            ecrire(dossier, affiche + ("\\" if wsl else os.sep), pistes, taux, tache["format"], mix)
            dossier = affiche
            dire("termine", index=i, dossier=dossier, secondes=round(time.time() - debut))
        except Arret as e:
            dire("erreur", index=i, texte=str(e))
        except OSError as e:
            traceback.print_exc()
            dire("erreur", index=i, texte=f"Lecture ou écriture impossible : {e}")
    if device == "cuda":
        dire("info", texte=f"Mémoire vidéo maximale : {torch.cuda.max_memory_reserved() / 2**30:.1f} Go")
    dire("fin")


if __name__ == "__main__":
    try:
        main()
    except Exception as e:
        traceback.print_exc()
        memoire = "out of memory" in str(e).lower() or isinstance(e, MemoryError)
        dire("fatal", texte="Mémoire insuffisante. Ferme les jeux et le navigateur, ou coche moins de pistes."
             if memoire else str(e) if isinstance(e, Arret) else f"{type(e).__name__} : {e}")
        sys.exit(1)
