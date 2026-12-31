using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Web.Script.Serialization;
using System.Windows.Forms;

[assembly: AssemblyTitle("Séparateur de pistes")]
[assembly: AssemblyProduct("Séparateur de pistes")]
[assembly: AssemblyDescription("Interface pour DeFormer et MVSep Mega 53")]
[assembly: AssemblyVersion("1.9.0.0")]

/// <summary>A stem the user can tick: the model's own name, and a French label.</summary>
class Piste
{
    public readonly string Id, Nom;
    public Piste(string id, string nom) { Id = id; Nom = nom; }
}

static class Catalogue
{
    static Piste[] L(params string[] paires)
    {
        return paires.Select(p => p.Split('|')).Select(p => new Piste(p[0], p[1])).ToArray();
    }

    public static readonly Piste[] DeFormer = L("vocals|Voix", "drums|Batterie", "bass|Basse", "piano|Piano",
        "keys|Claviers", "ac_guitar|Guitare acoustique", "e_guitar|Guitare électrique", "wind|Vents", "strings|Cordes",
        "pitched_perc|Percussions à clavier", "sitar|Sitar", "sfx|Effets sonores");

    public static readonly KeyValuePair<string, Piste[]>[] Mega =
    {
        G("Familles complètes", "brass|Cuivres", "woodwind|Bois", "strings|Cordes et harpe", "percussion|Percussions",
          "wind|Vents (bois et cuivres)"),
        G("Cuivres", "trumpet|Trompette", "french-horn|Cor", "trombone|Trombone", "tuba|Tuba"),
        G("Bois", "flute|Flûte", "oboe|Hautbois", "clarinet|Clarinette", "bassoon|Basson", "saxophone|Saxophone"),
        G("Cordes", "bowed_strings|Cordes frottées", "violin|Violon", "viola|Alto", "cello|Violoncelle",
          "double-bass|Contrebasse", "harp|Harpe"),
        G("Percussions", "timpani|Timbales", "drums|Batterie", "kick|Grosse caisse", "snare|Caisse claire", "toms|Toms",
          "hh|Charleston", "tambourine|Tambourin", "triangle|Triangle", "congas|Congas", "bells|Cloches",
          "glockenspiel|Glockenspiel", "marimba|Marimba", "wind-chimes|Carillon éolien"),
        G("Claviers", "piano|Piano", "digital-piano|Piano numérique", "keys|Claviers", "organ|Orgue",
          "harpsichord|Clavecin", "synth|Synthétiseur", "accordion|Accordéon"),
        G("Guitares et basse", "guitar|Guitares (toutes)", "acoustic-guitar|Guitare acoustique",
          "electric-guitar|Guitare électrique", "bass|Basse", "banjo|Banjo", "dobro|Dobro", "mandolin|Mandoline",
          "ukulele|Ukulélé", "sitar|Sitar"),
        G("Voix et autres", "vocal|Voix (toutes)", "lead-vocal|Voix principale", "back-vocal|Chœurs", "harmonica|Harmonica"),
    };

    static KeyValuePair<string, Piste[]> G(string nom, params string[] p)
    {
        return new KeyValuePair<string, Piste[]>(nom, L(p));
    }

    public static readonly KeyValuePair<string, string>[] Groupes =
    {
        P("Familles", "brass woodwind strings percussion"),
        P("Harmonie", "flute oboe clarinet bassoon saxophone trumpet french-horn trombone tuba double-bass percussion"),
        P("Orchestre", "violin viola cello double-bass harp flute oboe clarinet bassoon trumpet french-horn trombone tuba percussion"),
        P("Cuivres détaillés", "brass trumpet french-horn trombone tuba"),
        P("Bois détaillés", "woodwind flute oboe clarinet bassoon saxophone"),
        P("Cordes détaillées", "strings violin viola cello double-bass harp"),
        P("Groupe pop ou rock", "lead-vocal back-vocal drums bass acoustic-guitar electric-guitar piano synth"),
        P("Toutes les pistes", "*"),
        P("Aucune", ""),
    };

    static KeyValuePair<string, string> P(string nom, string ids) { return new KeyValuePair<string, string>(nom, ids); }

    /// <summary>General stem -> stems it already contains.</summary>
    public static readonly Dictionary<string, string> Contient = new Dictionary<string, string>
    {
        { "brass", "trumpet french-horn trombone tuba" },
        { "woodwind", "flute oboe clarinet bassoon saxophone" },
        { "wind", "brass woodwind trumpet french-horn trombone tuba flute oboe clarinet bassoon saxophone" },
        { "strings", "bowed_strings violin viola cello double-bass harp" },
        { "bowed_strings", "violin viola cello double-bass" },
        { "percussion", "timpani drums" },
        { "drums", "kick snare toms hh" },
        { "guitar", "acoustic-guitar electric-guitar" },
        { "vocal", "lead-vocal back-vocal" },
    };

    public static string Nom(string id, bool deformer = false)
    {
        var p = (deformer ? DeFormer : Mega.SelectMany(g => g.Value)).FirstOrDefault(x => x.Id == id);
        return p == null ? id : p.Nom;
    }
}

/// <summary>Folders and choices kept between two launches.</summary>
public class Reglages
{
    public string DossierDeFormer = "", DossierMega = "", Sortie = "", Format = "flac", Apparence = "windows";
    public bool DeFormer = true, Mega = false;
    public List<string> PistesDeFormer, PistesMega;

    // model updates
    public bool MajAuto = true;
    public string DerniereVerification = "";
    public Dictionary<string, string> Empreintes = new Dictionary<string, string>();    // file -> SHA-256
    public List<string> Refusees = new List<string>();          // downloads that did not work with the installed code
    public List<string> PistesEnPlus = new List<string>();      // stems a newer Mega model added

    public static string Dossier
    {
        get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SeparateurDePistes"); }
    }

    static string Fichier { get { return Path.Combine(Dossier, "reglages.json"); } }

    public static Reglages Charger()
    {
        try { return new JavaScriptSerializer().Deserialize<Reglages>(File.ReadAllText(Fichier, Encoding.UTF8)) ?? new Reglages(); }
        catch { return new Reglages(); }
    }

    public void Enregistrer()
    {
        try
        {
            Directory.CreateDirectory(Dossier);
            lock (Empreintes) File.WriteAllText(Fichier, new JavaScriptSerializer().Serialize(this), new UTF8Encoding(false));
        }
        catch { }
    }
}

/// <summary>One installed model: where its Python and its weights are.</summary>
class Installation
{
    public string Dossier, Python, Modele, Config, Probleme;
    public string Distribution;     // WSL distribution that runs this installation, null for Windows itself

    public bool DansWsl { get { return Distribution != null; } }

    /// <summary>A path of this installation, as its own Python sees it.</summary>
    public string Chemin(string windows) { return DansWsl && !string.IsNullOrEmpty(windows) ? Wsl.Linux(windows) : windows ?? ""; }

    static string Env(string dossier) { return Path.Combine(dossier, ".pixi", "envs", "default"); }

    public static string Trouver(string actuel, string nom, string temoin)
    {
        if (Wsl.Est(actuel) || !string.IsNullOrEmpty(actuel) && Directory.Exists(actuel)) return actuel.TrimEnd('\\');
        var bases = new List<string>();
        try
        {
            for (var d = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory); d != null; d = d.Parent) bases.Add(d.FullName);
            bases.Add(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
            bases.AddRange(DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady).Select(d => d.RootDirectory.FullName));
        }
        catch { }
        foreach (var b in bases)
        {
            if (Path.GetFileName(b.TrimEnd('\\', '/')).Equals(nom, StringComparison.OrdinalIgnoreCase) && Directory.Exists(Path.Combine(b, temoin))) return b.TrimEnd('\\', '/');
            var c = Path.Combine(b, nom);
            if (Directory.Exists(Path.Combine(c, temoin))) return c;
        }
        return "";
    }

    static Installation Base(string dossier, string temoin)
    {
        var i = new Installation { Dossier = dossier ?? "" };
        if (i.Dossier == "" || !Directory.Exists(i.Dossier)) i.Probleme = "dossier introuvable";
        else if (!Directory.Exists(Path.Combine(i.Dossier, temoin))) i.Probleme = "ce n'est pas le bon dossier";
        else
        {
            var env = Env(i.Dossier);
            i.Python = Path.Combine(env, "python.exe");
            if (Wsl.Est(i.Dossier)) i.Distribution = Wsl.Distribution(i.Dossier);
            else if (File.Exists(i.Python)) return i;
            var linux = Wsl.Linux(env) + "/bin/python";
            if (!i.DansWsl)
            {
                // on a Windows disk, but installed from Ubuntu (/mnt/c/...)
                if (Directory.Exists(Path.Combine(env, "bin"))) i.Distribution = Wsl.Distributions().FirstOrDefault(d => Wsl.Executable(d, linux));
                if (!i.DansWsl) i.Probleme = "aucun environnement Windows dans .pixi\\envs\\default. Installé dans Ubuntu : choisir le dossier dans \\\\wsl.localhost. Sinon : y lancer « pixi install »";
            }
            // what Windows cannot see (a link, a protected folder), Linux may
            else if (!Directory.Exists(Path.Combine(env, "bin")) && !Wsl.Executable(i.Distribution, linux))
                i.Probleme = i.Distribution + " ne trouve pas " + linux + " : y lancer « pixi install »";
            if (i.DansWsl) i.Python = linux;
        }
        return i;
    }

    public static Installation DeFormer(string dossier)
    {
        var i = Base(dossier, "deformer");
        if (i.Probleme != null) return i;
        i.Modele = ModelesDeFormer(dossier).FirstOrDefault();
        if (i.Modele == null) i.Probleme = "modèle absent : mettre deformer_m.pt dans le sous-dossier checkpoints";
        return i;
    }

    public static IEnumerable<string> ModelesDeFormer(string dossier)
    {
        return new[] { Path.Combine(dossier, "checkpoints"), dossier }.Where(Directory.Exists)
            .SelectMany(d => Directory.GetFiles(d, "deformer_*.pt"))
            .OrderBy(f => Path.GetFileName(f) == "deformer_m.pt" ? 0 : 1).ThenBy(f => f);
    }

    public static Installation Mega(string dossier)
    {
        var i = Base(dossier, "utils");
        if (i.Probleme != null) return i;
        var d = Path.Combine(dossier, "modeles");
        i.Probleme = "modèle absent du sous-dossier modeles";
        if (!Directory.Exists(d)) return i;
        // the latest installed version, with its own settings file (v1 came with a shorter name)
        foreach (var poids in Directory.GetFiles(d, "mvsep_mega_model_*.ckpt").OrderByDescending(f => File.GetLastWriteTimeUtc(f)))
        {
            i.Modele = poids;
            i.Config = new[] { Path.ChangeExtension(poids, ".yaml"), Path.Combine(d, "mvsep_mega_model_bs_roformer_53_stems.yaml") }.FirstOrDefault(File.Exists);
            if (i.Config != null) { i.Probleme = null; break; }
        }
        return i;
    }

    /// <summary>Same PATH as an activated pixi environment.</summary>
    public void Preparer(ProcessStartInfo p)
    {
        var env = Env(Dossier);
        var chemins = new[] { env, Path.Combine(env, "Library", "mingw-w64", "bin"), Path.Combine(env, "Library", "usr", "bin"),
                              Path.Combine(env, "Library", "bin"), Path.Combine(env, "Scripts"), Path.Combine(env, "bin") };
        p.EnvironmentVariables["PATH"] = string.Join(Path.PathSeparator.ToString(), chemins.Where(Directory.Exists))
                                         + Path.PathSeparator + p.EnvironmentVariables["PATH"];
        p.EnvironmentVariables["CONDA_PREFIX"] = env;
        p.EnvironmentVariables["PYTHONUTF8"] = "1";
        p.EnvironmentVariables["PYTHONNOUSERSITE"] = "1";
        p.EnvironmentVariables.Remove("PYTHONHOME");
        p.EnvironmentVariables.Remove("PYTHONPATH");
    }

    public string FFmpeg
    {
        get
        {
            if (DansWsl) return Wsl.Linux(Env(Dossier)) + "/bin/ffmpeg";
            var f = Path.Combine(Env(Dossier), "Library", "bin", "ffmpeg.exe");
            return File.Exists(f) ? f : "";
        }
    }
}

