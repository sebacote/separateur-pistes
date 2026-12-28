using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;

/// <summary>A file to download, with what is known of it.</summary>
class Fichier
{
    public string Url, Sha, Cible;
    public long Taille;
    public string Partiel { get { return Cible + ".part"; } }

    /// <summary>From an asset of a GitHub release.</summary>
    public static Fichier Piece(Dictionary<string, object> a, string cible)
    {
        object d;
        var sha = a.TryGetValue("digest", out d) && d is string && ((string)d).StartsWith("sha256:") ? ((string)d).Substring(7).ToLowerInvariant() : null;
        return new Fichier { Url = (string)a["browser_download_url"], Sha = sha, Taille = Convert.ToInt64(a["size"]), Cible = cible };
    }

    /// <summary>Download to `Partiel` and check size and SHA-256. Nothing else is touched.</summary>
    public void Telecharger(Action<string> etat, Action<string> noter, Func<bool> annule)
    {
        var nom = Path.GetFileName(Cible);
        noter("Téléchargement : " + Url);
        using (var reponse = Reseau.Demande(Url).GetResponse())
        using (var entree = reponse.GetResponseStream())
        using (var sortie = File.Create(Partiel))
        using (var sha = SHA256.Create())
        {
            var t = new byte[1 << 18];
            long total = 0;
            int n, dernier = -1;
            while ((n = entree.Read(t, 0, t.Length)) > 0)
            {
                if (annule()) throw new OperationCanceledException();
                sortie.Write(t, 0, n);
                sha.TransformBlock(t, 0, n, null, 0);
                total += n;
                if (total > Taille) break;
                int k = (int)(100 * total / Math.Max(1, Taille));
                if (k != dernier && Taille > 1 << 20) { dernier = k; etat("Téléchargement de " + nom + " : " + k + " % de " + (Taille >> 20) + " Mo"); }
            }
            sha.TransformFinalBlock(t, 0, 0);
            if (total != Taille || Sha != null && Reseau.Hex(sha.Hash) != Sha) throw new InvalidDataException("téléchargement de " + nom + " incomplet ou altéré, rien n'a été changé");
        }
    }
}

static class Reseau
{
    static Reseau() { try { ServicePointManager.SecurityProtocol |= (SecurityProtocolType)3072; } catch { } }      // TLS 1.2

    public static string Hex(byte[] b) { return BitConverter.ToString(b).Replace("-", "").ToLowerInvariant(); }

    public static string Base(string adresse)
    {
        var essai = Environment.GetEnvironmentVariable("SEPARATEUR_ESSAI_MAJ");      // local server, for tests only
        return string.IsNullOrEmpty(essai) ? adresse : essai;
    }

    public static HttpWebRequest Demande(string url)
    {
        var r = (HttpWebRequest)WebRequest.Create(url);
        r.UserAgent = "SeparateurDePistes";
        r.Timeout = 30000;
        r.ReadWriteTimeout = 60000;
        return r;
    }

    public static object Json(string url)
    {
        using (var r = Demande(url).GetResponse())
        using (var l = new StreamReader(r.GetResponseStream(), Encoding.UTF8))
            return new JavaScriptSerializer { MaxJsonLength = 1 << 26 }.DeserializeObject(l.ReadToEnd());
    }
}

/// <summary>
/// Updates the model weights (never the code) from their two official sources. A new file is downloaded beside
/// the old one, checked against the published SHA-256, tried for real, and only then installed.
/// </summary>
class MiseAJour
{
    const string HuggingFace = "https://huggingface.co", GitHub = "https://api.github.com";
    const string DepotDeFormer = "facebook/DeFormer", DepotMega = "ZFTurbo/Music-Source-Separation-Training";

    const string Refusee = "une nouvelle version existe, mais elle demande un programme plus récent. L'ancienne est conservée";

    readonly Reglages reglages;
    readonly string dosDeFormer, dosMega;
    readonly Action<string> etat, noter;
    readonly Func<bool> occupe;
    readonly Func<Installation, string, string, string, string> essayer;     // (installation, type, weights, config) -> error or null
    volatile bool annule;

    /// <summary>True while a new file is being tried or put in place: no separation should start.</summary>
    public volatile bool Installe;

    public MiseAJour(Reglages r, string deformer, string mega, Action<string> etat, Action<string> noter, Func<bool> occupe,
                     Func<Installation, string, string, string, string> essayer)
    {
        reglages = r; dosDeFormer = deformer; dosMega = mega;
        this.etat = etat; this.noter = noter; this.occupe = occupe; this.essayer = essayer;
    }

    public void Annuler() { annule = true; }

