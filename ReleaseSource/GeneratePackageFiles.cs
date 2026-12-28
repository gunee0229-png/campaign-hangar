using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

// Build-only helper. It is not included in the application or package allowlist.
// Uses the existing .NET compiler; no PowerShell execution-policy override.
internal static class GeneratePackageFiles
{
    static bool Retired(string name)
    {
        return name.StartsWith("assets/ui-hub/chat/",StringComparison.Ordinal) ||
            name.StartsWith("assets/ui-hub/hangar-chat/",StringComparison.Ordinal);
    }
    static int Main(string[] args)
    {
        try
        {
            if (args.Length < 2 || args.Length > 6) throw new ArgumentException("UI source and output file required.");
            string root = Path.GetFullPath(args[0]).TrimEnd(Path.DirectorySeparatorChar);
            if(args.Length>=4)
            {
                if(!String.Equals(root,Path.Combine(Path.GetDirectoryName(Path.GetFullPath(args[1])),"assets","ui-hub"),StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Build output required");
            }
            var extensions = new HashSet<string>(new[] {
                ".html", ".css", ".js", ".png", ".jpg", ".jpeg", ".webp", ".svg", ".ico", ".woff", ".woff2"
            }, StringComparer.OrdinalIgnoreCase);
            var names = Directory.GetFiles(root, "*", SearchOption.AllDirectories)
                .Where(path => extensions.Contains(Path.GetExtension(path)) &&
                    !String.Equals(path, Path.Combine(root, "progress.html"), StringComparison.OrdinalIgnoreCase))
                .Select(path => "assets/ui-hub/" + path.Substring(root.Length + 1).Replace('\\', '/'))
                .OrderBy(path => path, StringComparer.Ordinal).ToArray();
            if (names.Length == 0) throw new InvalidDataException("No UI resources found.");
            if(args.Length>=4)
            {
                // Outer inventory remains readable by the already shipped updater.
                // Only the main application consumes the embedded resource.
                if(args.Length==6)
                {
                    // An incremental build must not embed stale files from an earlier output.
                    string source=Path.GetFullPath(args[5]);
                    names=names.Where(x=>File.Exists(Path.Combine(source,x.Substring("assets/ui-hub/".Length)))).ToArray();
                }
                var fixedNames=File.ReadAllLines(args[3]).Where(x=>x.Length!=0).ToList();
                if(fixedNames.Count!=67||fixedNames.Distinct(StringComparer.OrdinalIgnoreCase).Count()!=67)
                    throw new InvalidDataException("Invalid UI compatibility inventory.");
                string profile=args.Length>=5?args[4]:"";
                if(profile!="")
                {
                    if(args[2]!="releaseqa"||(profile!="legacy67"&&profile!="legacy68"))
                        throw new InvalidDataException("Legacy inventory probes are isolated QA only.");
                    fixedNames.RemoveAll(Retired);
                    if(profile=="legacy68")
                    {
                        string retired="assets/ui-hub/hub-version-display.css";
                        File.WriteAllText(Path.Combine(root,"hub-version-display.css"),"/* retired */");
                        fixedNames.Add(retired);
                        if(!names.Contains(retired))names=names.Concat(new[]{retired}).ToArray();
                    }
                }
                // Older updaters require the exact outer inventory, even for retired features.
                names=names.Where(n=>!Retired(n)).ToArray();
                foreach(string entry in fixedNames.Where(Retired))
                {
                    string file=Path.GetFullPath(Path.Combine(root,entry.Substring("assets/ui-hub/".Length)));
                    if(!file.StartsWith(root+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException("Invalid compatibility path.");
                    Directory.CreateDirectory(Path.GetDirectoryName(file));
                    File.WriteAllText(file,entry.EndsWith(".html")?"<!-- retired -->":"/* retired */",new UTF8Encoding(false));
                }
                names=names.Concat(fixedNames.Where(Retired)).ToArray();
                if(names.Distinct(StringComparer.OrdinalIgnoreCase).Count()!=names.Length||fixedNames.Except(names,StringComparer.Ordinal).Any())
                    throw new InvalidDataException("Missing compatibility path or repeated resource. Retain an inert stub for retired assets.");
                var extra=names.Except(fixedNames,StringComparer.Ordinal).ToArray();
                if(extra.Length>2048)throw new InvalidDataException("Too many embedded resources.");
                var pack=Path.Combine(Path.GetDirectoryName(args[1]),".build","embedded-ui.bin");
                Directory.CreateDirectory(Path.GetDirectoryName(pack));
                using(var writer=new BinaryWriter(File.Create(pack),new UTF8Encoding(false,true)))
                {
                    writer.Write(extra.Length);
                    foreach(var entry in extra)
                    {
                        string rel=entry.Substring("assets/ui-hub/".Length);
                        var file=new FileInfo(Path.Combine(root,rel));
                        if(rel.IndexOfAny(new[]{'%', '#', '?', ':'})>=0||file.Length>16777216||
                            writer.BaseStream.Position+file.Length>67108864)throw new InvalidDataException("Invalid embedded UI path or size: "+rel);
                        byte[] bytes=File.ReadAllBytes(file.FullName);
                        writer.Write(rel);writer.Write(bytes.Length);writer.Write(bytes);
                    }
                }
                names=fixedNames.OrderBy(n=>n,StringComparer.Ordinal).ToArray();
            }
            var lines = new List<string> {
                "namespace CampaignHangar { public static partial class AppUpdate {",
                "static string[] UiFiles() { return new[] {"
            };
            foreach (string name in names)
                lines.Add("    \"" + name.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\",");
            lines.Add("}; } } }");
            File.WriteAllLines(args[1], lines, new UTF8Encoding(false));
            return 0;
        }
        catch (Exception error) { Console.Error.WriteLine(error.Message); return 1; }
    }
}
