using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

/// <summary>Band that shows who does the work: green for the graphics card, red for the processor, with live gauges.</summary>
class Voyant : Control
{
    public enum Etats { Inconnu, Bon, Attention, Mauvais }

    Etats etat;
    string titre = "", detail = "";
    double? gpu, vram, vramTotal, cpu;

    public Voyant()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        SetStyle(ControlStyles.Selectable, false);
    }

    public Etats Etat { get { return etat; } }

    public void Montrer(Etats e, string t, string d)
    {
        if (e == etat && t == titre && d == detail) return;
        etat = e; titre = t; detail = d;
        AccessibleName = Pastille + ". " + t + " " + d;
        Invalidate();
    }

    public void Mesurer(double? g, double? v, double? total, double? c)
    {
        gpu = g; vram = v; vramTotal = total; cpu = c;
        Invalidate();
    }

    string Pastille { get { return etat == Etats.Mauvais ? "CPU" : etat == Etats.Inconnu ? "?" : "GPU"; } }

    Color Couleur { get { return etat == Etats.Bon ? Theme.Succes : etat == Etats.Attention ? Theme.Alerte : etat == Etats.Mauvais ? Theme.Erreur : Theme.Attenue; } }

    static GraphicsPath Arrondi(RectangleF r, float d)
    {
        var p = new GraphicsPath();
        d = Math.Max(1, Math.Min(d, Math.Min(r.Width, r.Height)));
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        float k = g.DpiX / 96f;
        int marge = (int)(8 * k), h = Height;
        var couleur = Couleur;
        using (var fond = new SolidBrush(Theme.Surface))
        using (var bord = new Pen(couleur, 1.5f * k))
        using (var forme = Arrondi(new RectangleF(k, k, Width - 2 * k - 1, h - 2 * k - 1), 10 * k))
        {
            g.FillPath(fond, forme);
            g.DrawPath(bord, forme);
        }
        // the badge says it in words too: colour alone is not enough
        var pastille = new Rectangle(marge, marge, (int)(84 * k), h - 2 * marge);
        using (var plein = new SolidBrush(couleur))
        using (var forme = Arrondi(pastille, 8 * k)) g.FillPath(plein, forme);
        var encre = Theme.Sombre ? Theme.Fond : Color.White;
        using (var grand = new Font(Font.FontFamily, Font.Size * 1.55f, FontStyle.Bold))
        using (var gras = new Font(Font, FontStyle.Bold))
        {
            string mot = etat == Etats.Bon ? "OK" : etat == Etats.Attention ? "À surveiller" : etat == Etats.Mauvais ? "Pas OK" : "";
            const TextFormatFlags centre = TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine;
            int hautGrand = grand.Height, bloc = hautGrand + (mot == "" ? 0 : Font.Height), y = pastille.Y + (pastille.Height - bloc) / 2;
            TextRenderer.DrawText(g, Pastille, grand, new Rectangle(pastille.X, y, pastille.Width, hautGrand), encre, centre);
            if (mot != "") TextRenderer.DrawText(g, mot, Font, new Rectangle(pastille.X, y + hautGrand, pastille.Width, Font.Height), encre, centre);

            bool jauges = gpu != null || vram != null || cpu != null;
            int large = (int)(118 * k), ecart = (int)(14 * k), droite = Width - marge - (int)(4 * k);
            if (jauges)
            {
                droite -= large;
                Jauge(g, k, new Rectangle(droite, 0, large, h), "Processeur", cpu, 100, cpu == null ? "-" : Math.Round(cpu.Value) + " %", etat == Etats.Mauvais ? Theme.Erreur : Theme.Attenue);
                droite -= large + ecart;
                Jauge(g, k, new Rectangle(droite, 0, large, h), "Mémoire vidéo", vram, vramTotal ?? 1, vram == null ? "-" : vram.Value.ToString("0.0") + " / " + Math.Round(vramTotal ?? 0) + " Go", etat == Etats.Attention ? Theme.Alerte : Theme.Succes);
                droite -= large + ecart;
                Jauge(g, k, new Rectangle(droite, 0, large, h), "Carte graphique", gpu, 100, gpu == null ? "-" : Math.Round(gpu.Value) + " %", etat == Etats.Attention ? Theme.Alerte : Theme.Succes);
                droite -= ecart;
            }
            int x = pastille.Right + (int)(12 * k), largeur = Math.Max(10, droite - x);
            const TextFormatFlags bloc2 = TextFormatFlags.WordBreak | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix;
            int hTitre = Math.Min(2 * gras.Height, TextRenderer.MeasureText(g, titre, gras, new Size(largeur, 1000), bloc2).Height);
            int hDetail = detail == "" ? 0 : Math.Min(h - 2 * marge - hTitre, TextRenderer.MeasureText(g, detail, Font, new Size(largeur, 1000), bloc2).Height);
            int haut = (h - hTitre - hDetail) / 2;
            TextRenderer.DrawText(g, titre, gras, new Rectangle(x, haut, largeur, hTitre), etat == Etats.Inconnu ? Theme.Texte : couleur, bloc2);
            if (hDetail > 0) TextRenderer.DrawText(g, detail, Font, new Rectangle(x, haut + hTitre, largeur, hDetail), Theme.Texte, bloc2);
        }
    }

    void Jauge(Graphics g, float k, Rectangle zone, string nom, double? valeur, double maximum, string texte, Color couleur)
    {
        int haut = (int)(9 * k), y = (zone.Height - 2 * Font.Height - haut - (int)(3 * k)) / 2;
        const TextFormatFlags f = TextFormatFlags.NoPadding | TextFormatFlags.SingleLine;
        TextRenderer.DrawText(g, nom, Font, new Point(zone.X, y), Theme.Attenue, f);
        TextRenderer.DrawText(g, texte, Font, new Point(zone.X, y + Font.Height), Theme.Texte, f);
        var barre = new RectangleF(zone.X, y + 2 * Font.Height + 3 * k, zone.Width, haut);
        using (var fond = new SolidBrush(Theme.Fond))
        using (var bord = new Pen(Theme.Bord))
        using (var forme = Arrondi(barre, haut)) { g.FillPath(fond, forme); g.DrawPath(bord, forme); }
        float part = (float)Math.Max(0, Math.Min(1, (valeur ?? 0) / Math.Max(maximum, 1e-6)));
        if (part <= 0.01f) return;
        using (var plein = new SolidBrush(couleur))
        using (var forme = Arrondi(new RectangleF(barre.X, barre.Y, Math.Max(haut, barre.Width * part), haut), haut)) g.FillPath(plein, forme);
    }
}
