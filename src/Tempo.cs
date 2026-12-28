using System;
using System.Collections.Generic;

/// <summary>Kinds of tracks, each with the treatment that suits it when tempo or pitch changes.</summary>
enum Famille { Melodie, Voix, Percussion }

/// <summary>
/// Changes tempo and pitch of the mix while it plays. Input is asked for in song time; output comes in real time.
/// The tracks being separate, each family gets its own window: long for instruments, which keeps chords clean; medium
/// for voices, whose timbre is also kept when the pitch changes; short for percussion, which keeps attacks sharp and is
/// never transposed. All follow the same clock. With both settings neutral the sound is copied as it is.
/// </summary>
class Etireur
{
    /// <summary>Render n frames of the song from `position`, one interleaved stereo buffer per family.</summary>
    public delegate void Source(long position, int n, float[][] familles);

    const int Taille = 1 << 16, Masque = Taille - 1, Fondu = 512, Lot = 1024;
    readonly Source source;
    readonly float[][] anneaux = Tampons(Taille), lot = Tampons(Lot);      // last frames of the song
    readonly float[] a = new float[2 * Lot], b = new float[2 * Lot];
    readonly Vocodeur[] vocodeurs = { new Vocodeur(4096, 3, false), new Vocodeur(2048, 1, true), new Vocodeur(1024, 1, false) };
    long ecrit;                     // song frames already in the rings
    double x;                       // song position of the next output frame
    bool actif;
    int fondu;                      // frames left in the cross-fade between plain and processed sound

    public Etireur(Source s) { source = s; }

    static float[][] Tampons(int trames) { return new[] { new float[2 * trames], new float[2 * trames], new float[2 * trames] }; }

    public double Position { get { return x; } }

    public void Placer(long position)
    {
        foreach (var t in anneaux) Array.Clear(t, 0, t.Length);
        x = ecrit = position;
        actif = false;
        fondu = 0;
    }

    void Remplir(long jusque)
    {
        while (ecrit < jusque)
        {
            int n = (int)Math.Min(Lot, Math.Min(jusque - ecrit, Taille - (ecrit & Masque)));
            source(ecrit, n, lot);
            for (int f = 0; f < 3; f++) Array.Copy(lot[f], 0, anneaux[f], 2 * (int)(ecrit & Masque), 2 * n);
            ecrit += n;
        }
    }

    /// <summary>Write n frames; `tempo` 1 is normal speed, `hauteur` 1 is normal pitch.</summary>
    public void Lire(float[] sortie, int n, double tempo, double hauteur)
    {
        for (int fait = 0; fait < n;)
        {
            int m = Math.Min(Lot, n - fait);
            bool neutre = Math.Abs(tempo - 1) < 1e-4 && Math.Abs(hauteur - 1) < 1e-4;
            if (neutre == actif && fondu == 0)
            {
                actif = !neutre;
                fondu = Fondu;
                x = Math.Round(x);
                if (actif) foreach (var v in vocodeurs) v.Repartir();
            }
            bool traite = actif || fondu > 0, direct = !actif || fondu > 0;
            if (fondu > 0) m = Math.Min(m, fondu);
            if (direct)
            {
                long p = (long)Math.Round(x);
                Remplir(p + m);
                for (int i = 0; i < m; i++)
                {
                    int j = 2 * (int)((p + i) & Masque);
                    a[2 * i] = anneaux[0][j] + anneaux[1][j] + anneaux[2][j];
                    a[2 * i + 1] = anneaux[0][j + 1] + anneaux[1][j + 1] + anneaux[2][j + 1];
                }
            }
            if (traite)
            {
                Array.Clear(b, 0, 2 * m);
                for (int f = 0; f < 3; f++) vocodeurs[f].Ajouter(b, m, x, tempo, f == (int)Famille.Percussion ? 1 : hauteur, anneaux[f], Masque, Remplir);
            }
            for (int i = 0; i < m; i++)
            {
                float t = !traite ? 0f : !direct ? 1f : actif ? 1f - (fondu - i) / (float)Fondu : (fondu - i) / (float)Fondu;
                sortie[2 * (fait + i)] = (direct ? a[2 * i] * (1 - t) : 0f) + (traite ? b[2 * i] * t : 0f);
                sortie[2 * (fait + i) + 1] = (direct ? a[2 * i + 1] * (1 - t) : 0f) + (traite ? b[2 * i + 1] * t : 0f);
            }
            if (fondu > 0) fondu -= m;
            x += m * tempo;
            fait += m;
        }
    }
}

