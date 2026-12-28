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

/// <summary>
/// Updates the model weights (never the code) from their two official sources. A new file is downloaded beside
/// the old one, checked against the published SHA-256, tried for real, and only then installed.
/// </summary>
class MiseAJour
{
    const string HuggingFace = "https://huggingface.co", GitHub = "https://api.github.com";
    const string DepotDeFormer = "facebook/DeFormer", DepotMega = "ZFTurbo/Music-Source-Separation-Training";

    class Fichier
    {
        public string Url, Sha, Cible;
        public long Taille;
        public string Partiel { get { return Cible + ".part"; } }
    }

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
        try { ServicePointManager.SecurityProtocol |= (SecurityProtocolType)3072; } catch { }      // TLS 1.2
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

    string DeFormer()
    {
        var liste = (IList)Json(Base(HuggingFace) + "/api/models/" + DepotDeFormer + "/tree/main");
        var distants = new Dictionary<string, Dictionary<string, object>>();
        foreach (Dictionary<string, object> f in liste) if (f.ContainsKey("lfs") && f["lfs"] != null) distants[(string)f["path"]] = f;
        var faits = new List<string>();
        foreach (var local in Installation.ModelesDeFormer(dosDeFormer).ToList())
        {
            var nom = Path.GetFileName(local);
            Dictionary<string, object> d;
            if (!distants.TryGetValue(nom, out d)) continue;
            var sha = ((string)((Dictionary<string, object>)d["lfs"])["oid"]).ToLowerInvariant();
            if (Empreinte(local) == sha) continue;
            var f = new Fichier { Url = Base(HuggingFace) + "/" + DepotDeFormer + "/resolve/main/" + nom, Sha = sha, Taille = Convert.ToInt64(d["size"]), Cible = local };
            Installer(Installation.DeFormer(dosDeFormer), "deformer", f, null);
            faits.Add(nom);
        }
        var nouveaux = distants.Keys.Where(n => Regex.IsMatch(n, @"^deformer_[\w.-]+\.pt$") && !new[] { "deformer_s.pt", "deformer_m.pt", "deformer_paper.pt", "deformer_paper_adv.pt" }.Contains(n)
            && !Installation.ModelesDeFormer(dosDeFormer).Any(l => Path.GetFileName(l) == n)).ToArray();
        if (nouveaux.Length > 0) noter("Autres modèles DeFormer publiés, non installés : " + string.Join(", ", nouveaux));
        return faits.Count == 0 ? null : "mis à jour (" + string.Join(", ", faits) + ")";
    }

    string Mega()
    {
        // releases come newest first; the first one holding a Mega model with its settings wins
        foreach (Dictionary<string, object> version in (IList)Json(Base(GitHub) + "/repos/" + DepotMega + "/releases?per_page=50"))
        {
            if ((bool)version["draft"] || (bool)version["prerelease"]) continue;
            var pieces = ((IList)version["assets"]).Cast<Dictionary<string, object>>().Where(a => Regex.IsMatch((string)a["name"], @"^mvsep_mega_model_[\w.-]+\.(ckpt|yaml)$")).ToList();
            var poids = pieces.Where(a => ((string)a["name"]).EndsWith(".ckpt")).OrderByDescending(a => (string)a["name"], StringComparer.Ordinal).FirstOrDefault();
            if (poids == null) continue;
            var racine = Path.GetFileNameWithoutExtension((string)poids["name"]);
            var config = pieces.Where(a => ((string)a["name"]).EndsWith(".yaml")).OrderByDescending(a => Commun(racine, (string)a["name"])).FirstOrDefault();
            if (config == null) continue;
            var inst = Installation.Mega(dosMega);
            var f = Piece(poids, Path.Combine(dosMega, "modeles", racine + ".ckpt"));
            if (f.Sha == null) throw new InvalidDataException("la version publiée n'a pas d'empreinte, elle est ignorée");
            if (Empreinte(inst.Modele) == f.Sha) return null;
            var c = Piece(config, Path.Combine(dosMega, "modeles", racine + ".yaml"));
            Installer(inst, "mega", f, c);
            return "mis à jour (" + version["tag_name"] + ", " + racine + ")";
        }
        return null;
    }

