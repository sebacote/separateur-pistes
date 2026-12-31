using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

/// <summary>Reads one stem as interleaved stereo floats, from any position.</summary>
abstract class Lecteur : IDisposable
{
    public int Taux, Canaux;
    public long Longueur;           // in frames
    protected FileStream flux;

    public abstract void Aller(long position);

    /// <summary>Fill `sortie` with up to n stereo frames; returns how many were read (0 at the end).</summary>
    public abstract int Lire(float[] sortie, int n);

    public static Lecteur Ouvrir(string chemin)
    {
        var f = new FileStream(chemin, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 65536);
        try
        {
            var m = new byte[4];
            f.Read(m, 0, 4);
            f.Position = 0;
            var s = Encoding.ASCII.GetString(m);
            Lecteur l;
            if (s == "fLaC") l = new LecteurFlac(f);
            else if (s == "RIFF") l = new LecteurWav(f);
            else if (LecteurMp3.Reconnaitre(m)) l = new LecteurMp3(f);
            else throw new InvalidDataException("format non pris en charge");
            if (l.Canaux < 1 || l.Canaux > 2 || l.Longueur <= 0) throw new InvalidDataException("fichier vide ou à plus de deux canaux");
            return l;
        }
        catch { f.Dispose(); throw; }
    }

    public void Dispose() { flux.Dispose(); }
}

class LecteurWav : Lecteur
{
    readonly long debut;
    readonly int octets;            // per sample
    readonly bool flottant;
    long position;
    byte[] tampon = new byte[0];

    public LecteurWav(FileStream f)
    {
        flux = f;
        var r = new BinaryReader(f);
        f.Position = 12;
        int format = 0, bits = 0;
        while (f.Position + 8 <= f.Length)
        {
            var id = Encoding.ASCII.GetString(r.ReadBytes(4));
            long taille = r.ReadUInt32(), ici = f.Position;
            if (id == "fmt ")
            {
                format = r.ReadUInt16();
                Canaux = r.ReadUInt16();
                Taux = r.ReadInt32();
                f.Position += 6;
                bits = r.ReadUInt16();
                if (format == 0xFFFE && taille >= 26) { f.Position += 8; format = r.ReadUInt16(); }
            }
            else if (id == "data")
            {
                debut = ici;
                octets = bits / 8;
                flottant = format == 3;
                if (Canaux == 0 || !(flottant ? bits == 32 : format == 1 && (bits == 16 || bits == 24 || bits == 32))) throw new InvalidDataException("format WAV non pris en charge");
                Longueur = Math.Min(taille, f.Length - ici) / (octets * Canaux);
                break;
            }
            f.Position = ici + taille + (taille & 1);
        }
        Aller(0);
    }

    public override void Aller(long p)
    {
        position = Math.Max(0, Math.Min(p, Longueur));
        flux.Position = debut + position * octets * Canaux;
    }

    public override int Lire(float[] s, int n)
    {
        n = (int)Math.Min(n, Longueur - position);
        int total = n * octets * Canaux, lu = 0;
        if (tampon.Length < total) tampon = new byte[total];
        while (lu < total) { int k = flux.Read(tampon, lu, total - lu); if (k <= 0) break; lu += k; }
        n = lu / (octets * Canaux);
        position += n;
        for (int i = 0, o = 0; i < n; i++)
        {
            for (int c = 0; c < Canaux; c++, o += octets)
            {
                float v;
                if (flottant) v = BitConverter.ToSingle(tampon, o);
                else if (octets == 2) v = BitConverter.ToInt16(tampon, o) / 32768f;
                else if (octets == 3) v = ((tampon[o] << 8 | tampon[o + 1] << 16 | tampon[o + 2] << 24) >> 8) / 8388608f;
                else v = BitConverter.ToInt32(tampon, o) / 2147483648f;
                s[2 * i + c] = v;
            }
            if (Canaux == 1) s[2 * i + 1] = s[2 * i];
        }
        return n;
    }
}

/// <summary>FLAC decoder (RFC 9639). A first full read records where every frame starts, which makes seeking exact.</summary>
class LecteurFlac : Lecteur
{
    readonly int bits, blocMax;
    readonly byte[] tampon = new byte[1 << 16];
    int pos, fin;                   // read window in `tampon`
    ulong cache;                    // next bits, left aligned
    int nbCache;
    long decode;                    // first frame number of the block to decode next
    readonly List<long> debutsOctets = new List<long>(), debutsTrames = new List<long>();
    readonly long[][] voies = { null, null };
    int bloc, dansBloc;

