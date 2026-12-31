using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

/// <summary>
/// MP3 reader. A first pass over the frame headers records where each frame starts, and the information frame written by
/// the encoder tells how much silence it added at both ends: every stem starts and stops exactly with the song.
/// </summary>
class LecteurMp3 : Lecteur
{
    readonly List<long> trames = new List<long>();
    readonly List<int> tailles = new List<int>();
    readonly DecodeurMp3 decodeur = new DecodeurMp3();
    readonly byte[] tampon = new byte[4096];
    readonly float[] pcm = new float[2 * 1152];
    readonly int parTrame;
    readonly long avance;           // samples to skip before the song starts
    int suivante, pris, prets;      // next frame to decode, frames of `pcm` already given, frames in `pcm`
    long position;

    public static bool Reconnaitre(byte[] m)
    {
        return m[0] == 'I' && m[1] == 'D' && m[2] == '3' || m[0] == 0xFF && (m[1] & 0xE0) == 0xE0;
    }

    public LecteurMp3(FileStream f)
    {
        flux = f;
        long p = 0;
        while (Lire(p, 10) && tampon[0] == 'I' && tampon[1] == 'D' && tampon[2] == '3')
            p += 10 + ((tampon[6] & 127) << 21 | (tampon[7] & 127) << 14 | (tampon[8] & 127) << 7 | tampon[9] & 127) + ((tampon[5] & 16) != 0 ? 10 : 0);
        // a frame is trusted when another one of the same kind follows it
        byte[] modele = null;
        for (int perdus = 0; Lire(p, 4) && perdus < 65536;)
        {
            int taille = DecodeurMp3.Taille(tampon);
            bool bonne = taille > 0 && p + taille <= f.Length && (modele == null || Pareil(modele, tampon));
            if (bonne && modele == null)
            {
                var ici = new[] { tampon[0], tampon[1], tampon[2], tampon[3] };
                bonne = p + taille == f.Length || Lire(p + taille, 4) && DecodeurMp3.Taille(tampon) > 0 && Pareil(ici, tampon);
                if (bonne) modele = ici;
            }
            if (!bonne) { p++; perdus++; continue; }
            trames.Add(p);
            tailles.Add(taille);
            p += taille;
            perdus = 0;
        }
        if (modele == null) throw new InvalidDataException("MP3 non reconnu");
        Taux = DecodeurMp3.Frequence(modele);
        Canaux = (modele[3] & 0xC0) == 0xC0 ? 1 : 2;
        bool mpeg1 = (modele[1] & 8) != 0;
        parTrame = mpeg1 ? 1152 : 576;
        long fin = 0;
        // information frame: "Xing" or "Info", then what LAME and its cousins add
        if (Lire(trames[0], tailles[0]))
        {
            int i = 4 + (mpeg1 ? Canaux == 1 ? 17 : 32 : Canaux == 1 ? 9 : 17);
            var nom = i + 8 <= tailles[0] ? Encoding.ASCII.GetString(tampon, i, 4) : "";
            if (nom == "Xing" || nom == "Info")
            {
                int champs = tampon[i + 7], j = i + 8 + ((champs & 1) != 0 ? 4 : 0) + ((champs & 2) != 0 ? 4 : 0) + ((champs & 4) != 0 ? 100 : 0) + ((champs & 8) != 0 ? 4 : 0);
                if (j + 24 <= tailles[0] && tampon[j] == 'L')
                {
                    // the decoder itself adds 529 samples to the delay of the encoder
                    avance = (tampon[j + 21] << 4 | tampon[j + 22] >> 4) + 529;
                    fin = Math.Max(0, ((tampon[j + 22] & 15) << 8 | tampon[j + 23]) - 529);
                }
                trames.RemoveAt(0);
                tailles.RemoveAt(0);
            }
        }
        Longueur = trames.Count * (long)parTrame - avance - fin;
    }

    bool Lire(long p, int n)
    {
        if (p + n > flux.Length) return false;
        flux.Position = p;
        for (int fait = 0; fait < n;)
        {
            int k = flux.Read(tampon, fait, n - fait);
            if (k <= 0) return false;
            fait += k;
        }
        return true;
    }

    static bool Pareil(byte[] a, byte[] b) { return a[1] >> 1 == b[1] >> 1 && ((a[2] ^ b[2]) & 12) == 0 && (a[3] & 0xC0) == 0xC0 == ((b[3] & 0xC0) == 0xC0); }

    public override void Aller(long p)
    {
        position = Math.Max(0, Math.Min(Longueur, p));
        long brut = position + avance;
        int cible = (int)(brut / parTrame);
        // the two frames before the target feed its filters, and their own data may reach 511 bytes further back
        suivante = Math.Max(0, cible - 2);
        for (int octets = 0; suivante > 0 && octets < 511;) octets += Math.Max(0, tailles[--suivante] - 38);
        decodeur.Vider();
        prets = pris = 0;
        while (suivante <= cible && suivante < trames.Count) Decoder();
        pris = (int)(brut - (long)cible * parTrame);
    }

    void Decoder()
    {
        if (!Lire(trames[suivante], tailles[suivante])) throw new InvalidDataException("MP3 tronqué");
        decodeur.Decoder(tampon, tailles[suivante], pcm);
        suivante++;
        prets = parTrame;
        pris = 0;
    }

    public override int Lire(float[] s, int n)
    {
        if (suivante == 0 && prets == 0 && position == 0) Aller(0);
        n = (int)Math.Min(n, Longueur - position);
        for (int fait = 0; fait < n;)
        {
            if (pris >= prets) Decoder();
            int m = Math.Min(n - fait, prets - pris);
            if (Canaux == 2) Array.Copy(pcm, 2 * pris, s, 2 * fait, 2 * m);
            else for (int i = 0; i < m; i++) s[2 * (fait + i)] = s[2 * (fait + i) + 1] = pcm[pris + i];
            pris += m;
            fait += m;
        }
        position += Math.Max(0, n);
        return Math.Max(0, n);
    }
}

/// <summary>MPEG layer III frame decoder: a C# version of minimp3 by lieff (public domain, CC0).</summary>
class DecodeurMp3
{
    class Granule
    {
        public int Longueur, GrandesValeurs, Gain, Compression, Bloc, Melange, Longues, Courtes, Preaccent, Echelle, Table1, Partage;
        public int[] Tables = new int[3], Regions = new int[3], GainsBlocs = new int[3];
        public byte[] Bandes;
        public int Bande;           // first band in `Bandes`
    }

    readonly Granule[] granules = { new Granule(), new Granule(), new Granule(), new Granule() };
    readonly byte[] donnees = new byte[4096 + 511], reserve = new byte[511], entete = new byte[4];
    int enReserve, bit, limite;
    byte[] source;
    readonly float[] spectre = new float[2 * 576 + 8], echelles = new float[40], brouillon = new float[576], qmf = new float[15 * 64], lignes = new float[(18 + 15) * 64];
    readonly float[][] recouvrement = { new float[9 * 32], new float[9 * 32] };
    readonly int[][] positions = { new int[40], new int[40] };
    readonly int[] facteurs = new int[40], tailleFacteurs = new int[4], maxi = new int[3];
    readonly float[] co = new float[9], si = new float[9], court = new float[18], t = new float[32], a = new float[4], b = new float[4];

    // ---- headers

    static bool Mpeg1(byte[] h) { return (h[1] & 8) != 0; }
    static bool Mono(byte[] h) { return (h[3] & 0xC0) == 0xC0; }
    static bool Centre(byte[] h) { return (h[3] & 0xE0) == 0x60; }         // joint stereo, sum and difference
    static bool Intensite(byte[] h) { return (h[3] & 0x10) != 0; }
    static int RangTaux(byte[] h) { return (h[2] >> 2 & 3) + ((h[1] >> 3 & 1) + (h[1] >> 4 & 1)) * 3; }

