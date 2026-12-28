using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Text;
using System.Threading;

/// <summary>
/// Optional installation of a model in Windows: its official source code at the version tested with this application,
/// its Python environment (made by Pixi from a lock file, so the same versions everywhere), then its weights.
/// Every step is skipped when already done, so an interrupted installation resumes where it stopped.
/// </summary>
class Installeur
{
    const string CodeDeFormer = "/facebookresearch/DeFormer/archive/479901744958475bca09d0c1e52ae088752fb056.zip";
    const string CodeMega = "/ZFTurbo/Music-Source-Separation-Training/archive/7782c264f1b8bd038835883ea6f3d0b20ae52c2c.zip";
    const string VersionPixi = "/repos/prefix-dev/pixi/releases/latest", FichierPixi = "pixi-x86_64-pc-windows-msvc.exe";

    // PyPI only has processor-only builds of PyTorch for Windows
    const string TorchWindows = "[target.win-64.pypi-dependencies]\n"
        + "torch = { version = \"==2.15.0\", index = \"https://download.pytorch.org/whl/cu132\" }\n"
        + "torchaudio = { version = \"==2.11.1\", index = \"https://download.pytorch.org/whl/cu132\" }\n\n";

    readonly bool deformer;
    readonly string dossier;
    readonly Action<string> etat, noter;
    volatile bool annule;
    Process pixi;

    public Installeur(bool deformer, string dossier, Action<string> etat, Action<string> noter)
    {
        this.deformer = deformer; this.dossier = dossier; this.etat = etat; this.noter = noter;
    }

    string Temoin { get { return deformer ? "deformer" : "utils"; } }

    public void Annuler()
    {
        annule = true;
        var p = pixi;
        if (p != null) try { p.Kill(); } catch { }
    }

    void Continuer() { if (annule) throw new OperationCanceledException(); }

    /// <summary>Folder proposed first: the fixed drive with the most room, short path because Python packages nest deeply.</summary>
    public static string Proposer(bool deformer)
    {
        var nom = deformer ? "DeFormer" : "MSST-Mega53";
        var maison = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        try
        {
            var d = DriveInfo.GetDrives().Where(x => x.DriveType == DriveType.Fixed && x.IsReady).OrderByDescending(x => x.AvailableFreeSpace).FirstOrDefault();
            if (d != null && !maison.StartsWith(d.RootDirectory.FullName, StringComparison.OrdinalIgnoreCase)) return Path.Combine(d.RootDirectory.FullName, nom);
        }
        catch { }
        return Path.Combine(maison, nom);
    }