    public LecteurFlac(FileStream f)
    {
        flux = f;
        flux.Position = 4;
        bool dernier = false;
        while (!dernier)
        {
            int t = f.ReadByte();
            if (t < 0) throw new InvalidDataException("FLAC tronqué");
            dernier = (t & 0x80) != 0;
            int taille = f.ReadByte() << 16 | f.ReadByte() << 8 | f.ReadByte();
            long ici = f.Position;
            if ((t & 0x7F) == 0)
            {
                var b = new byte[34];
                f.Read(b, 0, 34);
                blocMax = b[2] << 8 | b[3];
                Taux = b[10] << 12 | b[11] << 4 | b[12] >> 4;
                Canaux = (b[12] >> 1 & 7) + 1;
                bits = ((b[12] & 1) << 4 | b[13] >> 4) + 1;
                Longueur = (long)(b[13] & 15) << 32 | (long)b[14] << 24 | (long)b[15] << 16 | (long)b[16] << 8 | b[17];
            }
            f.Position = ici + taille;
        }
        debutsOctets.Add(f.Position);
        debutsTrames.Add(0);
        if (Canaux > 2) return;
        for (int c = 0; c < Canaux; c++) voies[c] = new long[Math.Max(blocMax, 16)];
        Placer(0);
    }

    void Placer(int i)
    {
        flux.Position = debutsOctets[i];
        decode = debutsTrames[i];
        pos = fin = nbCache = bloc = dansBloc = 0;
        cache = 0;
    }

    public override void Aller(long p)
    {
        p = Math.Max(0, Math.Min(p, Longueur));
        long debutBloc = decode - bloc;
        if (bloc > 0 && p >= debutBloc && p < decode) { dansBloc = (int)(p - debutBloc); return; }
        int i = debutsTrames.BinarySearch(p);
        if (i < 0) i = ~i - 1;
        Placer(i);
        while (decode <= p && Decoder()) { }
        dansBloc = (int)Math.Max(0, Math.Min(bloc, p - (decode - bloc)));
    }

    public override int Lire(float[] s, int n)
    {
        float k = 1f / (1L << (bits - 1));
        int fait = 0;
        while (fait < n)
        {
            if (dansBloc >= bloc && !Decoder()) break;
            int m = Math.Min(n - fait, bloc - dansBloc);
            long[] g = voies[0], d = voies[Canaux - 1];
            for (int i = 0; i < m; i++)
            {
                s[2 * (fait + i)] = g[dansBloc + i] * k;
                s[2 * (fait + i) + 1] = d[dansBloc + i] * k;
            }
            fait += m;
            dansBloc += m;
        }
        return fait;
    }

    // ---- bits

    bool Remplir()
    {
        while (nbCache <= 56)
        {
            if (pos >= fin)
            {
                fin = flux.Read(tampon, 0, tampon.Length);
                pos = 0;
                if (fin <= 0) { fin = 0; return nbCache > 0; }
            }
            cache |= (ulong)tampon[pos++] << (56 - nbCache);
            nbCache += 8;
        }
        return true;
    }

    uint Bits(int n)
    {
        if (n == 0) return 0;
        if (nbCache < n) { Remplir(); if (nbCache < n) throw new InvalidDataException("FLAC tronqué"); }
        uint v = (uint)(cache >> (64 - n));
        cache <<= n;
        nbCache -= n;
        return v;
    }

    long Signe(int n)
    {
        long v = n > 32 ? (long)Bits(n - 32) << 32 | Bits(32) : Bits(n);
        return v << (64 - n) >> (64 - n);
    }

    int Unaire()
    {
        int n = 0;
        while (true)
        {
            if (nbCache == 0 && !Remplir()) throw new InvalidDataException("FLAC tronqué");
            if (cache == 0) { n += nbCache; nbCache = 0; continue; }
            int z = 0;
            ulong c = cache;
            if ((c >> 32) == 0) { z += 32; c <<= 32; }
            if ((c >> 48) == 0) { z += 16; c <<= 16; }
            if ((c >> 56) == 0) { z += 8; c <<= 8; }
            while ((c >> 63) == 0) { z++; c <<= 1; }
            cache = z == 63 ? 0 : cache << (z + 1);
            nbCache -= z + 1;
            return n + z;
        }
    }

    // ---- frames