    public static int Frequence(byte[] h)
    {
        return new[] { 44100, 48000, 32000 }[h[2] >> 2 & 3] >> (Mpeg1(h) ? 0 : 1) >> ((h[1] & 16) != 0 ? 0 : 1);
    }

    static readonly int[] Debits1 = { 0, 32, 40, 48, 56, 64, 80, 96, 112, 128, 160, 192, 224, 256, 320 }, Debits2 = { 0, 8, 16, 24, 32, 40, 48, 56, 64, 80, 96, 112, 128, 144, 160 };

    /// <summary>Size of a layer III frame from its header, 0 if this is not one.</summary>
    public static int Taille(byte[] h)
    {
        int d = h[2] >> 4;
        if (h[0] != 0xFF || !((h[1] & 0xF0) == 0xF0 || (h[1] & 0xFE) == 0xE2) || (h[1] & 6) != 2 || d == 0 || d == 15 || (h[2] >> 2 & 3) == 3) return 0;
        return (Mpeg1(h) ? 1152 * Debits1[d] : 576 * Debits2[d]) * 125 / Frequence(h) + (h[2] >> 1 & 1);
    }

    public void Vider()
    {
        enReserve = 0;
        Array.Clear(qmf, 0, qmf.Length);
        foreach (var r in recouvrement) Array.Clear(r, 0, r.Length);
    }

    /// <summary>Decode one frame. Silence when it needs data that came before the starting point.</summary>
    public void Decoder(byte[] trame, int taille, float[] sortie)
    {
        Array.Clear(sortie, 0, sortie.Length);
        Array.Copy(trame, entete, 4);
        source = trame;
        bit = 32 + ((trame[1] & 1) == 0 ? 16 : 0);
        limite = 8 * taille;
        int voies = Mono(trame) ? 1 : 2, retour = LireDescription();
        if (retour < 0 || bit > limite) { Vider(); return; }
        // the data of a frame may start in the previous ones
        int octets = (limite - bit) / 8, pris = Math.Min(enReserve, retour);
        Array.Copy(reserve, Math.Max(0, enReserve - retour), donnees, 0, pris);
        Array.Copy(trame, bit / 8, donnees, pris, octets);
        bool complet = enReserve >= retour;
        source = donnees;
        bit = 0;
        limite = 8 * (pris + octets);
        if (complet)
        {
            Array.Clear(positions[0], 0, 40);
            Array.Clear(positions[1], 0, 40);
            for (int g = 0; g < (Mpeg1(entete) ? 2 : 1); g++)
            {
                Array.Clear(spectre, 0, spectre.Length);
                Spectre(g * voies, voies);
                Synthese(voies, sortie, 576 * voies * g);
            }
        }
        int ici = (bit + 7) / 8, reste = limite / 8 - ici;
        if (reste > 511) { ici += reste - 511; reste = 511; }
        if (reste > 0) Array.Copy(donnees, ici, reserve, 0, reste);
        enReserve = Math.Max(0, reste);
    }

    int Bits(int n)
    {
        int v = 0;
        if (bit + n > limite) { bit += n; return 0; }
        while (n > 0)
        {
            int libre = 8 - (bit & 7), k = Math.Min(libre, n);
            v = v << k | source[bit >> 3] >> (libre - k) & (1 << k) - 1;
            bit += k;
            n -= k;
        }
        return v;
    }

    // ---- description of the granules

    int LireDescription()
    {
        bool mpeg1 = Mpeg1(entete), mono = Mono(entete);
        int nombre = mono ? 1 : 2, partage = 0, somme = 0, retour, rang = RangTaux(entete);
        if (rang != 0) rang--;
        if (mpeg1) { nombre *= 2; retour = Bits(9); partage = Bits(7 + nombre); }
        else retour = Bits(8 + nombre) >> nombre;
        for (int k = 0; k < nombre; k++)
        {
            var g = granules[k];
            if (mono) partage <<= 4;
            g.Longueur = Bits(12);
            somme += g.Longueur;
            g.GrandesValeurs = Bits(9);
            if (g.GrandesValeurs > 288) return -1;
            g.Gain = Bits(8);
            g.Compression = Bits(mpeg1 ? 4 : 9);
            g.Bandes = BandesLongues;
            g.Bande = 23 * rang;
            g.Longues = 22;
            g.Courtes = 0;
            int tables;
            if (Bits(1) != 0)
            {
                g.Bloc = Bits(2);
                if (g.Bloc == 0) return -1;
                g.Melange = Bits(1);
                g.Regions[0] = 7;
                g.Regions[1] = 255;
                if (g.Bloc == 2)
                {
                    partage &= 0x0F0F;
                    g.Bande = 40 * rang;
                    if (g.Melange == 0) { g.Regions[0] = 8; g.Bandes = BandesCourtes; g.Longues = 0; g.Courtes = 39; }
                    else { g.Bandes = BandesMelees; g.Longues = mpeg1 ? 8 : 6; g.Courtes = 30; }
                }
                tables = Bits(10) << 5;
                for (int i = 0; i < 3; i++) g.GainsBlocs[i] = Bits(3);
            }
            else
            {
                g.Bloc = g.Melange = 0;
                tables = Bits(15);
                g.Regions[0] = Bits(4);
                g.Regions[1] = Bits(3);
                g.Regions[2] = 255;
            }
            g.Tables[0] = tables >> 10;
            g.Tables[1] = tables >> 5 & 31;
            g.Tables[2] = tables & 31;
            g.Preaccent = mpeg1 ? Bits(1) : g.Compression >= 500 ? 1 : 0;
            g.Echelle = Bits(1);
            g.Table1 = Bits(1);
            g.Partage = partage >> 12 & 15;
            partage <<= 4;
        }
        return somme + bit > limite + retour * 8 ? -1 : retour;
    }

    // ---- scale factors

    static readonly float[] QuartsDePuissance = { 9.31322575e-10f, 7.83145814e-10f, 6.58544508e-10f, 5.53767716e-10f };

    static float Diviser(float y, int e)        // y * 2^(-e/4)
    {
        do
        {
            int k = Math.Min(120, e);
            y *= QuartsDePuissance[k & 3] * (1 << 30 >> (k >> 2));
            e -= k;
        } while (e > 0);
        return y;
    }

    static readonly byte[] Partitions = {
        6,5,5,5,6,5,5,5,6,5,7,3,11,10,0,0,7,7,7,0,6,6,6,3,8,8,5,0,
        8,9,6,12,6,9,9,9,6,9,12,6,15,18,0,0,6,15,12,0,6,12,9,6,6,18,9,0,
        9,9,6,12,9,9,9,9,9,9,12,6,18,18,0,0,12,12,12,0,12,9,9,6,15,12,9,0 };
    static readonly byte[] Compressions = { 0, 1, 2, 3, 12, 5, 6, 7, 9, 10, 11, 13, 14, 15, 18, 19 };
    static readonly byte[] Modules = { 5,5,4,4,5,5,4,1,4,3,1,1,5,6,6,1,4,4,4,1,4,3,1,1 };
    static readonly byte[] Accents = { 1, 1, 1, 1, 2, 2, 3, 3, 3, 2 };