/// <summary>Colours of the light and dark looks, and the Windows calls that darken title bar and scroll bars.</summary>
static class Theme
{
    public static bool Sombre;
    public static Color Fond, Surface, Texte, Attenue, Bord, Accent, Alerte, Succes, Erreur;

    public static void Choisir(string apparence)
    {
        Sombre = apparence == "sombre" || (apparence != "clair" && WindowsSombre());
        Fond = Sombre ? Color.FromArgb(30, 31, 34) : Color.FromArgb(245, 246, 248);
        Surface = Sombre ? Color.FromArgb(43, 45, 49) : Color.White;
        Texte = Sombre ? Color.FromArgb(230, 231, 233) : Color.FromArgb(30, 31, 34);
        Attenue = Sombre ? Color.FromArgb(138, 143, 152) : Color.FromArgb(125, 130, 138);
        Bord = Sombre ? Color.FromArgb(78, 82, 90) : Color.FromArgb(196, 200, 207);
        Accent = Sombre ? Color.FromArgb(88, 150, 255) : Color.FromArgb(37, 99, 235);
        Alerte = Sombre ? Color.FromArgb(236, 184, 96) : Color.FromArgb(150, 80, 0);
        Succes = Sombre ? Color.FromArgb(108, 203, 139) : Color.FromArgb(0, 110, 50);
        Erreur = Sombre ? Color.FromArgb(255, 123, 114) : Color.FromArgb(180, 30, 30);
        try { SetPreferredAppMode(Sombre ? 2 : 3); } catch { }
    }

    static bool WindowsSombre()
    {
        try { return 0.Equals(Microsoft.Win32.Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1)); }
        catch { return false; }
    }

    public static void Appliquer(Control c)
    {
        bool champ = c is TextBox || c is ListBox || c is ListView || c is ComboBox || c is ScrollBar || (c.Tag as string) == "surface" || (c.Parent != null && (c.Parent.Tag as string) == "surface");
        c.BackColor = champ ? Surface : Fond;
        c.ForeColor = Texte;
        var t = c as TextBox; if (t != null) t.BorderStyle = BorderStyle.FixedSingle;
        var l = c as ListBox; if (l != null) l.BorderStyle = BorderStyle.FixedSingle;
        var v = c as ListView; if (v != null) v.BorderStyle = BorderStyle.FixedSingle;
        var b = c as Button;
        if (b != null)
        {
            b.FlatStyle = FlatStyle.Flat;
            b.BackColor = Surface;
            b.FlatAppearance.BorderColor = Bord;
        }
        if (c is Form || champ) Foncer(c);
        foreach (Control e in c.Controls) Appliquer(e);
        c.Invalidate();
    }

    static void Foncer(Control c)
    {
        try
        {
            if (c is Form)
            {
                int oui = Sombre ? 1 : 0;
                if (DwmSetWindowAttribute(c.Handle, 20, ref oui, 4) != 0) DwmSetWindowAttribute(c.Handle, 19, ref oui, 4);
            }
            else SetWindowTheme(c.Handle, Sombre ? (c is ComboBox ? "DarkMode_CFD" : "DarkMode_Explorer") : "Explorer", null);
        }
        catch { }
    }

    [DllImport("dwmapi.dll")]
    static extern int DwmSetWindowAttribute(IntPtr fenetre, int attribut, ref int valeur, int taille);
    [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
    static extern int SetWindowTheme(IntPtr fenetre, string nom, string ids);
    [DllImport("uxtheme.dll", EntryPoint = "#135")]
    static extern int SetPreferredAppMode(int mode);
}

/// <summary>Check box or radio button drawn here, so it stays readable when greyed out on a dark background.</summary>
static class Dessin
{
    static int Boite(Font f) { return (int)(f.Height * 0.82f); }

    public static Size Taille(string texte, Font f)
    {
        var t = TextRenderer.MeasureText(texte, f, Size.Empty, TextFormatFlags.NoPrefix);
        return new Size(Boite(f) + 10 + t.Width, Math.Max(t.Height, f.Height) + 6);
    }

    public static void Case(Graphics g, Rectangle zone, string texte, Font police, bool coche, bool rond, bool actif, bool vise)
    {
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        int n = Boite(police), x = zone.X + 1, y = zone.Y + (zone.Height - n) / 2;
        var boite = new Rectangle(x, y, n, n);
        var plein = actif ? Theme.Accent : Theme.Attenue;
        using (var fond = new SolidBrush(coche ? plein : Theme.Surface))
        using (var bord = new Pen(coche ? plein : Theme.Attenue))
        using (var trait = new Pen(Theme.Sombre ? Theme.Fond : Color.White, Math.Max(1.6f, n / 7f)))
        using (var point = new SolidBrush(trait.Color))
        {
            if (rond) { g.FillEllipse(fond, boite); g.DrawEllipse(bord, boite); }
            else { g.FillRectangle(fond, boite); g.DrawRectangle(bord, boite); }
            if (coche && rond) g.FillEllipse(point, x + n * 0.3f, y + n * 0.3f, n * 0.4f, n * 0.4f);
            if (coche && !rond) g.DrawLines(trait, new[] { new PointF(x + n * 0.22f, y + n * 0.52f), new PointF(x + n * 0.43f, y + n * 0.73f), new PointF(x + n * 0.8f, y + n * 0.28f) });
        }
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.Default;
        var t = new Rectangle(x + n + 5, zone.Y, zone.Width - n - 6, zone.Height);
        TextRenderer.DrawText(g, texte, police, t, actif ? Theme.Texte : Theme.Attenue, TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        if (vise) ControlPaint.DrawFocusRectangle(g, t, Theme.Texte, Theme.Surface);
    }
}

class Case : CheckBox
{
    public Case() { SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true); }
    public override Size GetPreferredSize(Size s) { return Dessin.Taille(Text, Font); }
    protected override void OnPaint(PaintEventArgs e) { e.Graphics.Clear(BackColor); Dessin.Case(e.Graphics, ClientRectangle, Text, Font, Checked, false, Enabled, Focused); }
}

class Choix : RadioButton
{
    public Choix() { SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true); }
    public override Size GetPreferredSize(Size s) { return Dessin.Taille(Text, Font); }
    protected override void OnPaint(PaintEventArgs e) { e.Graphics.Clear(BackColor); Dessin.Case(e.Graphics, ClientRectangle, Text, Font, Checked, true, Enabled, Focused); }
}

class Cadre : GroupBox
{
    public Cadre() { SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true); }

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.Clear(BackColor);
        var t = TextRenderer.MeasureText(Text, Font);
        using (var p = new Pen(Theme.Bord)) e.Graphics.DrawRectangle(p, 0, t.Height / 2, Width - 1, Height - 1 - t.Height / 2);
        using (var f = new SolidBrush(BackColor)) e.Graphics.FillRectangle(f, 8, 0, t.Width + 4, t.Height);
        TextRenderer.DrawText(e.Graphics, Text, Font, new Point(10, 0), Theme.Texte);
    }
}

class Liste : ComboBox
{
    public Liste(int largeur)
    {
        DropDownStyle = ComboBoxStyle.DropDownList;
        FlatStyle = FlatStyle.Flat;
        DrawMode = DrawMode.OwnerDrawFixed;
        Width = largeur;
    }

    protected override void WndProc(ref Message m)
    {
        base.WndProc(ref m);
        if (m.Msg != 0x000F) return;        // WM_PAINT: the standard frame and arrow stay white on a dark background
        using (var g = Graphics.FromHwnd(Handle))
        using (var bord = new Pen(Theme.Bord))
        using (var interieur = new Pen(Theme.Surface))
        using (var fond = new SolidBrush(Theme.Surface))
        using (var fleche = new SolidBrush(Theme.Texte))
        {
            int l = SystemInformation.VerticalScrollBarWidth + 2, c = Math.Max(3, Height / 8), x = Width - l / 2 - 1, y = Height / 2;
            g.FillRectangle(fond, Width - l, 1, l - 1, Height - 2);
            g.DrawRectangle(interieur, 1, 1, Width - 3, Height - 3);
            g.DrawRectangle(bord, 0, 0, Width - 1, Height - 1);
            g.FillPolygon(fleche, new[] { new Point(x - c, y - c / 2), new Point(x + c, y - c / 2), new Point(x, y + c - c / 2) });
        }
    }