    /// <summary>Decode the next block into `voies`; false at the end of the stream.</summary>
    bool Decoder()
    {
        bloc = dansBloc = 0;
        if (decode >= Longueur) return false;
        long octet = flux.Position - (fin - pos) - nbCache / 8;
        if (decode > debutsTrames[debutsTrames.Count - 1]) { debutsTrames.Add(decode); debutsOctets.Add(octet); }

        if (Bits(15) != 0x7FFC) throw new InvalidDataException("trame FLAC invalide");
        Bits(1);
        uint codeTaille = Bits(4), codeTaux = Bits(4), codeVoies = Bits(4), codeBits = Bits(3);
        Bits(1);
        uint u = Bits(8);
        for (uint masque = 0x80; (u & masque) != 0 && masque > 1; masque >>= 1) if (masque != 0x80) Bits(8);
        int taille = codeTaille == 1 ? 192 : codeTaille <= 5 ? 576 << (int)(codeTaille - 2) : codeTaille == 6 ? (int)Bits(8) + 1
            : codeTaille == 7 ? (int)Bits(16) + 1 : 256 << (int)(codeTaille - 8);
        if (codeTaux == 12) Bits(8); else if (codeTaux >= 13) Bits(16);
        Bits(8);
        int b = codeBits == 0 ? bits : new[] { 0, 8, 12, 0, 16, 20, 24, 32 }[codeBits];
        if ((codeVoies < 8 ? codeVoies + 1 : 2) != Canaux || b == 0) throw new InvalidDataException("trame FLAC invalide");
        for (int c = 0; c < Canaux; c++)
        {
            if (voies[c].Length < taille) voies[c] = new long[taille];
            SousTrame(voies[c], taille, b + ((codeVoies == 8 || codeVoies == 10) && c == 1 || codeVoies == 9 && c == 0 ? 1 : 0));
        }
        long[] x = voies[0], y = voies[Canaux - 1];
        if (codeVoies == 8) for (int i = 0; i < taille; i++) y[i] = x[i] - y[i];
        else if (codeVoies == 9) for (int i = 0; i < taille; i++) x[i] += y[i];
        else if (codeVoies == 10)
            for (int i = 0; i < taille; i++)
            {
                long m = x[i] << 1 | (y[i] & 1), s = y[i];
                x[i] = m + s >> 1;
                y[i] = m - s >> 1;
            }
        Bits(nbCache % 8);
        Bits(16);
        bloc = (int)Math.Min(taille, Longueur - decode);
        decode += bloc;
        return true;
    }

    static readonly int[][] Fixes = { new int[0], new[] { 1 }, new[] { 2, -1 }, new[] { 3, -3, 1 }, new[] { 4, -6, 4, -1 } };

    void SousTrame(long[] v, int n, int b)
    {
        Bits(1);
        int type = (int)Bits(6), perdus = 0;
        if (Bits(1) == 1) perdus = Unaire() + 1;
        b -= perdus;
        if (type == 0) { long k = Signe(b); for (int i = 0; i < n; i++) v[i] = k; }
        else if (type == 1) for (int i = 0; i < n; i++) v[i] = Signe(b);
        else
        {
            int ordre = type >= 32 ? type - 31 : type - 8, decalage = 0;
            if (type < 8 || type > 12 && type < 32) throw new InvalidDataException("trame FLAC invalide");
            for (int i = 0; i < ordre; i++) v[i] = Signe(b);
            int[] coef;
            if (type >= 32)
            {
                int precision = (int)Bits(4) + 1;
                decalage = (int)Signe(5);
                coef = new int[ordre];
                for (int i = 0; i < ordre; i++) coef[i] = (int)Signe(precision);
            }
            else coef = Fixes[ordre];
            Residu(v, n, ordre);
            for (int i = ordre; i < n; i++)
            {
                long s = 0;
                for (int j = 0; j < coef.Length; j++) s += coef[j] * v[i - 1 - j];
                v[i] += s >> decalage;
            }
        }
        if (perdus > 0) for (int i = 0; i < n; i++) v[i] <<= perdus;
    }

    void Residu(long[] v, int n, int ordre)
    {
        int largeur = Bits(2) == 0 ? 4 : 5, parts = 1 << (int)Bits(4), i = ordre;
        for (int p = 0; p < parts; p++)
        {
            int borne = (n / parts) * (p + 1), k = (int)Bits(largeur);
            if (k == (1 << largeur) - 1)
            {
                int brut = (int)Bits(5);
                for (; i < borne; i++) v[i] = brut == 0 ? 0 : Signe(brut);
            }
            else
                for (; i < borne; i++)
                {
                    long u = (long)Unaire() << k | Bits(k);
                    v[i] = (u >> 1) ^ -(u & 1);
                }
        }
    }
}

/// <summary>One track of the multitrack: its reader, its waveform and its mixer settings.</summary>
class PisteAudio
{
    public const int Tranches = 3000;
    public string Id, Nom, Chemin, Erreur;
    public Lecteur Lecteur;
    public float[] Cretes;          // absolute peak of each slice of the song
    public volatile bool Muet, Solo;
    public volatile bool Cachee, Retiree;       // left out of the list: nearly empty, or removed by the user
    public volatile float Decibels;
    public volatile float Pan;                  // -1 left, 0 centre, 1 right
    public volatile float Recul;                // stage depth: 0 right in front, 1 at the back
    public float ScenePan, SceneRecul, PanAvant;        // place kept while the stage is off, and pan to restore when it goes off
    public float ReculPasse, FiltreG, FiltreD;  // depth at the end of the last block, and state of the treble filter
    public float[] Gains = new float[4];        // left to left, right to left, right to right, left to right: at the end of the last block

