using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

/// <summary>The « Multipiste » page: song list, transport, tracks, export.</summary>
class Multipiste : Panel
{
    class Dossier
    {
        public string Chemin, Titre;
        public override string ToString() { return Titre; }
    }

    readonly Liste chansons = new Liste(460);
    readonly VuePistes vue = new VuePistes { Dock = DockStyle.Fill };
    readonly Label temps = new Label { AutoSize = false, Width = 110, Height = 28, TextAlign = ContentAlignment.MiddleCenter };
    readonly Label message = new Label { AutoSize = false, Dock = DockStyle.Fill, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft };
    readonly CheckBox masquer = new Case { Text = "Masquer les pistes presque vides", AutoSize = true, Checked = true };
    readonly Button lire, exporter, remettre;
    readonly System.Windows.Forms.Timer horloge = new System.Windows.Forms.Timer { Interval = 33 };
    readonly Func<IEnumerable<string>> racines;

    List<PisteAudio> toutes = new List<PisteAudio>();
    Mixeur mixeur;
    volatile int generation;            // changes each time another song is opened
    volatile bool annuleExport;
    bool export;

    public Multipiste(Func<IEnumerable<string>> racines, Func<string, Action, Button> bouton)
    {
        this.racines = racines;
        Text = "Multipiste";
        Padding = new Padding(8);
        temps.Font = new Font("Segoe UI", 11f, FontStyle.Bold);
        lire = bouton("Lecture", Basculer);
        exporter = bouton("Exporter le mixage...", Exporter);
        remettre = bouton("Remettre", () => { foreach (var p in toutes) p.Retiree = false; Filtrer(); });
        remettre.Visible = false;
        lire.MinimumSize = new Size(100, 0);
        var t = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4 };
        t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        t.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        t.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        t.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        t.RowStyles.Add(new RowStyle(SizeType.Absolute, 26));
        t.Controls.Add(Ligne(new Label { Text = "Chanson :", AutoSize = true }, chansons, bouton("Ouvrir un dossier...", ChoisirDossier)), 0, 0);
        t.Controls.Add(Ligne(bouton("Début", () => Aller(0)), lire, temps, bouton("Tout entendre", () => Regler(p => { p.Muet = p.Solo = false; })),
            bouton("Réinitialiser", Defaut), exporter, masquer, remettre), 0, 1);
        t.Controls.Add(vue, 0, 2);
        t.Controls.Add(message, 0, 3);
        Controls.Add(t);

