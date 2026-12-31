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


_verrou = threading.Lock()


def dire(evenement, **infos):
    with _verrou:       # the gauges speak from their own thread
        sys.stdout.write("@@" + json.dumps({"e": evenement, **infos}) + "\n")
        sys.stdout.flush()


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
        while os.read(0, 1):        # not sys.stdin: its lock would break the normal exit
            pass
        os._exit(1)
    threading.Thread(target=attendre, daemon=True).start()


class Nvml:
    """NVIDIA's own monitoring library (the one behind nvidia-smi). Raises OSError when no card is visible."""

    def __init__(self, uuid=None):
        import ctypes as c
        self.c = c
        noms = ["nvml.dll", r"C:\Program Files\NVIDIA Corporation\NVSMI\nvml.dll"] if os.name == "nt" \
            else ["libnvidia-ml.so.1", "/usr/lib/wsl/lib/libnvidia-ml.so.1"]
        for nom in noms:
            try:
                self.lib = c.CDLL(nom)
                break
            except OSError:
                pass
        else:
            raise OSError("NVML absent")
        self.carte = c.c_void_p()
        self.appel("nvmlInit_v2")
        try:
            self.appel("nvmlDeviceGetHandleByUUID", c.c_char_p(f"GPU-{uuid}".encode()), c.byref(self.carte))
        except OSError:
            self.appel("nvmlDeviceGetHandleByIndex_v2", c.c_uint(0), c.byref(self.carte))

    def appel(self, nom, *args):
        code = getattr(self.lib, nom)(*args)
        if code:
            raise OSError(f"{nom} : erreur {code}")

    def nom(self):
        b = self.c.create_string_buffer(96)
        self.appel("nvmlDeviceGetName", self.carte, b, self.c.c_uint(96))
        return b.value.decode(errors="replace")

    def cuda(self):
        """Highest CUDA version the driver supports, such as (12, 7)."""
        v = self.c.c_int()
        self.appel("nvmlSystemGetCudaDriverVersion", self.c.byref(v))
        return v.value // 1000, v.value % 1000 // 10

    def usage(self):
        t = (self.c.c_uint * 2)()
        self.appel("nvmlDeviceGetUtilizationRates", self.carte, t)
        return int(t[0])

    def memoire(self):
        m = (self.c.c_ulonglong * 3)()      # total, free, used
        self.appel("nvmlDeviceGetMemoryInfo", self.carte, m)
        return m[2] / 2**30, m[0] / 2**30


def choisir_appareil(wsl):
    """Really compute something on the card. Otherwise say why the processor will do the work, and what to do about it."""
    import warnings
    import torch
    essai = ""
    with warnings.catch_warnings(record=True) as alertes:
        warnings.simplefilter("always")
        try:
            if torch.cuda.is_available():
                x = torch.ones(64, 64, device="cuda")
                float((x @ x).sum())
                dire("appareil", cuda=True, nom=torch.cuda.get_device_name())
                return "cuda"
        except Exception as e:
            essai = str(e).strip().split("\n")[0]
    for a in alertes:
        print(a.message)
    pilote = "Installe le pilote NVIDIA le plus récent dans Windows" + (" (rien à installer dans Ubuntu)" if wsl else "") + ", puis redémarre l'ordinateur."
    if torch.version.cuda is None:
        raison = "PyTorch est installé dans sa version sans carte graphique."
        conseil = "Dans le dossier du modèle, supprime le sous-dossier .pixi, puis relance « pixi install »." \
            + ("" if wsl else "\n\nDans Windows, le fichier pixi.toml doit demander une version CUDA de PyTorch (adresse finissant par cu132, par exemple). Le mode d'emploi donne le bloc à ajouter.")
    else:
        try:
            nvml = Nvml()
            nom, version = nvml.nom(), nvml.cuda()
        except OSError:
            raison = "Ubuntu (WSL) ne voit aucune carte NVIDIA." if wsl else "Windows ne voit aucune carte NVIDIA."
            conseil = pilote + ("\n\nEnsuite, dans PowerShell :\n    wsl --update\n    wsl --shutdown\n\nVérifie aussi que « wsl -l -v » indique la version 2, et que la commande « nvidia-smi » lancée dans Ubuntu affiche ta carte." if wsl else "")
        else:
            voulue = tuple(int(x) for x in torch.version.cuda.split(".")[:2])
            if version[0] < voulue[0]:
                raison = f"Pilote NVIDIA trop ancien : il s'arrête à CUDA {version[0]}.{version[1]}, il faut {voulue[0]}.{voulue[1]}."
                conseil = f"Carte détectée : {nom}.\n\n" + pilote
            else:
                raison = f"{nom} est visible, mais PyTorch n'arrive pas à l'utiliser."
                conseil = (f"Message de PyTorch : {essai}\n\n" if essai else "") + pilote \
                    + "\n\nSi ça ne change rien, la carte est peut-être trop ancienne pour cette version de PyTorch."
    dire("appareil", cuda=False, nom="processeur", raison=raison, conseil=conseil)
    return "cpu"


