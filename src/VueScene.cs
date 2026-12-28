using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;

/// <summary>Stage seen from above, listener at the bottom. Dragging an instrument places it left or right, near or far.</summary>
class VueScene : Control
{
    const double Ouverture = 62 * Math.PI / 180;    // half angle of the stage
    const double Proche = 0.34;                     // radius of the front row, 1 being the back wall

    readonly ToolTip bulle = new ToolTip { UseAnimation = false, UseFading = false };
    List<PisteAudio> pistes = new List<PisteAudio>();
    Mixeur mixeur;
    PisteAudio tenue;
    Point depart;
    bool bouge;
    float max;
    string aide = "";
    readonly Dictionary<PisteAudio, float> lueurs = new Dictionary<PisteAudio, float>();

    /// <summary>The placement is heard. Otherwise the instruments only show where they would stand.</summary>
    public bool Active;
    public event Action Activer, Change;
    public event Action<string> Dire;

    float K { get { return Font.Height / 16f; } }

    public VueScene()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
    }

    public void Montrer(List<PisteAudio> liste, Mixeur m)
    {
        pistes = liste;
        mixeur = m;
        tenue = null;
        lueurs.Clear();
        max = liste.Count == 0 ? 0f : liste.Max(p => p.Cretes.Max());
        Invalidate();
    }

    public void PlacerTete(long t)
    {
        if (!Visible || mixeur == null) return;
        bool unSolo = Mixeur.UnSolo(pistes), change = false;
        foreach (var p in pistes)
        {
            float vise = mixeur.Joue && Mixeur.Audible(p, unSolo) ? Math.Min(1f, p.Niveau(t, mixeur.Longueur) / Math.Max(p.Cretes.Max(), 0.12f * max)) : 0f, l;
            lueurs.TryGetValue(p, out l);
            float n = vise > l || !mixeur.Joue ? vise : l + 0.25f * (vise - l);     // lights up at once, fades out
            if (Math.Abs(n - l) > 0.01f) { lueurs[p] = n; change = true; }
        }
        if (change) Invalidate();
    }

    // ---- usual places: pop band and symphony orchestra

    static readonly Dictionary<string, float[]> Places = Lire(
        "vocals 0 0;lead-vocal 0 0;vocal 0 .05;back-vocal .3 .3;drums 0 .7;bass -.28 .45;piano -.62 .3;keys .62 .3;ac_guitar -.42 .1;acoustic-guitar -.42 .1;"
        + "e_guitar .42 .1;electric-guitar .42 .1;guitar .35 .1;wind .34 .55;strings -.75 .6;pitched_perc -.4 .85;sitar .8 .62;sfx .72 .95;"
        + "violin -.72 .08;bowed_strings -.5 .05;viola .3 .1;cello .62 .08;double-bass .92 .35;harp -.95 .4;"
        + "flute -.2 .38;oboe .18 .38;clarinet -.2 .55;bassoon .18 .55;saxophone -.52 .5;woodwind 0 .42;"
        + "french-horn -.5 .72;trumpet .15 .74;trombone .48 .74;tuba .76 .7;brass .45 .68;"
        + "percussion -.2 .95;timpani .12 .95;kick 0 .8;snare .1 .75;toms -.12 .75;hh .22 .8;glockenspiel -.5 .95;marimba -.7 .9;bells .5 .95;organ 0 1;synth .8 .4;digital-piano -.8 .3");

    static Dictionary<string, float[]> Lire(string t)
    {
        var c = System.Globalization.CultureInfo.InvariantCulture;
        return t.Split(';').Select(x => x.Split(' ')).ToDictionary(x => x[0], x => new[] { float.Parse(x[1], c), float.Parse(x[2], c) });
    }

    /// <summary>Give every track its usual place, then push apart those that would overlap.</summary>
    public static void Installer(List<PisteAudio> toutes)
    {
        int n = 0;
        foreach (var p in toutes)
        {
            float[] q;
            if (!Places.TryGetValue(p.Id, out q)) { q = new[] { (n % 2 == 0 ? -1 : 1) * (0.25f + 0.17f * (n / 2 % 5)), 0.5f + 0.1f * (n % 4) }; n++; }
            p.ScenePan = q[0];
            p.SceneRecul = q[1];
        }
        var visibles = toutes.Where(p => !p.Cachee && !p.Retiree).ToList();
        for (int tour = 0; tour < 60; tour++)
            for (int i = 0; i < visibles.Count; i++)
                for (int j = i + 1; j < visibles.Count; j++)
                {
                    PisteAudio a = visibles[i], b = visibles[j];
                    float dx = (b.ScenePan - a.ScenePan) * (0.55f + 0.6f * (a.SceneRecul + b.SceneRecul) / 2), dy = b.SceneRecul - a.SceneRecul, d = (float)Math.Sqrt(dx * dx + dy * dy);
                    if (d >= 0.21f) continue;
                    if (d < 0.001f) { dx = 0.7f; dy = 0.7f; d = 1f; }
                    float f = 0.25f * (0.21f - Math.Min(d, 0.2f)) / d;
                    Pousser(a, -dx * f, -dy * f);
                    Pousser(b, dx * f, dy * f);
                }
    }

    static void Pousser(PisteAudio p, float dx, float dy)
    {
        p.ScenePan = Math.Max(-1f, Math.Min(1f, p.ScenePan + dx));
        p.SceneRecul = Math.Max(0f, Math.Min(1f, p.SceneRecul + dy));
    }

    // ---- geometry

    float Pan(PisteAudio p) { return Active ? p.Pan : p.ScenePan; }
    float Recul(PisteAudio p) { return Active ? p.Recul : p.SceneRecul; }
    float Rx { get { return (float)((Width / 2f - 46 * K) / Math.Sin(Ouverture)); } }
    float Ry { get { return Height - 74 * K; } }
    PointF Pied { get { return new PointF(Width / 2f, Height - 26 * K); } }

    PointF Lieu(double pan, double recul)
    {
        double a = pan * Ouverture, r = Proche + recul * (0.93 - Proche);
        return new PointF((float)(Pied.X + Math.Sin(a) * r * Rx), (float)(Pied.Y - Math.Cos(a) * r * Ry));
    }

    float Rayon { get { return Math.Max(12 * K, Math.Min(21 * K, Math.Min(Width, 1.8f * Height) / 32f)); } }

    PisteAudio Sous(Point s)
    {
        return pistes.OrderBy(Recul).FirstOrDefault(p => { var l = Lieu(Pan(p), Recul(p)); double x = s.X - l.X, y = s.Y - l.Y, r = Rayon + 4 * K; return x * x + y * y < r * r; });
    }

    // ---- mouse

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        Focus();
        if (mixeur == null) return;
        var p = Sous(e.Location);
        if (p == null) return;
        if (e.Button == MouseButtons.Right) { p.Solo = !p.Solo; Signaler(); }
        else if (e.Button == MouseButtons.Left) { tenue = p; depart = e.Location; bouge = false; }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (tenue == null)
        {
            var p = mixeur == null ? null : Sous(e.Location);
            Cursor = p == null ? Cursors.Default : Cursors.Hand;
            var t = p == null ? "" : p.Nom + "\nGlisser : déplacer.  Clic : muet.  Clic droit : solo.";
            if (t != aide) { aide = t; bulle.SetToolTip(this, t); }
            return;
        }
        if (!bouge && Math.Abs(e.X - depart.X) + Math.Abs(e.Y - depart.Y) < 5 * K) return;
        if (!bouge) { bouge = true; bulle.SetToolTip(this, aide = ""); }
        if (!Active) { var a = Activer; if (a != null) a(); }
        double x = (e.X - Pied.X) / Rx, y = Math.Max(0, (Pied.Y - e.Y) / Ry);
        float pan = (float)Math.Max(-1, Math.Min(1, Math.Atan2(x, y) / Ouverture));
        tenue.Pan = Math.Abs(pan) < 0.04f ? 0f : pan;
        tenue.Recul = (float)Math.Max(0, Math.Min(1, (Math.Sqrt(x * x + y * y) - Proche) / (0.93 - Proche)));
        int n = (int)Math.Round(100 * Math.Abs(tenue.Pan)), d = (int)Math.Round(100 * tenue.Recul);
        var dire = Dire;
        if (dire != null) dire(tenue.Nom + " : " + (n == 0 ? "au centre" : (tenue.Pan < 0 ? "à gauche " : "à droite ") + n + " %") + ", " + (d < 5 ? "tout près" : "éloignement " + d + " %"));
        Invalidate();
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (tenue == null) return;
        if (!bouge) { tenue.Muet = !tenue.Muet; Signaler(); }
        tenue = null;
        Invalidate();
    }

    void Signaler() { Invalidate(); var c = Change; if (c != null) c(); }

    // ---- drawing

    static Color Meler(Color a, Color b, float f) { return Color.FromArgb((int)(a.R + f * (b.R - a.R)), (int)(a.G + f * (b.G - a.G)), (int)(a.B + f * (b.B - a.B))); }

    PointF[] Arc(double recul, double depuis, double vers)
    {
        return Enumerable.Range(0, 41).Select(i => Lieu(depuis + (vers - depuis) * i / 40, recul)).ToArray();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Theme.Surface);
        if (mixeur == null) return;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        const TextFormatFlags centre = TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine;

        // the floor, in three steps, lighter at the front
        for (int i = 2; i >= 0; i--)
        {
            double loin = i == 2 ? 1.1 : (i + 1) * 0.36, pres = i == 0 ? -0.13 : i * 0.36;
            using (var f = new SolidBrush(Meler(Theme.Surface, Theme.Fond, 0.45f + 0.25f * i)))
                g.FillPolygon(f, Arc(loin, -1.09, 1.09).Concat(Arc(pres, 1.09, -1.09)).ToArray());
        }
        using (var bord = new Pen(Theme.Bord, K))
        {
            for (int i = 0; i < 4; i++) g.DrawLines(bord, Arc(i == 0 ? -0.13 : i == 3 ? 1.1 : i * 0.36, -1.09, 1.09));
            g.DrawLine(bord, Lieu(-1.09, -0.13), Lieu(-1.09, 1.1));
            g.DrawLine(bord, Lieu(1.09, -0.13), Lieu(1.09, 1.1));
            bord.DashStyle = DashStyle.Dot;
            g.DrawLine(bord, Lieu(0, -0.13), Lieu(0, 1.1));
        }
        var fond = Lieu(0, 1.1);
        TextRenderer.DrawText(g, "Fond de la scène", Font, new Rectangle((int)(fond.X - 100 * K), (int)(fond.Y - 19 * K), (int)(200 * K), (int)(18 * K)), Theme.Attenue, centre);
        TextRenderer.DrawText(g, "Gauche", Font, new Point((int)(10 * K), (int)(Height - 44 * K)), Theme.Attenue);
        TextRenderer.DrawText(g, "Droite", Font, new Rectangle((int)(Width - 90 * K), (int)(Height - 44 * K), (int)(80 * K), (int)(20 * K)), Theme.Attenue, TextFormatFlags.Right);

        // the listener
        using (var b = new SolidBrush(Theme.Attenue))
        {
            g.FillEllipse(b, Pied.X - 9 * K, Pied.Y - 9 * K, 18 * K, 18 * K);
            g.FillEllipse(b, Pied.X - 12 * K, Pied.Y - 3.5f * K, 6 * K, 7 * K);
            g.FillEllipse(b, Pied.X + 6 * K, Pied.Y - 3.5f * K, 6 * K, 7 * K);
            g.FillPolygon(b, new[] { new PointF(Pied.X - 3 * K, Pied.Y - 8 * K), new PointF(Pied.X, Pied.Y - 13 * K), new PointF(Pied.X + 3 * K, Pied.Y - 8 * K) });
        }
        TextRenderer.DrawText(g, "Toi", Font, new Rectangle((int)(Pied.X - 30 * K), (int)(Pied.Y + 8 * K), (int)(60 * K), (int)(17 * K)), Theme.Attenue, centre);

        bool unSolo = Mixeur.UnSolo(pistes);
        float r = Rayon;
        using (var gras = new Font(Font, FontStyle.Bold))
            foreach (var p in pistes.OrderByDescending(Recul).ThenBy(p => p == tenue ? 1 : 0))
            {
                var l = Lieu(Pan(p), Recul(p));
                bool entendue = Mixeur.Audible(p, unSolo);
                var teinte = entendue ? VuePistes.Teinte(pistes.IndexOf(p)) : Theme.Bord;
                float lueur;
                lueurs.TryGetValue(p, out lueur);
                if (lueur > 0.03f)
                    using (var h = new SolidBrush(Color.FromArgb((int)(100 * lueur), teinte))) { float q = r * (1.15f + 0.75f * lueur); g.FillEllipse(h, l.X - q, l.Y - q, 2 * q, 2 * q); }
                using (var b = new SolidBrush(entendue ? Active ? teinte : Meler(Theme.Surface, teinte, 0.55f) : Theme.Surface)) g.FillEllipse(b, l.X - r, l.Y - r, 2 * r, 2 * r);
                using (var c = new Pen(p == tenue || p.Solo ? Theme.Texte : teinte, (p == tenue || p.Solo ? 2.4f : 1.4f) * K)) g.DrawEllipse(c, l.X - r, l.Y - r, 2 * r, 2 * r);
                if (!entendue) using (var c = new Pen(Theme.Attenue, 1.6f * K)) g.DrawLine(c, l.X - r * 0.7f, l.Y + r * 0.7f, l.X + r * 0.7f, l.Y - r * 0.7f);
                TextRenderer.DrawText(g, Abrege(p.Nom), gras, new Rectangle((int)(l.X - r), (int)(l.Y - r), (int)(2 * r), (int)(2 * r)), entendue ? (Theme.Sombre ? Theme.Fond : Color.White) : Theme.Attenue, centre);
                TextRenderer.DrawText(g, p.Nom, Font, new Rectangle((int)(l.X - 80 * K), (int)(l.Y + r + K), (int)(160 * K), (int)(16 * K)), entendue ? Theme.Texte : Theme.Attenue, centre);
            }
    }

    /// <summary>"Guitare électrique" -> "Gé", "Voix" -> "Voi".</summary>
    static string Abrege(string nom)
    {
        var m = nom.Split(new[] { ' ', '(', '-' }, StringSplitOptions.RemoveEmptyEntries).Where(x => x != "à" && x != "et" && x != "de").ToArray();
        return m.Length == 0 ? "" : m.Length > 1 && char.IsLetter(m[1][0]) ? m[0].Substring(0, 1) + m[1].Substring(0, 1) : m[0].Substring(0, Math.Min(3, m[0].Length));
    }
}
