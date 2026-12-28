using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

/// <summary>Map of the song: one coloured strip per instrument, bright where it plays. A click goes there.</summary>
class VueCarte : Control
{
    readonly VScrollBar defil = new VScrollBar { Dock = DockStyle.Right, Visible = false };
    readonly ToolTip bulle = new ToolTip { UseAnimation = false, UseFading = false };
    List<PisteAudio> pistes = new List<PisteAudio>();
    Mixeur mixeur;
    Bitmap image;
    string cleImage = "", aide = "", joues = "";
    long tete;
    bool glisse;
    public event Action<long> Deplacer;
    public event Action Change;         // mute or solo changed here

    float K { get { return Font.Height / 16f; } }
    int Regle { get { return (int)(24 * K); } }
    int Marge { get { return (int)(190 * K); } }
    int Largeur { get { return Math.Max(10, ClientSize.Width - Marge - (defil.Visible ? defil.Width : 0) - 4); } }
    int Rang { get { return pistes.Count == 0 ? 1 : Math.Max((int)(19 * K), Math.Min((int)(44 * K), (ClientSize.Height - Regle) / pistes.Count)); } }

    public VueCarte()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        Controls.Add(defil);
        defil.ValueChanged += (s, e) => Invalidate();
    }

    public void Montrer(List<PisteAudio> liste, Mixeur m)
    {
        if (m != mixeur) { tete = 0; defil.Value = 0; }
        pistes = liste;
        mixeur = m;
        cleImage = "";
        Ajuster();
        Invalidate();
    }

    void Ajuster()
    {
        int total = pistes.Count * Rang, visible = Math.Max(1, ClientSize.Height - Regle);
        defil.Maximum = Math.Max(0, total - 1);
        defil.LargeChange = visible;
        defil.SmallChange = Rang;
        defil.Visible = total > visible;
        if (defil.Value > Math.Max(0, total - visible)) defil.Value = Math.Max(0, total - visible);
    }

    protected override void OnResize(EventArgs e) { base.OnResize(e); Ajuster(); }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        if (defil.Visible) defil.Value = Math.Max(0, Math.Min(Math.Max(0, pistes.Count * Rang - (ClientSize.Height - Regle)), defil.Value - Math.Sign(e.Delta) * 2 * Rang));
    }

    int X(long t) { return Marge + (int)(mixeur == null ? 0 : t * (double)Largeur / mixeur.Longueur); }
    long Trame(int x) { return mixeur == null ? 0 : (long)(Math.Max(0, Math.Min(Largeur, x - Marge)) * (double)mixeur.Longueur / Largeur); }
    int Indice(int y) { int i = y < Regle ? -1 : (y - Regle + defil.Value) / Rang; return i < pistes.Count ? i : -1; }

    /// <summary>Loudness that counts as "full": the track's own peak, but never brighten the faint noise of a silent track.</summary>
    static float Reference(PisteAudio p, float max) { return Math.Max(p.Cretes.Max(), 0.12f * max); }

    public static bool Joue(PisteAudio p, long position, long longueur, float max) { return p.Niveau(position, longueur) > 0.07f * Reference(p, max); }

    float Max { get { return pistes.Count == 0 ? 0f : pistes.Max(p => p.Cretes.Max()); } }

    public void PlacerTete(long t)
    {
        if (glisse) return;
        int a = X(tete), b = X(t);
        tete = t;
        if (!Visible || mixeur == null) return;
        if (a != b) { Invalidate(new Rectangle(a - 2, 0, 5, Height)); Invalidate(new Rectangle(b - 2, 0, 5, Height)); }
        float max = Max;
        var j = string.Concat(pistes.Select(p => Joue(p, t, mixeur.Longueur, max) ? '1' : '0'));
        if (j != joues) { joues = j; Invalidate(new Rectangle(0, 0, Marge, Height)); }
    }

    // ---- mouse

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        Focus();
        if (mixeur == null) return;
        if (e.X >= Marge) { if (e.Button == MouseButtons.Left) { glisse = true; tete = Trame(e.X); Invalidate(); } return; }
        int i = Indice(e.Y);
        if (i < 0) return;
        if (e.Button == MouseButtons.Left) pistes[i].Muet = !pistes[i].Muet;
        else if (e.Button == MouseButtons.Right) pistes[i].Solo = !pistes[i].Solo;
        Invalidate();
        var c = Change; if (c != null) c();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (glisse) { tete = Trame(e.X); Invalidate(); return; }
        int i = Indice(e.Y);
        var t = i < 0 || mixeur == null ? "" : e.X < Marge ? "Clic : muet.  Clic droit : solo." : pistes[i].Nom + "  " + VuePistes.Temps(Trame(e.X) / (double)mixeur.Taux);
        if (t != aide) { aide = t; bulle.SetToolTip(this, t); }
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (!glisse) return;
        glisse = false;
        var d = Deplacer; if (d != null) d(tete);
        Invalidate();
    }

    // ---- drawing

    /// <summary>All strips in one picture, redrawn only when something visible in it changes.</summary>
    void Peindre(bool unSolo)
    {
        int w = Largeur, r = Rang, h = Math.Max(1, r * pistes.Count), fond = Theme.Surface.ToArgb();
        var cle = w + "/" + r + "/" + fond + "/" + string.Concat(pistes.Select(p => Mixeur.Audible(p, unSolo) ? '1' : '0'));
        if (cle == cleImage) return;
        cleImage = cle;
        if (image != null) image.Dispose();
        image = new Bitmap(w, h, PixelFormat.Format32bppPArgb);
        float max = Max;
        var ligne = new int[w];
        var vide = Enumerable.Repeat(fond, w).ToArray();
        var v = image.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format32bppPArgb);
        int marge = Math.Max(1, r / 8), autour = PisteAudio.Tranche(0.2, mixeur.Taux, mixeur.Longueur);     // wide enough to join the beats of a short song
        for (int i = 0; i < pistes.Count; i++)
        {
            var p = pistes[i];
            var c = Mixeur.Audible(p, unSolo) ? VuePistes.Teinte(i) : Theme.Attenue;
            float reference = Reference(p, max);
            for (int x = 0; x < w; x++)
            {
                int a = (int)((long)x * PisteAudio.Tranches / w), z = Math.Min(PisteAudio.Tranches, Math.Max(a + 1, (int)((long)(x + 1) * PisteAudio.Tranches / w)));
                float n = 0f;
                for (int k = Math.Max(0, a - autour); k < Math.Min(PisteAudio.Tranches, z + autour); k++) if (p.Cretes[k] > n) n = p.Cretes[k];
                n /= reference;
                float f = n < 0.07f ? 0.06f : 0.30f + 0.70f * (float)Math.Sqrt(Math.Min(1f, n));
                ligne[x] = Color.FromArgb((int)(Theme.Surface.R + f * (c.R - Theme.Surface.R)), (int)(Theme.Surface.G + f * (c.G - Theme.Surface.G)), (int)(Theme.Surface.B + f * (c.B - Theme.Surface.B))).ToArgb();
            }
            for (int y = 0; y < r; y++) Marshal.Copy(y < marge || y >= r - marge ? vide : ligne, 0, new IntPtr(v.Scan0.ToInt64() + (long)(i * r + y) * v.Stride), w);
        }
        image.UnlockBits(v);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Theme.Surface);
        if (mixeur == null) return;
        bool unSolo = Mixeur.UnSolo(pistes);
        Peindre(unSolo);
        int haut = Regle - defil.Value, r = Rang;
        float max = Max;
        if (pistes.Count > 0)
        {
            g.InterpolationMode = InterpolationMode.NearestNeighbor;
            g.PixelOffsetMode = PixelOffsetMode.Half;
            var z = Rectangle.Intersect(e.ClipRectangle, new Rectangle(Marge, haut, image.Width, image.Height));
            if (z.Width > 0 && z.Height > 0) g.DrawImage(image, z, z.X - Marge, z.Y - haut, z.Width, z.Height, GraphicsUnit.Pixel);
        }
        if (e.ClipRectangle.Left < Marge)
        {
            using (var f = new SolidBrush(Theme.Fond)) g.FillRectangle(f, 0, 0, Marge, Height);
            using (var gras = new Font(Font, FontStyle.Bold))
                for (int i = 0; i < pistes.Count; i++)
                {
                    var p = pistes[i];
                    int y = haut + i * r;
                    if (y > Height || y + r < Regle) continue;
                    bool entendue = Mixeur.Audible(p, unSolo), joue = entendue && Joue(p, tete, mixeur.Longueur, max);
                    var teinte = entendue ? VuePistes.Teinte(i) : Theme.Bord;
                    // the light is full while the instrument plays, an empty ring otherwise
                    float d = Math.Min(11 * K, r * 0.55f), cx = 12 * K, cy = y + r / 2f;
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    using (var b = new SolidBrush(teinte)) if (joue) g.FillEllipse(b, cx - d / 2, cy - d / 2, d, d);
                    using (var c = new Pen(teinte, 1.4f * K)) g.DrawEllipse(c, cx - d / 2, cy - d / 2, d, d);
                    g.SmoothingMode = SmoothingMode.Default;
                    TextRenderer.DrawText(g, p.Nom + (p.Solo ? "  (solo)" : p.Muet && !unSolo ? "  (muet)" : ""), joue ? gras : Font, new Rectangle((int)(24 * K), y, Marge - (int)(28 * K), r), entendue ? Theme.Texte : Theme.Attenue,
                        TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
                }
        }
        VuePistes.Graduer(g, Font, K, mixeur, Marge, Largeur, Regle, Width, Height);
        if (pistes.Count == 0) TextRenderer.DrawText(g, "Toutes les pistes sont masquées ou retirées.", Font, new Point((int)(12 * K), Regle + (int)(12 * K)), Theme.Attenue);
        using (var b = new SolidBrush(Theme.Accent)) g.FillRectangle(b, X(tete) - 1, 0, 2, Height);
    }
}