    void Facteurs(Granule g, int voie)
    {
        int partition = 28 * ((g.Courtes != 0 ? 1 : 0) + (g.Longues == 0 ? 1 : 0)), decalage = g.Echelle + 1, partage = g.Partage;
        var pos = positions[voie];
        if (Mpeg1(entete))
        {
            int p = Compressions[g.Compression];
            tailleFacteurs[0] = tailleFacteurs[1] = p >> 2;
            tailleFacteurs[2] = tailleFacteurs[3] = p & 3;
        }
        else
        {
            int ist = Intensite(entete) && voie == 1 ? 1 : 0, k = 12 * ist, produit;
            for (int s = g.Compression >> ist; s >= 0; s -= produit, k += 4)
            {
                produit = 1;
                for (int i = 3; i >= 0; i--) { tailleFacteurs[i] = s / produit % Modules[k + i]; produit *= Modules[k + i]; }
            }
            partition += k;
            partage = -16;
        }
        Array.Clear(facteurs, 0, 40);
        int o = 0;
        for (int i = 0; i < 4 && Partitions[partition + i] != 0; i++, partage *= 2)
        {
            int nombre = Partitions[partition + i], bits = tailleFacteurs[i];
            if ((partage & 8) != 0) Array.Copy(pos, o, facteurs, o, nombre);
            else if (bits == 0) Array.Clear(pos, o, nombre);
            else
            {
                int plafond = partage < 0 ? (1 << bits) - 1 : -1;
                for (int k = 0; k < nombre; k++) { int s = Bits(bits); pos[o + k] = s == plafond ? 255 : s; facteurs[o + k] = s; }
            }
            o += nombre;
        }
        for (int i = o; i < Math.Min(40, o + 3); i++) facteurs[i] = 0;
        if (g.Courtes != 0)
            for (int i = 0; i < g.Courtes; i++) facteurs[g.Longues + i] += g.GainsBlocs[i % 3] << (3 - decalage);
        else if (g.Preaccent != 0)
            for (int i = 0; i < 10; i++) facteurs[11 + i] += Accents[i];
        const int Maximum = 44;
        float gain = Diviser(1 << (Maximum / 4), Maximum - (g.Gain - 214 - (Centre(entete) ? 2 : 0)));
        for (int i = 0; i < g.Longues + g.Courtes; i++) echelles[i] = Diviser(gain, facteurs[i] << decalage);
    }

    // ---- Huffman

    static float Puissance43(int x)
    {
        if (x < 129) return Puissances[16 + x];
        int mult = 256;
        if (x < 1024) { mult = 16; x <<= 3; }
        int signe = 2 * x & 64;
        float f = (float)((x & 63) - signe) / ((x & ~63) + signe);
        return Puissances[16 + (x + signe >> 6)] * (1f + f * (4f / 3 + f * (2f / 9))) * mult;
    }

    void Huffman(Granule g, int d, int fin)
    {
        // `cache` always holds at least 24 valid bits; `manque` counts, from -8, how many were used
        int octet = bit >> 3, bout = limite >> 3, manque = (bit & 7) - 8;
        uint cache = 0;
        for (int i = 0; i < 4; i++) cache = cache << 8 | (octet + i < bout ? donnees[octet + i] : (uint)0);
        cache <<= bit & 7;
        octet += 4;
        int reste = g.GrandesValeurs, region = 0, bande = g.Bande, e = 0, np = 0;
        float un = 0f;
        while (reste > 0 && octet * 8 - 24 + manque <= fin)
        {
            int table = g.Tables[region], bandes = g.Regions[region++], livre = Index[table], ajout = BitsAjoutes[table];
            do
            {
                np = g.Bandes[bande++] / 2;
                int paires = Math.Min(reste, np);
                un = echelles[e++];
                do
                {
                    int w = 5, feuille = Livres[livre + (int)(cache >> 27)];
                    if (octet * 8 - 24 + manque > fin) break;
                    while (feuille < 0)
                    {
                        cache <<= w; manque += w;
                        w = feuille & 7;
                        feuille = Livres[livre + (int)(cache >> (32 - w)) - (feuille >> 3)];
                    }
                    cache <<= feuille >> 8; manque += feuille >> 8;
                    for (int j = 0; j < 2; j++, d++, feuille >>= 4)
                    {
                        int v = feuille & 15;
                        if (v == 15 && ajout != 0)
                        {
                            v += (int)(cache >> (32 - ajout));
                            cache <<= ajout; manque += ajout;
                            while (manque >= 0 && octet < bout) { cache |= (uint)donnees[octet++] << manque; manque -= 8; }
                            spectre[d] = un * Puissance43(v) * ((int)cache < 0 ? -1 : 1);
                        }
                        else spectre[d] = Puissances[16 + v - 16 * (int)(cache >> 31)] * un;
                        if (v != 0) { cache <<= 1; manque++; }
                    }
                    while (manque >= 0 && octet < bout) { cache |= (uint)donnees[octet++] << manque; manque -= 8; }
                } while (--paires > 0);
                reste -= np;
            } while (reste > 0 && --bandes >= 0);
        }
        // small values, four at a time
        var petit = g.Table1 != 0 ? Petits1 : Petits0;
        for (np = 1 - reste; ; d += 4)
        {
            int feuille = petit[(int)(cache >> 28)];
            if ((feuille & 8) == 0) feuille = petit[(feuille >> 3) + ((feuille & 3) == 0 ? 0 : (int)(cache << 4 >> (32 - (feuille & 3))))];
            cache <<= feuille & 7; manque += feuille & 7;
            if (octet * 8 - 24 + manque > fin) break;
            bool termine = false;
            for (int s = 0; s < 4; s++)
            {
                if ((s & 1) == 0 && --np == 0)
                {
                    np = g.Bandes[bande++] / 2;
                    if (np == 0) { termine = true; break; }
                    un = echelles[e++];
                }
                if ((feuille & 128 >> s) != 0) { spectre[d + s] = (int)cache < 0 ? -un : un; cache <<= 1; manque++; }
            }
            if (termine) break;
            while (manque >= 0 && octet < bout) { cache |= (uint)donnees[octet++] << manque; manque -= 8; }
        }
        bit = fin;
    }

    // ---- stereo

    void SommeDifference(int o, int n)
    {
        for (int i = o; i < o + n; i++) { float g = spectre[i], d = spectre[i + 576]; spectre[i] = g + d; spectre[i + 576] = g - d; }
    }

    static readonly float[] Panoramique = { 0, 1, 0.21132487f, 0.78867513f, 0.36602540f, 0.63397460f, 0.5f, 0.5f, 0.63397460f, 0.36602540f, 0.78867513f, 0.21132487f, 1, 0 };

    void StereoIntensite(int g0)
    {
        Granule g = granules[g0];
        var pos = positions[1];
        int nombre = g.Longues + g.Courtes, blocs = g.Courtes != 0 ? 3 : 1, d = 576;
        bool mpeg1 = Mpeg1(entete);
        maxi[0] = maxi[1] = maxi[2] = -1;
        for (int i = 0; i < nombre; i++)
        {
            int n = g.Bandes[g.Bande + i];
            for (int k = 0; k < n; k++) if (spectre[d + k] != 0) { maxi[i % 3] = i; break; }
            d += n;
        }
        if (g.Longues != 0) maxi[0] = maxi[1] = maxi[2] = Math.Max(Math.Max(maxi[0], maxi[1]), maxi[2]);
        for (int i = 0; i < blocs; i++)
        {
            int haut = nombre - blocs + i, avant = haut - blocs;
            pos[haut] = maxi[i] >= avant ? mpeg1 ? 3 : 0 : pos[avant];
        }
        int pas = granules[g0 + 1].Compression & 1, plafond = mpeg1 ? 7 : 64;
        d = 0;
        for (int i = 0; g.Bandes[g.Bande + i] != 0; i++)
        {
            int p = pos[i], n = g.Bandes[g.Bande + i];
            if (i > maxi[i % 3] && p < plafond)
            {
                float kg, kd, s = (entete[3] & 0x20) != 0 ? 1.41421356f : 1f;
                if (mpeg1) { kg = Panoramique[2 * p]; kd = Panoramique[2 * p + 1]; }
                else
                {
                    kg = 1;
                    kd = Diviser(1, p + 1 >> 1 << pas);
                    if ((p & 1) != 0) { kg = kd; kd = 1; }
                }
                for (int k = d; k < d + n; k++) { spectre[k + 576] = spectre[k] * kd * s; spectre[k] *= kg * s; }
            }
            else if ((entete[3] & 0x20) != 0) SommeDifference(d, n);
            d += n;
        }
    }

