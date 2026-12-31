using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

/// <summary>Play or pause button, with the usual symbols drawn here: no font to depend on.</summary>
class BoutonLecture : Button
{
    bool pause;

    /// <summary>True: a click will pause, so the pause symbol is shown.</summary>
    public bool Pause { get { return pause; } set { if (pause == value && AccessibleName != null) return; pause = value; AccessibleName = value ? "Pause" : "Lecture"; Invalidate(); } }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var g = e.Graphics;
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        float h = Font.Height * 0.80f, x = Width / 2f, y = Height / 2f;
        using (var b = new SolidBrush(Enabled ? Theme.Accent : Theme.Attenue))
            if (pause) { g.FillRectangle(b, x - h * 0.42f, y - h / 2, h * 0.30f, h); g.FillRectangle(b, x + h * 0.12f, y - h / 2, h * 0.30f, h); }
            else g.FillPolygon(b, new[] { new PointF(x - h * 0.38f, y - h * 0.56f), new PointF(x - h * 0.38f, y + h * 0.56f), new PointF(x + h * 0.56f, y) });
    }
}

/// <summary>The « Multipiste » page: song list, transport, tracks, export.</summary>
class Multipiste : Panel
{
    class Dossier
    {
        public string Chemin, Titre;
        public override string ToString() { return Titre; }
    }

    readonly Liste chansons = new Liste(460);
    readonly VuePistes vue = new VuePistes { Dock = DockStyle.Fill, Margin = new Padding(0) };
    readonly VueCarte carte = new VueCarte { Dock = DockStyle.Fill, Margin = new Padding(0), Visible = false };
    readonly VueScene scene = new VueScene { Dock = DockStyle.Fill, Margin = new Padding(0), Visible = false };
    readonly Button[] boutonsVue;
    readonly CheckBox cbScene = new Case { Text = "Entendre la scène", AutoSize = true, Visible = false };
    readonly BoutonLecture lire = new BoutonLecture { Text = " ", AutoSize = true, Padding = new Padding(6, 1, 6, 1), AutoSizeMode = AutoSizeMode.GrowAndShrink, MinimumSize = new Size(70, 0), Pause = false };
    readonly ToolTip bulle = new ToolTip { UseAnimation = false, UseFading = false };
    readonly Reglette tempo = new Reglette("Tempo", 50, 200, 100, true, 1, 5, v => v.ToString("0") + " %");
    readonly Reglette hauteur = new Reglette("Hauteur", -12, 12, 0, false, 1, 0.1, v => v == 0 ? "d'origine" : v.ToString("+0.#;-0.#") + (Math.Abs(v) < 2 ? " demi-ton" : " demi-tons"));
    int choixVue;
    readonly Label temps = new Label { AutoSize = false, Width = 110, Height = 28, TextAlign = ContentAlignment.MiddleCenter };
    readonly Label message = new Label { AutoSize = false, Dock = DockStyle.Fill, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft };
    readonly CheckBox masquer = new Case { Text = "Masquer les pistes presque vides", AutoSize = true, Checked = true };
    readonly Button exporter, remettre;
    readonly System.Windows.Forms.Timer horloge = new System.Windows.Forms.Timer { Interval = 33 };
    readonly Func<IEnumerable<string>> racines;

    List<PisteAudio> toutes = new List<PisteAudio>();
    Mixeur mixeur;
    volatile int generation;            // changes each time another song is opened
    readonly Func<EncodeurMp3> encodeur;
    int formatExport = 1;           // last choice in the export window: 1 WAV, 2 MP3
    volatile bool annuleExport;
    bool export, enCharge;