    static int Commun(string a, string b) { int i = 0; while (i < a.Length && i < b.Length && a[i] == b[i]) i++; return i; }

    static Fichier Piece(Dictionary<string, object> a, string cible)
    {
        object d;
        var sha = a.TryGetValue("digest", out d) && d is string && ((string)d).StartsWith("sha256:") ? ((string)d).Substring(7).ToLowerInvariant() : null;
        return new Fichier { Url = (string)a["browser_download_url"], Sha = sha, Taille = Convert.ToInt64(a["size"]), Cible = cible };
    }

    // ---- install

    void Installer(Installation inst, string type, Fichier poids, Fichier config)
    {
        if (reglages.Refusees.Contains(poids.Sha)) throw new InvalidDataException(Refusee);
        var fichiers = config == null ? new[] { poids } : new[] { config, poids };
        try
        {
            long libre = Wsl.Est(poids.Cible) ? long.MaxValue : new DriveInfo(Path.GetPathRoot(Path.GetFullPath(poids.Cible))).AvailableFreeSpace;
            if (libre < poids.Taille + (500L << 20)) throw new IOException("espace disque insuffisant pour la nouvelle version (" + (poids.Taille >> 20) + " Mo)");
            foreach (var f in fichiers) Telecharger(f);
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

    void Telecharger(Fichier f)
    {
        var nom = Path.GetFileName(f.Cible);
        noter("Téléchargement : " + f.Url);
        using (var reponse = Demande(f.Url).GetResponse())
        using (var entree = reponse.GetResponseStream())
        using (var sortie = File.Create(f.Partiel))
        using (var sha = SHA256.Create())
        {
            var t = new byte[1 << 18];
            long total = 0;
            int n, dernier = -1;
            while ((n = entree.Read(t, 0, t.Length)) > 0)
            {
                if (annule) throw new OperationCanceledException();
                sortie.Write(t, 0, n);
                sha.TransformBlock(t, 0, n, null, 0);
                total += n;
                if (total > f.Taille) break;
                int k = (int)(100 * total / Math.Max(1, f.Taille));
                if (k != dernier && f.Taille > 1 << 20) { dernier = k; etat("Téléchargement de " + nom + " : " + k + " % de " + (f.Taille >> 20) + " Mo"); }
            }
            sha.TransformFinalBlock(t, 0, 0);
            if (total != f.Taille || f.Sha != null && Hex(sha.Hash) != f.Sha) throw new InvalidDataException("téléchargement de " + nom + " incomplet ou altéré, rien n'a été changé");
        }
    }

    // ---- local fingerprints, remembered by size and date because hashing a gigabyte takes a while

    static string Hex(byte[] b) { return BitConverter.ToString(b).Replace("-", "").ToLowerInvariant(); }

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
        using (var flux = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1 << 20)) s = Hex(sha.ComputeHash(flux));
        Retenir(f, s);
        return s;
    }

    // ---- network

    static string Base(string adresse)
    {
        var essai = Environment.GetEnvironmentVariable("SEPARATEUR_ESSAI_MAJ");      // local server, for tests only
        return string.IsNullOrEmpty(essai) ? adresse : essai;
    }

    static HttpWebRequest Demande(string url)
    {
        var r = (HttpWebRequest)WebRequest.Create(url);
        r.UserAgent = "SeparateurDePistes";
        r.Timeout = 30000;
        r.ReadWriteTimeout = 60000;
        return r;
    }

    static object Json(string url)
    {
        using (var r = Demande(url).GetResponse())
        using (var l = new StreamReader(r.GetResponseStream(), Encoding.UTF8))
            return new JavaScriptSerializer { MaxJsonLength = 1 << 26 }.DeserializeObject(l.ReadToEnd());
    }
}