    // ---- from spectrum to 32 sub-bands

    void Spectre(int g0, int voies)
    {
        for (int v = 0; v < voies; v++)
        {
            var g = granules[g0 + v];
            int fin = bit + g.Longueur;
            Facteurs(g, v);
            Huffman(g, 576 * v, fin);
        }
        if (voies == 2 && Intensite(entete)) StereoIntensite(g0);
        else if (Centre(entete)) SommeDifference(0, 576);
        for (int v = 0; v < voies; v++)
        {
            var g = granules[g0 + v];
            int o = 576 * v, repliees = 31, longues = (g.Melange != 0 ? 2 : 0) << (RangTaux(entete) == 2 ? 1 : 0);
            if (g.Courtes != 0)
            {
                repliees = longues - 1;
                // short blocks: from three spectra one after the other to three interleaved
                int s = o + 18 * longues, d = 0, depart = s;
                for (int i = g.Bande + g.Longues, n; (n = g.Bandes[i]) != 0; i += 3, s += 2 * n)
                    for (int k = 0; k < n; k++, s++) { brouillon[d++] = spectre[s]; brouillon[d++] = spectre[s + n]; brouillon[d++] = spectre[s + 2 * n]; }
                Array.Copy(brouillon, 0, spectre, depart, d);
            }
            for (int k = 0, x = o; k < repliees; k++, x += 18)
                for (int i = 0; i < 8; i++)
                {
                    float u = spectre[x + 18 + i], w = spectre[x + 17 - i];
                    spectre[x + 18 + i] = u * Papillon[i] - w * Papillon[8 + i];
                    spectre[x + 17 - i] = u * Papillon[8 + i] + w * Papillon[i];
                }
            var r = recouvrement[v];
            Longs(o, r, 0, 0, longues);
            if (g.Bloc == 2) Courts(o + 18 * longues, r, 9 * longues, 32 - longues);
            else Longs(o + 18 * longues, r, 9 * longues, g.Bloc == 3 ? 18 : 0, 32 - longues);
            for (int k = 18; k < 576; k += 36) for (int i = 1; i < 18; i += 2) spectre[o + k + i] = -spectre[o + k + i];
        }
    }

    static readonly float[] Papillon = { 0.85749293f, 0.88174200f, 0.94962865f, 0.98331459f, 0.99551782f, 0.99916056f, 0.99989920f, 0.99999316f,
        0.51449576f, 0.47173197f, 0.31337745f, 0.18191320f, 0.09457419f, 0.04096558f, 0.01419856f, 0.00369997f };
    static readonly float[] Rotation9 = { 0.73727734f, 0.79335334f, 0.84339145f, 0.88701083f, 0.92387953f, 0.95371695f, 0.97629601f, 0.99144486f, 0.99904822f,
        0.67559021f, 0.60876143f, 0.53729961f, 0.46174861f, 0.38268343f, 0.30070580f, 0.21643961f, 0.13052619f, 0.04361938f };
    static readonly float[] Fenetres = { 0.99904822f, 0.99144486f, 0.97629601f, 0.95371695f, 0.92387953f, 0.88701083f, 0.84339145f, 0.79335334f, 0.73727734f,
        0.04361938f, 0.13052619f, 0.21643961f, 0.30070580f, 0.38268343f, 0.46174861f, 0.53729961f, 0.60876143f, 0.67559021f,
        1, 1, 1, 1, 1, 1, 0.99144486f, 0.92387953f, 0.79335334f, 0, 0, 0, 0, 0, 0, 0.13052619f, 0.38268343f, 0.60876143f };
    static readonly float[] Rotation3 = { 0.79335334f, 0.92387953f, 0.99144486f, 0.60876143f, 0.38268343f, 0.13052619f };

    static void Cosinus9(float[] y)
    {
        float s0 = y[0], s2 = y[2], s4 = y[4], s6 = y[6], s8 = y[8], t0 = s0 + s6 * 0.5f;
        s0 -= s6;
        float t4 = (s4 + s2) * 0.93969262f, t2 = (s8 + s2) * 0.76604444f;
        s6 = (s4 - s8) * 0.17364818f;
        s4 += s8 - s2;
        s2 = s0 - s4 * 0.5f;
        y[4] = s4 + s0;
        s8 = t0 - t2 + s6;
        s0 = t0 - t4 + t2;
        s4 = t0 + t4 - s6;
        float s1 = y[1], s3 = y[3] * 0.86602540f, s5 = y[5], s7 = y[7];
        t0 = (s5 + s1) * 0.98480775f;
        t4 = (s5 - s7) * 0.34202014f;
        t2 = (s1 + s7) * 0.64278761f;
        s1 = (s1 - s5 - s7) * 0.86602540f;
        s5 = t0 - s3 - t2;
        s7 = t4 - s3 - t0;
        s3 = t4 + s3 - t2;
        y[0] = s4 - s7; y[1] = s2 + s1; y[2] = s0 - s3; y[3] = s8 + s5; y[5] = s8 - s5; y[6] = s0 + s3; y[7] = s2 - s1; y[8] = s4 + s7;
    }

    void Longs(int x, float[] r, int o, int fenetre, int nombre)
    {
        var s = spectre;
        for (; nombre > 0; nombre--, x += 18, o += 9)
        {
            co[0] = -s[x];
            si[0] = s[x + 17];
            for (int i = 0; i < 4; i++)
            {
                si[8 - 2 * i] = s[x + 4 * i + 1] - s[x + 4 * i + 2];
                co[1 + 2 * i] = s[x + 4 * i + 1] + s[x + 4 * i + 2];
                si[7 - 2 * i] = s[x + 4 * i + 4] - s[x + 4 * i + 3];
                co[2 + 2 * i] = -(s[x + 4 * i + 3] + s[x + 4 * i + 4]);
            }
            Cosinus9(co);
            Cosinus9(si);
            for (int i = 1; i < 8; i += 2) si[i] = -si[i];
            for (int i = 0; i < 9; i++)
            {
                float avant = r[o + i], somme = co[i] * Rotation9[9 + i] + si[i] * Rotation9[i];
                r[o + i] = co[i] * Rotation9[i] - si[i] * Rotation9[9 + i];
                s[x + i] = avant * Fenetres[fenetre + i] - somme * Fenetres[fenetre + 9 + i];
                s[x + 17 - i] = avant * Fenetres[fenetre + 9 + i] + somme * Fenetres[fenetre + i];
            }
        }
    }

    static void Trois(float x0, float x1, float x2, float[] d)
    {
        float m = x1 * 0.86602540f, n = x0 - x2 * 0.5f;
        d[1] = x0 + x2; d[0] = n + m; d[2] = n - m;
    }