    /// <summary>
    /// Gains for the current volume and pan. On one side, that side keeps its own channel and receives the other
    /// one too, so nothing of a stereo track is lost (same law as the browsers' StereoPanner).
    /// </summary>
    public float[] Viser(bool audible)
    {
        if (!audible) return new float[4];
        double v = Math.Pow(10, (Decibels - 7 * Recul) / 20), p = Pan;
        if (p <= 0) { double x = (p + 1) * Math.PI / 2; return new[] { (float)v, p == 0 ? 0f : (float)(v * Math.Cos(x)), (float)(v * Math.Sin(x)), 0f }; }
        else { double x = p * Math.PI / 2; return new[] { (float)(v * Math.Cos(x)), 0f, (float)v, (float)(v * Math.Sin(x)) }; }
    }
    public long Position = -1;      // where the reader stands

    static readonly HashSet<string> Voix = new HashSet<string> { "vocals", "vocal", "lead-vocal", "back-vocal" },
        SansHauteur = new HashSet<string> { "drums", "kick", "snare", "toms", "hh", "tambourine", "triangle", "congas" };

    /// <summary>How the track is treated when tempo or pitch changes. Drums have no note to transpose.</summary>
    public Famille Famille { get { return Voix.Contains(Id) ? Famille.Voix : SansHauteur.Contains(Id) ? Famille.Percussion : Famille.Melodie; } }

    /// <summary>
    /// Nearly empty: soft everywhere, and above the faint noise models leave (-34 dB under the loudest track) for less
    /// than two seconds in all. The highest peak alone would let a single click keep a silent track on screen.
    /// </summary>
    public bool PresqueVide(float maxChanson)
    {
        double secondes = Lecteur.Longueur / (double)Lecteur.Taux;
        return Cretes.Max() < 0.1f * maxChanson && Cretes.Count(c => c > 0.02f * maxChanson) * secondes / Tranches < Math.Min(2, 0.04 * secondes);
    }

    /// <summary>How many slices of `Cretes` this duration covers, at least one.</summary>
    public static int Tranche(double secondes, int taux, long longueur) { return Math.Max(1, (int)(secondes * taux * Tranches / Math.Max(1, longueur))); }

    /// <summary>Peak level around a position, for the lights of the map and of the stage.</summary>
    public float Niveau(long position, long longueur)
    {
        int k = (int)(position * Tranches / Math.Max(1, longueur));
        int d = Tranche(0.06, Lecteur.Taux, longueur);
        float c = 0f;
        for (int i = Math.Max(0, k - d); i <= Math.Min(Tranches - 1, k + d); i++) if (Cretes[i] > c) c = Cretes[i];
        return c;
    }

    /// <summary>Open and read the whole file once: waveform and, for FLAC, the seek index.</summary>
    public void Analyser()
    {
        try
        {
            Lecteur = Lecteur.Ouvrir(Chemin);
            var c = new float[Tranches];
            var t = new float[2 * 8192];
            long p = 0;
            int n;
            while ((n = Lecteur.Lire(t, 8192)) > 0)
            {
                for (int i = 0; i < n; i++)
                {
                    int k = (int)Math.Min(Tranches - 1, (p + i) * Tranches / Lecteur.Longueur);
                    float a = Math.Max(Math.Abs(t[2 * i]), Math.Abs(t[2 * i + 1]));
                    if (a > c[k]) c[k] = a;
                }
                p += n;
            }
            Cretes = c;
        }
        catch (Exception e)
        {
            Erreur = e.Message;
            if (Lecteur != null) Lecteur.Dispose();
            Lecteur = null;
        }
    }
}

/// <summary>Room behind the stage: the classic Freeverb network (eight combs then four all-pass filters per side).</summary>
class Salle
{
    static readonly int[] Peignes = { 1116, 1188, 1277, 1356, 1422, 1491, 1557, 1617 }, Passes = { 556, 441, 341, 225 };
    readonly float[][] peignes = new float[16][], passes = new float[8][];
    readonly int[] ip = new int[16], ia = new int[8];
    readonly float[] amorti = new float[16];
    readonly int taux;
    int reste;                      // frames of tail still to play

