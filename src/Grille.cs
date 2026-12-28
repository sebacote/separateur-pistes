using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

/// <summary>
/// Scrollable grid of check boxes grouped under titles, drawn as a single control: 65 separate Windows
/// controls made every resize slow.
/// </summary>
class Grille : Control
{
    class Element { public string Id, Nom; public bool Titre, Coche; public Rectangle Place; }

    readonly List<Element> elements = new List<Element>();
    readonly VScrollBar defil = new VScrollBar { Dock = DockStyle.Right, Visible = false };
    readonly ToolTip bulle = new ToolTip();
    int hauteur, vise = -1, survol = -1;
    bool actif = true, defile;      // `defile`: own copy, Visible also depends on the page being shown

    /// <summary>A box was ticked or unticked by the user.</summary>
    public event Action Change;

    /// <summary>Called on a click while greyed out; returns true when the grid may now be used.</summary>
    public Func<bool> Activer;

    public Grille()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        TabStop = true;
        Dock = DockStyle.Fill;
        Controls.Add(defil);
        defil.ValueChanged += (s, e) => Invalidate();
    }

    /// <summary>Greyed out when false, but still scrollable.</summary>
    public bool Actif { get { return actif; } set { if (actif != value) { actif = value; Invalidate(); } } }

    public void Ajouter(string titre, IEnumerable<Piste> pistes)
    {
        if (titre != null) elements.Add(new Element { Titre = true, Nom = titre });
        elements.AddRange(pistes.Select(p => new Element { Id = p.Id, Nom = p.Nom }));
    }

    public List<string> Cochees { get { return elements.Where(e => e.Coche).Select(e => e.Id).ToList(); } }
    public int Nombre { get { return elements.Count(e => !e.Titre); } }

    /// <summary>Tick exactly these stems; null means all of them.</summary>
    public void Cocher(ICollection<string> ids)
    {
        foreach (var e in elements) e.Coche = !e.Titre && (ids == null || ids.Contains(e.Id));
        Invalidate();
    }

    // ---- layout

    float K { get { return Font.Height / 16f; } }

    void Placer()
    {
        int marge = (int)(8 * K), ligne = (int)(26 * K), utile = Math.Max(50, Width - SystemInformation.VerticalScrollBarWidth - 2 * marge);
        int colonnes = Math.Max(1, (int)(utile / (165 * K))), largeur = utile / colonnes, x = 0, y = marge / 2;
        foreach (var e in elements)
        {
            if (e.Titre)
            {
                if (x > 0) { x = 0; y += ligne; }
                if (y > marge) y += marge / 2;
                e.Place = new Rectangle(marge, y, utile, ligne);
                y += ligne;
                continue;
            }
            e.Place = new Rectangle(marge + x * largeur, y, largeur, ligne);
            if (++x == colonnes) { x = 0; y += ligne; }
        }
        hauteur = y + (x > 0 ? ligne : 0) + marge / 2;
        int visible = Math.Max(1, Height);
        bool faut = hauteur > visible;
        int max = Math.Max(0, hauteur - visible);
        defil.Maximum = Math.Max(0, hauteur - 1);
        defil.LargeChange = visible;
        defil.SmallChange = ligne;
        if (defil.Value > max) defil.Value = max;
        if (defile != faut) defil.Visible = defile = faut;
    }

    protected override void OnLayout(LayoutEventArgs e) { base.OnLayout(e); Placer(); }
    protected override void OnFontChanged(EventArgs e) { base.OnFontChanged(e); Placer(); }

    void Defiler(int v) { if (hauteur > Height) defil.Value = Math.Max(0, Math.Min(hauteur - Height, v)); }

    // ---- input

    int Sous(Point p) { return elements.FindIndex(e => !e.Titre && e.Place.Contains(p.X, p.Y + defil.Value)); }

    void Basculer(int i)
    {
        if (i < 0) return;
        if (!actif && (Activer == null || !Activer())) return;
        elements[i].Coche = !elements[i].Coche;
        vise = i;
        Invalidate();
        var c = Change; if (c != null) c();
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        Focus();
        if (e.Button == MouseButtons.Left) Basculer(Sous(e.Location));
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        int i = Sous(e.Location);
        if (i == survol) return;
        survol = i;
        bulle.SetToolTip(this, i < 0 ? "" : "Nom du fichier : " + elements[i].Id);
    }

    protected override void OnMouseWheel(MouseEventArgs e) { base.OnMouseWheel(e); Defiler(defil.Value - Math.Sign(e.Delta) * 3 * defil.SmallChange); }

    protected override bool IsInputKey(Keys k) { return k == Keys.Up || k == Keys.Down || k == Keys.Left || k == Keys.Right || base.IsInputKey(k); }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.KeyCode == Keys.Space) { Basculer(vise); return; }
        var ici = vise < 0 ? (Rectangle?)null : elements[vise].Place;
        int i = -1;
        if (ici == null) i = elements.FindIndex(x => !x.Titre);
        else if (e.KeyCode == Keys.Right) i = elements.FindIndex(vise + 1, x => !x.Titre);
        else if (e.KeyCode == Keys.Left) i = vise == 0 ? -1 : elements.FindLastIndex(vise - 1, x => !x.Titre);
        else if (e.KeyCode == Keys.Down) i = elements.FindIndex(x => !x.Titre && x.Place.Y > ici.Value.Y && x.Place.X == ici.Value.X);
        else if (e.KeyCode == Keys.Up) i = elements.FindLastIndex(x => !x.Titre && x.Place.Y < ici.Value.Y && x.Place.X == ici.Value.X);
        else return;
        if (i < 0) return;
        vise = i;
        var p = elements[i].Place;
        if (p.Y < defil.Value) Defiler(p.Y);
        else if (p.Bottom > defil.Value + Height) Defiler(p.Bottom - Height);
        Invalidate();
    }

    protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
    protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }

    // ---- drawing

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Theme.Surface);
        using (var gras = new Font(Font, FontStyle.Bold))
            for (int i = 0; i < elements.Count; i++)
            {
                var x = elements[i];
                var r = x.Place;
                r.Y -= defil.Value;
                if (r.Bottom < e.ClipRectangle.Top || r.Top > e.ClipRectangle.Bottom) continue;
                if (x.Titre) TextRenderer.DrawText(g, x.Nom, gras, r, actif ? Theme.Texte : Theme.Attenue, TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
                else Dessin.Case(g, r, x.Nom, Font, x.Coche, false, actif, Focused && i == vise);
            }
        using (var p = new Pen(Theme.Bord)) g.DrawRectangle(p, 0, 0, Width - 1, Height - 1);
    }
}
