"""DeFormer pour cartes graphiques de 16 Go : memes options que `deformer-separate`.

    pixi run python separate_lowmem.py --ckpt checkpoints/deformer_m.pt chanson.mp3 -o separated/

Le modele traite d'un seul coup des milliers de rangees independantes, ce qui depasse 16 Go.
Ici, ces memes calculs sont faits par tranches. Les poids et le resultat ne changent pas,
seule la memoire utilisee diminue. Le code de Meta n'est pas modifie sur le disque.

Si la memoire manque encore : $env:DEFORMER_ROWS = "8"  (16 par defaut)
"""
import os
import time

import torch

from deformer import cli
from deformer.inference import Separator
from deformer.model import blocks, layers

ROWS = int(os.environ.get("DEFORMER_ROWS", "16"))


def in_slices(fn, x, size, dim=0):
    """Apply `fn` to slices of x along `dim`, writing into one preallocated output."""
    out, start = None, 0
    for part in x.split(size, dim):
        y = fn(part)
        if out is None:
            shape = list(y.shape)
            shape[dim] = x.shape[dim]
            out = y.new_empty(shape)
        out.narrow(dim, start, y.shape[dim]).copy_(y)
        start += y.shape[dim]
    return out


_attention = layers.ResidualAttention.forward
_mlp = layers.ResidualMLP.forward
_fuse = blocks.JointFusionLayer._fuse
_starts = Separator._window_starts
_progress = {"total": 0, "done": 0, "t0": 0.0}


def attention(self, x):
    # x [rows, tokens, C]: attention never mixes two rows.
    return in_slices(lambda part: _attention(self, part), x, ROWS)


def mlp(self, x):
    # Position-wise, so any split is exact. 5-D input is [B, slots, Fr, T, C]: go slot by slot.
    size, dim = (1, 1) if x.dim() == 5 else (ROWS, 0)
    return in_slices(lambda part: _mlp(self, part), x, size, dim)


def fuse(self, x, skip):
    # x, skip [B * slots, C, Fr, T]: one slot at a time.
    out = None
    for i in range(x.shape[0]):
        y = _fuse(self, x[i:i + 1], skip[i:i + 1])
        if out is None:
            out = y.new_empty((x.shape[0], *y.shape[1:]))
        out[i:i + 1].copy_(y)
    return out


def window_starts(self, n_samples):
    starts = _starts(self, n_samples)
    _progress.update(total=len(starts), done=0, t0=time.time())
    return starts


def show_progress(model, args, output):
    p = _progress
    if output.is_cuda:
        torch.cuda.synchronize()
    p["done"] = min(p["done"] + args[0].shape[0], p["total"])
    elapsed = time.time() - p["t0"]
    left = elapsed / p["done"] * (p["total"] - p["done"])
    print(f"\r  fenetre {p['done']}/{p['total']}, {elapsed:.0f} s ecoulees, reste environ {left:.0f} s   ",
          end="\n" if p["done"] == p["total"] else "", flush=True)


_load_model = cli.load_model


def load_model(*args, **kwargs):
    model = _load_model(*args, **kwargs)
    model.register_forward_hook(show_progress)
    return model


layers.ResidualAttention.forward = attention
layers.ResidualMLP.forward = mlp
blocks.JointFusionLayer._fuse = fuse
Separator._window_starts = window_starts
cli.load_model = load_model


if __name__ == "__main__":
    cli.main()
    if torch.cuda.is_available():
        print(f"memoire video maximale reservee : {torch.cuda.max_memory_reserved() / 2**30:.1f} Go")