def surveiller(device):
    """Every second, tell who is really working: graphics card, video memory, processor."""
    import torch
    nvml = None
    try:
        nvml = Nvml(getattr(torch.cuda.get_device_properties(0), "uuid", None) if device == "cuda" else None)
    except Exception as e:
        print(f"Mesures de la carte graphique non disponibles ({e}).")

    def lire_mesure(f):
        try:
            return f()
        except OSError:
            return None

    def boucle():
        t0, c0 = time.monotonic(), time.process_time()
        while True:
            time.sleep(1)
            t1, c1 = time.monotonic(), time.process_time()
            memoire = lire_mesure(nvml.memoire) if nvml else None
            if memoire is None and device == "cuda":
                libre, total = torch.cuda.mem_get_info()
                memoire = (total - libre) / 2**30, total / 2**30
            dire("mesure", gpu=lire_mesure(nvml.usage) if nvml else None, vram=memoire and round(memoire[0], 2), vram_total=memoire and round(memoire[1], 2),
                 cpu=round(min(100, 100 * (c1 - c0) / (t1 - t0) / (os.cpu_count() or 1))))
            t0, c0 = t1, c1
    threading.Thread(target=boucle, daemon=True).start()


def controler(device, secondes):
    """Short load without any model, long enough for the gauges to move."""
    import torch
    fin = time.monotonic() + secondes
    x = torch.rand(2048, 2048, device=device)
    while time.monotonic() < fin:
        x = x @ x
        x = x / x.abs().max()
        float(x[0, 0])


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


TAUX_MP3 = 32000, 44100, 48000      # the only rates MP3 has at this quality


def ouvrir_mp3(chemin, sr):
    import soundfile as sf
    try:
        return sf.SoundFile(chemin, "w", sr, 2, format="MP3", subtype="MPEG_LAYER_III", compression_level=0.0, bitrate_mode="CONSTANT")
    except TypeError:
        raise Arret("Cette installation est trop ancienne pour écrire des MP3. Choisis un autre format, ou réinstalle le modèle depuis les Réglages.")


def convertir(source, cible):
    """The exported mix, from WAV to MP3, without holding it whole in memory."""
    import soundfile as sf
    with sf.SoundFile(source) as f:
        if f.samplerate not in TAUX_MP3:
            encoder(cible, f.read(dtype="float32", always_2d=True).T, f.samplerate, "mp3")
            return
        with ouvrir_mp3(cible, f.samplerate) as g:
            for bloc in f.blocks(1 << 16, dtype="float32", always_2d=True):
                g.write(bloc)