    void Douze(int x, float[] d, int o, float[] r, int q)
    {
        var c = court;
        Trois(-c[x], c[x + 6] + c[x + 3], c[x + 12] + c[x + 9], co);
        Trois(c[x + 15], c[x + 12] - c[x + 9], c[x + 6] - c[x + 3], si);
        si[1] = -si[1];
        for (int i = 0; i < 3; i++)
        {
            float avant = r[q + i], somme = co[i] * Rotation3[3 + i] + si[i] * Rotation3[i];
            r[q + i] = co[i] * Rotation3[i] - si[i] * Rotation3[3 + i];
            d[o + i] = avant * Rotation3[2 - i] - somme * Rotation3[5 - i];
            d[o + 5 - i] = avant * Rotation3[5 - i] + somme * Rotation3[2 - i];
        }
    }

    void Courts(int x, float[] r, int o, int nombre)
    {
        for (; nombre > 0; nombre--, x += 18, o += 9)
        {
            Array.Copy(spectre, x, court, 0, 18);
            Array.Copy(r, o, spectre, x, 6);
            Douze(0, spectre, x + 6, r, o + 6);
            Douze(1, spectre, x + 12, r, o + 6);
            Douze(2, r, o, r, o + 6);
        }
    }

    // ---- from sub-bands to sound

    void Cosinus32(int y)
    {
        var s = spectre;
        for (int i = 0; i < 8; i++)
        {
            float x0 = s[y + i * 18], x1 = s[y + (15 - i) * 18], x2 = s[y + (16 + i) * 18], x3 = s[y + (31 - i) * 18];
            float t0 = x0 + x3, t1 = x1 + x2, t2 = (x1 - x2) * Secantes[3 * i], t3 = (x0 - x3) * Secantes[3 * i + 1];
            t[i] = t0 + t1;
            t[8 + i] = (t0 - t1) * Secantes[3 * i + 2];
            t[16 + i] = t3 + t2;
            t[24 + i] = (t3 - t2) * Secantes[3 * i + 2];
        }
        for (int i = 0; i < 32; i += 8)
        {
            float x0 = t[i], x1 = t[i + 1], x2 = t[i + 2], x3 = t[i + 3], x4 = t[i + 4], x5 = t[i + 5], x6 = t[i + 6], x7 = t[i + 7], xt;
            xt = x0 - x7; x0 += x7;
            x7 = x1 - x6; x1 += x6;
            x6 = x2 - x5; x2 += x5;
            x5 = x3 - x4; x3 += x4;
            x4 = x0 - x3; x0 += x3;
            x3 = x1 - x2; x1 += x2;
            t[i] = x0 + x1;
            t[i + 4] = (x0 - x1) * 0.70710677f;
            x5 = x5 + x6;
            x6 = (x6 + x7) * 0.70710677f;
            x7 = x7 + xt;
            x3 = (x3 + x4) * 0.70710677f;
            x5 -= x7 * 0.198912367f;
            x7 += x5 * 0.382683432f;
            x5 -= x7 * 0.198912367f;
            x0 = xt - x6; xt += x6;
            t[i + 1] = (xt + x7) * 0.50979561f;
            t[i + 2] = (x4 + x3) * 0.54119611f;
            t[i + 3] = (x0 - x5) * 0.60134488f;
            t[i + 5] = (x0 + x5) * 0.89997619f;
            t[i + 6] = (x4 - x3) * 1.30656302f;
            t[i + 7] = (xt - x7) * 2.56291556f;
        }
        for (int i = 0; i < 7; i++, y += 72)
        {
            s[y] = t[i];
            s[y + 18] = t[16 + i] + t[24 + i] + t[25 + i];
            s[y + 36] = t[8 + i] + t[9 + i];
            s[y + 54] = t[17 + i] + t[24 + i] + t[25 + i];
        }
        s[y] = t[7]; s[y + 18] = t[23] + t[31]; s[y + 36] = t[15]; s[y + 54] = t[31];
    }

    void Paire(float[] p, int o, int voies, int z)
    {
        var l = lignes;
        float x = (l[z + 896] - l[z]) * 29;
        x += (l[z + 64] + l[z + 832]) * 213;
        x += (l[z + 768] - l[z + 128]) * 459;
        x += (l[z + 192] + l[z + 704]) * 2037;
        x += (l[z + 640] - l[z + 256]) * 5153;
        x += (l[z + 320] + l[z + 576]) * 6574;
        x += (l[z + 512] - l[z + 384]) * 37489;
        x += l[z + 448] * 75038;
        p[o] = x / 32768f;
        z += 2;
        x = l[z + 896] * 104 + l[z + 768] * 1567 + l[z + 640] * 9727 + l[z + 512] * 64019 + l[z + 384] * -9975 + l[z + 256] * -45 + l[z + 128] * 146 + l[z] * -5;
        p[o + 16 * voies] = x / 32768f;
    }

    void Synthese(int voies, float[] p, int o)
    {
        for (int v = 0; v < voies; v++) for (int k = 0; k < 18; k++) Cosinus32(576 * v + k);
        var l = lignes;
        var s = spectre;
        Array.Copy(qmf, l, 960);
        Array.Clear(l, 960, l.Length - 960);
        for (int k = 0; k < 18; k += 2)
        {
            int g = k, d = k + 576 * (voies - 1), base_ = 64 * k, z = base_ + 960, og = o + 32 * voies * k, od = og + voies - 1;
            l[z + 60] = s[g + 288]; l[z + 61] = s[d + 288]; l[z + 62] = s[g]; l[z + 63] = s[d];
            l[z + 124] = s[g + 289]; l[z + 125] = s[d + 289]; l[z + 126] = s[g + 1]; l[z + 127] = s[d + 1];
            Paire(p, od, voies, base_ + 61);
            Paire(p, od + 32 * voies, voies, base_ + 125);
            Paire(p, og, voies, base_ + 60);
            Paire(p, og + 32 * voies, voies, base_ + 124);
            for (int i = 14, w = 0; i >= 0; i--)
            {
                int q = z + 4 * i, h = 18 * (31 - i), c = 18 * (1 + i);
                l[q] = s[g + h]; l[q + 1] = s[d + h]; l[q + 2] = s[g + 1 + h]; l[q + 3] = s[d + 1 + h];
                l[q + 64] = s[g + 1 + c]; l[q + 65] = s[d + 1 + c]; l[q - 62] = s[g + c]; l[q - 61] = s[d + c];
                for (int j = 0; j < 4; j++)
                {
                    float x = 0f, y = 0f;
                    for (int m = 0; m < 8; m++)
                    {
                        float w0 = Synthetiseur[w + 2 * m], w1 = Synthetiseur[w + 2 * m + 1], vz = l[q - 64 * m + j], vy = l[q - 64 * (15 - m) + j];
                        y += vz * w1 + vy * w0;
                        if ((m & 1) == 0) x += vz * w0 - vy * w1; else x += vy * w1 - vz * w0;
                    }
                    a[j] = x / 32768f; b[j] = y / 32768f;
                }
                w += 16;
                p[od + (15 - i) * voies] = a[1]; p[od + (17 + i) * voies] = b[1];
                p[og + (15 - i) * voies] = a[0]; p[og + (17 + i) * voies] = b[0];
                p[od + (47 - i) * voies] = a[3]; p[od + (49 + i) * voies] = b[3];
                p[og + (47 - i) * voies] = a[2]; p[og + (49 + i) * voies] = b[2];
            }
        }
        Array.Copy(l, 64 * 18, qmf, 0, 960);
        if (voies == 1) for (int i = 1; i < 960; i += 2) qmf[i] = 0f;
    }

    // ---- tables of the standard, as laid out by minimp3