    /// <summary>What prevents an installation there, or null.</summary>
    public static string Refus(bool deformer, string dossier)
    {
        if (string.IsNullOrWhiteSpace(dossier) || !Path.IsPathRooted(dossier)) return "Indique un dossier complet, comme D:\\DeFormer.";
        if (dossier.StartsWith(@"\\")) return "Choisis un dossier sur un disque de cet ordinateur, pas dans WSL ni sur le réseau.";
        if (dossier.Length > 60) return "Ce chemin est trop long pour certains fichiers de PyTorch. Choisis un dossier plus court, comme D:\\DeFormer.";
        if (Directory.Exists(dossier) && Directory.EnumerateFileSystemEntries(dossier).Any() && !Directory.Exists(Path.Combine(dossier, deformer ? "deformer" : "utils")))
            return "Ce dossier contient déjà autre chose. Choisis un dossier vide ou nouveau.";
        try
        {
            long libre = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(dossier))).AvailableFreeSpace >> 30;
            if (libre < 10) return "Il faut environ 10 Go libres sur ce disque. Il en reste " + libre + ".";
        }
        catch (Exception e) { return e.Message; }
        return null;
    }

    /// <summary>Runs on a worker thread. Throws with a sentence for the user when something fails.</summary>
    public void Lancer()
    {
        Directory.CreateDirectory(dossier);
        Continuer();
        if (!Directory.Exists(Path.Combine(dossier, Temoin))) Code();
        bool verrouille = Preparer();
        Continuer();
        Environnement(Pixi(), verrouille);
        Continuer();
        foreach (var f in MiseAJour.Modeles(deformer, dossier))
        {
            if (File.Exists(f.Cible) && new FileInfo(f.Cible).Length == f.Taille) continue;
            Directory.CreateDirectory(Path.GetDirectoryName(f.Cible));
            Recuperer(f);
        }
        noter("Installation terminée : " + dossier);
    }

    void Recuperer(Fichier f)
    {
        try
        {
            f.Telecharger(etat, noter, () => annule);
            if (File.Exists(f.Cible)) File.Delete(f.Cible);
            File.Move(f.Partiel, f.Cible);
        }
        finally { try { File.Delete(f.Partiel); } catch { } }
    }

    /// <summary>Source code: unpacked beside its final place, then moved in one go, so it is never half there.</summary>
    void Code()
    {
        var url = Reseau.Base("https://github.com") + (deformer ? CodeDeFormer : CodeMega);
        etat("Téléchargement du code de " + (deformer ? "DeFormer" : "Mega 53") + "...");
        noter("Téléchargement : " + url);
        var temp = Path.Combine(dossier, ".code");
        if (Directory.Exists(temp)) Directory.Delete(temp, true);
        using (var memoire = new MemoryStream())
        {
            using (var r = Reseau.Demande(url).GetResponse())
            using (var s = r.GetResponseStream()) s.CopyTo(memoire);
            memoire.Position = 0;
            using (var zip = new ZipArchive(memoire, ZipArchiveMode.Read))
                foreach (var e in zip.Entries)
                {
                    int i = e.FullName.IndexOf('/');        // drop the "name-commit/" folder of GitHub archives
                    var nom = e.FullName.Substring(i + 1);
                    if (nom == "" || nom.EndsWith("/")) continue;
                    if (nom.Split('/', '\\').Contains("..") || nom.Contains(":")) throw new InvalidDataException("archive inattendue : " + e.FullName);
                    var cible = Path.Combine(temp, nom.Replace('/', Path.DirectorySeparatorChar));
                    Directory.CreateDirectory(Path.GetDirectoryName(cible));
                    using (var de = e.Open())
                    using (var vers = File.Create(cible)) de.CopyTo(vers);
                }
        }
        if (!Directory.Exists(Path.Combine(temp, Temoin))) throw new InvalidDataException("le code téléchargé n'a pas la forme attendue");
        foreach (var d in Directory.GetDirectories(temp).Where(d => Path.GetFileName(d) != Temoin)) Deplacer(d);
        foreach (var f in Directory.GetFiles(temp)) File.Move(f, Neuf(f));
        Deplacer(Path.Combine(temp, Temoin));       // last: its presence says the code is complete
        Directory.Delete(temp, true);
    }

    string Neuf(string f)
    {
        var c = Path.Combine(dossier, Path.GetFileName(f));
        if (File.Exists(c)) File.Delete(c);
        return c;
    }

    void Deplacer(string d)
    {
        var c = Path.Combine(dossier, Path.GetFileName(d));
        if (Directory.Exists(c)) Directory.Delete(c, true);
        Directory.Move(d, c);
    }

    static string Ressource(string nom)
    {
        using (var l = new StreamReader(Assembly.GetExecutingAssembly().GetManifestResourceStream(nom), Encoding.UTF8)) return l.ReadToEnd();
    }

    static void Ecrire(string f, string texte) { File.WriteAllText(f, texte, new UTF8Encoding(false)); }

    /// <summary>Windows settings for Pixi. Returns true when the versions tested with this application will be used.</summary>
    bool Preparer()
    {
        string projet = Path.Combine(dossier, "pixi.toml"), verrou = Path.Combine(dossier, "pixi.lock"), teste = Ressource(deformer ? "deformer.lock" : "mega.lock");
        if (deformer)
        {
            var t = File.ReadAllText(projet, Encoding.UTF8).Replace("\r\n", "\n");
            if (!t.Contains("\"win-64\""))
            {
                const string plateformes = "\"osx-arm64\"]";
                if (!t.Contains(plateformes) || !t.Contains("[tasks]")) throw new InvalidDataException("le fichier pixi.toml de DeFormer n'a pas la forme attendue");
                Ecrire(projet, t.Replace(plateformes, "\"osx-arm64\", \"win-64\"]").Replace("[tasks]", TorchWindows + "[tasks]"));
                Ecrire(verrou, teste);
            }
        }
        else if (!File.Exists(projet))
        {
            Ecrire(Path.Combine(dossier, "separer.py"), Ressource("mega.py"));
            Ecrire(verrou, teste);
            Ecrire(projet, Ressource("mega.toml"));
        }
        return File.Exists(verrou) && File.ReadAllText(verrou, Encoding.UTF8).Replace("\r\n", "\n") == teste.Replace("\r\n", "\n");
    }

    /// <summary>Our own copy of Pixi, kept with the application's settings. Nothing is added to the system.</summary>
    string Pixi()
    {
        var pixiExe = Path.Combine(Reglages.Dossier, "pixi.exe");
        if (File.Exists(pixiExe)) return pixiExe;
        Directory.CreateDirectory(Reglages.Dossier);
        var version = (Dictionary<string, object>)Reseau.Json(Reseau.Base("https://api.github.com") + VersionPixi);
        var a = ((IList)version["assets"]).Cast<Dictionary<string, object>>().FirstOrDefault(x => (string)x["name"] == FichierPixi);
        if (a == null) throw new InvalidDataException("Pixi pour Windows est introuvable");
        var f = Fichier.Piece(a, pixiExe);
        if (f.Sha == null) throw new InvalidDataException("la version publiée de Pixi n'a pas d'empreinte, elle est refusée");
        Recuperer(f);
        return pixiExe;
    }

    void Environnement(string programme, bool verrouille)
    {
        var p = new ProcessStartInfo(programme, "install " + (verrouille ? "--frozen " : "") + "--manifest-path \"" + Path.Combine(dossier, "pixi.toml") + "\"")
        {
            WorkingDirectory = dossier, UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
        };
        p.EnvironmentVariables["NO_COLOR"] = "1";
        p.EnvironmentVariables["PIXI_NO_PROGRESS"] = "true";
        noter("Pixi : " + p.Arguments);
        var derniers = new List<string>();
        DataReceivedEventHandler recu = (s, e) => { if (string.IsNullOrWhiteSpace(e.Data)) return; noter(e.Data); lock (derniers) derniers.Add(e.Data.Trim()); };
        var chrono = Stopwatch.StartNew();
        using (var x = new Process { StartInfo = p })
        {
            x.OutputDataReceived += recu;
            x.ErrorDataReceived += recu;
            x.Start();
            pixi = x;
            x.BeginOutputReadLine();
            x.BeginErrorReadLine();
            while (!x.WaitForExit(1000))
            {
                if (annule) try { x.Kill(); } catch { }
                etat("Installation de Python et de PyTorch, environ 4 Go : " + (int)chrono.Elapsed.TotalMinutes + " min " + chrono.Elapsed.Seconds.ToString("00") + " s");
            }
            x.WaitForExit();
            pixi = null;
            Continuer();
            if (x.ExitCode != 0)
            {
                string fin;
                lock (derniers) fin = derniers.Select(l => string.Concat(l.SkipWhile(c => !char.IsLetterOrDigit(c)))).LastOrDefault(l => l != "") ?? "code " + x.ExitCode;
                throw new InvalidOperationException("Pixi n'a pas pu installer l'environnement (" + fin + ")");
            }
        }
    }
}

