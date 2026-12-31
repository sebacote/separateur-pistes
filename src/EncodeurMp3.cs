using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;

/// <summary>
/// Turns the exported mix into an MP3 with the encoder that comes with an installed model, the same one as for the stems.
/// Both files stay in the engine's folder, which Windows and WSL can always reach; the caller then moves the result.
/// </summary>
class EncodeurMp3
{
    readonly string[] dossiers;             // DeFormer, Mega 53
    readonly Action<string> noter;
    Installation inst;

    public EncodeurMp3(string deFormer, string mega, Action<string> noter) { dossiers = new[] { deFormer, mega }; this.noter = noter; }

    public string Wav { get { return Path.Combine(Fenetre.DossierMoteur, "mixage.wav"); } }
    string Mp3 { get { return Path.Combine(Fenetre.DossierMoteur, "mixage.mp3"); } }

    /// <summary>Called first, so that a missing encoder is known before the mix is computed.</summary>
    public void Preparer()
    {
        inst = new Func<Installation>[] { () => Installation.DeFormer(dossiers[0]), () => Installation.Mega(dossiers[1]) }.Select(f => f()).FirstOrDefault(i => i.Probleme == null);
        if (inst == null) throw new InvalidOperationException("le MP3 demande un modèle installé (voir l'onglet Réglages). Choisis WAV.");
        Fenetre.ExtraireMoteur();
        Nettoyer();
    }

    public void Encoder(string vers, Func<bool> annule)
    {
        var json = Path.Combine(Fenetre.DossierMoteur, "mixage.json");
        File.WriteAllText(json, new JavaScriptSerializer().Serialize(new Dictionary<string, object> { { "type", "mp3" }, { "source", Path.GetFileName(Wav) }, { "cible", Path.GetFileName(Mp3) }, { "wsl", inst.DansWsl } }), new UTF8Encoding(false));
        string erreur = null;
        using (var p = new Process { StartInfo = Fenetre.Commande(inst, json) })
        {
            DataReceivedEventHandler recu = (s, e) =>
            {
                var t = (e.Data ?? "").Replace("\0", "");
                if (!t.StartsWith("@@")) { if (t != "") noter(t); return; }
                var m = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(t.Substring(2));
                if ((string)m["e"] == "fatal") erreur = (string)m["texte"];
            };
            p.OutputDataReceived += recu;
            p.ErrorDataReceived += recu;
            p.Start();
            p.BeginOutputReadLine();
            p.BeginErrorReadLine();
            while (!p.WaitForExit(200))
                if (annule()) { Fenetre.Tuer(p); p.WaitForExit(6000); throw new OperationCanceledException(); }
            p.WaitForExit();
            if (erreur != null || p.ExitCode != 0 || !File.Exists(Mp3)) throw new InvalidOperationException(erreur ?? "l'encodeur MP3 s'est arrêté (code " + p.ExitCode + "). Voir l'onglet Journal.");
        }
        if (annule()) throw new OperationCanceledException();
        File.Copy(Mp3, vers, true);
    }

    public void Nettoyer()
    {
        foreach (var f in new[] { Wav, Mp3 }) try { File.Delete(f); } catch { }
    }
}