    static readonly byte[] BandesLongues = {
        6,6,6,6,6,6,8,10,12,14,16,20,24,28,32,38,46,52,60,68,58,54,0,12,12,12,12,12,12,16,20,24,28,32,40,48,56,64,76,90,2,2,2,2,2,0,6,6,6,6,6,6,8,10,12,14,16,20,24,28,32,38,46,
        52,60,68,58,54,0,6,6,6,6,6,6,8,10,12,14,16,18,22,26,32,38,46,54,62,70,76,36,0,6,6,6,6,6,6,8,10,12,14,16,20,24,28,32,38,46,52,60,68,58,54,0,4,4,4,4,4,4,6,6,8,8,10,12,16,
        20,24,28,34,42,50,54,76,158,0,4,4,4,4,4,4,6,6,6,8,10,12,16,18,22,28,34,40,46,54,54,192,0,4,4,4,4,4,4,6,6,8,10,12,16,20,24,30,38,46,56,68,84,102,26,0 };
    static readonly byte[] BandesCourtes = {
        4,4,4,4,4,4,4,4,4,6,6,6,8,8,8,10,10,10,12,12,12,14,14,14,18,18,18,24,24,24,30,30,30,40,40,40,18,18,18,0,8,8,8,8,8,8,8,8,8,12,12,12,16,16,16,20,20,20,24,24,24,28,28,28,36,
        36,36,2,2,2,2,2,2,2,2,2,26,26,26,0,4,4,4,4,4,4,4,4,4,6,6,6,6,6,6,8,8,8,10,10,10,14,14,14,18,18,18,26,26,26,32,32,32,42,42,42,18,18,18,0,4,4,4,4,4,4,4,4,4,6,6,6,8,8,8,10,
        10,10,12,12,12,14,14,14,18,18,18,24,24,24,32,32,32,44,44,44,12,12,12,0,4,4,4,4,4,4,4,4,4,6,6,6,8,8,8,10,10,10,12,12,12,14,14,14,18,18,18,24,24,24,30,30,30,40,40,40,18,18,
        18,0,4,4,4,4,4,4,4,4,4,4,4,4,6,6,6,8,8,8,10,10,10,12,12,12,14,14,14,18,18,18,22,22,22,30,30,30,56,56,56,0,4,4,4,4,4,4,4,4,4,4,4,4,6,6,6,6,6,6,10,10,10,12,12,12,14,14,14,
        16,16,16,20,20,20,26,26,26,66,66,66,0,4,4,4,4,4,4,4,4,4,4,4,4,6,6,6,8,8,8,12,12,12,16,16,16,20,20,20,26,26,26,34,34,34,42,42,42,12,12,12,0 };
    static readonly byte[] BandesMelees = {
        6,6,6,6,6,6,6,6,6,8,8,8,10,10,10,12,12,12,14,14,14,18,18,18,24,24,24,30,30,30,40,40,40,18,18,18,0,0,0,0,12,12,12,12,12,12,12,12,12,16,16,16,20,20,20,24,24,24,28,28,28,36,
        36,36,2,2,2,2,2,2,2,2,2,26,26,26,0,0,0,0,6,6,6,6,6,6,6,6,6,6,6,6,8,8,8,10,10,10,14,14,14,18,18,18,26,26,26,32,32,32,42,42,42,18,18,18,0,0,0,0,6,6,6,6,6,6,6,6,6,8,8,8,10,
        10,10,12,12,12,14,14,14,18,18,18,24,24,24,32,32,32,44,44,44,12,12,12,0,0,0,0,6,6,6,6,6,6,6,6,6,8,8,8,10,10,10,12,12,12,14,14,14,18,18,18,24,24,24,30,30,30,40,40,40,18,18,
        18,0,0,0,0,4,4,4,4,4,4,6,6,4,4,4,6,6,6,8,8,8,10,10,10,12,12,12,14,14,14,18,18,18,22,22,22,30,30,30,56,56,56,0,0,4,4,4,4,4,4,6,6,4,4,4,6,6,6,6,6,6,10,10,10,12,12,12,14,14,
        14,16,16,16,20,20,20,26,26,26,66,66,66,0,0,4,4,4,4,4,4,6,6,4,4,4,6,6,6,8,8,8,12,12,12,16,16,16,20,20,20,26,26,26,34,34,34,42,42,42,12,12,12,0,0 };
    static readonly float[] Puissances = {
        0,-1,-2.519842f,-4.326749f,-6.349604f,-8.549880f,-10.902724f,-13.390518f,-16.000000f,-18.720754f,-21.544347f,-24.463781f,-27.473142f,-30.567351f,-33.741992f,-36.993181f,
        0,1,2.519842f,4.326749f,6.349604f,8.549880f,10.902724f,13.390518f,16.000000f,18.720754f,21.544347f,24.463781f,27.473142f,30.567351f,33.741992f,36.993181f,40.317474f,
        43.711787f,47.173345f,50.699631f,54.288352f,57.937408f,61.644865f,65.408941f,69.227979f,73.100443f,77.024898f,81.000000f,85.024491f,89.097188f,93.216975f,97.382800f,
        101.593667f,105.848633f,110.146801f,114.487321f,118.869381f,123.292209f,127.755065f,132.257246f,136.798076f,141.376907f,145.993119f,150.646117f,155.335327f,160.060199f,
        164.820202f,169.614826f,174.443577f,179.305980f,184.201575f,189.129918f,194.090580f,199.083145f,204.107210f,209.162385f,214.248292f,219.364564f,224.510845f,229.686789f,
        234.892058f,240.126328f,245.389280f,250.680604f,256.000000f,261.347174f,266.721841f,272.123723f,277.552547f,283.008049f,288.489971f,293.998060f,299.532071f,305.091761f,
        310.676898f,316.287249f,321.922592f,327.582707f,333.267377f,338.976394f,344.709550f,350.466646f,356.247482f,362.051866f,367.879608f,373.730522f,379.604427f,385.501143f,
        391.420496f,397.362314f,403.326427f,409.312672f,415.320884f,421.350905f,427.402579f,433.475750f,439.570269f,445.685987f,451.822757f,457.980436f,464.158883f,470.357960f,
        476.577530f,482.817459f,489.077615f,495.357868f,501.658090f,507.978156f,514.317941f,520.677324f,527.056184f,533.454404f,539.871867f,546.308458f,552.764065f,559.238575f,
        565.731879f,572.243870f,578.774440f,585.323483f,591.890898f,598.476581f,605.080431f,611.702349f,618.342238f,625.000000f,631.675540f,638.368763f,645.079578f };
    static readonly float[] Secantes = {
        10.19000816f,0.50060302f,0.50241929f,3.40760851f,0.50547093f,0.52249861f,2.05778098f,0.51544732f,0.56694406f,1.48416460f,0.53104258f,0.64682180f,1.16943991f,0.55310392f,
        0.78815460f,0.97256821f,0.58293498f,1.06067765f,0.83934963f,0.62250412f,1.72244716f,0.74453628f,0.67480832f,5.10114861f };
    static readonly float[] Synthetiseur = {
        -1,26,-31,208,218,401,-519,2063,2000,4788,-5517,7134,5959,35640,-39336,74992,-1,24,-35,202,222,347,-581,2080,1952,4425,-5879,7640,5288,33791,-41176,74856,-1,21,-38,196,
        225,294,-645,2087,1893,4063,-6237,8092,4561,31947,-43006,74630,-1,19,-41,190,227,244,-711,2085,1822,3705,-6589,8492,3776,30112,-44821,74313,-1,17,-45,183,228,197,-779,
        2075,1739,3351,-6935,8840,2935,28289,-46617,73908,-1,16,-49,176,228,153,-848,2057,1644,3004,-7271,9139,2037,26482,-48390,73415,-2,14,-53,169,227,111,-919,2032,1535,2663,
        -7597,9389,1082,24694,-50137,72835,-2,13,-58,161,224,72,-991,2001,1414,2330,-7910,9592,70,22929,-51853,72169,-2,11,-63,154,221,36,-1064,1962,1280,2006,-8209,9750,-998,
        21189,-53534,71420,-2,10,-68,147,215,2,-1137,1919,1131,1692,-8491,9863,-2122,19478,-55178,70590,-3,9,-73,139,208,-29,-1210,1870,970,1388,-8755,9935,-3300,17799,-56778,
        69679,-3,8,-79,132,200,-57,-1283,1817,794,1095,-8998,9966,-4533,16155,-58333,68692,-4,7,-85,125,189,-83,-1356,1759,605,814,-9219,9959,-5818,14548,-59838,67629,-4,7,-91,
        117,177,-106,-1428,1698,402,545,-9416,9916,-7154,12980,-61289,66494,-5,6,-97,111,163,-127,-1498,1634,185,288,-9585,9838,-8540,11455,-62684,65290 };
    static readonly short[] Livres = {
        0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,785,785,785,785,784,784,784,784,513,513,513,513,513,513,513,513,256,256,256,256,256,256,256,256,256,256,
        256,256,256,256,256,256,-255,1313,1298,1282,785,785,785,785,784,784,784,784,769,769,769,769,256,256,256,256,256,256,256,256,256,256,256,256,256,256,256,256,290,288,-255,
        1313,1298,1282,769,769,769,769,529,529,529,529,529,529,529,529,528,528,528,528,528,528,528,528,512,512,512,512,512,512,512,512,290,288,-253,-318,-351,-367,785,785,785,
        785,784,784,784,784,769,769,769,769,256,256,256,256,256,256,256,256,256,256,256,256,256,256,256,256,819,818,547,547,275,275,275,275,561,560,515,546,289,274,288,258,-254,
        -287,1329,1299,1314,1312,1057,1057,1042,1042,1026,1026,784,784,784,784,529,529,529,529,529,529,529,529,769,769,769,769,768,768,768,768,563,560,306,306,291,259,-252,-413,
        -477,-542,1298,-575,1041,1041,784,784,784,784,769,769,769,769,256,256,256,256,256,256,256,256,256,256,256,256,256,256,256,256,-383,-399,1107,1092,1106,1061,849,849,789,
        789,1104,1091,773,773,1076,1075,341,340,325,309,834,804,577,577,532,532,516,516,832,818,803,816,561,561,531,531,515,546,289,289,288,258,-252,-429,-493,-559,1057,1057,
        1042,1042,529,529,529,529,529,529,529,529,784,784,784,784,769,769,769,769,512,512,512,512,512,512,512,512,-382,1077,-415,1106,1061,1104,849,849,789,789,1091,1076,1029,
        1075,834,834,597,581,340,340,339,324,804,833,532,532,832,772,818,803,817,787,816,771,290,290,290,290,288,258,-253,-349,-414,-447,-463,1329,1299,-479,1314,1312,1057,1057,
        1042,1042,1026,1026,785,785,785,785,784,784,784,784,769,769,769,769,768,768,768,768,-319,851,821,-335,836,850,805,849,341,340,325,336,533,533,579,579,564,564,773,832,578,
        548,563,516,321,276,306,291,304,259,-251,-572,-733,-830,-863,-879,1041,1041,784,784,784,784,769,769,769,769,256,256,256,256,256,256,256,256,256,256,256,256,256,256,256,
        256,-511,-527,-543,1396,1351,1381,1366,1395,1335,1380,-559,1334,1138,1138,1063,1063,1350,1392,1031,1031,1062,1062,1364,1363,1120,1120,1333,1348,881,881,881,881,375,374,
        359,373,343,358,341,325,791,791,1123,1122,-703,1105,1045,-719,865,865,790,790,774,774,1104,1029,338,293,323,308,-799,-815,833,788,772,818,803,816,322,292,307,320,561,531,
        515,546,289,274,288,258,-251,-525,-605,-685,-765,-831,-846,1298,1057,1057,1312,1282,785,785,785,785,784,784,784,784,769,769,769,769,512,512,512,512,512,512,512,512,1399,
        1398,1383,1367,1382,1396,1351,-511,1381,1366,1139,1139,1079,1079,1124,1124,1364,1349,1363,1333,882,882,882,882,807,807,807,807,1094,1094,1136,1136,373,341,535,535,881,
        775,867,822,774,-591,324,338,-671,849,550,550,866,864,609,609,293,336,534,534,789,835,773,-751,834,804,308,307,833,788,832,772,562,562,547,547,305,275,560,515,290,290,
        -252,-397,-477,-557,-622,-653,-719,-735,-750,1329,1299,1314,1057,1057,1042,1042,1312,1282,1024,1024,785,785,785,785,784,784,784,784,769,769,769,769,-383,1127,1141,1111,
        1126,1140,1095,1110,869,869,883,883,1079,1109,882,882,375,374,807,868,838,881,791,-463,867,822,368,263,852,837,836,-543,610,610,550,550,352,336,534,534,865,774,851,821,
        850,805,593,533,579,564,773,832,578,578,548,548,577,577,307,276,306,291,516,560,259,259,-250,-2107,-2507,-2764,-2909,-2974,-3007,-3023,1041,1041,1040,1040,769,769,769,
        769,256,256,256,256,256,256,256,256,256,256,256,256,256,256,256,256,-767,-1052,-1213,-1277,-1358,-1405,-1469,-1535,-1550,-1582,-1614,-1647,-1662,-1694,-1726,-1759,-1774,
        -1807,-1822,-1854,-1886,1565,-1919,-1935,-1951,-1967,1731,1730,1580,1717,-1983,1729,1564,-1999,1548,-2015,-2031,1715,1595,-2047,1714,-2063,1610,-2079,1609,-2095,1323,
        1323,1457,1457,1307,1307,1712,1547,1641,1700,1699,1594,1685,1625,1442,1442,1322,1322,-780,-973,-910,1279,1278,1277,1262,1276,1261,1275,1215,1260,1229,-959,974,974,989,
        989,-943,735,478,478,495,463,506,414,-1039,1003,958,1017,927,942,987,957,431,476,1272,1167,1228,-1183,1256,-1199,895,895,941,941,1242,1227,1212,1135,1014,1014,490,489,
        503,487,910,1013,985,925,863,894,970,955,1012,847,-1343,831,755,755,984,909,428,366,754,559,-1391,752,486,457,924,997,698,698,983,893,740,740,908,877,739,739,667,667,953,
        938,497,287,271,271,683,606,590,712,726,574,302,302,738,736,481,286,526,725,605,711,636,724,696,651,589,681,666,710,364,467,573,695,466,466,301,465,379,379,709,604,665,
        679,316,316,634,633,436,436,464,269,424,394,452,332,438,363,347,408,393,448,331,422,362,407,392,421,346,406,391,376,375,359,1441,1306,-2367,1290,-2383,1337,-2399,-2415,
        1426,1321,-2431,1411,1336,-2447,-2463,-2479,1169,1169,1049,1049,1424,1289,1412,1352,1319,-2495,1154,1154,1064,1064,1153,1153,416,390,360,404,403,389,344,374,373,343,358,
        372,327,357,342,311,356,326,1395,1394,1137,1137,1047,1047,1365,1392,1287,1379,1334,1364,1349,1378,1318,1363,792,792,792,792,1152,1152,1032,1032,1121,1121,1046,1046,1120,
        1120,1030,1030,-2895,1106,1061,1104,849,849,789,789,1091,1076,1029,1090,1060,1075,833,833,309,324,532,532,832,772,818,803,561,561,531,560,515,546,289,274,288,258,-250,
        -1179,-1579,-1836,-1996,-2124,-2253,-2333,-2413,-2477,-2542,-2574,-2607,-2622,-2655,1314,1313,1298,1312,1282,785,785,785,785,1040,1040,1025,1025,768,768,768,768,-766,
        -798,-830,-862,-895,-911,-927,-943,-959,-975,-991,-1007,-1023,-1039,-1055,-1070,1724,1647,-1103,-1119,1631,1767,1662,1738,1708,1723,-1135,1780,1615,1779,1599,1677,1646,
        1778,1583,-1151,1777,1567,1737,1692,1765,1722,1707,1630,1751,1661,1764,1614,1736,1676,1763,1750,1645,1598,1721,1691,1762,1706,1582,1761,1566,-1167,1749,1629,767,766,751,
        765,494,494,735,764,719,749,734,763,447,447,748,718,477,506,431,491,446,476,461,505,415,430,475,445,504,399,460,489,414,503,383,474,429,459,502,502,746,752,488,398,501,
        473,413,472,486,271,480,270,-1439,-1455,1357,-1471,-1487,-1503,1341,1325,-1519,1489,1463,1403,1309,-1535,1372,1448,1418,1476,1356,1462,1387,-1551,1475,1340,1447,1402,
        1386,-1567,1068,1068,1474,1461,455,380,468,440,395,425,410,454,364,467,466,464,453,269,409,448,268,432,1371,1473,1432,1417,1308,1460,1355,1446,1459,1431,1083,1083,1401,
        1416,1458,1445,1067,1067,1370,1457,1051,1051,1291,1430,1385,1444,1354,1415,1400,1443,1082,1082,1173,1113,1186,1066,1185,1050,-1967,1158,1128,1172,1097,1171,1081,-1983,
        1157,1112,416,266,375,400,1170,1142,1127,1065,793,793,1169,1033,1156,1096,1141,1111,1155,1080,1126,1140,898,898,808,808,897,897,792,792,1095,1152,1032,1125,1110,1139,
        1079,1124,882,807,838,881,853,791,-2319,867,368,263,822,852,837,866,806,865,-2399,851,352,262,534,534,821,836,594,594,549,549,593,593,533,533,848,773,579,579,564,578,548,
        563,276,276,577,576,306,291,516,560,305,305,275,259,-251,-892,-2058,-2620,-2828,-2957,-3023,-3039,1041,1041,1040,1040,769,769,769,769,256,256,256,256,256,256,256,256,256,
        256,256,256,256,256,256,256,-511,-527,-543,-559,1530,-575,-591,1528,1527,1407,1526,1391,1023,1023,1023,1023,1525,1375,1268,1268,1103,1103,1087,1087,1039,1039,1523,-604,
        815,815,815,815,510,495,509,479,508,463,507,447,431,505,415,399,-734,-782,1262,-815,1259,1244,-831,1258,1228,-847,-863,1196,-879,1253,987,987,748,-767,493,493,462,477,
        414,414,686,669,478,446,461,445,474,429,487,458,412,471,1266,1264,1009,1009,799,799,-1019,-1276,-1452,-1581,-1677,-1757,-1821,-1886,-1933,-1997,1257,1257,1483,1468,1512,
        1422,1497,1406,1467,1496,1421,1510,1134,1134,1225,1225,1466,1451,1374,1405,1252,1252,1358,1480,1164,1164,1251,1251,1238,1238,1389,1465,-1407,1054,1101,-1423,1207,-1439,
        830,830,1248,1038,1237,1117,1223,1148,1236,1208,411,426,395,410,379,269,1193,1222,1132,1235,1221,1116,976,976,1192,1162,1177,1220,1131,1191,963,963,-1647,961,780,-1663,
        558,558,994,993,437,408,393,407,829,978,813,797,947,-1743,721,721,377,392,844,950,828,890,706,706,812,859,796,960,948,843,934,874,571,571,-1919,690,555,689,421,346,539,
        539,944,779,918,873,932,842,903,888,570,570,931,917,674,674,-2575,1562,-2591,1609,-2607,1654,1322,1322,1441,1441,1696,1546,1683,1593,1669,1624,1426,1426,1321,1321,1639,
        1680,1425,1425,1305,1305,1545,1668,1608,1623,1667,1592,1638,1666,1320,1320,1652,1607,1409,1409,1304,1304,1288,1288,1664,1637,1395,1395,1335,1335,1622,1636,1394,1394,1319,
        1319,1606,1621,1392,1392,1137,1137,1137,1137,345,390,360,375,404,373,1047,-2751,-2767,-2783,1062,1121,1046,-2799,1077,-2815,1106,1061,789,789,1105,1104,263,355,310,340,
        325,354,352,262,339,324,1091,1076,1029,1090,1060,1075,833,833,788,788,1088,1028,818,818,803,803,561,561,531,531,816,771,546,546,289,274,288,258,-253,-317,-381,-446,-478,
        -509,1279,1279,-811,-1179,-1451,-1756,-1900,-2028,-2189,-2253,-2333,-2414,-2445,-2511,-2526,1313,1298,-2559,1041,1041,1040,1040,1025,1025,1024,1024,1022,1007,1021,991,
        1020,975,1019,959,687,687,1018,1017,671,671,655,655,1016,1015,639,639,758,758,623,623,757,607,756,591,755,575,754,559,543,543,1009,783,-575,-621,-685,-749,496,-590,750,
        749,734,748,974,989,1003,958,988,973,1002,942,987,957,972,1001,926,986,941,971,956,1000,910,985,925,999,894,970,-1071,-1087,-1102,1390,-1135,1436,1509,1451,1374,-1151,
        1405,1358,1480,1420,-1167,1507,1494,1389,1342,1465,1435,1450,1326,1505,1310,1493,1373,1479,1404,1492,1464,1419,428,443,472,397,736,526,464,464,486,457,442,471,484,482,
        1357,1449,1434,1478,1388,1491,1341,1490,1325,1489,1463,1403,1309,1477,1372,1448,1418,1433,1476,1356,1462,1387,-1439,1475,1340,1447,1402,1474,1324,1461,1371,1473,269,448,
        1432,1417,1308,1460,-1711,1459,-1727,1441,1099,1099,1446,1386,1431,1401,-1743,1289,1083,1083,1160,1160,1458,1445,1067,1067,1370,1457,1307,1430,1129,1129,1098,1098,268,
        432,267,416,266,400,-1887,1144,1187,1082,1173,1113,1186,1066,1050,1158,1128,1143,1172,1097,1171,1081,420,391,1157,1112,1170,1142,1127,1065,1169,1049,1156,1096,1141,1111,
        1155,1080,1126,1154,1064,1153,1140,1095,1048,-2159,1125,1110,1137,-2175,823,823,1139,1138,807,807,384,264,368,263,868,838,853,791,867,822,852,837,866,806,865,790,-2319,
        851,821,836,352,262,850,805,849,-2399,533,533,835,820,336,261,578,548,563,577,532,532,832,772,562,562,547,547,305,275,560,515,290,290,288,258 };
    static readonly byte[] Petits0 = { 130,162,193,209,44,28,76,140,9,9,9,9,9,9,9,9,190,254,222,238,126,94,157,157,109,61,173,205 };
    static readonly byte[] Petits1 = { 252,236,220,204,188,172,156,140,124,108,92,76,60,44,28,12 };
    static readonly short[] Index = { 0,32,64,98,0,132,180,218,292,364,426,538,648,746,0,1126,1460,1460,1460,1460,1460,1460,1460,1460,1842,1842,1842,1842,1842,1842,1842,1842 };
    static readonly byte[] BitsAjoutes = { 0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,1,2,3,4,6,8,10,13,4,5,6,7,8,9,11,13 };
}
