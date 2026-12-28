using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

/// <summary>Track list: names, M / S buttons, volume, pan, waveforms and playhead, all drawn here.</summary>
class VuePistes : Control
{
    /// <summary>Waveform of one row, kept as a picture: only redrawn when its size or colour changes.</summary>
    class Image { public Bitmap Bitmap; public int Largeur, Hauteur, Couleur; public float Echelle; }

    enum Prise { Rien, Volume, Pan }

    readonly VScrollBar defil = new VScrollBar { Dock = DockStyle.Right, Visible = false };
    readonly Dictionary<PisteAudio, Image> images = new Dictionary<PisteAudio, Image>();
    readonly ToolTip bulle = new ToolTip { UseAnimation = false, UseFading = false };
    List<PisteAudio> pistes = new List<PisteAudio>();
    Mixeur mixeur;
    public event Action<long> Deplacer;
    public event Action<PisteAudio> Retirer;

    float echelle = 1f;
    long tete, teteGlissee = -1;
    PisteAudio tenue;
    Prise prise;
    string aide = "";
    bool defile;

    float K { get { return Font.Height / 16f; } }
    int Regle { get { return (int)(24 * K); } }
    int Rang { get { return (int)(52 * K); } }
    int Marge { get { return (int)(390 * K); } }
    int Largeur { get { return Math.Max(10, ClientSize.Width - Marge - defil.Width - 4); } }