    public Multipiste(Func<IEnumerable<string>> racines, Func<string, Action, Button> bouton, Func<EncodeurMp3> encodeur)
    {
        this.encodeur = encodeur;
        this.racines = racines;
        Text = "Multipiste";
        Padding = new Padding(8);
        temps.Font = new Font("Segoe UI", 11f, FontStyle.Bold);
        lire.Click += (s, e) => Basculer();
        bulle.SetToolTip(lire, "Lecture ou pause (Espace)");
        exporter = bouton("Exporter le mixage...", Exporter);
        remettre = bouton("Remettre", () => { foreach (var p in toutes) p.Retiree = false; Filtrer(); });
        remettre.Visible = false;
        boutonsVue = new[] { "Pistes", "Carte", "Scène" }.Select((nom, i) => bouton(nom, () => ChoisirVue(i))).ToArray();
        foreach (var b in boutonsVue) b.Margin = new Padding(0, 3, 0, 3);
        boutonsVue[0].Margin = new Padding(20, 3, 0, 3);
        bulle.SetToolTip(boutonsVue[0], "Volumes, gauche et droite, formes d'onde");
        bulle.SetToolTip(boutonsVue[1], "Qui joue quand, en un coup d'œil");
        bulle.SetToolTip(boutonsVue[2], "Placer les instruments autour de toi");
        bulle.SetToolTip(cbScene, "Décoche pour comparer avec le mixage d'origine");
        var t = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 5 };
        t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        t.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        t.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        t.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        t.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        t.RowStyles.Add(new RowStyle(SizeType.Absolute, 26));
        t.Controls.Add(Ligne(new Label { Text = "Chanson :", AutoSize = true }, chansons, bouton("Ouvrir un dossier...", ChoisirDossier), boutonsVue[0], boutonsVue[1], boutonsVue[2]), 0, 0);
        t.Controls.Add(Ligne(bouton("Début", () => Aller(0)), lire, temps, bouton("Tout entendre", () => Regler(p => { p.Muet = p.Solo = false; })),
            bouton("Réinitialiser", Defaut), exporter, masquer, cbScene, remettre), 0, 1);
        var vues = new Panel { Dock = DockStyle.Fill, Margin = new Padding(3) };
        vues.Controls.AddRange(new Control[] { vue, carte, scene });
        t.Controls.Add(Ligne(tempo, hauteur), 0, 2);
        t.Controls.Add(vues, 0, 3);
        t.Controls.Add(message, 0, 4);
        Controls.Add(t);