    /// <summary>Run `action` when the user has confirmed a choice, once the list is closed.</summary>
    public void Choisi(Action action) { SelectionChangeCommitted += (s, e) => BeginInvoke(action); }

    protected override void OnDrawItem(DrawItemEventArgs e)
    {
        bool choisi = (e.State & DrawItemState.Selected) != 0 && (e.State & DrawItemState.ComboBoxEdit) == 0;
        using (var f = new SolidBrush(choisi ? Theme.Accent : Theme.Surface)) e.Graphics.FillRectangle(f, e.Bounds);
        if (e.Index >= 0)
            TextRenderer.DrawText(e.Graphics, Items[e.Index].ToString(), Font, e.Bounds, choisi ? Theme.Surface : Enabled ? Theme.Texte : Theme.Attenue, TextFormatFlags.VerticalCenter | TextFormatFlags.Left);
    }
}

class Barre : Control
{
    int valeur;
    public int Value { get { return valeur; } set { if (valeur != value) { valeur = value; Invalidate(); } } }
    public Barre() { SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true); }

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.Clear(Theme.Surface);
        using (var f = new SolidBrush(Theme.Accent)) e.Graphics.FillRectangle(f, 0, 0, Width * valeur / 1000, Height);
        using (var p = new Pen(Theme.Bord)) e.Graphics.DrawRectangle(p, 0, 0, Width - 1, Height - 1);
    }
}

/// <summary>Tabs: the standard Windows control cannot be darkened.</summary>
class Onglets : TableLayoutPanel
{
    readonly FlowLayoutPanel tetes = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, WrapContents = false, Margin = new Padding(8, 6, 8, 0) };
    readonly Panel corps = new Panel { Dock = DockStyle.Fill, Margin = new Padding(0) };
    readonly List<Panel> pages = new List<Panel>();     // own list: the order inside `corps` changes with what is shown
    int choisi = -1;
    public event Action Change;

    public Onglets()
    {
        ColumnCount = 1;
        RowCount = 2;
        ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        RowStyles.Add(new RowStyle(SizeType.AutoSize));
        RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        Controls.Add(tetes, 0, 0);
        Controls.Add(corps, 0, 1);
    }

    public void Ajouter(Panel page)
    {
        int i = pages.Count;
        var b = new Button { Text = page.Text, AutoSize = true, Padding = new Padding(10, 3, 10, 3), Margin = new Padding(0, 0, 4, 0) };
        b.Click += (s, e) => SelectedIndex = i;
        page.Dock = DockStyle.Fill;
        page.Visible = false;
        tetes.Controls.Add(b);
        corps.Controls.Add(page);
        pages.Add(page);
    }

    public int SelectedIndex
    {
        get { return choisi; }
        set
        {
            choisi = value;
            pages[value].Visible = true;
            pages[value].BringToFront();
            for (int i = 0; i < pages.Count; i++) if (i != value) pages[i].Visible = false;
            Colorer();
            var c = Change; if (c != null) c();
        }
    }

    public void Colorer()
    {
        for (int i = 0; i < tetes.Controls.Count; i++)
        {
            var b = (Button)tetes.Controls[i];
            b.BackColor = i == choisi ? Theme.Accent : Theme.Fond;
            b.ForeColor = i == choisi ? (Theme.Sombre ? Theme.Fond : Color.White) : Theme.Texte;
            b.FlatAppearance.BorderColor = i == choisi ? Theme.Accent : Theme.Bord;
        }
    }
}

class Travail
{
    public string Type, Titre;
    public Installation Inst;
    public List<string> Pistes;
}

class Fenetre : Form
{
    static readonly string[] Audio = { ".mp3", ".wav", ".flac", ".ogg", ".aif", ".aiff", ".m4a", ".aac", ".wma", ".opus", ".mp4", ".mkv", ".mov" };

    readonly Reglages reglages = Reglages.Charger();
    const int PageResultats = 1, PageMultipiste = 2, PageReglages = 3;
    readonly Multipiste multipiste;
    readonly Onglets onglets = new Onglets { Dock = DockStyle.Fill };
    readonly ListBox fichiers = new ListBox { Dock = DockStyle.Fill, SelectionMode = SelectionMode.MultiExtended, IntegralHeight = false, HorizontalScrollbar = true, AllowDrop = true };
    readonly CheckBox cbDeFormer = new Case { Text = "DeFormer : chansons, musique pop (12 pistes)", AutoSize = true };
    readonly CheckBox cbMega = new Case { Text = "Mega 53 : orchestre, harmonie, instrument précis (53 pistes)", AutoSize = true };
    readonly Grille pistesDeFormer = new Grille(), pistesMega = new Grille();
    readonly Liste groupe = new Liste(210), modeleDeFormer = new Liste(150), apparence = new Liste(210);
    readonly CheckBox cbMaj = new Case { Text = "Installer automatiquement les mises à jour des modèles (vérification une fois par jour)", AutoSize = true };
    readonly Label etatMaj = new Label { AutoSize = true, MaximumSize = new Size(760, 0) };
    Button boutonMaj;
    MiseAJour maj;
    Process essai;
    readonly Label doublons = new Label { AutoSize = false, Dock = DockStyle.Fill, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft };
    readonly TextBox sortie = new TextBox { Anchor = AnchorStyles.Left | AnchorStyles.Right };
    readonly RadioButton rbFlac = new Choix { Text = "FLAC", AutoSize = true }, rbWav = new Choix { Text = "WAV 32 bits", AutoSize = true }, rbMp3 = new Choix { Text = "MP3 320 kb/s", AutoSize = true };
    readonly Button go = new Button { Text = "Séparer", Dock = DockStyle.Fill, MinimumSize = new Size(150, 40) };
    readonly Barre barre = new Barre { Dock = DockStyle.Fill };
    readonly Label etat = new Label { AutoSize = false, Dock = DockStyle.Fill, Height = 24, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft };
    readonly ListView resultats = new ListView { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, HideSelection = false };
    readonly TextBox journal = new TextBox { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Both, WordWrap = false, Font = new Font("Consolas", 9f), MaxLength = 0 };
    readonly TextBox dosDeFormer = new TextBox { Anchor = AnchorStyles.Left | AnchorStyles.Right }, dosMega = new TextBox { Anchor = AnchorStyles.Left | AnchorStyles.Right };
    readonly Label etatDeFormer = new Label { AutoSize = true }, etatMega = new Label { AutoSize = true };
    readonly Voyant voyant = new Voyant { Dock = DockStyle.Fill };
    Button btVerifier, btCorriger, btApercu;
    readonly TableLayoutPanel choix = new TableLayoutPanel();
    readonly ToolTip bulle = new ToolTip { UseAnimation = false, UseFading = false };

    const string PresqueVide = "presque vide";
    readonly Queue<Travail> file = new Queue<Travail>();
    List<string> aTraiter;
    string sortieChoisie, formatChoisi;
    string FormatCoche { get { return rbWav.Checked ? "wav" : rbMp3.Checked ? "mp3" : "flac"; } }
    Process processus;
    Travail enCours;
    bool annule, remplit, fatal, finRecue, apercu;
    string dernierDossier;
    int nbTravaux, travauxFinis, index, nbErreurs, nbReussis;
    DateTime debutFichier;


    static Button Bouton(string texte, Action action)
    {
        var b = new Button { Text = texte, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(6, 1, 6, 1), MinimumSize = new Size(88, 0) };
        b.Click += (s, e) => action();
        return b;
    }