    public VuePistes()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        Controls.Add(defil);
        defil.ValueChanged += (s, e) => Invalidate();
    }

    /// <summary>Replace the rows. Playhead and scrolling are kept while the song is the same.</summary>
    public void Montrer(List<PisteAudio> liste, Mixeur m)
    {
        if (m != mixeur)
        {
            foreach (var i in images.Values) i.Bitmap.Dispose();
            images.Clear();
            tete = 0;
            teteGlissee = -1;
            tenue = null;
            defil.Value = 0;
        }
        pistes = liste;
        mixeur = m;
        float max = liste.Count == 0 ? 0f : liste.Max(p => p.Cretes.Max());
        echelle = max > 0f ? 1f / max : 1f;
        Ajuster();
        Invalidate();
    }

    void Ajuster()
    {
        int total = pistes.Count * Rang, visible = Math.Max(1, ClientSize.Height - Regle);
        defil.Maximum = Math.Max(0, total - 1);
        defil.LargeChange = visible;
        defil.SmallChange = Rang;
        if (defile != total > visible) defil.Visible = defile = total > visible;
        if (defil.Value > Math.Max(0, total - visible)) defil.Value = Math.Max(0, total - visible);
    }

    protected override void OnResize(EventArgs e) { base.OnResize(e); Ajuster(); }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        if (defile) defil.Value = Math.Max(0, Math.Min(Math.Max(0, pistes.Count * Rang - (ClientSize.Height - Regle)), defil.Value - Math.Sign(e.Delta) * Rang));
    }

    // ---- geometry of one row

    Rectangle Ligne(int i) { return new Rectangle(0, Regle + i * Rang - defil.Value, Marge + Largeur, Rang); }
    Rectangle Zone(Rectangle l, int x, int largeur) { return new Rectangle((int)(x * K), l.Y + (int)(25 * K), (int)(largeur * K), (int)(20 * K)); }
    Rectangle BoutonM(Rectangle l) { return Zone(l, 8, 26); }
    Rectangle BoutonS(Rectangle l) { return Zone(l, 38, 26); }
    Rectangle Volume(Rectangle l) { return Zone(l, 78, 110); }
    Rectangle Pan(Rectangle l) { return Zone(l, 262, 70); }
    Rectangle BoutonX(Rectangle l) { return new Rectangle((int)(362 * K), l.Y + (int)(4 * K), (int)(20 * K), (int)(18 * K)); }

    const float Bas = -40f, Haut = 6f;
    static float VersDb(float x) { return x <= 0.01f ? -100f : Bas + Math.Min(1f, x) * (Haut - Bas); }
    static float DepuisDb(float db) { return Math.Max(0f, Math.Min(1f, (db - Bas) / (Haut - Bas))); }

    static string TextePan(float p) { int n = (int)Math.Round(100 * Math.Abs(p)); return n == 0 ? "centre" : (p < 0 ? "G " : "D ") + n; }

    int X(long trame) { return Marge + (int)(mixeur == null ? 0 : trame * (double)Largeur / mixeur.Longueur); }
    long Trame(int x) { return mixeur == null ? 0 : (long)(Math.Max(0, Math.Min(Largeur, x - Marge)) * (double)mixeur.Longueur / Largeur); }

    public void PlacerTete(long t)
    {
        if (teteGlissee >= 0) return;
        int a = X(tete), b = X(t);
        tete = t;
        if (a == b) return;
        Invalidate(new Rectangle(a - 2, 0, 5, Height));
        Invalidate(new Rectangle(b - 2, 0, 5, Height));
    }

    // ---- mouse

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        Focus();
        if (mixeur == null || e.Button != MouseButtons.Left) return;
        if (e.X >= Marge) { teteGlissee = Trame(e.X); OnMouseMove(e); return; }
        int i = e.Y < Regle ? -1 : (e.Y - Regle + defil.Value) / Rang;
        if (i < 0 || i >= pistes.Count) return;
        var p = pistes[i];
        var l = Ligne(i);
        if (BoutonX(l).Contains(e.Location)) { var r = Retirer; if (r != null) r(p); return; }
        if (BoutonM(l).Contains(e.Location)) p.Muet = !p.Muet;
        else if (BoutonS(l).Contains(e.Location))
        {
            bool seul = (ModifierKeys & Keys.Control) != 0;
            if (seul) foreach (var q in pistes) if (q != p) q.Solo = false;
            p.Solo = seul || !p.Solo;
        }
        else if (Rectangle.Inflate(Volume(l), 6, 3).Contains(e.Location)) Prendre(p, Prise.Volume, e);
        else if (Rectangle.Inflate(Pan(l), 6, 3).Contains(e.Location)) Prendre(p, Prise.Pan, e);
        else return;
        Invalidate();
    }

    void Prendre(PisteAudio p, Prise quoi, MouseEventArgs e)
    {
        if (e.Clicks == 2) { if (quoi == Prise.Volume) p.Decibels = 0f; else p.Pan = 0f; return; }
        tenue = p;
        prise = quoi;
        OnMouseMove(e);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (tenue != null)
        {
            var z = prise == Prise.Volume ? Volume(new Rectangle()) : Pan(new Rectangle());
            float x = (e.X - z.X) / (float)z.Width;
            if (prise == Prise.Volume) { float db = VersDb(x); tenue.Decibels = Math.Abs(db) < 0.8f ? 0f : db; }
            else { float p = Math.Max(-1f, Math.Min(1f, 2 * x - 1)); tenue.Pan = Math.Abs(p) < 0.08f ? 0f : p; }
            Invalidate(new Rectangle(0, 0, Marge, Height));
        }
        else if (teteGlissee >= 0) { teteGlissee = Trame(e.X); Invalidate(); }
        else Aider(e.Location);
    }

    void Aider(Point p)
    {
        int i = p.Y < Regle || p.X >= Marge ? -1 : (p.Y - Regle + defil.Value) / Rang;
        var t = "";
        if (i >= 0 && i < pistes.Count)
        {
            var l = Ligne(i);
            t = BoutonX(l).Contains(p) ? "Retirer cette piste du mixage (le fichier n'est pas supprimé)" : BoutonM(l).Contains(p) ? "Muet" : BoutonS(l).Contains(p) ? "Solo (Ctrl+clic : solo exclusif)"
                : Volume(l).Contains(p) ? "Volume (double-clic : 0 dB)" : Pan(l).Contains(p) ? "Gauche ou droite (double-clic : centre)" : "";
        }
        if (t != aide) { aide = t; bulle.SetToolTip(this, t); }
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        tenue = null;
        prise = Prise.Rien;
        if (teteGlissee < 0) return;
        tete = teteGlissee;
        teteGlissee = -1;
        var d = Deplacer; if (d != null) d(tete);
        Invalidate();
    }

    // ---- drawing

    public static Color Teinte(int i)
    {
        // well separated hues, same visual weight
        double h = (210 + i * 137.508) % 360 / 60, s = Theme.Sombre ? 0.55 : 0.70, v = Theme.Sombre ? 0.92 : 0.72;
        double c = v * s, x = c * (1 - Math.Abs(h % 2 - 1)), m = v - c;
        var r = h < 1 ? new[] { c, x, 0 } : h < 2 ? new[] { x, c, 0 } : h < 3 ? new[] { 0, c, x } : h < 4 ? new[] { 0, x, c } : h < 5 ? new[] { x, 0, c } : new[] { c, 0, x };
        return Color.FromArgb((int)(255 * (r[0] + m)), (int)(255 * (r[1] + m)), (int)(255 * (r[2] + m)));
    }

    public static string Temps(double s) { return (int)s / 60 + ":" + ((int)s % 60).ToString("00"); }

    /// <summary>Time ruler, shared with the map of the song.</summary>
    public static void Graduer(Graphics g, Font police, float k, Mixeur mixeur, int marge, int largeur, int regle, int w, int h)
    {
        using (var bord = new Pen(Theme.Bord))
        using (var f = new SolidBrush(Theme.Fond))
        {
            g.FillRectangle(f, 0, 0, w, regle);
            double duree = mixeur.Longueur / (double)mixeur.Taux, pas = new[] { 1.0, 2, 5, 10, 15, 30, 60, 120, 300, 600, 1800 }.FirstOrDefault(q => q / duree * largeur > 70 * k);
            if (pas == 0) pas = 3600;
            for (double t = 0; t < duree; t += pas)
            {
                int x = marge + (int)(t / duree * largeur);
                g.DrawLine(bord, x, regle / 2, x, regle);
                TextRenderer.DrawText(g, Temps(t), police, new Point(x + 2, (int)(2 * k)), Theme.Attenue, TextFormatFlags.NoPadding);
            }
            g.DrawLine(bord, 0, regle, w, regle);
            g.DrawLine(bord, marge - 1, 0, marge - 1, h);
        }
    }

    /// <summary>Waveform picture of a track, written straight into pixels: much faster than one drawing call per column.</summary>
    Bitmap Onde(PisteAudio p, Color teinte)
    {
        int w = Largeur, h = Rang - 1, couleur = teinte.ToArgb(), fond = Theme.Surface.ToArgb();
        Image i;
        if (images.TryGetValue(p, out i) && i.Largeur == w && i.Hauteur == h && i.Couleur == (couleur ^ fond) && i.Echelle == echelle) return i.Bitmap;
        if (i != null) i.Bitmap.Dispose();
        var pixels = new int[w * h];
        for (int k = 0; k < pixels.Length; k++) pixels[k] = fond;
        int centre = h / 2, max = (int)(Rang * 0.42);
        for (int x = 0; x < w; x++)
        {
            int a = (int)((long)x * PisteAudio.Tranches / w), z = Math.Min(PisteAudio.Tranches, Math.Max(a + 1, (int)((long)(x + 1) * PisteAudio.Tranches / w)));
            float c = 0f;
            for (int k = a; k < z; k++) if (p.Cretes[k] > c) c = p.Cretes[k];
            int d = Math.Min(centre, (int)(Math.Min(1f, c * echelle) * max));
            for (int y = Math.Max(0, centre - d); y <= centre + d && y < h; y++) pixels[y * w + x] = couleur;
        }
        var b = new Bitmap(w, h, PixelFormat.Format32bppPArgb);
        var v = b.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format32bppPArgb);
        for (int y = 0; y < h; y++) Marshal.Copy(pixels, y * w, new IntPtr(v.Scan0.ToInt64() + (long)y * v.Stride), w);
        b.UnlockBits(v);
        images[p] = new Image { Bitmap = b, Largeur = w, Hauteur = h, Couleur = couleur ^ fond, Echelle = echelle };
        return b;
    }

    void Bouton(Graphics g, Rectangle r, string t, bool actif, Color couleur)
    {
        using (var f = new SolidBrush(actif ? couleur : Theme.Surface)) g.FillRectangle(f, r);
        using (var p = new Pen(actif ? couleur : Theme.Bord)) g.DrawRectangle(p, r);
        TextRenderer.DrawText(g, t, Font, r, actif ? (Theme.Sombre ? Theme.Fond : Color.White) : Theme.Texte, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
    }

    /// <summary>Slider filled from `origine` to `valeur`, both between 0 and 1.</summary>
    void Curseur(Graphics g, Rectangle z, float origine, float valeur, bool vif)
    {
        int y = z.Y + z.Height / 2, e = Math.Max(1, (int)(1.6f * K)), o = z.X + (int)(origine * z.Width), v = z.X + (int)(valeur * z.Width);
        using (var b = new SolidBrush(Theme.Bord))
        {
            g.FillRectangle(b, z.X, y - e, z.Width, 2 * e);
            if (origine > 0f) g.FillRectangle(b, o - e, y - (int)(5 * K), 2 * e, (int)(10 * K));
        }
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var b = new SolidBrush(vif ? Theme.Accent : Theme.Attenue))
        {
            g.FillRectangle(b, Math.Min(o, v), y - e, Math.Abs(v - o), 2 * e);
            g.FillEllipse(b, v - 6 * K, y - 6 * K, 12 * K, 12 * K);
        }
        g.SmoothingMode = SmoothingMode.Default;
    }

    void Texte(Graphics g, string t, Rectangle r, Color c)
    {
        TextRenderer.DrawText(g, t, Font, r, c, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
    }

    void EnTete(Graphics g, Rectangle l, PisteAudio p, bool entendue, Color teinte)
    {
        using (var b = new SolidBrush(Theme.Fond)) g.FillRectangle(b, 0, l.Y, Marge, Rang);
        using (var b = new SolidBrush(teinte)) g.FillRectangle(b, 0, l.Y + 1, (int)(4 * K), Rang - 1);
        var x = BoutonX(l);
        Texte(g, p.Nom, new Rectangle((int)(8 * K), l.Y + (int)(3 * K), x.X - (int)(12 * K), (int)(20 * K)), entendue ? Theme.Texte : Theme.Attenue);
        TextRenderer.DrawText(g, "×", Font, x, Theme.Attenue, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
        Bouton(g, BoutonM(l), "M", p.Muet, Theme.Erreur);
        Bouton(g, BoutonS(l), "S", p.Solo, Theme.Alerte);
        Rectangle v = Volume(l), n = Pan(l);
        Curseur(g, v, 0f, DepuisDb(p.Decibels), entendue);
        Texte(g, p.Decibels <= -99f ? "-∞ dB" : p.Decibels.ToString("+0.0;-0.0;0.0") + " dB", new Rectangle(v.Right + (int)(9 * K), v.Y, (int)(56 * K), v.Height), Theme.Attenue);
        Curseur(g, n, 0.5f, (p.Pan + 1) / 2, entendue);
        Texte(g, TextePan(p.Pan), new Rectangle(n.Right + (int)(9 * K), n.Y, Marge - n.Right - (int)(10 * K), n.Height), Theme.Attenue);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Theme.Surface);
        if (mixeur == null) return;
        bool unSolo = Mixeur.UnSolo(pistes);
        var zone = e.ClipRectangle;
        int x0 = Math.Max(Marge, zone.Left), x1 = Math.Min(Marge + Largeur, zone.Right);
        g.InterpolationMode = InterpolationMode.NearestNeighbor;
        g.PixelOffsetMode = PixelOffsetMode.Half;
        using (var bord = new Pen(Theme.Bord))
        {
            for (int i = 0; i < pistes.Count; i++)
            {
                var l = Ligne(i);
                if (l.Bottom < zone.Top || l.Top > zone.Bottom) continue;
                bool entendue = Mixeur.Audible(pistes[i], unSolo);
                var teinte = entendue ? Teinte(i) : Theme.Bord;
                if (zone.Left < Marge) EnTete(g, l, pistes[i], entendue, teinte);
                if (x1 > x0)
                {
                    var onde = Onde(pistes[i], teinte);
                    g.DrawImage(onde, new Rectangle(x0, l.Y + 1, x1 - x0, onde.Height), x0 - Marge, 0, x1 - x0, onde.Height, GraphicsUnit.Pixel);
                }
                g.DrawLine(bord, 0, l.Bottom, Marge + Largeur, l.Bottom);
            }

        }
        Graduer(g, Font, K, mixeur, Marge, Largeur, Regle, Width, Height);      // last, so that scrolled rows pass under it
        if (pistes.Count == 0) TextRenderer.DrawText(g, "Toutes les pistes sont masquées ou retirées.", Font, new Point((int)(12 * K), Regle + (int)(12 * K)), Theme.Attenue);
        int xt = X(teteGlissee >= 0 ? teteGlissee : tete);
        using (var b = new SolidBrush(Theme.Accent)) g.FillRectangle(b, xt - 1, 0, 2, Height);
    }
}
