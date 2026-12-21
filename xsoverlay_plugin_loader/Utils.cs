using System.Collections.Generic;
using System.IO;

namespace xsoverlay_plugin_loader
{
    public static class Utils
    {
        public static IEnumerable<string> GetFilesRecursive(string path, string searchPattern)
        {
            var list = new List<string>();
            try
            {
                list.AddRange(Directory.GetFiles(path, searchPattern));
                foreach (string subDir in Directory.GetDirectories(path))
                    list.AddRange(GetFilesRecursive(subDir, searchPattern));
            }
            catch
            {
                // Ignore IO exceptions
            }
            return list;
        }
    }
}