    static FlowLayoutPanel Rangee(params Control[] c)
    {
        var f = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Dock = DockStyle.Fill, WrapContents = false, Margin = new Padding(0) };
        foreach (var x in c) x.Anchor = AnchorStyles.Left;
        f.Controls.AddRange(c);
        return f;
    }

    public Fenetre(string[] args)
    {
        SuspendLayout();
        AutoScaleDimensions = new SizeF(96f, 96f);
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = new Font("Segoe UI", 9.5f);
        Text = "Séparateur de pistes " + Assembly.GetExecutingAssembly().GetName().Version.ToString(3);
        ClientSize = new Size(1060, 800);
        MinimumSize = new Size(900, 720);
        StartPosition = FormStartPosition.CenterScreen;
        try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

        multipiste = new Multipiste(() => new[] { sortie.Text, Path.Combine(dosMega.Text, "sortie"), Path.Combine(dosDeFormer.Text, "separated") }.Where(d => !Wsl.Est(d)), Bouton, () => new EncodeurMp3(dosDeFormer.Text, dosMega.Text, x => Poster(() => Noter(x))));
        onglets.Change += () => { if (onglets.SelectedIndex == PageMultipiste) multipiste.Entrer(); else multipiste.Arreter(); };
        onglets.Ajouter(OngletSeparer());
        onglets.Ajouter(OngletResultats());
        onglets.Ajouter(multipiste);
        onglets.Ajouter(OngletReglages());
        onglets.Ajouter(new Panel { Text = "Journal", Controls = { journal }, Padding = new Padding(8) });
        onglets.SelectedIndex = 0;
        Controls.Add(onglets);

        AllowDrop = true;
        foreach (Control c in new Control[] { this, fichiers })
        {
            c.DragEnter += (s, e) => e.Effect = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
            c.DragDrop += (s, e) => Ajouter((string[])e.Data.GetData(DataFormats.FileDrop));
        }
        FormClosing += Fermeture;
        ResumeLayout(false);
        PerformLayout();

        Restaurer();
        Ajouter(args);
        Shown += (s, e) =>
        {
            DateTime d;
            bool recent = DateTime.TryParse(reglages.DerniereVerification, out d) && (DateTime.Now - d).TotalHours < 24;
            ChercherDansWsl(() => { if (reglages.MajAuto && !recent) { ChercherApp(false); MettreAJour(); } });
        };
    }

    Panel OngletSeparer()
    {
        var page = new Panel { Text = "Séparer", Padding = new Padding(8) };
        var t = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4 };
        t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        t.RowStyles.Add(new RowStyle(SizeType.Absolute, 152));
        t.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        t.RowStyles.Add(new RowStyle(SizeType.Absolute, 183));
        t.RowStyles.Add(new RowStyle(SizeType.Absolute, 84));

        // 1. files
        var g1 = new Cadre { Text = "1. Chansons (glisse tes fichiers ici)", Dock = DockStyle.Fill, Padding = new Padding(8) };
        var t1 = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2 };
        t1.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        t1.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var boutons = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false, Margin = new Padding(0) };
        boutons.Controls.Add(Bouton("Ajouter...", Choisir));
        boutons.Controls.Add(Bouton("Retirer", () => { foreach (var x in fichiers.SelectedItems.Cast<object>().ToArray()) fichiers.Items.Remove(x); }));
        boutons.Controls.Add(Bouton("Vider", () => fichiers.Items.Clear()));
        t1.Controls.Add(fichiers, 0, 0);
        t1.Controls.Add(boutons, 1, 0);
        g1.Controls.Add(t1);
        fichiers.KeyDown += (s, e) => { if (e.KeyCode == Keys.Delete) foreach (var x in fichiers.SelectedItems.Cast<object>().ToArray()) fichiers.Items.Remove(x); };

        // 2. models and stems
        var g2 = new Cadre { Text = "2. Modèle et pistes", Dock = DockStyle.Fill, Padding = new Padding(8) };
        choix.Dock = DockStyle.Fill;
        choix.ColumnCount = 2;
        choix.RowCount = 4;
        choix.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 36));
        choix.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 64));
        choix.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        choix.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        choix.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        choix.RowStyles.Add(new RowStyle(SizeType.Absolute, 26));
        cbDeFormer.Font = cbMega.Font = new Font("Segoe UI", 9.5f, FontStyle.Bold);
        choix.Controls.Add(cbDeFormer, 0, 0);
        choix.Controls.Add(cbMega, 1, 0);
        choix.Controls.Add(Rangee(Bouton("Tout", () => Cocher(pistesDeFormer, null)), Bouton("Aucune", () => Cocher(pistesDeFormer, new string[0])), modeleDeFormer), 0, 1);
        choix.Controls.Add(Rangee(new Label { Text = "Sélection rapide :", AutoSize = true }, groupe), 1, 1);
        choix.Controls.Add(pistesDeFormer, 0, 2);
        choix.Controls.Add(pistesMega, 1, 2);
        choix.Controls.Add(doublons, 0, 3);
        choix.SetColumnSpan(doublons, 2);
        pistesDeFormer.Ajouter(null, Catalogue.DeFormer);
        foreach (var f in Catalogue.Mega) pistesMega.Ajouter(f.Key, f.Value);
        if (reglages.PistesEnPlus != null && reglages.PistesEnPlus.Count > 0)
            pistesMega.Ajouter("Ajoutées par une mise à jour", reglages.PistesEnPlus.Select(x => new Piste(x, x)));
        foreach (var x in new[] { Tuple.Create(pistesDeFormer, cbDeFormer), Tuple.Create(pistesMega, cbMega) })
        {
            var y = x;
            y.Item1.Change += Actualiser;
            // a click on a greyed stem ticks its model
            y.Item1.Activer = () => { if (processus != null) return false; y.Item2.Checked = true; return true; };
        }
        groupe.Items.Add("Personnalisée");
        groupe.Items.AddRange(Catalogue.Groupes.Select(g => (object)g.Key).ToArray());
        groupe.Choisi(() =>
        {
            if (processus != null || groupe.SelectedIndex < 1) { Actualiser(); return; }
            var ids = Catalogue.Groupes[groupe.SelectedIndex - 1].Value;
            cbMega.Checked = true;
            Cocher(pistesMega, ids == "*" ? null : ids.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries));
        });
        cbDeFormer.CheckedChanged += (s, e) => Actualiser();
        cbMega.CheckedChanged += (s, e) => Actualiser();
        g2.Controls.Add(choix);

        // 3. output and start
        var g3 = new Cadre { Text = "3. Sortie", Dock = DockStyle.Fill, Padding = new Padding(8) };
        var t3 = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 5 };
        foreach (var h in new[] { 38, 37, 32, 28 }) t3.RowStyles.Add(new RowStyle(SizeType.Absolute, h));
        t3.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        t3.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        t3.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        t3.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        t3.Controls.Add(new Label { Text = "Dossier :", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 0);
        t3.Controls.Add(sortie, 1, 0);
        t3.Controls.Add(Bouton("Parcourir...", () => Parcourir(sortie)), 2, 0);
        t3.Controls.Add(new Label { Text = "Format :", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 1);
        t3.Controls.Add(Rangee(rbFlac, rbWav, rbMp3), 1, 1);
        btApercu = Bouton("Aperçu 20 s", () => Demarrer(true));
        btApercu.Margin = new Padding(3, 1, 3, 1);
        btApercu.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        bulle.SetToolTip(btApercu, "Sépare seulement les 20 secondes les plus fournies, puis les ouvre dans le multipiste");
        t3.Controls.Add(btApercu, 2, 1);
        t3.Controls.Add(barre, 0, 2);
        t3.SetColumnSpan(barre, 2);
        t3.Controls.Add(go, 2, 2);
        t3.SetRowSpan(go, 2);
        t3.Controls.Add(etat, 0, 3);
        t3.SetColumnSpan(etat, 2);
        go.Font = new Font("Segoe UI", 11f, FontStyle.Bold);
        go.Click += (s, e) => { if (processus == null) Demarrer(false); else Annuler(); };
        bulle.SetToolTip(rbFlac, "24 bits, sans perte, plus léger que le WAV");
        bulle.SetToolTip(rbMp3, "Les fichiers les plus légers, pratiques à partager. Légère perte de qualité");
        bulle.SetToolTip(rbWav, "Fichiers plus lourds, compatibles avec tous les logiciels audio");
        g3.Controls.Add(t3);

        t.Controls.Add(g1, 0, 0);
        t.Controls.Add(g2, 0, 1);
        t.Controls.Add(g3, 0, 2);

        // who does the work: graphics card or processor
        var t4 = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = new Padding(3, 6, 3, 0) };
        t4.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        t4.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        btVerifier = Bouton("Vérifier", () => ControlerCarte(4));
        btCorriger = Bouton("Corriger...", () => MessageBox.Show(this, raisonCarte + "\n\n" + conseilCarte + "\n\nEnsuite, clique sur « Vérifier ».", "Pourquoi le processeur est utilisé", MessageBoxButtons.OK, MessageBoxIcon.Information));
        btCorriger.Visible = false;
        var cote = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = false, Anchor = AnchorStyles.None, Margin = new Padding(6, 0, 0, 0) };
        cote.Controls.Add(btCorriger);
        cote.Controls.Add(btVerifier);
        bulle.SetToolTip(btVerifier, "Fait calculer la carte graphique pendant quelques secondes, sans séparer de chanson");
        t4.Controls.Add(voyant, 0, 0);
        t4.Controls.Add(cote, 1, 0);
        t.Controls.Add(t4, 0, 3);
        page.Controls.Add(t);
        return page;
    }

    Panel OngletResultats()
    {
        var page = new Panel { Text = "Résultats", Padding = new Padding(8) };
        var t = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3 };
        t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        t.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        t.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        t.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        resultats.Columns.Add("Piste", 210);
        resultats.Columns.Add("Chanson", 300);
        resultats.Columns.Add("Modèle", 160);
        resultats.Columns.Add("Niveau", 100, HorizontalAlignment.Right);
        resultats.Columns.Add("Fichier", 260);
        resultats.OwnerDraw = true;
        resultats.DrawItem += (s, e) => e.DrawDefault = true;
        resultats.DrawSubItem += (s, e) => e.DrawDefault = true;
        resultats.DrawColumnHeader += (s, e) =>
        {
            using (var f = new SolidBrush(Theme.Fond)) e.Graphics.FillRectangle(f, e.Bounds);
            using (var p = new Pen(Theme.Bord)) e.Graphics.DrawRectangle(p, e.Bounds.X - 1, e.Bounds.Y - 1, e.Bounds.Width, e.Bounds.Height);
            var zone = Rectangle.Inflate(e.Bounds, -5, 0);
            TextRenderer.DrawText(e.Graphics, e.Header.Text, resultats.Font, zone, Theme.Texte, TextFormatFlags.VerticalCenter | (e.Header.TextAlign == HorizontalAlignment.Right ? TextFormatFlags.Right : TextFormatFlags.Left));
        };
        // the last column fills the row: Windows paints the empty end of the header in white
        resultats.Resize += (s, e) =>
        {
            int reste = resultats.ClientSize.Width - resultats.Columns.Cast<ColumnHeader>().Take(4).Sum(c => c.Width);
            if (reste > 80) resultats.Columns[4].Width = reste;
        };
        resultats.DoubleClick += (s, e) => Ecouter();
        // drag the selected stems straight into Audition or a folder
        resultats.ItemDrag += (s, e) =>
        {
            var f = Selection();
            if (f.Length > 0) resultats.DoDragDrop(new DataObject(DataFormats.FileDrop, f), DragDropEffects.Copy);
        };
        t.Controls.Add(new Label { Text = "Double-clique pour écouter. Tu peux aussi glisser les pistes vers Audition ou un dossier.", AutoSize = true, Margin = new Padding(3, 3, 3, 8) }, 0, 0);
        t.Controls.Add(resultats, 0, 1);
        t.Controls.Add(Rangee(Bouton("Ouvrir dans le multipiste", OuvrirMultipiste), Bouton("Écouter", Ecouter), Bouton("Ouvrir le dossier", OuvrirDossier), Bouton("Effacer la liste", () => resultats.Items.Clear())), 0, 2);
        page.Controls.Add(t);
        return page;
    }

    Panel OngletReglages()
    {
        var page = new Panel { Text = "Réglages", Padding = new Padding(16) };
        var t = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 3 };
        t.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        t.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var intro = new Label { Text = "Dossiers où les modèles sont installés. L'application les trouve seule s'ils s'appellent DeFormer et MSST-Mega53, dans Windows ou dans WSL.", AutoSize = true, Margin = new Padding(3, 3, 3, 12) };
        t.Controls.Add(intro, 0, 0);
        t.SetColumnSpan(intro, 3);
        int r = 1;
        foreach (var x in new[] { Tuple.Create("DeFormer :", dosDeFormer, etatDeFormer), Tuple.Create("Mega 53 :", dosMega, etatMega) })
        {
            var boite = x.Item2;
            t.Controls.Add(new Label { Text = x.Item1, AutoSize = true, Anchor = AnchorStyles.Left }, 0, r);
            t.Controls.Add(boite, 1, r);
            t.Controls.Add(Bouton("Parcourir...", () => { Parcourir(boite); Verifier(); }), 2, r);
            t.Controls.Add(x.Item3, 1, r + 1);
            bool deformer = boite == dosDeFormer;
            var b = Bouton("Installer...", () => { if (installeur == null) Installer(deformer); else installeur.Annuler(); });
            b.Visible = false;
            b.Margin = new Padding(3, 0, 3, 14);
            bulle.SetToolTip(b, "Facultatif : télécharge et installe tout ce qu'il faut dans Windows");
            btInstaller[deformer ? 0 : 1] = b;
            t.Controls.Add(b, 2, r + 1);
            x.Item3.Margin = new Padding(3, 0, 3, 14);
            boite.Leave += (s, e) => Verifier();
            r += 2;
        }
        t.Controls.Add(new Label { Text = "Apparence :", AutoSize = true, Anchor = AnchorStyles.Left }, 0, r);
        t.Controls.Add(Rangee(apparence), 1, r);
        apparence.Items.AddRange(new object[] { "Comme Windows", "Clair", "Sombre" });
        apparence.Choisi(() =>
        {
            reglages.Apparence = Apparences[apparence.SelectedIndex];
            Habiller();
            Sauver();
        });
        boutonMaj = Bouton("Vérifier maintenant", () => { if (maj == null) { reglages.Refusees.Clear(); MettreAJour(); } else maj.Annuler(); });
        t.Controls.Add(new Label { Text = "Modèles :", AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(3, 18, 3, 3) }, 0, r + 1);
        cbMaj.Margin = new Padding(3, 18, 3, 3);
        t.Controls.Add(cbMaj, 1, r + 1);
        t.Controls.Add(Rangee(boutonMaj), 1, r + 2);
        t.Controls.Add(etatMaj, 1, r + 3);
        cbMaj.CheckedChanged += (s, e) => { if (!remplit) Sauver(); };
        btApp = Bouton("Vérifier", () => { if (nouvelleApp == null) ChercherApp(true); else InstallerApp(); });
        t.Controls.Add(new Label { Text = "Application :", AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(3, 18, 3, 3) }, 0, r + 4);
        var ligneApp = Rangee(btApp, Bouton("Page des versions", () => Lancer(MajApplication.Page, "")));
        ligneApp.Margin = new Padding(0, 15, 0, 0);
        t.Controls.Add(ligneApp, 1, r + 4);
        t.Controls.Add(etatApp, 1, r + 5);
        page.Controls.Add(t);
        return page;
    }

    // ------------------------------------------------------------------ optional installation of a model

    readonly Button[] btInstaller = new Button[2];
    Installeur installeur;

    void Installer(bool deformer)
    {
        string nom = deformer ? "DeFormer" : "Mega 53", choisi = null;
        using (var f = new Form { Text = "Installer " + nom, Font = Font, FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false, ShowInTaskbar = false, StartPosition = FormStartPosition.CenterParent, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(14) })
        {
            int large = Font.Height * 34;
            var t = new TableLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 2 };
            t.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            t.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            var texte = new Label { AutoSize = true, MaximumSize = new Size(large, 0), Margin = new Padding(3, 3, 3, 14), Text =
                "L'application va installer " + nom + " dans Windows, sans WSL ni ligne de commande :\n\n"
                + "  •  le code officiel, à la version essayée avec cette application\n  •  Python et PyTorch, avec l'outil Pixi (environ 4 Go)\n  •  le modèle (" + (deformer ? "0,6" : "1,4") + " Go)\n\n"
                + "Compte de 5 à 30 minutes selon ta connexion, et 10 Go libres. Il faut une carte NVIDIA avec un pilote récent. "
                + "Tu peux annuler, puis reprendre plus tard."
                + (deformer ? "\n\nLicence de DeFormer : CC-BY-NC 4.0, usage non commercial seulement." : "") };
            t.Controls.Add(texte, 0, 0);
            t.SetColumnSpan(texte, 2);
            var boite = new TextBox { Text = Installeur.Proposer(deformer), Width = large - 110, Anchor = AnchorStyles.Left | AnchorStyles.Right };
            t.Controls.Add(boite, 0, 1);
            t.Controls.Add(Bouton("Parcourir...", () => { Parcourir(boite); }), 1, 1);
            var refus = new Label { AutoSize = true, MaximumSize = new Size(large, 0), Margin = new Padding(3, 6, 3, 6), Text = " " };
            t.Controls.Add(refus, 0, 2);
            t.SetColumnSpan(refus, 2);
            var ok = Bouton("Installer", () => { refus.Text = Installeur.Refus(deformer, boite.Text.Trim()) ?? ""; if (refus.Text == "") { choisi = boite.Text.Trim(); f.DialogResult = DialogResult.OK; } });
            var non = Bouton("Annuler", () => f.DialogResult = DialogResult.Cancel);
            var rangee = Rangee(ok, non);
            t.Controls.Add(rangee, 0, 3);
            t.SetColumnSpan(rangee, 2);
            f.Controls.Add(t);
            f.AcceptButton = ok;
            f.CancelButton = non;
            Theme.Appliquer(f);
            refus.ForeColor = Theme.Erreur;
            if (f.ShowDialog(this) != DialogResult.OK) return;
        }
        var zone = deformer ? etatDeFormer : etatMega;
        var ici = installeur = new Installeur(deformer, choisi, x => Poster(() => { if (installeur != null) zone.Text = x; }), x => Poster(() => Noter(x)));
        zone.ForeColor = Theme.Texte;
        zone.Text = "Préparation...";
        btInstaller[deformer ? 0 : 1].Text = "Annuler";
        btInstaller[deformer ? 1 : 0].Enabled = false;
        Noter("=== Installation de " + nom + " dans " + choisi);
        System.Threading.ThreadPool.QueueUserWorkItem(_ =>
        {
            string probleme = null;
            try { ici.Lancer(); }
            catch (OperationCanceledException) { probleme = ""; }
            catch (Exception e) { probleme = e.Message; Poster(() => Noter(e.ToString())); }
            Poster(() =>
            {
                installeur = null;
                btInstaller[0].Text = btInstaller[1].Text = "Installer...";
                btInstaller[0].Enabled = btInstaller[1].Enabled = true;
                if (probleme == null) (deformer ? dosDeFormer : dosMega).Text = choisi;
                Verifier();
                Sauver();
                if (probleme == null) Refuser(nom + " est installé dans " + choisi + ".");
                else if (probleme != "") Refuser("L'installation de " + nom + " n'a pas abouti.\n\n" + probleme + "\n\nClique de nouveau sur « Installer... » avec le même dossier : elle reprendra où elle s'est arrêtée. Les détails sont dans l'onglet Journal.");
            });
        });
    }

    // ------------------------------------------------------------------ the application itself

    Button btApp;
    readonly Label etatApp = new Label { AutoSize = true, Text = "" };
    MajApplication nouvelleApp;

    void ChercherApp(bool demande)
    {
        btApp.Enabled = false;
        if (demande) etatApp.Text = "Vérification...";
        System.Threading.ThreadPool.QueueUserWorkItem(_ =>
        {
            MajApplication m = null;
            string bilan;
            try { m = MajApplication.Chercher(); bilan = m == null ? "À jour." : "La version " + m.Version + " est disponible."; }
            catch (UnauthorizedAccessException) { bilan = "Le dépôt est privé : l'application ne peut pas vérifier seule. Ouvre la page des versions, connecté à GitHub."; }
            catch (Exception e) { bilan = "Vérification impossible : " + e.Message; }
            Poster(() =>
            {
                btApp.Enabled = true;
                nouvelleApp = m;
                btApp.Text = m == null ? "Vérifier" : "Installer la version " + m.Version;
                if (demande || m != null) etatApp.Text = bilan;
                if (m != null) Noter("Application : " + bilan + " Voir l'onglet Réglages.");
            });
        });
    }

    void InstallerApp()
    {
        if (processus != null || installeur != null || maj != null) { Refuser("Attends la fin du travail en cours."); return; }
        btApp.Enabled = false;
        var m = nouvelleApp;
        System.Threading.ThreadPool.QueueUserWorkItem(_ =>
        {
            string probleme = null;
            try { m.Installer(x => Poster(() => etatApp.Text = x), x => Poster(() => Noter(x)), () => false); }
            catch (Exception e) { probleme = e.Message; }
            Poster(() =>
            {
                btApp.Enabled = true;
                if (probleme != null) { etatApp.Text = "Mise à jour impossible : " + probleme; return; }
                Sauver();
                Close();
                MajApplication.Relancer();
            });
        });
    }

    // ------------------------------------------------------------------ model updates

    void MettreAJour()
    {
        if (maj != null) return;
        Verifier();
        Sauver();
        maj = new MiseAJour(reglages, dosDeFormer.Text, dosMega.Text, x => Poster(() => etatMaj.Text = x), x => Poster(() => Noter(x)), () => processus != null, Essayer);
        boutonMaj.Text = "Annuler la mise à jour";
        var m = maj;
        System.Threading.ThreadPool.QueueUserWorkItem(_ =>
        {
            string bilan;
            try { bilan = m.Lancer(); } catch (Exception e) { bilan = "Mise à jour impossible : " + e.Message; }
            Poster(() =>
            {
                maj = null;
                boutonMaj.Text = "Vérifier maintenant";
                etatMaj.Text = bilan;
                Noter(bilan);
                Verifier();
                Sauver();
            });
        });
    }

    /// <summary>Load and run a downloaded model before installing it. Worker thread. Returns the problem, or null.</summary>
    string Essayer(Installation inst, string type, string poids, string config)
    {
        ExtraireMoteur();
        var json = Path.Combine(DossierMoteur, "essai.json");
        File.WriteAllText(json, new JavaScriptSerializer().Serialize(new Dictionary<string, object>
        {
            { "type", type }, { "dossier", inst.Chemin(inst.Dossier) }, { "modele", inst.Chemin(poids) }, { "config", inst.Chemin(config) }, { "pistes", new string[0] }, { "essai", true }, { "wsl", inst.DansWsl },
        }), new UTF8Encoding(false));
        string probleme = "le moteur s'est arrêté sans réponse";
        using (var p = new Process { StartInfo = Commande(inst, json) })
        {
            p.OutputDataReceived += (s, e) =>
            {
                if (e.Data == null || !e.Data.StartsWith("@@")) return;
                var m = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(e.Data.Substring(2));
                if ((string)m["e"] == "fatal") probleme = (string)m["texte"];
                if ((string)m["e"] != "valide") return;
                probleme = null;
                if (type == "mega") reglages.PistesEnPlus = ((System.Collections.IEnumerable)m["pistes"]).Cast<string>().Where(x => !Catalogue.Mega.Any(g => g.Value.Any(q => q.Id == x))).ToList();
            };
            p.ErrorDataReceived += (s, e) => { if (e.Data != null) Poster(() => Noter(e.Data)); };
            p.Start();
            essai = p;
            p.BeginOutputReadLine();
            p.BeginErrorReadLine();
            p.WaitForExit();
            essai = null;
        }
        return probleme;
    }

    // ------------------------------------------------------------------ state

    static readonly string[] Apparences = { "windows", "clair", "sombre" };

    void Habiller()
    {
        Theme.Choisir(reglages.Apparence);
        SuspendLayout();
        Theme.Appliquer(this);
        onglets.Colorer();
        multipiste.Colorer();
        doublons.ForeColor = Theme.Alerte;
        go.BackColor = Theme.Accent;
        go.ForeColor = Theme.Sombre ? Theme.Fond : Color.White;
        foreach (ListViewItem i in resultats.Items) i.ForeColor = i.SubItems[3].Text == PresqueVide ? Theme.Attenue : Theme.Texte;
        ResumeLayout();
        Verifier();
        Actualiser();
        Refresh();
    }

    void Restaurer()
    {
        remplit = true;
        dosDeFormer.Text = Installation.Trouver(reglages.DossierDeFormer, "DeFormer", "deformer");
        dosMega.Text = Installation.Trouver(reglages.DossierMega, "MSST-Mega53", "utils");
        sortie.Text = reglages.Sortie;
        if (sortie.Text == "")
        {
            var pres = dosMega.Text != "" ? dosMega.Text : dosDeFormer.Text;
            var parent = pres != "" && !Wsl.Est(pres) ? Path.GetDirectoryName(pres.TrimEnd('\\', '/')) : null;
            sortie.Text = Path.Combine(parent ?? Environment.GetFolderPath(Environment.SpecialFolder.MyMusic), "Pistes séparées");
        }
        rbWav.Checked = reglages.Format == "wav";
        rbMp3.Checked = reglages.Format == "mp3";
        rbFlac.Checked = !rbWav.Checked && !rbMp3.Checked;
        cbDeFormer.Checked = reglages.DeFormer;
        cbMega.Checked = reglages.Mega;
        cbMaj.Checked = reglages.MajAuto;
        etatMaj.Text = reglages.DerniereVerification == "" ? "Jamais vérifié." : "Dernière vérification : " + reglages.DerniereVerification;
        apparence.SelectedIndex = Math.Max(0, Array.IndexOf(Apparences, reglages.Apparence));
        remplit = false;
        Cocher(pistesDeFormer, reglages.PistesDeFormer);
        Cocher(pistesMega, reglages.PistesMega ?? Catalogue.Groupes[0].Value.Split(' ').ToList());
        Habiller();
        etat.Text = "Prêt.";
    }

    // ------------------------------------------------------------------ graphics card or processor

    Process controle;
    int numeroControle;
    string cleControle, nomCarte = "", raisonCarte = "", conseilCarte = "";
    bool? surCarte;
    readonly List<double> usages = new List<double>();
    bool calcul;            // the model itself is computing, not loading

    /// <summary>Ask each installed model's Python whether it can use the card. With a duration, make it work so the gauges move.</summary>
    void ControlerCarte(int secondes)
    {
        if (processus != null) return;
        string a = dosDeFormer.Text, b = dosMega.Text;
        int n = ++numeroControle;
        ArreterControle();
        btVerifier.Enabled = false;
        voyant.Mesurer(null, null, null, null);
        voyant.Montrer(Voyant.Etats.Inconnu, "Vérification de la carte graphique...", "Quelques secondes.");
        System.Threading.ThreadPool.QueueUserWorkItem(_ =>
        {
            string bilan = null;
            bool vu = false;
            foreach (var x in new[] { Tuple.Create("DeFormer", Installation.DeFormer(a)), Tuple.Create("Mega 53", Installation.Mega(b)) })
            {
                if (x.Item2.Probleme != null || n != numeroControle) continue;
                string titre = x.Item1;
                bool repondu = false, carte = false;
                try
                {
                    ExtraireMoteur();
                    var json = Path.Combine(DossierMoteur, "controle.json");
                    File.WriteAllText(json, new JavaScriptSerializer().Serialize(new Dictionary<string, object> { { "type", "controle" }, { "secondes", secondes }, { "wsl", x.Item2.DansWsl } }), new UTF8Encoding(false));
                    using (var p = new Process { StartInfo = Commande(x.Item2, json) })
                    {
                        p.OutputDataReceived += (s, e) =>
                        {
                            var texte = (e.Data ?? "").Replace("\0", "");
                            if (!texte.StartsWith("@@")) { if (texte != "") Poster(() => Noter(texte)); return; }
                            var m = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(texte.Substring(2));
                            if ((string)m["e"] == "fatal") bilan = titre + " : " + m["texte"];
                            if ((string)m["e"] == "appareil") { repondu = true; carte = (bool)m["cuda"]; }
                            Poster(() => { if (n == numeroControle) Materiel(m, titre); });
                        };
                        p.ErrorDataReceived += (s, e) => { if (!string.IsNullOrEmpty(e.Data)) Poster(() => Noter(e.Data.Replace("\0", ""))); };
                        p.Start();
                        controle = p;
                        p.BeginOutputReadLine();
                        p.BeginErrorReadLine();
                        p.WaitForExit();
                        controle = null;
                    }
                }
                catch (Exception e) { bilan = e.Message; }
                if (repondu) vu = true; else if (bilan == null) bilan = titre + " n'a pas répondu.";
                if (!carte) break;          // keep the bad news on screen
            }
            Poster(() =>
            {
                if (n != numeroControle) return;
                btVerifier.Enabled = processus == null;
                voyant.Mesurer(null, null, null, null);
                if (surCarte == true && vu && bilan == null) Repos();
                else if (bilan != null) { voyant.Montrer(Voyant.Etats.Inconnu, "La vérification n'a pas abouti.", bilan + " Voir l'onglet Journal."); }
                else if (!vu) voyant.Montrer(Voyant.Etats.Inconnu, "Carte graphique pas encore vérifiée.", "Il faut d'abord un modèle prêt : voir l'onglet Réglages.");
            });
        });
    }

    void ArreterControle()
    {
        var p = controle;
        controle = null;
        if (p != null) Tuer(p);
    }

    /// <summary>Events of the engine about the hardware: which device, then one measurement per second.</summary>
    void Materiel(Dictionary<string, object> m, string titre)
    {
        if ((string)m["e"] == "appareil")
        {
            surCarte = (bool)m["cuda"];
            usages.Clear();
            calcul = false;
            nomCarte = (string)m["nom"];
            raisonCarte = surCarte.Value ? "" : (string)m["raison"];
            conseilCarte = surCarte.Value ? "" : (string)m["conseil"];
            btCorriger.Visible = !surCarte.Value;
            Noter("Appareil (" + titre + ") : " + nomCarte);
            if (surCarte.Value) voyant.Montrer(Voyant.Etats.Bon, titre + " utilise la carte graphique.", nomCarte);
            else
            {
                Noter("ATTENTION : la carte graphique n'est pas utilisée, le calcul sera très lent.\r\n" + raisonCarte + "\r\n" + conseilCarte.Replace("\n", "\r\n"));
                voyant.Montrer(Voyant.Etats.Mauvais, titre + " utilise le processeur et la mémoire vive : très lent.", raisonCarte);
            }
        }
        if ((string)m["e"] != "mesure" || surCarte == null) return;
        Func<string, double?> lire = x => m[x] == null ? (double?)null : Convert.ToDouble(m[x]);
        double? gpu = lire("gpu"), vram = lire("vram"), total = lire("vram_total");
        voyant.Mesurer(gpu, vram, total, lire("cpu"));
        if (!surCarte.Value) return;
        if (calcul && gpu != null) usages.Add(gpu.Value);
        if (vram != null && total > 0 && vram / total > 0.97)
            voyant.Montrer(Voyant.Etats.Attention, "Mémoire vidéo presque pleine.", "Le surplus peut déborder dans la mémoire vive, beaucoup plus lente. Ferme les jeux et le navigateur.");
        else if (usages.Count >= 15 && usages.Skip(usages.Count - 15).Average() < 15)
            voyant.Montrer(Voyant.Etats.Attention, "La carte graphique travaille très peu.", nomCarte);
        else voyant.Montrer(Voyant.Etats.Bon, titre + " utilise la carte graphique.", nomCarte);
    }

    /// <summary>Nothing running any more: keep the verdict, and what the last separation really used.</summary>
    void Repos()
    {
        if (surCarte == null) return;
        voyant.Mesurer(null, null, null, null);
        var moyenne = usages.Count > 0 ? " Dernière séparation : carte utilisée à " + Math.Round(usages.Average()) + " % en moyenne." : "";
        if (surCarte.Value) voyant.Montrer(Voyant.Etats.Bon, "Carte graphique prête.", nomCarte + "." + moyenne);
        else voyant.Montrer(Voyant.Etats.Mauvais, "Carte graphique non utilisée : le processeur fait le calcul, très lentement.", raisonCarte);
    }

    int verification;

    /// <summary>Check both folders in the background, because the first access to WSL takes a few seconds.</summary>
    void Verifier()
    {
        int v = ++verification;
        string a = dosDeFormer.Text, b = dosMega.Text;
        Action<Label, Installation> montrer = (l, i) =>
        {
            if (installeur != null) return;     // the label shows its progress
            btInstaller[l == etatDeFormer ? 0 : 1].Visible = i.Probleme != null || i.DansWsl;
            if (i.Dossier == "") { l.Text = "Non installé"; l.ForeColor = Theme.Attenue; return; }
            l.Text = i.Probleme == null ? "Prêt" + (i.DansWsl ? " (WSL, " + i.Distribution + ")" : "") : "Problème : " + i.Probleme;
            l.ForeColor = i.Probleme == null ? Theme.Succes : Theme.Erreur;
        };
        System.Threading.ThreadPool.QueueUserWorkItem(_ =>
        {
            string da = Wsl.Interpreter(a), db = Wsl.Interpreter(b);
            Installation x = Installation.DeFormer(da), y = Installation.Mega(db);
            var modeles = x.Probleme == null ? Installation.ModelesDeFormer(da).Select(f => Path.GetFileName(f)).Distinct().ToArray() : new string[0];
            Poster(() =>
            {
                if (v != verification) return;
                if (da != a) dosDeFormer.Text = da;
                if (db != b) dosMega.Text = db;
                montrer(etatDeFormer, x);
                montrer(etatMega, y);
                var choisi = modeleDeFormer.SelectedItem as string;
                modeleDeFormer.Items.Clear();
                modeleDeFormer.Items.AddRange(modeles);
                if (modeles.Length > 0) modeleDeFormer.SelectedIndex = Math.Max(0, Array.IndexOf(modeles, choisi));
                modeleDeFormer.Visible = modeles.Length > 1;
                var cle = (x.Probleme == null ? x.Python : "") + "|" + (y.Probleme == null ? y.Python : "");
                if (cle != cleControle && processus == null) { cleControle = cle; surCarte = null; btCorriger.Visible = false; ControlerCarte(0); }
            });
        });
    }

    /// <summary>Nothing found on the Windows side: look in the home folders of WSL.</summary>
    void ChercherDansWsl(Action ensuite)
    {
        bool a = dosDeFormer.Text == "", b = dosMega.Text == "";
        if (!a && !b) { ensuite(); return; }
        System.Threading.ThreadPool.QueueUserWorkItem(_ =>
        {
            string x = a ? Wsl.Chercher("DeFormer", "deformer") : "", y = b ? Wsl.Chercher("MSST-Mega53", "utils") : "";
            Poster(() =>
            {
                if (x != "" && dosDeFormer.Text == "") dosDeFormer.Text = x;
                if (y != "" && dosMega.Text == "") dosMega.Text = y;
                if (x != "" || y != "") { Verifier(); Sauver(); }
                ensuite();
            });
        });
    }

    void Cocher(Grille grille, ICollection<string> ids)
    {
        grille.Cocher(ids);
        Actualiser();
    }

    void Actualiser()
    {
        if (remplit) return;
        var mega = pistesMega.Cochees;
        remplit = true;
        var i = Array.FindIndex(Catalogue.Groupes, g => g.Value == "*" ? mega.Count == pistesMega.Nombre
            : new HashSet<string>(g.Value.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries)).SetEquals(mega));
        groupe.SelectedIndex = i + 1;
        remplit = false;
        bool libre = processus == null;
        pistesDeFormer.Actif = cbDeFormer.Checked && libre;
        pistesMega.Actif = cbMega.Checked && libre;

        var notes = new List<string>();
        if (cbMega.Checked)
            foreach (var g in Catalogue.Contient)
            {
                if (!mega.Contains(g.Key)) continue;
                var d = g.Value.Split(' ').Where(mega.Contains).Select(x => Catalogue.Nom(x)).ToArray();
                if (d.Length > 0) notes.Add("« " + Catalogue.Nom(g.Key) + " » contient déjà : " + (d.Length > 5 ? d.Length + " autres pistes cochées" : string.Join(", ", d)) + ".");
            }
        doublons.Text = notes.Count == 0 ? "" : (notes.Count > 2 ? "Plusieurs pistes cochées se recoupent (une famille et ses instruments)." : string.Join(" ", notes))
                        + " C'est permis, mais ne les mixe pas ensemble.";
        if (processus != null) btVerifier.Enabled = false; else if (controle == null) btVerifier.Enabled = true;
        btApercu.Enabled = libre;
        go.Text = processus == null ? "Séparer" : "Annuler";
    }

    void Sauver()
    {
        reglages.DossierDeFormer = dosDeFormer.Text;
        reglages.DossierMega = dosMega.Text;
        reglages.Sortie = sortie.Text;
        reglages.Format = FormatCoche;
        reglages.DeFormer = cbDeFormer.Checked;
        reglages.Mega = cbMega.Checked;
        reglages.MajAuto = cbMaj.Checked;
        reglages.PistesDeFormer = pistesDeFormer.Cochees;
        reglages.PistesMega = pistesMega.Cochees;
        reglages.Enregistrer();
    }

    // ------------------------------------------------------------------ files

    void Choisir()
    {
        using (var d = new OpenFileDialog { Multiselect = true, Filter = "Audio et vidéo|" + string.Join(";", Audio.Select(x => "*" + x)) + "|Tous les fichiers|*.*" })
            if (d.ShowDialog(this) == DialogResult.OK) Ajouter(d.FileNames);
    }

    void Ajouter(IEnumerable<string> chemins)
    {
        foreach (var c in chemins ?? new string[0])
        {
            IEnumerable<string> f = new[] { c };
            try
            {
                if (Directory.Exists(c)) f = Directory.GetFiles(c).Where(x => Audio.Contains(Path.GetExtension(x).ToLowerInvariant())).OrderBy(x => x);
                foreach (var x in f) if (File.Exists(x) && !fichiers.Items.Contains(Path.GetFullPath(x))) fichiers.Items.Add(Path.GetFullPath(x));
            }
            catch (Exception e) { Noter(e.Message); }
        }
    }

    void Parcourir(TextBox boite)
    {
        using (var d = new FolderBrowserDialog { SelectedPath = Directory.Exists(boite.Text) ? boite.Text : "" })
            if (d.ShowDialog(this) == DialogResult.OK) boite.Text = d.SelectedPath;
    }

    string[] Selection()
    {
        return resultats.SelectedItems.Cast<ListViewItem>().Select(i => (string)i.Tag).Where(File.Exists).ToArray();
    }

    void Lancer(string fichier, string arguments)
    {
        try { Process.Start(new ProcessStartInfo(fichier, arguments) { UseShellExecute = true }); }
        catch (Exception e) { MessageBox.Show(this, "Impossible d'ouvrir : " + fichier + "\n\n" + e.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning); }
    }

    void Ecouter()
    {
        var f = Selection();
        if (f.Length > 0) Lancer(f[0], "");
    }

    void OuvrirMultipiste()
    {
        var f = Selection().FirstOrDefault() ?? resultats.Items.Cast<ListViewItem>().Select(i => (string)i.Tag).LastOrDefault(File.Exists);
        if (f == null) { Refuser("Aucun résultat à ouvrir pour l'instant."); return; }
        multipiste.Ouvrir(Path.GetDirectoryName(f));
        onglets.SelectedIndex = PageMultipiste;
    }

    protected override bool ProcessCmdKey(ref Message m, Keys k)
    {
        return onglets.SelectedIndex == PageMultipiste && multipiste.Touche(k) || base.ProcessCmdKey(ref m, k);
    }

    void OuvrirDossier()
    {
        var f = Selection();
        if (f.Length > 0) Lancer("explorer.exe", "/select,\"" + f[0] + "\"");
        else if (resultats.Items.Count > 0) Lancer(Path.GetDirectoryName((string)resultats.Items[resultats.Items.Count - 1].Tag), "");
        else if (Directory.Exists(sortie.Text)) Lancer(sortie.Text, "");
    }

    // ------------------------------------------------------------------ work

    void Refuser(string texte) { MessageBox.Show(this, texte, Text, MessageBoxButtons.OK, MessageBoxIcon.Information); }

    void Demarrer(bool extrait)
    {
        if (processus != null) return;
        file.Clear();
        if (maj != null && maj.Installe) { Refuser("Une nouvelle version d'un modèle est en cours d'installation. Réessaie dans une minute."); return; }
        if (fichiers.Items.Count == 0) { Refuser("Ajoute au moins une chanson."); return; }
        if (!cbDeFormer.Checked && !cbMega.Checked) { Refuser("Coche au moins un modèle : DeFormer ou Mega 53."); return; }
        if (cbDeFormer.Checked)
        {
            var inst = Installation.DeFormer(dosDeFormer.Text);
            if (inst.Probleme == null && modeleDeFormer.SelectedItem != null)
                inst.Modele = Installation.ModelesDeFormer(inst.Dossier).First(f => Path.GetFileName(f) == (string)modeleDeFormer.SelectedItem);
            if (!Planifier("deformer", "DeFormer", inst, pistesDeFormer.Cochees)) return;
        }
        if (cbMega.Checked && !Planifier("mega", "Mega 53", Installation.Mega(dosMega.Text), pistesMega.Cochees)) return;
        try
        {
            sortie.Text = Path.GetFullPath(sortie.Text.Trim());
            Directory.CreateDirectory(sortie.Text);
            ExtraireMoteur();
        }
        catch (Exception e) { Refuser("Impossible d'écrire dans le dossier de sortie.\n\n" + e.Message); return; }

        Sauver();
        multipiste.Liberer();       // its files may be overwritten
        aTraiter = fichiers.Items.Cast<string>().ToList();
        sortieChoisie = sortie.Text;
        formatChoisi = FormatCoche;
        apercu = extrait;
        dernierDossier = null;
        nbTravaux = file.Count;
        travauxFinis = nbErreurs = nbReussis = index = 0;
        annule = false;
        barre.Value = 0;
        numeroControle++;
        ArreterControle();
        usages.Clear();
        Suivant();
    }

    static readonly object verrouMoteur = new object();

    internal static void ExtraireMoteur()
    {
        lock (verrouMoteur)
        {
            Directory.CreateDirectory(DossierMoteur);
            foreach (var r in new[] { "moteur.py", "separate_lowmem.py" })
                using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream(r))
                using (var f = File.Create(Path.Combine(DossierMoteur, r))) s.CopyTo(f);
        }
    }

    internal static ProcessStartInfo Commande(Installation inst, string json)
    {
        // inside WSL the engine starts in the current Windows folder, so plain file names are enough
        var p = inst.DansWsl
            ? new ProcessStartInfo(Wsl.Programme, "-d " + inst.Distribution + " --exec " + (inst.Python.Contains(" ") ? "\"" + inst.Python + "\"" : inst.Python) + " -u moteur.py " + Path.GetFileName(json)) { WorkingDirectory = DossierMoteur, RedirectStandardInput = true }
            : new ProcessStartInfo(inst.Python, "-u \"" + Path.Combine(DossierMoteur, "moteur.py") + "\" \"" + json + "\"") { WorkingDirectory = inst.Dossier };
        p.UseShellExecute = false;
        p.CreateNoWindow = p.RedirectStandardOutput = p.RedirectStandardError = true;
        p.StandardOutputEncoding = p.StandardErrorEncoding = Encoding.UTF8;
        if (!inst.DansWsl) inst.Preparer(p);
        return p;
    }

    /// <summary>Stop the engine. Killing wsl.exe would leave it running in Linux: there, closing its input makes it quit.</summary>
    internal static void Tuer(Process p)
    {
        try
        {
            if (!p.StartInfo.RedirectStandardInput) { p.Kill(); return; }
            p.StandardInput.Close();
            System.Threading.ThreadPool.QueueUserWorkItem(_ => { try { if (!p.WaitForExit(4000)) p.Kill(); } catch { } });
        }
        catch { }
    }

    internal static string DossierMoteur { get { return Path.Combine(Reglages.Dossier, "moteur"); } }

    bool Planifier(string type, string titre, Installation inst, List<string> pistes)
    {
        if (inst.Probleme != null)
        {
            Refuser(titre + " n'est pas prêt : " + inst.Probleme + ".\n\nVérifie son dossier dans l'onglet Réglages.");
            onglets.SelectedIndex = PageReglages;
            return false;
        }
        if (pistes.Count == 0) { Refuser("Coche au moins une piste pour " + titre + "."); return false; }
        file.Enqueue(new Travail { Type = type, Titre = titre, Inst = inst, Pistes = pistes });
        return true;
    }

    void Suivant()
    {
        if (annule || file.Count == 0) { Terminer(); return; }
        enCours = file.Dequeue();
        fatal = finRecue = false;
        index = 0;
        // DeFormer's environment has ffmpeg; it serves both models when they live on the same side
        var ffmpeg = new[] { Installation.DeFormer(dosDeFormer.Text), enCours.Inst }.Where(i => i.Distribution == enCours.Inst.Distribution && i.Python != null).Select(i => i.FFmpeg).FirstOrDefault(f => f != "") ?? "";
        var tache = new Dictionary<string, object>
        {
            { "type", enCours.Type }, { "dossier", enCours.Inst.Chemin(enCours.Inst.Dossier) }, { "modele", enCours.Inst.Chemin(enCours.Inst.Modele) }, { "config", enCours.Inst.Chemin(enCours.Inst.Config) }, { "wsl", enCours.Inst.DansWsl },
            { "pistes", enCours.Pistes }, { "fichiers", aTraiter }, { "sortie", sortieChoisie }, { "sous_dossier", enCours.Titre + (apercu ? " (aperçu)" : "") }, { "apercu", apercu ? 20 : 0 },
            { "format", formatChoisi }, { "ffmpeg", ffmpeg },
        };
        var json = Path.Combine(DossierMoteur, "tache.json");
        try
        {
            File.WriteAllText(json, new JavaScriptSerializer().Serialize(tache), new UTF8Encoding(false));
            Noter("=== " + enCours.Titre + " : " + string.Join(", ", enCours.Pistes));
            var proc = new Process { StartInfo = Commande(enCours.Inst, json) };
            DataReceivedEventHandler recu = (s, e) => { if (e.Data != null) Poster(() => { if (processus == proc) Ligne(e.Data); }); };
            proc.OutputDataReceived += recu;
            proc.ErrorDataReceived += recu;
            proc.Start();
            processus = proc;
            proc.BeginOutputReadLine();
            proc.BeginErrorReadLine();
            // WaitForExit() without a timeout also waits for the last lines of output
            System.Threading.ThreadPool.QueueUserWorkItem(_ => { try { proc.WaitForExit(); } catch (InvalidOperationException) { } Poster(() => { if (processus == proc) FinProcessus(); }); });
        }
        catch (Exception e)
        {
            processus = null;
            file.Clear();
            nbErreurs++;
            Noter(e.ToString());
            Refuser("Impossible de démarrer " + enCours.Titre + ".\n\n" + e.Message);
            Terminer();
            return;
        }
        etat.Text = enCours.Titre + " : démarrage...";
        Actualiser();
    }

    void Poster(Action a)
    {
        try { if (IsHandleCreated && !IsDisposed) BeginInvoke(a); } catch (InvalidOperationException) { }
    }

    void Noter(string texte) { journal.AppendText(texte + Environment.NewLine); }

    void Ligne(string texte)
    {
        texte = texte.Replace("\0", "");        // wsl.exe writes its own messages in UTF-16
        if (!texte.StartsWith("@@")) { Noter(texte); return; }
        Dictionary<string, object> m;
        try { m = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(texte.Substring(2)); }
        catch { Noter(texte); return; }
        var prefixe = enCours.Titre + (aTraiter.Count > 1 ? " (" + (index + 1) + "/" + aTraiter.Count + ")" : "") + " : ";
        switch ((string)m["e"])
        {
            case "etat": etat.Text = prefixe + m["texte"]; break;
            case "info": Noter((string)m["texte"]); break;
            case "appareil":
            case "mesure":
                Materiel(m, enCours.Titre);
                break;
            case "fichier":
                index = Convert.ToInt32(m["index"]);
                debutFichier = DateTime.Now;
                Noter("--- " + m["nom"]);
                etat.Text = enCours.Titre + (aTraiter.Count > 1 ? " (" + (index + 1) + "/" + aTraiter.Count + ")" : "") + " : " + m["nom"];
                Avancer(0);
                break;
            case "avance":
                double f = Convert.ToDouble(m["fait"]) / Math.Max(1, Convert.ToInt32(m["total"]));
                Avancer(f);
                calcul = true;
                etat.Text = prefixe + Math.Round(100 * f) + " %, reste environ " + Duree((DateTime.Now - debutFichier).TotalSeconds * (1 - f) / Math.Max(f, 1e-6)) + "  -  " + Path.GetFileName(aTraiter[index]);
                break;
            case "piste": AjouterResultat((string)m["nom"], (string)m["chemin"], Convert.ToDouble(m["niveau"])); break;
            case "termine":
                nbReussis++;
                dernierDossier = (string)m["dossier"];
                Avancer(1);
                Noter("Terminé en " + Duree(Convert.ToDouble(m["secondes"])) + " : " + m["dossier"]);
                break;
            case "erreur":
                nbErreurs++;
                Noter("ERREUR (" + Path.GetFileName(aTraiter[Convert.ToInt32(m["index"])]) + ") : " + m["texte"]);
                break;
            case "fatal":
                fatal = true;
                nbErreurs++;
                Noter("ERREUR : " + m["texte"]);
                Refuser(enCours.Titre + " s'est arrêté.\n\n" + m["texte"] + "\n\nLes détails sont dans l'onglet Journal.");
                break;
            case "fin": finRecue = true; break;
        }
    }

    static string Duree(double s)
    {
        int n = (int)Math.Ceiling(s);
        return n < 60 ? n + " s" : (n / 60) + " min " + (n % 60).ToString("00") + " s";
    }

    void Avancer(double fraction)
    {
        double total = (travauxFinis + (index + fraction) / aTraiter.Count) / nbTravaux;
        barre.Value = Math.Max(0, Math.Min(1000, (int)(1000 * total)));
    }

    void AjouterResultat(string id, string chemin, double niveau)
    {
        // a second run replaces the file, so replace its row too
        foreach (var vieux in resultats.Items.Cast<ListViewItem>().Where(i => (string)i.Tag == chemin).ToArray()) resultats.Items.Remove(vieux);
        bool vide = niveau < -40;
        var ligne = new ListViewItem(new[] { Catalogue.Nom(id, enCours.Type == "deformer"), Path.GetFileName(aTraiter[index]), enCours.Titre + (apercu ? " (aperçu)" : ""), vide ? PresqueVide : niveau.ToString("0.0") + " dB", Path.GetFileName(chemin) }) { Tag = chemin };
        ligne.ForeColor = vide ? Theme.Attenue : Theme.Texte;
        resultats.Items.Add(ligne);
    }

    void FinProcessus()
    {
        int code = -1;
        try { code = processus.ExitCode; } catch { }
        processus.Dispose();
        processus = null;
        travauxFinis++;
        if (!annule && !finRecue && !fatal)
        {
            nbErreurs++;
            Noter("Le moteur s'est arrêté sans prévenir (code " + code + ").");
            Refuser(enCours.Titre + " s'est arrêté de façon inattendue (code " + code + ").\n\nLes détails sont dans l'onglet Journal.");
        }
        Suivant();
    }

    void Annuler()
    {
        annule = true;
        file.Clear();
        etat.Text = "Annulation...";
        Tuer(processus);
    }

    void Terminer()
    {
        Actualiser();
        if (usages.Count > 0) Noter("Carte graphique utilisée à " + Math.Round(usages.Average()) + " % en moyenne.");
        Repos();
        if (annule) { barre.Value = 0; etat.Text = "Annulé."; return; }
        if (nbErreurs == 0) barre.Value = 1000;
        etat.Text = nbErreurs == 0 ? "Terminé. Les pistes sont dans " + sortieChoisie
            : (nbReussis > 0 ? "Terminé, mais avec " : "Échec : ") + nbErreurs + (nbErreurs > 1 ? " erreurs" : " erreur") + ". Voir l'onglet Journal.";
        if (apercu && dernierDossier != null)
        {
            etat.Text = "Aperçu prêt. Clique sur « Séparer » pour la chanson complète.";
            multipiste.Ouvrir(dernierDossier);
            onglets.SelectedIndex = PageMultipiste;
        }
        else if (nbReussis > 0) onglets.SelectedIndex = PageResultats;
    }

    void Fermeture(object s, FormClosingEventArgs e)
    {
        if (processus != null)
        {
            if (e.CloseReason == CloseReason.UserClosing && MessageBox.Show(this, "Une séparation est en cours. L'arrêter et quitter ?", Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) { e.Cancel = true; return; }
            annule = true;
            file.Clear();
            var p = processus;
            processus = null;
            if (p != null) Tuer(p);
        }
        multipiste.Liberer();
        if (installeur != null) installeur.Annuler();
        numeroControle++;
        ArreterControle();
        if (maj != null) maj.Annuler();
        var enEssai = essai;
        if (enEssai != null) Tuer(enEssai);
        Sauver();
    }

    [DllImport("user32.dll")]
    static extern bool SetProcessDPIAware();

    [STAThread]
    static void Main(string[] args)
    {
        try { SetProcessDPIAware(); } catch { }
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        MajApplication.Nettoyer();
        Application.Run(new Fenetre(args));
    }
}