    public Salle(int taux)
    {
        this.taux = taux;
        for (int c = 0; c < 2; c++)
        {
            for (int i = 0; i < 8; i++) peignes[8 * c + i] = new float[(int)((Peignes[i] + 23 * c) * (long)taux / 44100)];
            for (int i = 0; i < 4; i++) passes[4 * c + i] = new float[(int)((Passes[i] + 23 * c) * (long)taux / 44100)];
        }
    }

    public void Vider()
    {
        if (reste == 0) return;
        foreach (var t in peignes.Concat(passes)) Array.Clear(t, 0, t.Length);
        Array.Clear(amorti, 0, 16);
        reste = 0;
    }

    /// <summary>Add the reverberation of `envoi` (mono) to `sortie` (stereo).</summary>
    public void Ajouter(float[] envoi, float[] sortie, int n, bool entree)
    {
        if (entree) reste = 4 * taux;
        if (reste <= 0) return;
        for (int c = 0; c < 2; c++)
        {
            for (int k = 8 * c; k < 8 * c + 8; k++) if (ip[k] >= peignes[k].Length) ip[k] = 0;
            for (int i = 0; i < n; i++)
            {
                float x = envoi[i] * 0.028f + 1e-20f, y = 0f;
                for (int k = 8 * c; k < 8 * c + 8; k++)
                {
                    var t = peignes[k];
                    int j = ip[k];
                    float v = t[j];
                    y += v;
                    amorti[k] = v * 0.7f + amorti[k] * 0.3f;
                    t[j] = x + amorti[k] * 0.82f;
                    ip[k] = j + 1 == t.Length ? 0 : j + 1;
                }
                for (int k = 4 * c; k < 4 * c + 4; k++)
                {
                    var t = passes[k];
                    int j = ia[k];
                    float v = t[j];
                    t[j] = y + v * 0.5f;
                    y = v - y;
                    ia[k] = j + 1 == t.Length ? 0 : j + 1;
                }
                sortie[2 * i + c] += y;
            }
        }
        reste -= n;
        if (reste <= 0) { reste = 1; Vider(); }
    }
}

/// <summary>Plays and exports the sum of the audible tracks, all read from the same position.</summary>
class Mixeur : IDisposable
{
    public readonly List<PisteAudio> Pistes;
    public readonly int Taux;
    public readonly long Longueur;
    public volatile float Volume = 1f;
    public volatile float Tempo = 1f, DemiTons = 0f;        // 1 and 0: as recorded
    public volatile bool Sature;
    public event Action Fini;
    public string Erreur;

    readonly float[] somme = new float[2 * Bloc], lecture = new float[2 * Bloc], envoi = new float[Bloc];
    readonly Salle salle;
    readonly Etireur etireur;

    /// <summary>Which part of the song each block sent to the sound card holds.</summary>
    struct Repere { public long Sortie; public double Chanson, Tempo; }
    readonly List<Repere> reperes = new List<Repere>();
    const int Bloc = 2048;
    long position;
    SortieAudio sortie;
    Thread fil;
    volatile bool arret;

    public Mixeur(List<PisteAudio> pistes)
    {
        Pistes = pistes;
        Taux = pistes[0].Lecteur.Taux;
        Longueur = pistes.Max(p => p.Lecteur.Longueur);
        salle = new Salle(Taux);
        etireur = new Etireur(Mixer);
    }

    public bool Joue { get { return fil != null; } }

    public long Position
    {
        get
        {
            var s = sortie;
            if (s == null) return position;
            long joues = s.Joues;
            lock (reperes)
            {
                while (reperes.Count > 1 && reperes[1].Sortie <= joues) reperes.RemoveAt(0);
                if (reperes.Count == 0) return position;
                return Math.Max(0, Math.Min(Longueur, (long)(reperes[0].Chanson + (joues - reperes[0].Sortie) * reperes[0].Tempo)));
            }
        }
        set
        {
            bool jouait = Joue;
            if (jouait) Pause();
            position = Math.Max(0, Math.Min(value, Longueur));
            if (jouait) Jouer();
        }
    }

    public static bool UnSolo(IEnumerable<PisteAudio> pistes) { return pistes.Any(p => p.Solo && !p.Cachee && !p.Retiree); }

    /// <summary>A solo is always heard, even on a muted track.</summary>
    public static bool Audible(PisteAudio p, bool unSolo) { return !p.Cachee && !p.Retiree && (unSolo ? p.Solo : !p.Muet); }

    double Hauteur { get { return Math.Pow(2, DemiTons / 12.0); } }

    /// <summary>Frames of output still to come at this tempo, at most one block.</summary>
    int Suite(double tempo) { return (int)Math.Min(Bloc, Math.Ceiling((Longueur - etireur.Position) / tempo)); }

