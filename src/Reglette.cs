using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

/// <summary>Named slider with - and + buttons and its value in words. Double-click: back to the starting value.</summary>
class Reglette : Control
{
    readonly string nom;
    readonly double bas, haut, depart, pas, pasCtrl;
    readonly bool log;              // equal ratios take equal room: half and double are at the same distance from the start
    readonly Func<double, string> dire;
    double valeur;
    bool tenue;
    public event Action Change;

    public Reglette(string nom, double bas, double haut, double depart, bool log, double pas, double pasCtrl, Func<double, string> dire)
    {
        this.nom = nom; this.bas = bas; this.haut = haut; this.depart = valeur = depart; this.log = log; this.pas = pas; this.pasCtrl = pasCtrl; this.dire = dire;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        Size = new Size(412, 28);
        Margin = new Padding(3, 0, 20, 0);
        AccessibleName = nom + " : " + dire(valeur);
    }

    public double Valeur
    {
        get { return valeur; }
        set
        {
            double v = Math.Round(Math.Max(bas, Math.Min(haut, value)), 1);
            if (v == valeur) return;
            valeur = v;
            AccessibleName = nom + " : " + dire(v);
            Invalidate();
            var c = Change; if (c != null) c();
        }
    }

    float K { get { return Font.Height / 16f; } }
    Rectangle Moins { get { return new Rectangle((int)(60 * K), (Height - (int)(20 * K)) / 2, (int)(22 * K), (int)(20 * K)); } }
    Rectangle Plus { get { var m = Moins; return new Rectangle(Width - (int)(104 * K) - m.Width, m.Y, m.Width, m.Height); } }
    int Debut { get { return Moins.Right + (int)(12 * K); } }
    int Fin { get { return Plus.X - (int)(12 * K); } }

    double Part(double v) { return log ? Math.Log(v / bas) / Math.Log(haut / bas) : (v - bas) / (haut - bas); }

    static bool Ctrl { get { return (ModifierKeys & Keys.Control) != 0; } }

    void Suivre(int x)
    {
        double p = Math.Max(0, Math.Min(1, (x - Debut) / (double)Math.Max(1, Fin - Debut)));
        if (Math.Abs(p - Part(depart)) < 0.018) { Valeur = depart; return; }
        Valeur = Math.Round(log ? bas * Math.Pow(haut / bas, p) : bas + p * (haut - bas));
    }

    void Avancer(int sens) { double q = Ctrl ? pasCtrl : pas; Valeur = Math.Round((valeur + sens * q) / q) * q; }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        Focus();
        if (e.Button != MouseButtons.Left) return;
        if (Moins.Contains(e.Location)) Avancer(-1);
        else if (Plus.Contains(e.Location)) Avancer(1);
        else if (e.Clicks == 2) Valeur = depart;
        else if (e.X > Debut - 8 * K && e.X < Fin + 8 * K) { tenue = true; Suivre(e.X); }
    }

    protected override void OnMouseMove(MouseEventArgs e) { base.OnMouseMove(e); if (tenue) Suivre(e.X); }
    protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); tenue = false; }
    protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); if (Form.ActiveForm == FindForm()) Focus(); }       // so that the wheel works at once
    protected override void OnMouseWheel(MouseEventArgs e) { base.OnMouseWheel(e); Avancer(Math.Sign(e.Delta)); }
    protected override void OnEnabledChanged(EventArgs e) { base.OnEnabledChanged(e); Invalidate(); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(BackColor);
        const TextFormatFlags centre = TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding, gauche = TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding;
        bool change = valeur != depart;
        var vif = !Enabled ? Theme.Attenue : Theme.Accent;
        TextRenderer.DrawText(g, nom, Font, new Rectangle(0, 0, Moins.X, Height), Enabled ? Theme.Texte : Theme.Attenue, gauche);
        TextRenderer.DrawText(g, dire(valeur), Font, new Rectangle(Plus.Right + (int)(10 * K), 0, Width - Plus.Right - (int)(10 * K), Height), change && Enabled ? Theme.Accent : Theme.Attenue, gauche);
        foreach (var z in new[] { Moins, Plus })
        {
            using (var f = new SolidBrush(Theme.Surface)) g.FillRectangle(f, z);
            using (var p = new Pen(Theme.Bord)) g.DrawRectangle(p, z);
            TextRenderer.DrawText(g, z == Moins ? "−" : "+", Font, z, Enabled ? Theme.Texte : Theme.Attenue, centre);
        }
        int y = Height / 2, h = Math.Max(1, (int)(1.6f * K)), l = Fin - Debut, o = Debut + (int)(Part(depart) * l), v = Debut + (int)(Part(valeur) * l);
        using (var b = new SolidBrush(Theme.Bord))
        {
            g.FillRectangle(b, Debut, y - h, l, 2 * h);
            g.FillRectangle(b, o - h, y - (int)(6 * K), 2 * h, (int)(12 * K));
        }
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var b = new SolidBrush(vif))
        {
            g.FillRectangle(b, Math.Min(o, v), y - h, Math.Abs(v - o), 2 * h);
            g.FillEllipse(b, v - 6 * K, y - 6 * K, 12 * K, 12 * K);
        }
    }
}
