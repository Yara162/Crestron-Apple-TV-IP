using System.IO;
using System.Text;

namespace AppleTvIp.Core.Platform
{
    /// <summary>Stores each file as UTF-8 text (no BOM) in one directory, created on the first write.</summary>
    public sealed class DirectoryFileStore : IFileStore
    {
        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false);
        private readonly string _directory;

        public DirectoryFileStore(string directory)
        {
            _directory = directory;
        }

        public string Read(string name)
        {
            string path = Path.Combine(_directory, name);
            if (!File.Exists(path)) return null;
            return File.ReadAllText(path, Utf8);
        }

        public void Write(string name, string text)
        {
            Directory.CreateDirectory(_directory);
            File.WriteAllText(Path.Combine(_directory, name), text, Utf8);
        }

        public void Delete(string name)
        {
            string path = Path.Combine(_directory, name);
            if (File.Exists(path)) File.Delete(path);
        }
    }
}