/// <summary>
/// Phase vocoder with phases locked around spectral peaks (Laroche and Dolson). Each frame looks at the song twice, one
/// synthesis hop apart: the phase advance is read, not estimated, so tempo can change at any moment. Left and right get
/// the same rotation, so the stereo image does not move. Pitch is a stretch followed by a resampling.
/// </summary>
class Vocodeur
{
    readonly int N, Pas, large;
    readonly bool timbre;
    readonly Fourier fft;
    readonly float[] fenetre;
    readonly float[] xr, xi, pr, pi, yr, yi;        // now, one hop before, and last synthesis: left in the real part, right in the imaginary part
    readonly float[] gr, gi, dr, di, agr, agi, adr, adi, vgr, vgi, vdr, vdi, puissance, enveloppe;
    readonly float[] somme;                         // overlap-add ring, stereo
    readonly int masque;
    long pret;                                      // stretched frames ready
    long prochaine;                                 // centre of the next frame, in stretched time
    double r;                                       // next stretched frame to read
    bool premiere;

    const int Points = 16, Phases = 512;
    static readonly float[] sinus = Noyau();

    /// <param name="large">bins on each side of a peak used to read its phase: more for a long window</param>
    /// <param name="timbre">keep the resonances of a voice in place when the pitch changes</param>
    public Vocodeur(int n, int large, bool timbre)
    {
        this.large = large;
        this.timbre = timbre;
        N = n;
        Pas = n / 4;
        fft = new Fourier(n);
        fenetre = new float[n];
        for (int i = 0; i < n; i++) fenetre[i] = (float)(0.5 - 0.5 * Math.Cos(2 * Math.PI * i / n));
        xr = new float[n]; xi = new float[n]; pr = new float[n]; pi = new float[n]; yr = new float[n]; yi = new float[n];
        int k = n / 2 + 1;
        gr = new float[k]; gi = new float[k]; dr = new float[k]; di = new float[k];
        agr = new float[k]; agi = new float[k]; adr = new float[k]; adi = new float[k];
        vgr = new float[k]; vgi = new float[k]; vdr = new float[k]; vdi = new float[k];
        puissance = new float[k];
        enveloppe = new float[k];
        somme = new float[8 * n];
        masque = 4 * n - 1;
    }

    static float[] Noyau()
    {
        // Blackman-Harris windowed sinc, enough taps for a clean pitch change
        var t = new float[(Phases + 1) * Points];
        for (int p = 0; p <= Phases; p++)
            for (int i = 0; i < Points; i++)
            {
                double d = i - (Points / 2 - 1) - p / (double)Phases, u = (d + Points / 2) / Points * 2 * Math.PI;
                double w = 0.35875 - 0.48829 * Math.Cos(u) + 0.14128 * Math.Cos(2 * u) - 0.01168 * Math.Cos(3 * u);
                t[p * Points + i] = (float)(w * (Math.Abs(d) < 1e-9 ? 1 : Math.Sin(Math.PI * d) / (Math.PI * d)));
            }
        return t;
    }

    public void Repartir()
    {
        Array.Clear(somme, 0, somme.Length);
        premiere = true;
        r = 4 * N;                      // room for the frames that start before it
        prochaine = 4 * N - 2 * Pas;
        pret = 0;
    }

    /// <summary>Add n output frames whose first one is at song position x.</summary>
    public void Ajouter(float[] sortie, int n, double x, double tempo, double hauteur, float[] chanson, int masqueChanson, Action<long> remplir)
    {
        for (int i = 0; i < n; i++)
        {
            long e = (long)r;
            while (pret < e + Points / 2 + 1)
            {
                // where the centre of this frame will be heard gives where to look in the song: both vocoders stay together
                double centre = x + i * tempo + (prochaine - r) / hauteur * tempo;
                Trame((long)Math.Round(centre), hauteur, chanson, masqueChanson, remplir);
            }
            float f = (float)(r - e) * Phases;
            int q = Math.Min((int)f, Phases - 1);
            f -= q;
            float g = 0f, d = 0f;
            int c = q * Points;
            for (int j = 0; j < Points; j++)
            {
                float w = sinus[c + j] + f * (sinus[c + Points + j] - sinus[c + j]);
                int o = 2 * (int)((e - (Points / 2 - 1) + j) & masque);
                g += w * somme[o];
                d += w * somme[o + 1];
            }
            sortie[2 * i] += g;
            sortie[2 * i + 1] += d;
            r += hauteur;
        }
    }

