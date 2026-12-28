using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

/// <summary>Models installed inside WSL (Ubuntu...), seen from Windows as \\wsl.localhost\Ubuntu\home\...</summary>
static class Wsl
{
    static readonly Regex Forme = new Regex(@"^\\\\(wsl\.localhost|wsl\$)\\([^\\]+)(\\.*)?$", RegexOptions.IgnoreCase);

    public static bool Est(string chemin) { return Forme.IsMatch(chemin ?? ""); }

    public static string Distribution(string chemin) { return Forme.Match(chemin).Groups[2].Value; }

    /// <summary>\\wsl.localhost\Ubuntu\home\x -> /home/x, and C:\x -> /mnt/c/x</summary>
    public static string Linux(string chemin)
    {
        if (chemin.Length > 1 && chemin[1] == ':') return "/mnt/" + char.ToLowerInvariant(chemin[0]) + chemin.Substring(2).Replace('\\', '/').TrimEnd('/');
        var suite = Forme.Match(chemin).Groups[3].Value.Replace('\\', '/').TrimEnd('/');
        return suite == "" ? "/" : suite;
    }

    public static string Programme
    {
        get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "wsl.exe"); }
    }

    /// <summary>Installed distributions, read from the registry so that none is started for nothing.</summary>
    public static IEnumerable<string> Distributions()
    {
        var noms = new List<string>();
        try
        {
            using (var cle = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Lxss"))
            {
                if (cle == null) return noms;
                var parDefaut = cle.GetValue("DefaultDistribution") as string;
                foreach (var id in cle.GetSubKeyNames().OrderBy(x => x == parDefaut ? 0 : 1))
                    using (var d = cle.OpenSubKey(id))
                    {
                        var nom = d.GetValue("DistributionName") as string;
                        if (!string.IsNullOrEmpty(nom) && !nom.StartsWith("docker-desktop")) noms.Add(nom);
                    }
            }
        }
        catch { }
        return noms;
    }

    /// <summary>Ask Linux itself whether it can run this program.</summary>
    public static bool Executable(string distribution, string chemin)
    {
        try
        {
            using (var p = Process.Start(new ProcessStartInfo(Programme, "-d " + distribution + " --exec test -x \"" + chemin + "\"") { UseShellExecute = false, CreateNoWindow = true }))
            {
                if (p.WaitForExit(30000)) return p.ExitCode == 0;
                p.Kill();
            }
        }
        catch { }
        return false;
    }

    /// <summary>Z:\DeFormer -> \\wsl.localhost\Ubuntu\...\DeFormer when Z: is a network drive that points into WSL.</summary>
    static string SansLecteur(string chemin)
    {
        if (chemin.Length < 2 || chemin[1] != ':' || Path.DirectorySeparatorChar == '/') return chemin;
        try
        {
            var cible = new StringBuilder(1024);
            int n = cible.Capacity;
            if (WNetGetConnection(chemin.Substring(0, 2), cible, ref n) == 0 && Est(cible.ToString())) return cible.ToString().TrimEnd('\\') + chemin.Substring(2);
        }
        catch { }
        return chemin;
    }

    [DllImport("mpr.dll", CharSet = CharSet.Unicode)]
    static extern int WNetGetConnection(string lecteur, StringBuilder cible, ref int taille);

    static IEnumerable<string> Racines()
    {
        foreach (var d in Distributions())
        {
            var r = new[] { @"\\wsl.localhost\" + d, @"\\wsl$\" + d }.FirstOrDefault(x => Directory.Exists(x + @"\home"));
            if (r != null) yield return r;
        }
    }

    static IEnumerable<string> Maisons(string racine)
    {
        string[] h;
        try { h = Directory.GetDirectories(racine + @"\home"); } catch { h = new string[0]; }
        return h.Concat(new[] { racine + @"\root" });
    }

    static bool Existe(string d) { try { return Directory.Exists(d); } catch { return false; } }

    /// <summary>Look for ~/nom in every distribution. Slow the first time (starts WSL): call it from a worker thread.</summary>
    public static string Chercher(string nom, string temoin)
    {
        return Racines().SelectMany(Maisons).Select(m => m + "\\" + nom).FirstOrDefault(d => Existe(d + "\\" + temoin)) ?? "";
    }

    /// <summary>Accept a path typed the Linux way: ~/DeFormer or /home/moi/DeFormer.</summary>
    public static string Interpreter(string texte)
    {
        var t = (texte ?? "").Trim().Trim('"');
        if (t.Length > 3) t = t.TrimEnd('\\', '/');
        if (!t.StartsWith("/") && !t.StartsWith("~") || Path.DirectorySeparatorChar == '/') return SansLecteur(t);
        var suite = t.TrimStart('~').Replace('/', '\\');
        foreach (var r in Racines())
            foreach (var d in t.StartsWith("~") ? Maisons(r).Select(m => m + suite) : new[] { r + suite })
                if (Existe(d)) return d;
        return t;
    }
}