    /// <summary>Mix n frames at position p, one buffer per family. Gains glide over the block, so mute and solo never click.</summary>
    void Mixer(long p, int n, float[][] familles)
    {
        foreach (var f in familles) Array.Clear(f, 0, 2 * n);
        Array.Clear(envoi, 0, n);
        bool unSolo = UnSolo(Pistes), dansSalle = false;
        float grave = 1f - (float)Math.Exp(-2 * Math.PI * 2500 / Taux);
        foreach (var x in Pistes)
        {
            var somme = familles[(int)x.Famille];
            float recul = x.ReculPasse, reculVise = x.Recul;
            x.ReculPasse = reculVise;
            float[] cible = x.Viser(Audible(x, unSolo)), g = x.Gains;
            x.Gains = cible;
            if (cible.Concat(g).All(v => v == 0f)) continue;
            if (x.Position != p) x.Lecteur.Aller(p);
            int m = x.Lecteur.Lire(lecture, n);
            x.Position = p + m;
            float a = g[0], b = g[1], c = g[2], d = g[3], pa = (cible[0] - a) / n, pb = (cible[1] - b) / n, pc = (cible[2] - c) / n, pd = (cible[3] - d) / n;
            if (recul == 0f && reculVise == 0f)
            {
                for (int i = 0; i < m; i++)
                {
                    a += pa; b += pb; c += pc; d += pd;
                    float gauche = lecture[2 * i], droite = lecture[2 * i + 1];
                    somme[2 * i] += gauche * a + droite * b;
                    somme[2 * i + 1] += droite * c + gauche * d;
                }
                continue;
            }
            // further away: softer (in the gains), less treble, more room
            dansSalle = true;
            float pr = (reculVise - recul) / n, fg = x.FiltreG, fd = x.FiltreD;
            for (int i = 0; i < m; i++)
            {
                a += pa; b += pb; c += pc; d += pd; recul += pr;
                float gauche = lecture[2 * i], droite = lecture[2 * i + 1], g1 = gauche * a + droite * b, d1 = droite * c + gauche * d;
                fg += grave * (g1 - fg); fd += grave * (d1 - fd);
                g1 += 0.65f * recul * (fg - g1); d1 += 0.65f * recul * (fd - d1);
                somme[2 * i] += g1;
                somme[2 * i + 1] += d1;
                envoi[i] += recul * (g1 + d1);
            }
            x.FiltreG = fg; x.FiltreD = fd;
        }
        salle.Ajouter(envoi, familles[(int)Famille.Melodie], n, dansSalle);
    }

    void Reprendre()
    {
        salle.Vider();
        foreach (var x in Pistes) { x.Position = -1; x.Gains = new float[4]; x.ReculPasse = x.Recul; x.FiltreG = x.FiltreD = 0f; }
    }

    public void Jouer()
    {
        if (Joue) return;
        if (position >= Longueur) position = 0;
        Erreur = null;
        arret = false;
        Reprendre();
        etireur.Placer(position);
        lock (reperes) reperes.Clear();
        sortie = SortieAudio.Creer(Taux, Bloc);
        fil = new Thread(Boucle) { IsBackground = true, Priority = ThreadPriority.AboveNormal, Name = "mixeur" };
        fil.Start();
    }

    void Boucle()
    {
        var s = sortie;
        long envoyes = 0;
        var pcm = new short[2 * Bloc];
        try
        {
            while (!arret && etireur.Position < Longueur)
            {
                double tempo = Tempo, debut = etireur.Position;
                int n = Suite(tempo);
                etireur.Lire(somme, n, tempo, Hauteur);
                float v = Volume;
                bool trop = false;
                for (int i = 0; i < 2 * n; i++)
                {
                    float x = somme[i] * v;
                    if (x > 1f || x < -1f) { trop = true; x = x > 0 ? 1f : -1f; }
                    pcm[i] = (short)(x * 32767f);
                }
                if (trop) Sature = true;
                lock (reperes) reperes.Add(new Repere { Sortie = envoyes, Chanson = debut, Tempo = tempo });
                if (!s.Ecrire(pcm, n, () => arret)) break;
                envoyes += n;
            }
            if (!arret) s.Attendre(() => arret);
        }
        catch (Exception e) { Erreur = e.Message; }
        if (!arret) { var f = Fini; if (f != null) f(); }
    }

    public void Pause()
    {
        if (fil == null) return;
        long ici = Position;
        arret = true;
        sortie.Reveiller();
        fil.Join();
        fil = null;
        sortie.Dispose();
        sortie = null;
        position = ici;
    }