        chansons.Choisi(() => { if (chansons.SelectedItem != null) Charger(((Dossier)chansons.SelectedItem).Chemin); });
        chansons.DropDown += (s, e) => Lister(null);
        masquer.CheckedChanged += (s, e) => Filtrer();
        vue.Deplacer += Aller;
        carte.Deplacer += Aller;
        scene.Activer += () => Placer(true);
        scene.Dire += x => message.Text = x;
        carte.Change += vue.Invalidate;
        scene.Change += vue.Invalidate;
        tempo.Change += () => { if (mixeur != null) mixeur.Tempo = (float)(tempo.Valeur / 100); };
        hauteur.Change += () => { if (mixeur != null) mixeur.DemiTons = (float)hauteur.Valeur; };
        bulle.SetToolTip(tempo, "Ralentit ou accélère sans changer les notes.\nMolette : 1 %.  Ctrl+molette : 5 %.  Double-clic : 100 %.");
        bulle.SetToolTip(hauteur, "Monte ou baisse les notes sans changer le tempo. La batterie garde son son.\nMolette : 1 demi-ton.  Ctrl+molette : 0,1.  Double-clic : hauteur d'origine.");
        cbScene.CheckedChanged += (s, e) => Placer(cbScene.Checked);
        vue.Retirer += p =>
        {
            p.Retiree = true;
            p.Solo = false;
            Filtrer();
            message.Text = "« " + p.Nom + " » est retirée du mixage. Son fichier n'est pas supprimé.";
        };
        horloge.Tick += (s, e) => Tic();
        bulle.SetToolTip(remettre, "Elles reviennent dans le mixage");
        Afficher();
        message.Text = "Choisis une chanson déjà séparée, ou ouvre un dossier de pistes FLAC, WAV ou MP3.";
    }

    // ---- the three views: tracks, map of the song, stage

    void ChoisirVue(int i)
    {
        choixVue = i;
        var vues = new Control[] { vue, carte, scene };
        vues[i].Visible = true;
        vues[i].BringToFront();
        for (int j = 0; j < 3; j++) if (j != i) vues[j].Visible = false;
        if (i == 2 && mixeur != null) Placer(true);
        Montrer();
        Colorer();
        vues[i].Focus();
        if (mixeur != null) message.Text = Conseil;
    }

    string Conseil
    {
        get
        {
            return choixVue == 0 ? "Espace : lecture ou pause. Ctrl+clic sur S : solo exclusif. Double-clic sur un curseur : retour à la valeur de départ."
                : choixVue == 1 ? "Plus la bande est vive, plus l'instrument joue fort. Clic dans une bande : s'y rendre. Clic sur un nom : muet. Clic droit : solo."
                : "Glisse un instrument pour le placer. Clic : muet. Clic droit : solo. Plus il est loin, plus il est doux, feutré et réverbéré.";
        }
    }

    public void Colorer()
    {
        for (int i = 0; i < 3; i++)
        {
            var b = boutonsVue[i];
            b.BackColor = i == choixVue ? Theme.Accent : Theme.Surface;
            b.ForeColor = i == choixVue ? (Theme.Sombre ? Theme.Fond : Color.White) : Theme.Texte;
        }
    }

    /// <summary>Make the placement on the stage heard, or go back to the pan sliders as they were.</summary>
    void Placer(bool actif)
    {
        if (actif != scene.Active)
        {
            scene.Active = actif;
            foreach (var p in toutes)
                if (actif) { p.PanAvant = p.Pan; p.Pan = p.ScenePan; p.Recul = p.SceneRecul; }
                else { p.ScenePan = p.Pan; p.SceneRecul = p.Recul; p.Pan = p.PanAvant; p.Recul = 0f; }
        }
        if (cbScene.Checked != actif) cbScene.Checked = actif;
        cbScene.Visible = mixeur != null && (actif || choixVue == 2);
        scene.Invalidate();
        vue.Invalidate();
    }

    /// <summary>Give the same rows and playhead to the three views.</summary>
    void Montrer()
    {
        var liste = toutes.Where(p => !p.Cachee && !p.Retiree).ToList();
        vue.Montrer(liste, mixeur);
        carte.Montrer(liste, mixeur);
        scene.Montrer(liste, mixeur);
        if (mixeur != null) PlacerTete(mixeur.Position);
    }

    void PlacerTete(long t) { vue.PlacerTete(t); carte.PlacerTete(t); scene.PlacerTete(t); }

    static FlowLayoutPanel Ligne(params Control[] c)
    {
        var f = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Dock = DockStyle.Fill, WrapContents = true, Margin = new Padding(0, 0, 0, 4) };
        foreach (var x in c) x.Anchor = AnchorStyles.Left;
        f.Controls.AddRange(c);
        return f;
    }

    // ---- choosing a song

    static bool EstPiste(string f)
    {
        var x = Path.GetExtension(f).ToLowerInvariant();
        return x == ".flac" || x == ".wav" || x == ".mp3";
    }

    static string Titre(string dossier)
    {
        var d = new DirectoryInfo(dossier);
        if (d.Name.StartsWith("DeFormer") || d.Name.StartsWith("Mega 53")) return d.Parent.Name + "  (" + d.Name.Replace(" (aperçu)", ", aperçu") + ")";
        return d.Name + (d.Parent == null ? "" : d.Parent.Name == "sortie" ? "  (Mega 53)" : d.Parent.Name == "separated" ? "  (DeFormer)" : "");
    }

    static bool Contient(string d)
    {
        try { return Directory.EnumerateFiles(d).Any(EstPiste); } catch { return false; }
    }

    /// <summary>Date of the stems: replacing files does not change the date of their folder.</summary>
    static DateTime Date(string d) { try { return Directory.EnumerateFiles(d).Where(EstPiste).Select(File.GetLastWriteTime).Max(); } catch { return DateTime.MinValue; } }

    /// <summary>Refill the list with every separated song found, most recent first.</summary>
    void Lister(string aChoisir)
    {
        var choisi = aChoisir ?? (chansons.SelectedItem == null ? null : ((Dossier)chansons.SelectedItem).Chemin);
        var trouves = new List<string>();
        foreach (var r in racines().Where(Directory.Exists))
            try
            {
                foreach (var a in Directory.GetDirectories(r)) trouves.AddRange(new[] { a }.Concat(Directory.GetDirectories(a)).Where(Contient));
            }
            catch { }
        if (choisi != null && !trouves.Contains(choisi) && Contient(choisi)) trouves.Add(choisi);
        chansons.Items.Clear();
        foreach (var d in trouves.Distinct().OrderByDescending(Date)) chansons.Items.Add(new Dossier { Chemin = d, Titre = Titre(d) });
        for (int i = 0; i < chansons.Items.Count; i++) if (((Dossier)chansons.Items[i]).Chemin == choisi) chansons.SelectedIndex = i;
    }

    /// <summary>Show this folder of stems.</summary>
    public void Ouvrir(string dossier) { Lister(dossier); Charger(dossier); }

    /// <summary>The page has just been shown: offer the latest song if nothing is open yet.</summary>
    public void Entrer()
    {
        if (mixeur != null || enCharge) return;
        Lister(null);
        if (chansons.Items.Count > 0) Charger(((Dossier)chansons.Items[0]).Chemin);
    }

    void ChoisirDossier()
    {
        using (var d = new FolderBrowserDialog { Description = "Dossier contenant des pistes FLAC, WAV ou MP3" })
            if (d.ShowDialog(this) == DialogResult.OK)
            {
                if (Contient(d.SelectedPath)) Ouvrir(d.SelectedPath);
                else message.Text = "Ce dossier ne contient pas de pistes FLAC, WAV ou MP3.";
            }
    }

    // ---- loading

    /// <summary>Stop and close every file, so that a new separation can overwrite them.</summary>
    public void Liberer()
    {
        generation++;
        enCharge = false;
        annuleExport = true;
        horloge.Stop();
        var m = mixeur;
        mixeur = null;
        if (m != null && !export) m.Dispose();
        toutes = new List<PisteAudio>();
        scene.Active = false;
        Montrer();
        Afficher();
        chansons.SelectedIndex = -1;
    }

    void Charger(string dossier)
    {
        if (export) return;
        Liberer();
        Lister(dossier);
        int g = generation;
        var ids = Catalogue.DeFormer.Concat(Catalogue.Mega.SelectMany(x => x.Value)).Select(x => x.Id).ToList();
        bool deformer = Titre(dossier).Contains("  (DeFormer");
        if (!deformer) ids = Catalogue.Mega.SelectMany(x => x.Value).Select(x => x.Id).ToList();
        List<PisteAudio> pistes;
        try
        {
            pistes = Directory.GetFiles(dossier).Where(EstPiste)
                .Select(f => new { f, id = Path.GetFileNameWithoutExtension(f) })
                .GroupBy(x => x.id).Select(x => x.OrderByDescending(y => File.GetLastWriteTime(y.f)).First())      // same stem in several formats: keep the latest
                .Select(x => new PisteAudio { Chemin = x.f, Id = x.id, Nom = Catalogue.Nom(x.id, deformer) })
                .OrderBy(p => { int i = ids.IndexOf(p.Id); return i < 0 ? 999 : i; }).ThenBy(p => p.Nom).ToList();
        }
        catch (Exception e) { message.Text = e.Message; return; }
        int faits = 0;
        enCharge = true;
        message.Text = "Lecture des pistes...";
        ThreadPool.QueueUserWorkItem(_ =>
        {
            Parallel.ForEach(pistes, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount - 1) }, p =>
            {
                if (g != generation) return;
                p.Analyser();
                int n = Interlocked.Increment(ref faits);
                Poster(() => { if (g == generation) message.Text = "Lecture des pistes : " + n + " sur " + pistes.Count; });
            });
            Poster(() =>
            {
                if (g == generation) Pretes(pistes);
                else foreach (var p in pistes) if (p.Lecteur != null) p.Lecteur.Dispose();
            });
        });
    }

    void Poster(Action a) { try { if (IsHandleCreated && !IsDisposed) BeginInvoke(a); } catch (InvalidOperationException) { } }

    void Pretes(List<PisteAudio> pistes)
    {
        enCharge = false;
        var ok = pistes.Where(p => p.Lecteur != null).ToList();
        int refusees = pistes.Count - ok.Count;
        if (ok.Count > 0)
        {
            int taux = ok.GroupBy(p => p.Lecteur.Taux).OrderByDescending(x => x.Count()).First().Key;
            foreach (var p in ok.Where(p => p.Lecteur.Taux != taux).ToArray()) { p.Lecteur.Dispose(); ok.Remove(p); refusees++; }
        }
        if (ok.Count == 0) { message.Text = "Aucune piste lisible dans ce dossier."; return; }
        toutes = ok;
        mixeur = new Mixeur(toutes);
        mixeur.Fini += () => Poster(FinLecture);
        Filtrer();
        Defaut();
        if (refusees > 0) message.Text = refusees + " fichier(s) ignoré(s) : illisibles ou à une fréquence différente. " + message.Text;
        Afficher();
    }

    void Filtrer()
    {
        float max = toutes.Count == 0 ? 0f : toutes.Max(p => p.Cretes.Max());
        foreach (var p in toutes) p.Cachee = masquer.Checked && p.PresqueVide(max);
        Montrer();
        int n = toutes.Count(p => p.Cachee);
        int r = toutes.Count(p => p.Retiree);
        remettre.Visible = r > 0;
        remettre.Text = r > 1 ? "Remettre les " + r + " pistes retirées" : "Remettre la piste retirée";
        masquer.Text = "Masquer les pistes presque vides" + (n > 0 ? " (" + n + ")" : "");
    }

    /// <summary>All volumes at 0 dB and centred, tempo and pitch as recorded; a family mutes the instruments it already contains, so nothing is heard twice.</summary>
    void Defaut()
    {
        var ids = new HashSet<string>(toutes.Select(p => p.Id));
        var muettes = new HashSet<string>();
        if (ids.Contains("wind") && (ids.Contains("brass") || ids.Contains("woodwind"))) muettes.Add("wind");
        foreach (var g in Catalogue.Contient)
            if (ids.Contains(g.Key) && !(g.Key == "wind" && muettes.Contains("wind")))
                foreach (var x in g.Value.Split(' ')) if (ids.Contains(x)) muettes.Add(x);
        Placer(false);
        Regler(p => { p.Solo = false; p.Decibels = p.Pan = 0f; p.Muet = muettes.Contains(p.Id); });
        tempo.Valeur = 100;
        hauteur.Valeur = 0;
        VueScene.Installer(toutes);
        Placer(choixVue == 2 && mixeur != null);
        message.Text = muettes.Count > 0 ? "Les pistes déjà comprises dans une famille sont en sourdine (M). Clique sur S pour en écouter une."
                                         : Conseil;
    }

    void Regler(Action<PisteAudio> a)
    {
        foreach (var p in toutes) a(p);
        vue.Invalidate();
        carte.Invalidate();
        scene.Invalidate();
    }

    // ---- transport

    void Afficher()
    {
        lire.Enabled = mixeur != null && !export;
        exporter.Enabled = mixeur != null;
        tempo.Enabled = hauteur.Enabled = mixeur != null && !export;
        lire.Pause = mixeur != null && mixeur.Joue;
        exporter.Text = export ? "Annuler l'export" : "Exporter le mixage...";
        double d = mixeur == null ? 0 : mixeur.Taux;
        temps.Text = mixeur == null ? "0:00 / 0:00" : VuePistes.Temps(mixeur.Position / d) + " / " + VuePistes.Temps(mixeur.Longueur / d);
    }

    void Basculer()
    {
        if (mixeur == null || export) return;
        if (mixeur.Joue) { mixeur.Pause(); horloge.Stop(); PlacerTete(mixeur.Position); }
        else
        {
            mixeur.Sature = false;
            try { mixeur.Jouer(); horloge.Start(); }
            catch (Exception e) { message.Text = e.Message; }
        }
        Afficher();
    }

    void Aller(long t)
    {
        if (mixeur == null || export) return;
        try { mixeur.Position = t; } catch (Exception e) { message.Text = e.Message; }
        PlacerTete(mixeur.Position);
        Afficher();
    }

    void Tic()
    {
        if (mixeur == null) return;
        PlacerTete(mixeur.Position);
        var a = VuePistes.Temps(mixeur.Position / (double)mixeur.Taux) + " / " + VuePistes.Temps(mixeur.Longueur / (double)mixeur.Taux);
        if (temps.Text != a) temps.Text = a;
        if (mixeur.Sature) { mixeur.Sature = false; message.Text = "Le mixage sature : baisse le volume de quelques pistes."; }
    }

    void FinLecture()
    {
        if (mixeur == null || !mixeur.Joue) return;
        var erreur = mixeur.Erreur;
        mixeur.Pause();
        horloge.Stop();
        if (erreur != null) message.Text = "Lecture interrompue : " + erreur;
        else mixeur.Position = 0;
        PlacerTete(mixeur.Position);
        Afficher();
    }

    public void Arreter() { if (mixeur != null && mixeur.Joue) Basculer(); }

    public bool Touche(Keys k)
    {
        if (mixeur == null || chansons.DroppedDown) return false;
        if (k == Keys.Space) { Basculer(); return true; }
        if (k == Keys.Home) { Aller(0); return true; }
        if (k == Keys.Left || k == Keys.Right) { Aller(mixeur.Position + (k == Keys.Left ? -5 : 5) * mixeur.Taux); return true; }
        return false;
    }

    // ---- export

    void Exporter()
    {
        if (export) { annuleExport = true; return; }
        if (mixeur == null) return;
        bool unSolo = Mixeur.UnSolo(toutes);
        if (!toutes.Any(p => Mixeur.Audible(p, unSolo))) { message.Text = "Toutes les pistes sont en sourdine : rien à exporter."; return; }
        Arreter();
        var dossier = Path.GetDirectoryName(toutes[0].Chemin);
        string chemin;
        using (var d = new SaveFileDialog { Filter = "WAV 24 bits (*.wav)|*.wav|MP3 320 kb/s (*.mp3)|*.mp3", FilterIndex = formatExport, DefaultExt = formatExport == 2 ? "mp3" : "wav", FileName = Titre(dossier).Split(new[] { "  (" }, StringSplitOptions.None)[0] + (formatExport == 2 ? " - mixage.mp3" : " - mixage.wav") })
        {
            var parent = Directory.GetParent(dossier);
            if (parent != null) d.InitialDirectory = parent.FullName;
            if (d.ShowDialog(this) != DialogResult.OK) return;
            chemin = d.FileName;
            // the list decides when it was changed or when the name has no known extension; otherwise the name typed does
            var types = new[] { ".wav", ".mp3" };
            int tape = Array.IndexOf(types, Path.GetExtension(chemin).ToLowerInvariant()) + 1;
            int choix = tape == 0 || tape == formatExport ? d.FilterIndex : tape;
            formatExport = choix;
            if (tape != choix)
            {
                chemin = (tape == 0 ? chemin : chemin.Substring(0, chemin.Length - 4)) + types[choix - 1];
                if (File.Exists(chemin) && MessageBox.Show(this, Path.GetFileName(chemin) + " existe déjà. Le remplacer ?", "Exporter le mixage", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            }
        }
        ExporterVers(chemin);
    }

    public void ExporterVers(string chemin)
    {
        if (toutes.Any(p => string.Equals(Path.GetFullPath(p.Chemin), Path.GetFullPath(chemin), StringComparison.OrdinalIgnoreCase))) { message.Text = "Choisis un autre nom : ce fichier est une des pistes."; return; }
        export = true;
        annuleExport = false;
        vue.Enabled = carte.Enabled = scene.Enabled = cbScene.Enabled = chansons.Enabled = masquer.Enabled = false;
        Afficher();
        var m = mixeur;
        var mp3 = chemin.EndsWith(".mp3", StringComparison.OrdinalIgnoreCase) ? encodeur() : null;
        ThreadPool.QueueUserWorkItem(_ =>
        {
            string resultat;
            int dernier = -1;
            try
            {
                if (mp3 != null) mp3.Preparer();
                float gain = m.Exporter(mp3 == null ? chemin : mp3.Wav, f => { int k = (int)(100 * f); if (k != dernier) { dernier = k; Poster(() => { if (export) message.Text = "Export du mixage : " + k + " %"; }); } }, () => annuleExport, mp3 == null ? 1f : 0.97f);     // MP3 overshoots a little when decoded
                if (mp3 != null)
                {
                    Poster(() => { if (export) message.Text = "Encodage en MP3..."; });
                    mp3.Encoder(chemin, () => annuleExport);
                }
                resultat = "Mixage exporté : " + chemin + (gain < 1f ? "  (baissé de " + (-20 * Math.Log10(gain)).ToString("0.0") + " dB pour éviter la saturation)" : "");
            }
            catch (OperationCanceledException) { resultat = "Export annulé."; if (mp3 == null) Effacer(chemin); }
            catch (Exception e) { resultat = "Export impossible : " + e.Message; }
            finally { if (mp3 != null) mp3.Nettoyer(); }
            Poster(() =>
            {
                export = false;
                vue.Enabled = carte.Enabled = scene.Enabled = cbScene.Enabled = chansons.Enabled = masquer.Enabled = true;
                if (mixeur != m) m.Dispose();       // closed while exporting
                else message.Text = resultat;
                Afficher();
            });
        });
    }

    static void Effacer(string f) { try { File.Delete(f); } catch { } }
}