        chansons.Choisi(() => { if (chansons.SelectedItem != null) Charger(((Dossier)chansons.SelectedItem).Chemin); });
        chansons.DropDown += (s, e) => Lister(null);
        masquer.CheckedChanged += (s, e) => Filtrer();
        vue.Deplacer += Aller;
        vue.Retirer += p =>
        {
            p.Retiree = true;
            p.Solo = false;
            Filtrer();
            message.Text = "« " + p.Nom + " » est retirée du mixage. Son fichier n'est pas supprimé.";
        };
        horloge.Tick += (s, e) => Tic();
        Afficher();
        message.Text = "Choisis une chanson déjà séparée, ou ouvre un dossier de pistes FLAC ou WAV.";
    }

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
        return x == ".flac" || x == ".wav";
    }

    static string Titre(string dossier)
    {
        var d = new DirectoryInfo(dossier);
        if (d.Name == "DeFormer" || d.Name == "Mega 53") return d.Parent.Name + "  (" + d.Name + ")";
        return d.Name + (d.Parent == null ? "" : d.Parent.Name == "sortie" ? "  (Mega 53)" : d.Parent.Name == "separated" ? "  (DeFormer)" : "");
    }

    static bool Contient(string d)
    {
        try { return Directory.EnumerateFiles(d).Any(EstPiste); } catch { return false; }
    }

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
        foreach (var d in trouves.Distinct().OrderByDescending(d => Directory.GetLastWriteTime(d))) chansons.Items.Add(new Dossier { Chemin = d, Titre = Titre(d) });
        for (int i = 0; i < chansons.Items.Count; i++) if (((Dossier)chansons.Items[i]).Chemin == choisi) chansons.SelectedIndex = i;
    }

    /// <summary>Show this folder of stems.</summary>
    public void Ouvrir(string dossier) { Lister(dossier); Charger(dossier); }

    /// <summary>The page has just been shown: offer the latest song if nothing is open yet.</summary>
    public void Entrer()
    {
        if (mixeur != null || generation > 0) return;
        Lister(null);
        if (chansons.Items.Count > 0) Charger(((Dossier)chansons.Items[0]).Chemin);
    }

    void ChoisirDossier()
    {
        using (var d = new FolderBrowserDialog { Description = "Dossier contenant des pistes FLAC ou WAV" })
            if (d.ShowDialog(this) == DialogResult.OK)
            {
                if (Contient(d.SelectedPath)) Ouvrir(d.SelectedPath);
                else message.Text = "Ce dossier ne contient pas de pistes FLAC ou WAV.";
            }
    }

    // ---- loading

    /// <summary>Stop and close every file, so that a new separation can overwrite them.</summary>
    public void Liberer()
    {
        generation++;
        annuleExport = true;
        horloge.Stop();
        var m = mixeur;
        mixeur = null;
        if (m != null && !export) m.Dispose();
        toutes = new List<PisteAudio>();
        vue.Montrer(toutes, null);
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
        bool deformer = Titre(dossier).EndsWith("(DeFormer)");
        if (!deformer) ids = Catalogue.Mega.SelectMany(x => x.Value).Select(x => x.Id).ToList();
        List<PisteAudio> pistes;
        try
        {
            pistes = Directory.GetFiles(dossier).Where(EstPiste)
                .Select(f => new { f, id = Path.GetFileNameWithoutExtension(f) })
                .GroupBy(x => x.id).Select(x => x.First())      // same stem in FLAC and WAV: keep one
                .Select(x => new PisteAudio { Chemin = x.f, Id = x.id, Nom = Catalogue.Nom(x.id, deformer) })
                .OrderBy(p => { int i = ids.IndexOf(p.Id); return i < 0 ? 999 : i; }).ThenBy(p => p.Nom).ToList();
        }
        catch (Exception e) { message.Text = e.Message; return; }
        int faits = 0;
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
        Defaut();
        Filtrer();
        if (refusees > 0) message.Text = refusees + " fichier(s) ignoré(s) : illisibles ou à une fréquence différente. " + message.Text;
        Afficher();
    }

    void Filtrer()
    {
        float max = toutes.Count == 0 ? 0f : toutes.Max(p => p.Cretes.Max());
        foreach (var p in toutes) p.Cachee = masquer.Checked && p.Cretes.Max() < 0.02f * max;
        vue.Montrer(toutes.Where(p => !p.Cachee && !p.Retiree).ToList(), mixeur);
        if (mixeur != null) vue.PlacerTete(mixeur.Position);
        int n = toutes.Count(p => p.Cachee);
        int r = toutes.Count(p => p.Retiree);
        remettre.Visible = r > 0;
        remettre.Text = r > 1 ? "Remettre les " + r + " pistes retirées" : "Remettre la piste retirée";
        masquer.Text = "Masquer les pistes presque vides" + (n > 0 ? " (" + n + ")" : "");
    }

    /// <summary>All volumes at 0 dB and centred; a family mutes the instruments it already contains, so nothing is heard twice.</summary>
    void Defaut()
    {
        var ids = new HashSet<string>(toutes.Select(p => p.Id));
        var muettes = new HashSet<string>();
        if (ids.Contains("wind") && (ids.Contains("brass") || ids.Contains("woodwind"))) muettes.Add("wind");
        foreach (var g in Catalogue.Contient)
            if (ids.Contains(g.Key) && !(g.Key == "wind" && muettes.Contains("wind")))
                foreach (var x in g.Value.Split(' ')) if (ids.Contains(x)) muettes.Add(x);
        Regler(p => { p.Solo = false; p.Decibels = p.Pan = 0f; p.Muet = muettes.Contains(p.Id); });
        message.Text = muettes.Count > 0 ? "Les pistes déjà comprises dans une famille sont en sourdine (M). Clique sur S pour en écouter une."
                                         : "Espace : lecture ou pause. Ctrl+clic sur S : solo exclusif. Double-clic sur un curseur : retour à la valeur de départ.";
    }

    void Regler(Action<PisteAudio> a)
    {
        foreach (var p in toutes) a(p);
        vue.Invalidate();
    }

    // ---- transport

    void Afficher()
    {
        lire.Enabled = mixeur != null && !export;
        exporter.Enabled = mixeur != null;
        lire.Text = mixeur != null && mixeur.Joue ? "Pause" : "Lecture";
        exporter.Text = export ? "Annuler l'export" : "Exporter le mixage...";
        double d = mixeur == null ? 0 : mixeur.Taux;
        temps.Text = mixeur == null ? "0:00 / 0:00" : VuePistes.Temps(mixeur.Position / d) + " / " + VuePistes.Temps(mixeur.Longueur / d);
    }

    void Basculer()
    {
        if (mixeur == null || export) return;
        if (mixeur.Joue) { mixeur.Pause(); horloge.Stop(); }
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
        vue.PlacerTete(mixeur.Position);
        Afficher();
    }

    void Tic()
    {
        if (mixeur == null) return;
        vue.PlacerTete(mixeur.Position);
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
        vue.PlacerTete(mixeur.Position);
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
        using (var d = new SaveFileDialog { Filter = "WAV 24 bits|*.wav", FileName = Titre(dossier).Split(new[] { "  (" }, StringSplitOptions.None)[0] + " - mixage.wav" })
        {
            var parent = Directory.GetParent(dossier);
            if (parent != null) d.InitialDirectory = parent.FullName;
            if (d.ShowDialog(this) != DialogResult.OK) return;
            chemin = d.FileName;
        }
        ExporterVers(chemin);
    }

    public void ExporterVers(string chemin)
    {
        if (toutes.Any(p => string.Equals(Path.GetFullPath(p.Chemin), Path.GetFullPath(chemin), StringComparison.OrdinalIgnoreCase))) { message.Text = "Choisis un autre nom : ce fichier est une des pistes."; return; }
        export = true;
        annuleExport = false;
        vue.Enabled = chansons.Enabled = masquer.Enabled = false;
        Afficher();
        var m = mixeur;
        ThreadPool.QueueUserWorkItem(_ =>
        {
            string resultat;
            int dernier = -1;
            try
            {
                float gain = m.Exporter(chemin, f => { int k = (int)(100 * f); if (k != dernier) { dernier = k; Poster(() => { if (export) message.Text = "Export du mixage : " + k + " %"; }); } }, () => annuleExport);
                resultat = "Mixage exporté : " + chemin + (gain < 1f ? "  (baissé de " + (-20 * Math.Log10(gain)).ToString("0.0") + " dB pour éviter la saturation)" : "");
            }
            catch (OperationCanceledException) { resultat = "Export annulé."; Effacer(chemin); }
            catch (Exception e) { resultat = "Export impossible : " + e.Message; }
            Poster(() =>
            {
                export = false;
                vue.Enabled = chansons.Enabled = masquer.Enabled = true;
                if (mixeur != m) m.Dispose();       // closed while exporting
                else message.Text = resultat;
                Afficher();
            });
        });
    }

    static void Effacer(string f) { try { File.Delete(f); } catch { } }
}