    /// <summary>Write the current mix as a 24-bit WAV; lowered just enough when it would clip.</summary>
    public float Exporter(string chemin, Action<double> avance, Func<bool> annule, float plafond = 1f)
    {
        float crete = 0f, gain = 1f;
        double tempo = Tempo, hauteur = Hauteur;
        long trames = (long)Math.Ceiling(Longueur / tempo);
        for (int passe = 0; passe < 2; passe++)
        {
            Reprendre();
            etireur.Placer(0);
            // no fade-in: start each track at its final gain
            bool unSolo = UnSolo(Pistes);
            foreach (var x in Pistes) x.Gains = x.Viser(Audible(x, unSolo));
            float v = Volume;
            BinaryWriter w = null;
            try
            {
                if (passe == 1)
                {
                    if (crete > plafond) gain = 0.999f * plafond / crete;
                    w = new BinaryWriter(new BufferedStream(File.Create(chemin), 1 << 18));
                    uint taille = (uint)Math.Min(uint.MaxValue - 36, trames * 6);
                    w.Write(Encoding.ASCII.GetBytes("RIFF")); w.Write(36 + taille); w.Write(Encoding.ASCII.GetBytes("WAVEfmt "));
                    w.Write(16); w.Write((short)1); w.Write((short)2); w.Write(Taux); w.Write(Taux * 6); w.Write((short)6); w.Write((short)24);
                    w.Write(Encoding.ASCII.GetBytes("data")); w.Write(taille);
                }
                for (long p = 0; p < trames; p += Bloc)
                {
                    if (annule()) throw new OperationCanceledException();
                    int n = (int)Math.Min(Bloc, trames - p);
                    etireur.Lire(somme, n, tempo, hauteur);
                    for (int i = 0; i < 2 * n; i++)
                    {
                        float x = somme[i] * v;
                        if (w == null) { x = Math.Abs(x); if (x > crete) crete = x; continue; }
                        int e = (int)Math.Round(Math.Max(-1f, Math.Min(1f, x * gain)) * 8388607.0);
                        w.Write((byte)e); w.Write((byte)(e >> 8)); w.Write((byte)(e >> 16));
                    }
                    avance((passe + (double)p / trames) / 2);
                }
            }
            finally { if (w != null) w.Dispose(); }
        }
        Reprendre();
        return gain;
    }

    public void Dispose()
    {
        Pause();
        foreach (var p in Pistes) if (p.Lecteur != null) p.Lecteur.Dispose();
    }
}

/// <summary>16-bit stereo output. Blocks are queued ahead; Joues says how many frames were really heard.</summary>
abstract class SortieAudio : IDisposable
{
    public abstract long Joues { get; }
    public abstract bool Ecrire(short[] pcm, int trames, Func<bool> arret);
    public abstract void Attendre(Func<bool> arret);
    public virtual void Reveiller() { }
    public abstract void Dispose();

    public static SortieAudio Creer(int taux, int bloc)
    {
        var essai = Environment.GetEnvironmentVariable("SEPARATEUR_ESSAI_WAV");
        return string.IsNullOrEmpty(essai) ? (SortieAudio)new SortieWindows(taux, bloc) : new SortieFichier(taux, essai);
    }
}

/// <summary>Test output: same pace as a sound card, samples appended to a raw file.</summary>
class SortieFichier : SortieAudio
{
    readonly FileStream f;
    readonly int taux;
    readonly System.Diagnostics.Stopwatch chrono = System.Diagnostics.Stopwatch.StartNew();
    long ecrites;
    public SortieFichier(int taux, string chemin) { this.taux = taux; f = new FileStream(chemin, FileMode.Append); }
    public override long Joues { get { return Math.Min(ecrites, (long)(chrono.Elapsed.TotalSeconds * taux)); } }

    public override bool Ecrire(short[] pcm, int trames, Func<bool> arret)
    {
        while (ecrites - Joues > taux / 5) { if (arret()) return false; Thread.Sleep(5); }
        var b = new byte[4 * trames];
        Buffer.BlockCopy(pcm, 0, b, 0, b.Length);
        f.Write(b, 0, b.Length);
        ecrites += trames;
        return true;
    }

    public override void Attendre(Func<bool> arret) { while (Joues < ecrites && !arret()) Thread.Sleep(5); }
    public override void Dispose() { f.Dispose(); }
}

/// <summary>Default Windows sound device, through the waveOut functions.</summary>
class SortieWindows : SortieAudio
{
    const int Nombre = 5, Pret = 1;

    [StructLayout(LayoutKind.Sequential, Pack = 2)]
    struct Format { public ushort Type, Canaux; public uint Taux, OctetsParSeconde; public ushort Alignement, Bits, Extra; }

    [StructLayout(LayoutKind.Sequential)]
    struct Entete { public IntPtr Donnees; public uint Taille, Enregistres; public IntPtr Libre; public uint Etat, Boucles; public IntPtr Suivant, Reserve; }

