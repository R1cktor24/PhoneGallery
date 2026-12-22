using System;
using System.IO;
using System.Text.RegularExpressions;

namespace PhoneGallery
{
    internal sealed class CopyException : IOException
    {
        public CopyException(string message, Exception inner = null) : base(message, inner) { }
    }

    internal static class CopyDestination
    {
        static readonly Regex DeviceName = new Regex(
            @"^(CON|PRN|AUX|NUL|CONIN\$|CONOUT\$|COM[0-9¹²³]|LPT[0-9¹²³]) *(\.|$)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        internal static string FilePath(string folder, string name)
        {
            if (string.IsNullOrWhiteSpace(name) || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
                name.EndsWith(".", StringComparison.Ordinal) || name.EndsWith(" ", StringComparison.Ordinal) ||
                DeviceName.IsMatch(name))
                throw new CopyException("Назва файла непридатна для Windows.");
            if (Formats.Identify(name, MediaKind.Other) == MediaKind.Other)
                throw new CopyException("Невідоме розширення медіафайла.");
            return Path.Combine(folder, name);
        }

        internal static void CheckDirectory(string path)
        {
            for (var dir = new DirectoryInfo(path); dir != null; dir = dir.Parent)
            {
                if ((File.GetAttributes(dir.FullName) & FileAttributes.ReparsePoint) != 0)
                    throw new CopyException("У шляху є посилання. Вибери звичайну локальну папку.");
            }
        }

        internal static void RequireUnused(string path)
        {
            if (File.Exists(path) || Directory.Exists(path))
                throw new CopyException("Це ім’я вже зайняте. Вибери іншу папку. Наявні файли залишилися без змін.");
        }

        internal static DriveInfo CheckDrive(string root)
        {
            if (string.IsNullOrEmpty(root) || !Regex.IsMatch(root, @"^[A-Za-z]:\\") || !Directory.Exists(root))
                throw new CopyException("Вибери наявну папку на локальному диску.");
            string folder = Path.GetFullPath(root);
            var drive = new DriveInfo(Path.GetPathRoot(folder));
            if (drive.DriveType != DriveType.Fixed && drive.DriveType != DriveType.Removable)
                throw new CopyException("Вибери папку на локальному або знімному диску.");
            CheckDirectory(folder);
            return drive;
        }

        internal static string Prepare(string root, MediaItem item, string targetName)
        {
            if (!(item.Bytes > 0))
                throw new CopyException("Файл порожній або розмір невідомий. Повтори сканування.");
            var drive = CheckDrive(root);
            string path = FilePath(Path.GetFullPath(root), targetName);
            RequireUnused(path);
            if (drive.AvailableFreeSpace < item.Bytes.Value)
                throw new CopyException("Недостатньо вільного місця на диску. Вибери іншу папку.");
            return path;
        }
    }
}