    /// <summary>Check both models and install what changed. Returns the sentence to show; runs on a worker thread.</summary>
    public string Lancer()
    {
        var phrases = new List<string>();
        bool horsLigne = false;
        foreach (var x in new[] { Tuple.Create("DeFormer", dosDeFormer, (Func<string>)DeFormer), Tuple.Create("Mega 53", dosMega, (Func<string>)Mega) })
        {
            var inst = x.Item1 == "DeFormer" ? Installation.DeFormer(x.Item2) : Installation.Mega(x.Item2);
            if (inst.Probleme != null) continue;
            try
            {
                etat("Vérification de " + x.Item1 + "...");
                foreach (var reste in Directory.GetFiles(Path.GetDirectoryName(inst.Modele), "*.part")) File.Delete(reste);     // interrupted download
                phrases.Add(x.Item1 + " : " + (x.Item3() ?? "à jour"));
            }
            catch (OperationCanceledException) { return "Mise à jour annulée."; }
            catch (Exception e)
            {
                if (e is WebException) horsLigne = true;
                noter("Mise à jour de " + x.Item1 + " : " + e);
                phrases.Add(x.Item1 + " : " + (e is WebException ? "vérification impossible (" + e.Message + ")" : e.Message));
            }
        }
        if (phrases.Count == 0) return "Aucun modèle installé à vérifier.";
        if (!horsLigne) reglages.DerniereVerification = DateTime.Now.ToString("yyyy-MM-dd HH:mm");
        return string.Join(".  ", phrases) + ".";
    }

    // ---- the two sources

    /// <summary>Published DeFormer weights: file name -> file, not yet given a destination.</summary>
    static Dictionary<string, Fichier> PoidsDeFormer()
    {
        var r = new Dictionary<string, Fichier>();
        foreach (Dictionary<string, object> f in (IList)Reseau.Json(Reseau.Base(HuggingFace) + "/api/models/" + DepotDeFormer + "/tree/main"))
        {
            if (!f.ContainsKey("lfs") || f["lfs"] == null) continue;
            var nom = (string)f["path"];
            r[nom] = new Fichier { Url = Reseau.Base(HuggingFace) + "/" + DepotDeFormer + "/resolve/main/" + nom, Sha = ((string)((Dictionary<string, object>)f["lfs"])["oid"]).ToLowerInvariant(), Taille = Convert.ToInt64(f["size"]) };
        }
        return r;
    }

    string DeFormer()
    {
        var distants = PoidsDeFormer();
        var faits = new List<string>();
        foreach (var local in Installation.ModelesDeFormer(dosDeFormer).ToList())
        {
            var nom = Path.GetFileName(local);
            Fichier f;
            if (!distants.TryGetValue(nom, out f) || Empreinte(local) == f.Sha) continue;
            f.Cible = local;
            Installer(Installation.DeFormer(dosDeFormer), "deformer", f, null);
            faits.Add(nom);
        }
        var nouveaux = distants.Keys.Where(n => Regex.IsMatch(n, @"^deformer_[\w.-]+\.pt$") && !new[] { "deformer_s.pt", "deformer_m.pt", "deformer_paper.pt", "deformer_paper_adv.pt" }.Contains(n)
            && !Installation.ModelesDeFormer(dosDeFormer).Any(l => Path.GetFileName(l) == n)).ToArray();
        if (nouveaux.Length > 0) noter("Autres modèles DeFormer publiés, non installés : " + string.Join(", ", nouveaux));
        return faits.Count == 0 ? null : "mis à jour (" + string.Join(", ", faits) + ")";
    }

    /// <summary>Latest published Mega model and its settings, to be saved in `dossier`. Null if none.</summary>
    static Tuple<Fichier, Fichier, string> PoidsMega(string dossier)
    {
        // releases come newest first; the first one holding a Mega model with its settings wins
        foreach (Dictionary<string, object> version in (IList)Reseau.Json(Reseau.Base(GitHub) + "/repos/" + DepotMega + "/releases?per_page=50"))
        {
            if ((bool)version["draft"] || (bool)version["prerelease"]) continue;
            var pieces = ((IList)version["assets"]).Cast<Dictionary<string, object>>().Where(a => Regex.IsMatch((string)a["name"], @"^mvsep_mega_model_[\w.-]+\.(ckpt|yaml)$")).ToList();
            var poids = pieces.Where(a => ((string)a["name"]).EndsWith(".ckpt")).OrderByDescending(a => (string)a["name"], StringComparer.Ordinal).FirstOrDefault();
            if (poids == null) continue;
            var racine = Path.GetFileNameWithoutExtension((string)poids["name"]);
            var config = pieces.Where(a => ((string)a["name"]).EndsWith(".yaml")).OrderByDescending(a => Commun(racine, (string)a["name"])).FirstOrDefault();
            if (config == null) continue;
            var f = Fichier.Piece(poids, Path.Combine(dossier, racine + ".ckpt"));
            if (f.Sha == null) throw new InvalidDataException("la version publiée n'a pas d'empreinte, elle est ignorée");
            return Tuple.Create(f, Fichier.Piece(config, Path.Combine(dossier, racine + ".yaml")), version["tag_name"] + ", " + racine);
        }
        return null;
    }