    void Charger(long debut, float[] chanson, int m, float[] re, float[] im)
    {
        for (int i = 0; i < N; i++)
        {
            int j = 2 * (int)((debut + i) & m);
            re[i] = chanson[j] * fenetre[i];
            im[i] = chanson[j + 1] * fenetre[i];
        }
        fft.Calculer(re, im);
    }

    /// <summary>Separate the spectra of left and right, transformed together.</summary>
    void Separer(float[] re, float[] im, float[] gr, float[] gi, float[] dr, float[] di)
    {
        for (int k = 0; k <= N / 2; k++)
        {
            int j = (N - k) & (N - 1);
            gr[k] = 0.5f * (re[k] + re[j]); gi[k] = 0.5f * (im[k] - im[j]);
            dr[k] = 0.5f * (im[k] + im[j]); di[k] = 0.5f * (re[j] - re[k]);
        }
    }

    void Trame(long centre, double hauteur, float[] chanson, int m, Action<long> remplir)
    {
        remplir(centre + N / 2);
        int K = N / 2;
        Charger(centre - N / 2, chanson, m, xr, xi);
        Separer(xr, xi, gr, gi, dr, di);
        float total = 0f;
        for (int k = 0; k <= K; k++) total += puissance[k] = gr[k] * gr[k] + gi[k] * gi[k] + dr[k] * dr[k] + di[k] * di[k];
        if (premiere || total < 1e-9f)
        {
            Array.Copy(gr, vgr, K + 1); Array.Copy(gi, vgi, K + 1); Array.Copy(dr, vdr, K + 1); Array.Copy(di, vdi, K + 1);
            premiere = false;
        }
        else
        {
            Charger(centre - N / 2 - Pas, chanson, m, pr, pi);
            Separer(pr, pi, agr, agi, adr, adi);
            for (int debut = 0; debut <= K;)
            {
                // region of one peak: up to the lowest point before the next one
                int pic = debut;
                while (pic < K && !Pic(pic)) pic++;
                int fin = pic + 1;
                while (fin <= K && !Pic(fin)) fin++;
                if (fin <= K) { int bas = pic; for (int k = pic; k <= fin; k++) if (puissance[k] < puissance[bas]) bas = k; fin = Math.Max(bas, debut + 1); }
                Tourner(debut, pic, fin);
                debut = fin;
            }
        }
        // back to sound; what would fold over after a raise in pitch is left out
        bool corriger = timbre && Math.Abs(hauteur - 1) > 1e-4 && total > 1e-9f;
        if (corriger) Envelopper();
        int limite = hauteur > 1 ? (int)(K / hauteur) - 2 : K + 1;
        for (int k = 0; k <= K; k++)
        {
            bool garde = k < limite;
            float a = garde ? vgr[k] : 0f, b = garde ? vgi[k] : 0f, c = garde ? vdr[k] : 0f, d = garde ? vdi[k] : 0f;
            if (corriger && garde)
            {
                // this bin will be heard at k * hauteur: give it the level the voice has there
                float v = Math.Max(0.1f, Math.Min(10f, (float)Math.Exp(enveloppe[(int)Math.Min(K, k * hauteur)] - enveloppe[k])));
                                a *= v; b *= v; c *= v; d *= v;
            }
            if (k == 0 || k == K) b = d = 0f;
            // conjugate, so that a forward transform gives the inverse one
            yr[k] = a - d; yi[k] = -(b + c);
            if (k > 0 && k < K) { yr[N - k] = a + d; yi[N - k] = b - c; }
        }
        fft.Calculer(yr, yi);
        float g = 1f / (1.5f * N);
        long d0 = prochaine - N / 2;
        for (int i = 0; i < N; i++)
        {
            int o = 2 * (int)((d0 + i) & masque);
            if (i >= N - Pas) { somme[o] = 0f; somme[o + 1] = 0f; }     // first use of this place
            somme[o] += yr[i] * fenetre[i] * g;
            somme[o + 1] -= yi[i] * fenetre[i] * g;
        }
        pret = d0 + Pas;
        prochaine += Pas;
    }

