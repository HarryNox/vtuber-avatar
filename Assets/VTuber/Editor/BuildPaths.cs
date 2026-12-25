using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace VTuber.Editor
{
    // Compilers write the folder they worked in into their output (the debug entry of a DLL, the name of a Mac library),
    // and with it the name of the user who made the build. Removes it from the finished build.
    public static class BuildPaths
    {
        // Returns the files that still name the project folder or the home folder afterwards.
        public static List<string> Remove(string buildFolder, out int cleaned)
        {
            string project = Path.GetFullPath(".").TrimEnd('/', '\\');
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile).TrimEnd('/', '\\');
            var projectNames = Spellings(project);
            var homeNames = Spellings(home);
            var left = new List<string>();
            cleaned = 0;
            foreach (var file in Directory.EnumerateFiles(buildFolder, "*", SearchOption.AllDirectories))
            {
                // Debugging files next to the build; the build scripts delete them.
                if (file.Contains("DoNotShip") || file.Contains("DontShipIt")) continue;
                var data = File.ReadAllBytes(file);
                int changes = CutPrefix(data, projectNames);
                if (changes > 0)
                {
                    File.WriteAllBytes(file, data);
                    cleaned++;
                }
                if (homeNames.Any(name => Find(data, name, 0) >= 0)) left.Add(file);
            }
            return left;
        }

        // macOS spells accented letters and kana in two ways; Windows binaries may hold wide characters.
        static List<byte[]> Spellings(string path)
        {
            var names = new List<byte[]>();
            foreach (var form in new[] { NormalizationForm.FormC, NormalizationForm.FormD })
                foreach (var encoding in new Encoding[] { new UTF8Encoding(false), new UnicodeEncoding(false, false) })
                {
                    var name = encoding.GetBytes(path.Normalize(form));
                    if (!names.Any(n => n.SequenceEqual(name))) names.Add(name);
                }
            return names;
        }

        // Only zero-terminated text that begins with the folder. The length of the file stays the same: the rest of the path
        // moves to the front and zeros fill the end.
        static int CutPrefix(byte[] data, List<byte[]> names)
        {
            int changes = 0;
            foreach (var name in names)
                for (int at = Find(data, name, 0); at >= 0; at = Find(data, name, at + 1))
                {
                    int from = at + name.Length + 1;   // without the separator
                    if (at == 0 || data[at - 1] != 0 || from >= data.Length || name[1] == 0) continue;
                    int end = Array.IndexOf(data, (byte)0, from);
                    if (end < 0) continue;
                    Array.Copy(data, from, data, at, end - from);
                    Array.Clear(data, at + end - from, from - at);
                    changes++;
                }
            return changes;
        }

        static int Find(byte[] data, byte[] name, int start)
        {
            int at = data.AsSpan(start).IndexOf(name);
            return at < 0 ? -1 : start + at;
        }
    }
}