/// <summary>New versions of the application itself, from the releases of its repository. Never installed without a click.</summary>
class MajApplication
{
    public const string Page = "https://github.com/sebacote/separateur-pistes/releases";
    const string Derniere = "https://api.github.com/repos/sebacote/separateur-pistes/releases/latest";

    public string Version;
    Fichier fichier;

    static string Programme { get { return Assembly.GetExecutingAssembly().Location; } }
    static string Ancien { get { return Programme + ".ancien"; } }

    /// <summary>The newer version, or null. While the repository is private GitHub answers 404: UnauthorizedAccessException.</summary>
    public static MajApplication Chercher()
    {
        Dictionary<string, object> v;
        try
        {
            var essai = Environment.GetEnvironmentVariable("SEPARATEUR_ESSAI_MAJ");
            v = (Dictionary<string, object>)Reseau.Json(string.IsNullOrEmpty(essai) ? Derniere : essai + "/app/latest");
        }
        catch (WebException e)
        {
            var r = e.Response as HttpWebResponse;
            if (r != null && r.StatusCode == HttpStatusCode.NotFound) throw new UnauthorizedAccessException();
            throw;
        }
        Version publiee;
        if (!System.Version.TryParse(((string)v["tag_name"]).TrimStart('v'), out publiee)) return null;
        var ici = Assembly.GetExecutingAssembly().GetName().Version;
        if (new Version(publiee.Major, publiee.Minor, Math.Max(0, publiee.Build)) <= new Version(ici.Major, ici.Minor, ici.Build)) return null;
        var a = ((IList)v["assets"]).Cast<Dictionary<string, object>>().FirstOrDefault(x => ((string)x["name"]).EndsWith(".exe"));
        if (a == null) return null;
        var f = Fichier.Piece(a, Programme);
        return f.Sha == null ? null : new MajApplication { Version = publiee.ToString(), fichier = f };
    }

    /// <summary>Download, check, and swap. Windows allows renaming a running program, so the new one takes its place at once.</summary>
    public void Installer(Action<string> etat, Action<string> noter, Func<bool> annule)
    {
        try
        {
            fichier.Telecharger(etat, noter, annule);
            if (File.Exists(Ancien)) File.Delete(Ancien);
            File.Move(Programme, Ancien);
            try { File.Move(fichier.Partiel, Programme); }
            catch { File.Move(Ancien, Programme); throw; }
        }
        finally { try { File.Delete(fichier.Partiel); } catch { } }
    }

    public static void Relancer() { Process.Start(new ProcessStartInfo(Programme) { UseShellExecute = true }); }

    /// <summary>At start: remove what the last update left.</summary>
    public static void Nettoyer() { try { if (File.Exists(Ancien)) File.Delete(Ancien); } catch { } }
}