    /// <summary>Resonances of the voice: logarithm of the spectrum, smoothed by keeping only its first cepstrum terms.</summary>
    void Envelopper()
    {
        int K = N / 2, garde = N * 3 / 100;
        for (int k = 0; k <= K; k++) { yr[k] = 0.5f * (float)Math.Log(puissance[k] + 1e-9f); yi[k] = 0f; }
        for (int k = 1; k < K; k++) { yr[N - k] = yr[k]; yi[N - k] = 0f; }
        fft.Calculer(yr, yi);
        for (int k = 0; k < N; k++)
        {
            int q = Math.Min(k, N - k);
            float w = q >= garde ? 0f : (float)(0.5 + 0.5 * Math.Cos(Math.PI * q / garde)) / N;
            yr[k] *= w;
            yi[k] *= w;
        }
        fft.Calculer(yr, yi);
        Array.Copy(yr, enveloppe, K + 1);
    }

    bool Pic(int k)
    {
        float v = puissance[k];
        return v > (k > 0 ? puissance[k - 1] : -1f) && v >= (k < N / 2 ? puissance[k + 1] : -1f)
            && v > (k > 1 ? puissance[k - 2] : -1f) && v >= (k < N / 2 - 1 ? puissance[k + 2] : -1f);
    }

    /// <summary>
    /// Turn a whole region by the angle that continues the last synthesis at its peak. A region that has just become much
    /// louder is a new note: it keeps its own phases, so its attack stays sharp.
    /// </summary>
    void Tourner(int debut, int pic, int fin)
    {
        float cr = 0f, ci = 0f, avant = 0f, ici = 0f;
        for (int k = Math.Max(debut, pic - large); k <= Math.Min(fin - 1, pic + large); k++)
        {
            // last synthesis times the conjugate of the song one hop earlier, both sides together
            cr += vgr[k] * agr[k] + vgi[k] * agi[k] + vdr[k] * adr[k] + vdi[k] * adi[k];
            ci += vgi[k] * agr[k] - vgr[k] * agi[k] + vdi[k] * adr[k] - vdr[k] * adi[k];
            avant += agr[k] * agr[k] + agi[k] * agi[k] + adr[k] * adr[k] + adi[k] * adi[k];
            ici += puissance[k];
        }
        float n = (float)Math.Sqrt(cr * cr + ci * ci);
        if (n < 1e-20f || ici > 4f * avant) { cr = 1f; ci = 0f; }
        else { cr /= n; ci /= n; }
        for (int k = debut; k < fin; k++)
        {
            float a = gr[k], b = gi[k], c = dr[k], d = di[k];
            vgr[k] = a * cr - b * ci; vgi[k] = a * ci + b * cr;
            vdr[k] = c * cr - d * ci; vdi[k] = c * ci + d * cr;
        }
    }

}

/// <summary>In-place radix-2 Fourier transform.</summary>
class Fourier
{
    readonly int n;
    readonly int[] ordre;
    readonly float[] cos, sin;

    public Fourier(int n)
    {
        this.n = n;
        ordre = new int[n];
        int bits = (int)Math.Round(Math.Log(n, 2));
        for (int i = 0; i < n; i++) { int v = 0; for (int b = 0; b < bits; b++) if ((i >> b & 1) != 0) v |= 1 << (bits - 1 - b); ordre[i] = v; }
        cos = new float[n / 2];
        sin = new float[n / 2];
        for (int i = 0; i < n / 2; i++) { cos[i] = (float)Math.Cos(2 * Math.PI * i / n); sin[i] = -(float)Math.Sin(2 * Math.PI * i / n); }
    }

    public void Calculer(float[] re, float[] im)
    {
        for (int i = 0; i < n; i++)
        {
            int j = ordre[i];
            if (j <= i) continue;
            float t = re[i]; re[i] = re[j]; re[j] = t;
            t = im[i]; im[i] = im[j]; im[j] = t;
        }
        for (int m = 1, saut = n / 2; m < n; m <<= 1, saut >>= 1)
            for (int k = 0; k < m; k++)
            {
                float c = cos[k * saut], s = sin[k * saut];
                for (int i = k; i < n; i += 2 * m)
                {
                    int j = i + m;
                    float a = re[j] * c - im[j] * s, b = re[j] * s + im[j] * c;
                    re[j] = re[i] - a; im[j] = im[i] - b;
                    re[i] += a; im[i] += b;
                }
            }
    }
}