    string Mega()
    {
        var v = PoidsMega(Path.Combine(dosMega, "modeles"));
        var inst = Installation.Mega(dosMega);
        if (v == null || Empreinte(inst.Modele) == v.Item1.Sha) return null;
        Installer(inst, "mega", v.Item1, v.Item2);
        return "mis à jour (" + v.Item3 + ")";
    }

    /// <summary>Files a fresh installation needs, in the order to download them.</summary>
    public static Fichier[] Modeles(bool deformer, string dossier)
    {
        if (deformer)
        {
            var f = PoidsDeFormer()["deformer_m.pt"];
            f.Cible = Path.Combine(dossier, "checkpoints", "deformer_m.pt");
            return new[] { f };
        }
        var v = PoidsMega(Path.Combine(dossier, "modeles"));
        if (v == null) throw new InvalidDataException("aucun modèle Mega 53 publié");
        return new[] { v.Item2, v.Item1 };
    }

    static int Commun(string a, string b) { int i = 0; while (i < a.Length && i < b.Length && a[i] == b[i]) i++; return i; }

    // ---- install

    void Installer(Installation inst, string type, Fichier poids, Fichier config)
    {
        if (reglages.Refusees.Contains(poids.Sha)) throw new InvalidDataException(Refusee);
        var fichiers = config == null ? new[] { poids } : new[] { config, poids };
        try
        {
            long libre = Wsl.Est(poids.Cible) ? long.MaxValue : new DriveInfo(Path.GetPathRoot(Path.GetFullPath(poids.Cible))).AvailableFreeSpace;
            if (libre < poids.Taille + (500L << 20)) throw new IOException("espace disque insuffisant pour la nouvelle version (" + (poids.Taille >> 20) + " Mo)");
            foreach (var f in fichiers) f.Telecharger(etat, noter, () => annule);
            while (occupe()) { if (annule) throw new OperationCanceledException(); etat("Nouvelle version prête, installation après la séparation en cours..."); Thread.Sleep(1000); }
            Installe = true;
            etat("Essai de la nouvelle version...");
            var probleme = essayer(inst, type, poids.Partiel, config == null ? "" : config.Partiel);
            if (probleme != null)
            {
                noter("Essai refusé : " + probleme);
                if (!annule) reglages.Refusees.Add(poids.Sha);
                throw annule ? (Exception)new OperationCanceledException() : new InvalidDataException(Refusee);
            }
            foreach (var f in fichiers)
            {
                if (File.Exists(f.Cible))
                {
                    var ancien = Path.Combine(Path.GetDirectoryName(f.Cible), "ancien");
                    Directory.CreateDirectory(ancien);
                    ancien = Path.Combine(ancien, Path.GetFileName(f.Cible));
                    if (File.Exists(ancien)) File.Delete(ancien);
                    File.Move(f.Cible, ancien);
                    try { File.Move(f.Partiel, f.Cible); }
                    catch { File.Move(ancien, f.Cible); throw; }
                }
                else File.Move(f.Partiel, f.Cible);
            }
            Retenir(poids.Cible, poids.Sha);
            noter("Installé : " + poids.Cible);
        }
        finally
        {
            Installe = false;
            foreach (var f in fichiers) try { File.Delete(f.Partiel); } catch { }
        }
    }

    // ---- local fingerprints, remembered by size and date because hashing a gigabyte takes a while

    static string Cle(string f) { var i = new FileInfo(f); return i.FullName + "|" + i.Length + "|" + i.LastWriteTimeUtc.Ticks; }

    void Retenir(string f, string sha)
    {
        lock (reglages.Empreintes)
        {
            foreach (var k in reglages.Empreintes.Keys.Where(k => k.StartsWith(new FileInfo(f).FullName + "|")).ToArray()) reglages.Empreintes.Remove(k);
            reglages.Empreintes[Cle(f)] = sha;
        }
    }

    string Empreinte(string f)
    {
        string s;
        lock (reglages.Empreintes) if (reglages.Empreintes.TryGetValue(Cle(f), out s)) return s;
        using (var sha = SHA256.Create())
        using (var flux = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1 << 20)) s = Reseau.Hex(sha.ComputeHash(flux));
        Retenir(f, s);
        return s;
    }
}