    [StructLayout(LayoutKind.Sequential)]
    struct Temps { public uint Type, Valeur, Suite; }

    [DllImport("winmm.dll")] static extern int waveOutOpen(out IntPtr h, IntPtr appareil, ref Format f, IntPtr evenement, IntPtr instance, uint options);
    [DllImport("winmm.dll")] static extern int waveOutPrepareHeader(IntPtr h, IntPtr entete, int taille);
    [DllImport("winmm.dll")] static extern int waveOutUnprepareHeader(IntPtr h, IntPtr entete, int taille);
    [DllImport("winmm.dll")] static extern int waveOutWrite(IntPtr h, IntPtr entete, int taille);
    [DllImport("winmm.dll")] static extern int waveOutReset(IntPtr h);
    [DllImport("winmm.dll")] static extern int waveOutClose(IntPtr h);
    [DllImport("winmm.dll")] static extern int waveOutGetPosition(IntPtr h, ref Temps t, int taille);

    static readonly int TailleEntete = Marshal.SizeOf(typeof(Entete));
    static readonly int PlaceEtat = (int)Marshal.OffsetOf(typeof(Entete), "Etat");
    static readonly int PlaceTaille = (int)Marshal.OffsetOf(typeof(Entete), "Taille");

    readonly AutoResetEvent evenement = new AutoResetEvent(false);
    readonly IntPtr[] entetes = new IntPtr[Nombre], donnees = new IntPtr[Nombre];
    readonly object verrou = new object();
    IntPtr h;
    int suivant;

    public SortieWindows(int taux, int bloc)
    {
        var f = new Format { Type = 1, Canaux = 2, Taux = (uint)taux, OctetsParSeconde = (uint)taux * 4, Alignement = 4, Bits = 16 };
        int r = waveOutOpen(out h, new IntPtr(-1), ref f, evenement.SafeWaitHandle.DangerousGetHandle(), IntPtr.Zero, 0x50000);
        if (r != 0) { h = IntPtr.Zero; throw new InvalidOperationException("Aucune sortie audio disponible (code " + r + ")."); }
        for (int i = 0; i < Nombre; i++)
        {
            donnees[i] = Marshal.AllocHGlobal(bloc * 4);
            entetes[i] = Marshal.AllocHGlobal(TailleEntete);
            Marshal.StructureToPtr(new Entete { Donnees = donnees[i], Taille = (uint)bloc * 4 }, entetes[i], false);
            waveOutPrepareHeader(h, entetes[i], TailleEntete);
            Marshal.WriteInt32(entetes[i], PlaceEtat, Marshal.ReadInt32(entetes[i], PlaceEtat) | Pret);
        }
    }

    bool Libre(int i) { return (Marshal.ReadInt32(entetes[i], PlaceEtat) & Pret) != 0; }

    public override long Joues
    {
        get
        {
            lock (verrou)
            {
                if (h == IntPtr.Zero) return 0;
                var t = new Temps { Type = 2 };
                if (waveOutGetPosition(h, ref t, Marshal.SizeOf(typeof(Temps))) != 0) return 0;
                return t.Type == 4 ? t.Valeur / 4 : t.Valeur;
            }
        }
    }

    public override bool Ecrire(short[] pcm, int trames, Func<bool> arret)
    {
        while (!Libre(suivant)) { if (arret()) return false; evenement.WaitOne(100); }
        if (arret()) return false;
        Marshal.Copy(pcm, 0, donnees[suivant], trames * 2);
        Marshal.WriteInt32(entetes[suivant], PlaceTaille, trames * 4);
        Marshal.WriteInt32(entetes[suivant], PlaceEtat, Marshal.ReadInt32(entetes[suivant], PlaceEtat) & ~Pret);
        int r = waveOutWrite(h, entetes[suivant], TailleEntete);
        if (r != 0) throw new InvalidOperationException("La sortie audio s'est arrêtée (code " + r + ").");
        suivant = (suivant + 1) % Nombre;
        return true;
    }

    public override void Attendre(Func<bool> arret)
    {
        while (!arret() && Enumerable.Range(0, Nombre).Any(i => !Libre(i))) evenement.WaitOne(100);
    }

    public override void Reveiller() { evenement.Set(); }

    public override void Dispose()
    {
        lock (verrou)
        {
            if (h == IntPtr.Zero) return;
            waveOutReset(h);
            for (int i = 0; i < Nombre; i++)
            {
                waveOutUnprepareHeader(h, entetes[i], TailleEntete);
                Marshal.FreeHGlobal(entetes[i]);
                Marshal.FreeHGlobal(donnees[i]);
            }
            waveOutClose(h);
            h = IntPtr.Zero;
        }
        evenement.Close();
    }
}