def encoder(chemin, audio, sr, format_):
    """One stem [2, N] -> file. FLAC in 24 bits, WAV in 32-bit float, MP3 at 320 kb/s."""
    import soundfile as sf
    if format_ != "mp3":
        sf.write(chemin, audio.T, sr, subtype="PCM_24" if format_ == "flac" else "FLOAT")
        return
    if sr not in TAUX_MP3:
        import torch
        import torchaudio
        cible = 44100 if sr % 11025 == 0 else 48000
        audio, sr = torchaudio.functional.resample(torch.from_numpy(audio), sr, cible).numpy(), cible
    with ouvrir_mp3(chemin, sr) as f:
        for i in range(0, audio.shape[1], 1 << 16):
            f.write(audio[:, i:i + (1 << 16)].T)


def ecrire(dossier, affiche, pistes, sr, format_, reference):
    """Write every stem; in FLAC and MP3, one common gain for the song so the balance between stems is kept.
    `affiche` is the same folder as the application knows it."""
    import numpy as np
    from concurrent.futures import ThreadPoolExecutor
    os.makedirs(dossier, exist_ok=True)
    crete = max(float(np.abs(a).max()) for a in pistes.values())
    # MP3 overshoots a little when decoded: leave it some room
    plafond = {"flac": 1.0, "mp3": 0.97}.get(format_, math.inf)
    gain = min(1.0, plafond / max(crete, 1e-12))
    if gain < 1.0:
        dire("info", texte=f"Niveau de toutes les pistes baissé de {-20 * math.log10(gain):.1f} dB pour éviter la saturation.")
    ref = float(np.sqrt(np.mean(np.square(reference, dtype=np.float64)))) + 1e-12

    def une(nom):
        audio = pistes[nom]
        encoder(os.path.join(dossier, f"{nom}.{format_}"), audio * gain, sr, format_)
        return float(np.sqrt(np.mean(np.square(audio, dtype=np.float64))))

    # encoding MP3 is slow: several stems at once, but not so many that their copies fill the memory
    with ThreadPoolExecutor(min(6, os.cpu_count() or 1) if format_ == "mp3" else 1) as equipe:
        for nom, rms in zip(pistes, equipe.map(une, pistes)):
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


def extrait(mix, sr, secondes):
    """The loudest passage of the song: that is where the most instruments play. Returns (audio, start in seconds)."""
    import numpy as np
    n = int(secondes * sr)
    if mix.shape[-1] <= n + sr:
        return mix, 0.0
    pas = sr // 2
    energie = np.add.reduceat(np.square(mix, dtype=np.float64).sum(0), np.arange(0, mix.shape[-1], pas))
    cumul = np.concatenate([[0.0], np.cumsum(energie)])
    k = n // pas
    debut = min(int(np.argmax(cumul[k:] - cumul[:-k])) * pas, mix.shape[-1] - n)
    x = mix[:, debut:debut + n].copy()
    fondu = np.linspace(0, 1, sr // 50, dtype=x.dtype)      # no click where the song was cut
    x[:, :len(fondu)] *= fondu
    x[:, -len(fondu):] *= fondu[::-1]
    return x, debut / sr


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
    if tache["type"] == "mp3":
        ici = os.path.dirname(os.path.abspath(sys.argv[1]))
        convertir(os.path.join(ici, tache["source"]), os.path.join(ici, tache["cible"]))
        dire("fin")
        return
    dire("etat", texte="Chargement du modèle...")
    device = choisir_appareil(wsl)
    if tache["type"] == "controle":
        if tache["secondes"]:
            surveiller(device)
            controler(device, tache["secondes"])
        dire("fin")
        return
    if not tache.get("essai"):
        surveiller(device)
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
            if tache.get("apercu"):
                mix, depart = extrait(mix, sr, tache["apercu"])
                fin = depart + mix.shape[-1] / sr
                dire("info", texte=f"Aperçu : de {int(depart) // 60}:{int(depart) % 60:02d} à {int(fin) // 60}:{int(fin) % 60:02d}, le passage le plus fourni.")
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
        import torch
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
