using Microsoft.Win32;
using System.Diagnostics;
using System.Text.RegularExpressions;
namespace PukeyPilot;
static class Discovery
{
    const string ProcessName=Native.Game+"-Win64-Shipping";
    static string? Steam=>Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam","SteamPath",null) as string
        ?? Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\WOW6432Node\Valve\Steam","InstallPath",null) as string;
    static IEnumerable<string> Fields(string path,string field)
    {
        if(!File.Exists(path))return [];
        try{
            return Regex.Matches(File.ReadAllText(path),"\""+field+"\"\\s*\"([^\"\\r\\n]+)\"",RegexOptions.IgnoreCase)
                .Select(m=>m.Groups[1].Value.Replace(@"\\",@"\")).ToArray();
        }catch(Exception e) when(e is IOException or UnauthorizedAccessException){return [];}
    }
    public static string Binary(string root)=>Path.Combine(root,Native.Game,"Binaries","Win64",ProcessName+".exe");
    static bool Valid(string root)=>File.Exists(Binary(root)) && File.Exists(Path.Combine(root,Native.Game+".exe")) &&
        File.Exists(Path.Combine(root,Native.Game,"Content","Paks","global.utoc"));
    public static IEnumerable<string> Libraries(string steam)
    {
        var vdf=Path.Combine(steam,"steamapps","libraryfolders.vdf");
        foreach(var path in Fields(vdf,"path").Prepend(steam).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if(!Path.IsPathFullyQualified(path))continue;
            var apps=Path.Combine(path,"steamapps");
            var manifest=Path.Combine(apps,"appmanifest_4150720.acf");
            if(!Fields(manifest,"appid").Contains("4150720"))continue;
            var folder=Fields(manifest,"installdir").FirstOrDefault();
            if(string.IsNullOrWhiteSpace(folder)||folder!=Path.GetFileName(folder)||folder is "." or "..")continue;
            var root=Path.GetFullPath(Path.Combine(apps,"common",folder));
            if(Valid(root))yield return root;
        }
    }
    public static string Resolve()
    {
        var local=Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,@"..\.."));
        var candidates=Steam is string path?Libraries(path).ToArray():[];
        var active=candidates.FirstOrDefault(p=>Pid(Binary(p))!=null);
        return active??candidates.FirstOrDefault()??(Valid(local)?local:"");
    }
    public static int? Pid(string exe)
    {
        int? found=null;
        foreach(var p in Process.GetProcessesByName(ProcessName))
        {
            using(p)try
            {
                if(string.Equals(p.MainModule?.FileName,exe,StringComparison.OrdinalIgnoreCase))found=p.Id;
            }
            catch(Exception e) when(e is InvalidOperationException or System.ComponentModel.Win32Exception){}
        }
        return found;
    }
}
